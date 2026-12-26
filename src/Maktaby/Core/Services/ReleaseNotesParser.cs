using Maktaby.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Maktaby.Core.Services;

/// <summary>
/// Turns a GitHub release body into the complete, display-ready change list.
/// </summary>
/// <remarks>
/// <para>
/// The body we generate has this shape:
/// <code>
/// ### Maktaby 1.0.34
/// &gt; **Pre-release** ...
/// **Download**
/// | Asset | Size | ... |
/// **SHA-256**
/// ```
/// abc123  Maktaby-....exe
/// ```
/// ### Changes
/// **Highlights**
/// - feat: add a thing
/// **Fixed**
/// - fix: correct another thing
/// **Internal**
/// - chore: bump something
/// </code>
/// so the parser reads everything that follows <c>### Changes</c> (or the whole body when a
/// release has no Changes heading) and keeps every heading and bullet. It never drops
/// sections or caps the number of bullets: the prompt scrolls the full changelog instead of
/// showing a truncated preview.
/// </para>
/// <para>
/// Markdown scaffolding is cleaned only where it would make the text unreadable in a plain
/// text prompt; link targets and bullet text are preserved. The parser stays tolerant: a
/// blank body yields nothing rather than throwing, and the prompt degrades to the release
/// page link.
/// </para>
/// </remarks>
public static class ReleaseNotesParser
{
    /// <summary>Headings that introduce the change list, matched case-insensitively.</summary>
    private static readonly string[] ChangesHeadings =
    {
        "changes", "what's changed", "whats changed", "change log", "changelog",
    };

    // Markdown links keep both the label and the target: dropping either loses information.
    private static readonly Regex LinkPattern = new(
        @"\[(?<label>[^\]]*)\]\((?<url>[^)]*)\)", RegexOptions.Compiled);
    private static readonly Regex ConventionalPrefix = new(
        @"^(?<type>[a-z]+)(\((?<scope>[^)]*)\))?!?:\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Parses a release body into display-ready sections. Never throws; returns an empty list for
    /// anything it does not recognize.
    /// </summary>
    public static IReadOnlyList<ReleaseNotesSection> Parse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) { return Array.Empty<ReleaseNotesSection>(); }

        var lines = body.Replace("\r\n", "\n").Split('\n');

        int start = FindChangesStart(lines);
        bool hasChangesHeading = start >= 0;
        if (!hasChangesHeading)
        {
            // Hand-written releases often omit a "Changes" heading. Parse the whole body
            // instead of returning nothing and losing the entire changelog.
            start = 0;
        }

        var sections = new List<ReleaseNotesSection>();
        string? title = null;
        var items = new List<string>();
        bool inFence = false;

        void Flush()
        {
            if (title is null) { return; }
            if (items.Count > 0)
            {
                sections.Add(new ReleaseNotesSection
                {
                    Title = title,
                    Items = items.ToArray(),
                    HiddenItemCount = 0,
                });
            }
            title = null;
            items.Clear();
        }

        for (int i = start; i < lines.Length; i++)
        {
            var line = lines[i].Trim();

            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                // Fenced blocks in the generated body hold SHA-256 hashes, and rendering 64
                // hex characters per installer as a bullet helps nobody.
                inFence = !inFence;
                continue;
            }
            if (inFence || line.Length == 0) { continue; }

            if (line.StartsWith("|", StringComparison.Ordinal)) { continue; }   // table row
            if (line.StartsWith("![", StringComparison.Ordinal)) { continue; }   // badge
            if (IsCompareFooter(line)) { continue; }

            var heading = HeadingText(line);
            if (heading is not null)
            {
                Flush();
                title = heading;
                continue;
            }

            var item = BulletText(line) ?? ParagraphText(line);
            if (item is not null)
            {
                if (title is null)
                {
                    // Text with no heading: only a fallback body (no Changes heading) has
                    // nowhere else to go, so give it an implicit section instead of losing it.
                    if (hasChangesHeading) { continue; }
                    title = "Changes";
                }
                items.Add(item);
            }
        }

        Flush();
        return sections;
    }

    /// <summary>Index of the first line after the changes heading, or -1.</summary>
    private static int FindChangesStart(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            var heading = HeadingText(lines[i].Trim());
            if (heading is null) { continue; }
            if (ChangesHeadings.Contains(heading!.ToLowerInvariant())) { return i + 1; }
        }
        return -1;
    }

    /// <summary>
    /// The text of a markdown heading - <c>###</c>, <c>##</c> or a bold label - or null if the
    /// line is not a heading. Bold is included because that is what the workflow emits for its
    /// buckets.
    /// </summary>
    private static string? HeadingText(string line)
    {
        if (line.StartsWith("#", StringComparison.Ordinal))
        {
            return line.TrimStart('#').Trim('*', ' ', '\t').Trim();
        }

        if (line.Length > 4 && line[0] == '*' && line[^1] == '*' && line[1] == '*' && line[^2] == '*')
        {
            var text = line.Trim('*').Trim();
            // "**Pre-release** - built from..." is a bold phrase inside a sentence, not a heading.
            if (text.Length == 0 || line.Length > text.Length + 8) { return null; }
            return text;
        }

        return null;
    }

    private static string? BulletText(string line)
    {
        if (line.Length < 3) { return null; }
        if (!(line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal)))
        {
            return null;
        }

        var text = Clean(line[2..].Trim());
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Plain prose lines inside a changes section are kept as items too, so hand-written
    /// release notes (which are not only bullets) are not silently discarded.
    /// </summary>
    private static string? ParagraphText(string line)
    {
        if (line.StartsWith(">", StringComparison.Ordinal)) { return null; }
        if (line.StartsWith("<", StringComparison.Ordinal)) { return null; }
        if (line.All(c => c is '-' or '*' or '_' or ' ')) { return null; }   // horizontal rule
        var text = Clean(line);
        return text.Length == 0 ? null : text;
    }

    private static bool IsCompareFooter(string line) =>
        line.StartsWith("[Compare", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("**Full Changelog", StringComparison.OrdinalIgnoreCase);

    /// <summary>Markdown and conventional-commit scaffolding off one item, without dropping
    /// content (links, issue references and trailing details are preserved).</summary>
    private static string Clean(string text)
    {
        // "... (scope): subject" -> "subject". The type is already encoded by the section it is in,
        // so "fix: " in front of a bullet under Fixed is pure noise.
        text = ConventionalPrefix.Replace(text, string.Empty);

        text = LinkPattern.Replace(text, match =>
        {
            var label = match.Groups["label"].Value.Trim();
            var url = match.Groups["url"].Value.Trim();
            if (url.Length == 0) { return label; }
            if (label.Length == 0 || string.Equals(label, url, StringComparison.Ordinal)) { return url; }
            return $"{label} ({url})";
        });

        text = text.Replace("`", string.Empty);
        text = text.Replace("**", string.Empty).Replace("*", string.Empty);

        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
