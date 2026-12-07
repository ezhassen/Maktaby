using System.IO;

namespace Maktaby.Core.Services;

/// <summary>
/// Folder/slug validation shared by the web and native widget editors. The slug is the widget's
/// folder name, so the rules are the Windows file-name rules plus a duplicate check.
/// </summary>
public static class WidgetSlugRules
{
    /// <summary>Returns null when the name is usable, otherwise the user-facing reason.</summary>
    public static string? Validate(string? value, Func<string, bool>? exists = null)
    {
        string name = (value ?? "").Trim();
        if (name.Length == 0)
        {
            return "Name is required.";
        }

        var bad = name.Distinct().Where(c => Path.GetInvalidFileNameChars().Contains(c)).ToArray();
        if (bad.Length > 0)
        {
            return $"Name contains invalid characters: {string.Join(" ", bad.Select(c => $"'{c}'"))}.";
        }

        if (name.EndsWith('.') || name.EndsWith(' '))
        {
            return "Name cannot end with a dot or space.";
        }

        if (name is "." or "..")
        {
            return "Name is reserved.";
        }

        string stem = name.ToUpperInvariant().Split('.')[0];
        if (stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
        {
            return $"'{stem}' is a reserved Windows name.";
        }

        if (exists is not null && exists(name))
        {
            return $"A widget named '{name}' already exists.";
        }

        return null;
    }
}
