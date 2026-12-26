using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Maktaby.Core.Services;

/// <summary>
/// Checks GitHub Releases for a newer Maktaby build.
/// </summary>
/// <remarks>
/// Unauthenticated by design. A shipped desktop app cannot hold a GitHub token — it would be
/// readable by every user of the app — so the repository has to stay public for this to work
/// at all, and a private repo answers 404 (which surfaces as
/// <see cref="UpdateCheckStatus.Unavailable"/>, never as "no update").
/// <para>
/// Every failure mode is a value, not an exception: a desktop app that throws because a Wi-Fi
/// router rebooted would be reporting its own bug as an outage.
/// </para>
/// </remarks>
public sealed class UpdateService : IUpdateService, IDisposable
{
    private const string RepoOwner = "ezhassen";
    private const string RepoName = "Maktaby";
    private const string UserAgent = "Maktaby-Desktop-UpdateCheck";

    /// <summary>Only the release channel is needed, not every release ever.</summary>
    private const int ReleasesToFetch = 10;

    /// <summary>Asset naming convention the release workflow publishes:
    /// <c>Maktaby-&lt;version&gt;-&lt;arch&gt;-setup.exe</c> for a framework-dependent build and
    /// <c>…-setup-full.exe</c> for a self-contained one. Neither the architecture token nor
    /// the flavor suffix is hard-coded here - both are matched against the running process,
    /// so adding an arm64 or a full release to the same tag needs no change beyond what
    /// <see cref="InstallFlavorInfo"/> already knows.</summary>
    /// <remarks>
    /// Living on the class rather than on a constant is deliberate: the suffix moved into
    /// <see cref="InstallFlavorInfo"/> when self-contained builds shipped, and a private copy
    /// here is how the updater would have kept offering the wrong flavor.
    /// </remarks>
    private static string InstallerAssetSuffix(Architecture architecture, InstallFlavor flavor) =>
        $"{ArchitectureToken(architecture)}{InstallFlavorInfo.AssetSuffix(flavor)}";

    /// <summary>Architecture token in a release asset name -> the process architecture it
    /// serves. Extended (not replaced) as new runtimes ship: an unknown token simply matches
    /// nothing, and the check degrades to "no installer for this machine" rather than
    /// offering the wrong build.</summary>
    private static readonly IReadOnlyDictionary<string, Architecture> s_archTokens =
        new Dictionary<string, Architecture>(StringComparer.OrdinalIgnoreCase)
        {
            ["x64"] = Architecture.X64,
            ["amd64"] = Architecture.X64,
            ["x86"] = Architecture.X86,
            ["win32"] = Architecture.X86,
            ["arm64"] = Architecture.Arm64,
        };

    private static readonly JsonSerializerOptions s_json = new()
    {
        PropertyNameCaseInsensitive = true,

        // REQUIRED, not cosmetic: GitHub's REST API returns snake_case (tag_name,
        // browser_download_url, published_at). PropertyNameCaseInsensitive only folds CASE -
        // it does not fold underscores - so without this policy every DTO field silently
        // deserialises to its default and the checker reports "up to date" against a repo
        // that clearly has newer releases. Caught by running the real service against
        // api.github.com/repos/ezhassen/Maktaby/releases.
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly HttpClient _http;

    public UpdateService() : this(null) { }

    public UpdateService(HttpMessageHandler? handler)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(20);
        // GitHub rejects API requests without a User-Agent outright (403).
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public async Task<UpdateCheckResult> CheckAsync(
        UpdateChannel channel,
        string currentVersion,
        string? skippedVersion,
        CancellationToken cancellationToken = default)
    {
        if (!SemVersion.TryParse(currentVersion, out var current))
        {
            // A dev build (no tag reachable) has no meaningful comparison. Not an error.
            return new UpdateCheckResult
            {
                Status = UpdateCheckStatus.Unavailable,
                Diagnostic = $"Cannot parse the running version '{currentVersion}'.",
            };
        }

        var effective = ResolveChannel(channel, current);

        List<ReleaseDto> releases;
        try
        {
            releases = await FetchAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            // HttpClient surfaces its own timeout as TaskCanceledException, not OCE.
            return Fail($"Request timed out: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            return Fail(ex.Message);
        }
        catch (JsonException ex)
        {
            return Fail($"Malformed release JSON: {ex.Message}");
        }

        if (releases.Count == 0)
        {
            return Fail("No releases returned.");
        }

        ReleaseDto? bestRelease = null;
        SemVersion? bestVersion = null;

        foreach (var release in releases)
        {
            if (release.Draft) { continue; }

            // Stable is stable-only. Beta (and Auto resolved to Beta for a prerelease build)
            // considers BOTH prereleases and stable releases: if the beta series has no newer
            // release but a newer stable exists, that stable is the best available upgrade
            // (and if a newer beta exists, SemVer ordering picks the highest overall).
            if (effective == UpdateChannel.Stable && release.Prerelease) { continue; }

            if (!SemVersion.TryParse(release.TagName, out var candidate)) { continue; }

            // Drafts and non-upgrades are not "newer". Keep scanning every release and pick
            // the highest SemVer newer than the running build rather than trusting API order
            // (published order can differ from version order across channels).
            if (!current.IsOlderThan(candidate)) { continue; }

            if (bestVersion is null || candidate.CompareTo(bestVersion) > 0)
            {
                bestVersion = candidate;
                bestRelease = release;
            }
        }

        if (bestRelease is null || bestVersion is null)
        {
            return new UpdateCheckResult { Status = UpdateCheckStatus.UpToDate };
        }

        var asset = SelectInstaller(bestRelease.Assets);
        if (asset is null)
        {
            // Name what was actually looked for: "no installer" and "no installer for a
            // self-contained copy of an x64 build" are different bugs to go looking for.
            var running = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
            return Fail($"Release {bestRelease.TagName} has no '{InstallerAssetSuffix(running, InstallFlavorInfo.Current)}' asset.");
        }

        if (!string.IsNullOrWhiteSpace(skippedVersion) &&
            SemVersion.TryParse(skippedVersion, out var skipped) &&
            skipped.CompareTo(bestVersion) == 0)
        {
            // "Skip this version" applies to exactly this version, not to everything newer.
            return new UpdateCheckResult
            {
                Status = UpdateCheckStatus.Skipped,
                Update = BuildInfo(bestRelease, bestVersion, asset),
            };
        }

        return new UpdateCheckResult
        {
            Status = UpdateCheckStatus.UpdateAvailable,
            Update = BuildInfo(bestRelease, bestVersion, asset),
        };
    }

    /// <summary>Auto follows the installed build: a beta install tracks the beta line (which
    /// also accepts a newer stable fallback), a stable install tracks stable only.</summary>
    private static UpdateChannel ResolveChannel(UpdateChannel requested, SemVersion current)
    {
        if (requested != UpdateChannel.Auto) { return requested; }
        return current.IsPreRelease ? UpdateChannel.Beta : UpdateChannel.Stable;
    }

    private async Task<List<ReleaseDto>> FetchAsync(CancellationToken cancellationToken)
    {
        var url = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases?per_page={ReleasesToFetch}";
        using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            // Deliberately does not throw; the status is folded into a diagnostic.
            throw new HttpRequestException(
                $"GitHub API returned {(int)response.StatusCode} ({response.StatusCode}).");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<List<ReleaseDto>>(json, s_json) ?? new List<ReleaseDto>();
    }

    /// <summary>
    /// Picks the installer for the architecture AND the flavor this process is running on.
    /// </summary>
    /// <remarks>
    /// Ordered by decreasing confidence, because picking the wrong one is worse than picking
    /// none - a user would be offered an arm64 setup on an x64 machine and it would fail
    /// mid-install:
    /// <list type="number">
    ///   <item><description>the exact <c>-&lt;arch&gt;-setup[-full].exe</c> this build needs;</description></item>
    ///   <item><description>the same architecture, the other flavor (a release that ships
    ///   only one of the two - upgrading to it is a real change, but it is never offered
    ///   while the exact one exists);</description></item>
    ///   <item><description>any other arch-tagged <c>.exe</c> for this architecture, preferring
    ///   an un-flavored name (covers the older <c>Maktaby.1.0.32-beta-x64.exe</c> naming);</description></item>
    ///   <item><description>a single un-tagged <c>.exe</c>, only when it is unambiguously the
    ///   only one;</description></item>
    ///   <item><description>nothing - several candidates, or none for this architecture.</description></item>
    /// </list>
    /// </remarks>
    private static ReleaseAssetDto? SelectInstaller(ReleaseAssetDto[]? assets)
    {
        if (assets is null || assets.Length == 0) { return null; }

        var running = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
        var flavor = InstallFlavorInfo.Current;

        // 1. The conventional name for this architecture and this build type.
        var wanted = InstallerAssetSuffix(running, flavor);
        var exact = assets.FirstOrDefault(a =>
            a.Name is not null
            && a.Name.EndsWith(wanted, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) { return exact; }

        var executables = assets
            .Where(a => !string.IsNullOrEmpty(a.Name) && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        // 2. Right architecture, the other flavor.
        var otherFlavor = executables.FirstOrDefault(a =>
            TokenFor(a.Name!) == running && InstallFlavorInfo.FlavorFromAssetName(a.Name) is not null);
        if (otherFlavor is not null) { return otherFlavor; }

        // 3. Any arch-tagged executable that matches the running process. Un-flavored names
        //    first: a legacy asset is "whatever you already have", whereas a flavored one is
        //    explicitly a different build type and belongs in step 2, not here.
        var tagged = executables
            .Where(a => TokenFor(a.Name!) == running)
            .OrderBy(a => InstallFlavorInfo.FlavorFromAssetName(a.Name) is not null ? 1 : 0)
            .FirstOrDefault();
        if (tagged is not null) { return tagged; }

        // 4. A lone untagged executable is safe only when there is exactly one; two or more
        //    would be a guess between architectures.
        var untagged = executables.Where(a => TokenFor(a.Name!) is null).ToArray();
        if (untagged.Length == 1) { return untagged[0]; }

        return null;
    }

    /// <summary>The architecture token for the running process, e.g. <c>x64</c>.</summary>
    private static string ArchitectureToken(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "x86",
        Architecture.Arm64 => "arm64",
        _ => architecture.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// Reads the architecture out of an asset name, or null when it carries none.
    /// Only tokens that actually separate words count, so a version like "1.0.3" is not
    /// mistaken for an architecture.
    /// </summary>
    private static Architecture? TokenFor(string assetName)
    {
        var stem = Path.GetFileNameWithoutExtension(assetName);
        if (string.IsNullOrEmpty(stem)) { return null; }

        foreach (var (token, architecture) in s_archTokens)
        {
            // Require a separator before the token, so "x64" matches in "beta-x64" and
            // "-x64-setup" but never inside a longer word.
            if (stem.Contains($"-{token}", StringComparison.OrdinalIgnoreCase)
                || stem.EndsWith(token, StringComparison.OrdinalIgnoreCase))
            {
                return architecture;
            }
        }

        return null;
    }

    private static UpdateInfo BuildInfo(ReleaseDto release, SemVersion candidate, ReleaseAssetDto asset)
    {
        var notes = ReleaseNotesParser.Parse(release.Body);

        return new UpdateInfo
        {
            // candidate.ToString() drops the 'v' prefix and any '+sha', so the displayed and
            // compared versions are the same string the app would have written to disk.
            Version = candidate.ToString(),
            TagName = release.TagName ?? candidate.ToString(),
            DownloadUrl = asset.BrowserDownloadUrl ?? string.Empty,
            Sha256 = ParseDigest(asset.Digest),
            SizeBytes = asset.Size,
            IsPreRelease = release.Prerelease,
            PublishedAt = release.PublishedAt,
            ReleasePageUrl = release.HtmlUrl ?? string.Empty,
            Notes = notes,
            ReleaseNotes = Flatten(notes),
        };
    }

    /// <summary>
    /// Plain-text form of the complete parsed notes, for callers that want a single string.
    /// The prompt renders <see cref="UpdateInfo.Notes"/> instead; neither is truncated.
    /// </summary>
    private static string? Flatten(IReadOnlyList<ReleaseNotesSection> notes)
    {
        if (notes.Count == 0) { return null; }

        var lines = new List<string>();
        foreach (var section in notes)
        {
            lines.Add(section.Title);
            lines.AddRange(section.Items.Select(i => "- " + i));
        }

        return string.Join('\n', lines);
    }

    /// <summary>GitHub returns <c>sha256:&lt;hex&gt;</c>; store the bare lowercase hex.</summary>
    private static string ParseDigest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) { return string.Empty; }
        var value = digest.Trim();
        int colon = value.IndexOf(':');
        if (colon >= 0) { value = value[(colon + 1)..]; }
        return value.Trim().ToLowerInvariant();
    }

    private static UpdateCheckResult Fail(string diagnostic) => new()
    {
        Status = UpdateCheckStatus.Unavailable,
        Diagnostic = diagnostic,
    };

    public void Dispose() => _http.Dispose();

    // ---- DTOs: only the fields actually read, so a GitHub schema addition cannot break us.
    private sealed class ReleaseDto
    {
        public string? TagName { get; set; }
        public bool Draft { get; set; }
        public bool Prerelease { get; set; }
        public string? HtmlUrl { get; set; }
        public string? Body { get; set; }
        public DateTimeOffset? PublishedAt { get; set; }
        public ReleaseAssetDto[]? Assets { get; set; }
    }

    private sealed class ReleaseAssetDto
    {
        public string? Name { get; set; }
        public long Size { get; set; }
        public string? BrowserDownloadUrl { get; set; }

        /// <summary>Present on current GitHub (e.g. <c>sha256:ab12…</c>). Null on older ones
        /// and on API responses from a private repo.</summary>
        public string? Digest { get; set; }
    }
}
