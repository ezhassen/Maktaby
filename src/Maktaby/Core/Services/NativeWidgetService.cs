using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Shared;
using Maktaby.WidgetSdk;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Appearance;

namespace Maktaby.Core.Services;

/// <summary>Discovery + instantiation for native (DLL / source-compiled) widgets living in
/// the shared UserWidgets root. Folder identity is the slug; <c>nwidget.json</c> presence
/// decides ownership (see <see cref="WidgetFolder"/>) so web folders are never touched
/// here. Heavy work (Roslyn compile, assembly load) happens off the UI thread — callers
/// must offload it; instantiation and thumbnail rendering require the UI thread.</summary>
public sealed class NativeWidgetService : INativeWidgetService
{
    private readonly ISettingsService _settings;

    public NativeWidgetService(ISettingsService settings)
    {
        _settings = settings;
    }
    public string UserWidgetsRoot => Path.Combine(SettingsService.AppDataDir, "UserWidgets");
    public string NativeCacheRoot => Path.Combine(SettingsService.AppDataDir, "NativeCache");

    public string AppWidgetsRoot
    {
        get
        {
            var baseDir = AppContext.BaseDirectory;
            var candidate = Path.Combine(baseDir, "NativeWidgets");
            if (Directory.Exists(candidate)) return candidate;
            try
            {
                var dev = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "src", "Maktaby", "NativeWidgets"));
                if (Directory.Exists(dev)) return dev;
                var dev2 = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "NativeWidgets"));
                if (Directory.Exists(dev2)) return dev2;
            }
            catch { }
            return candidate;
        }
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<string, PluginLoadContext> _contexts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Slugs whose shipped <c>plugin.dll</c> failed to bind against this build. The file
    /// lives in the install folder and may be read-only, so it cannot be deleted the way a
    /// cached build is; remembering the verdict is what stops it being offered again.</summary>
    private readonly HashSet<string> _prebuiltDisabled = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Slugs whose source-compile cache has already been dropped as superseded.</summary>
    private readonly HashSet<string> _supersededCleaned = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string>? _trust;

    public IReadOnlyList<NativeWidgetInfo> GetAvailableWidgets()
    {
        var list = new List<NativeWidgetInfo>();
        list.AddRange(GetAppWidgets());
        list.AddRange(GetUserWidgets());
        return list;
    }

    public IReadOnlyList<NativeWidgetInfo> GetAppWidgets() => EnumerateWidgets(AppWidgetsRoot, NativeWidgetSource.App);
    public IReadOnlyList<NativeWidgetInfo> GetUserWidgets() => EnumerateWidgets(UserWidgetsRoot, NativeWidgetSource.User);

    private IReadOnlyList<NativeWidgetInfo> EnumerateWidgets(string root, NativeWidgetSource source)
    {
        var result = new List<NativeWidgetInfo>();
        if (!Directory.Exists(root)) return result;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            try
            {
                var name = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.')) continue; // e.g. .cache
                if (WidgetFolder.PeekKind(dir) != WidgetFolderKind.Native) continue;
                var info = TryGetWidget(name, source);
                if (info is not null) result.Add(info);
            }
            catch { }
        }
        return result;
    }

    public NativeWidgetInfo? TryGetWidget(string slug, NativeWidgetSource source)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        slug = SanitizeSlug(slug);
        var root = source == NativeWidgetSource.App ? AppWidgetsRoot : UserWidgetsRoot;
        var folder = Path.Combine(root, slug);
        if (!Directory.Exists(folder)) return null;
        if (WidgetFolder.PeekKind(folder) != WidgetFolderKind.Native) return null;

        var manifestPath = Path.Combine(folder, WidgetFolder.NativeManifestFileName);
        if (!File.Exists(manifestPath))
            return new NativeWidgetInfo(slug, source, folder, NativeWidgetManifest.DefaultFor(slug),
                ResolveThumbnail(folder, null, source), "Missing nwidget.json.");
        NativeWidgetManifest? manifest;
        try
        {
            manifest = NativeWidgetManifest.TryParse(File.ReadAllText(manifestPath, Encoding.UTF8), slug, out var error);
            if (manifest is null)
                return new NativeWidgetInfo(slug, source, folder, NativeWidgetManifest.DefaultFor(slug),
                    ResolveThumbnail(folder, null, source), error ?? "Unparsable nwidget.json.");
        }
        catch (Exception ex)
        {
            return new NativeWidgetInfo(slug, source, folder, NativeWidgetManifest.DefaultFor(slug),
                ResolveThumbnail(folder, null, source), ex.Message);
        }
        return new NativeWidgetInfo(slug, source, folder, manifest, ResolveThumbnail(folder, manifest.Thumbnail, source), null);
    }

    public NativeWidgetInfo? TryGetWidget(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        return TryGetWidget(slug, NativeWidgetSource.User) ?? TryGetWidget(slug, NativeWidgetSource.App);
    }

    public NativeWidgetInfo? TryGetWidgetForContainer(DesktopItemContainer container)
    {
        if (container.Type != DesktopItemContainerType.NativeWidget) return null;
        if (string.IsNullOrWhiteSpace(container.NativeWidgetName)) return null;
        return TryGetWidget(container.NativeWidgetName);
    }

    public bool WidgetExists(string slug) =>
        !string.IsNullOrWhiteSpace(slug) && Directory.Exists(Path.Combine(UserWidgetsRoot, SanitizeSlug(slug)));

    public void DeleteWidget(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return;
        slug = SanitizeSlug(slug);
        lock (_gate) UnloadLocked(slug);
        Forget(slug);
        var folder = Path.Combine(UserWidgetsRoot, slug);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    public string CreateUserWidget(string desiredName, string manifestJson, IReadOnlyDictionary<string, string> sources)
    {
        var baseSlug = SanitizeSlug(desiredName);
        var slug = baseSlug;
        for (int suffix = 1; Directory.Exists(Path.Combine(UserWidgetsRoot, slug)); suffix++)
        {
            slug = baseSlug + suffix;
        }

        var folder = Path.Combine(UserWidgetsRoot, slug);
        Directory.CreateDirectory(folder);
        WriteWidgetFiles(folder, manifestJson, sources);
        Refresh();
        Serilog.Log.Information($"Native widget created: {slug}");
        return slug;
    }

    public void UpdateUserWidget(string slug, string manifestJson, IReadOnlyDictionary<string, string> sources)
    {
        slug = SanitizeSlug(slug);
        var folder = Path.Combine(UserWidgetsRoot, slug);
        Directory.CreateDirectory(folder);

        // Sources are the widget now: a file the editor no longer shows must not linger and
        // compile alongside the new ones.
        foreach (var stale in Directory.EnumerateFiles(folder, "*.cs", SearchOption.TopDirectoryOnly))
        {
            try { File.Delete(stale); } catch { }
        }

        WriteWidgetFiles(folder, manifestJson, sources);
        Refresh();
        Serilog.Log.Information($"Native widget updated: {slug}");
    }

    private static void WriteWidgetFiles(string folder, string manifestJson, IReadOnlyDictionary<string, string> sources)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(Path.Combine(folder, WidgetFolder.NativeManifestFileName), manifestJson ?? "{}", utf8);
        foreach (var (name, content) in sources)
        {
            var fileName = Path.GetFileName(name);
            if (string.IsNullOrWhiteSpace(fileName) || !fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Source name '{name}' must be a .cs file name.", nameof(sources));
            }
            File.WriteAllText(Path.Combine(folder, fileName), content ?? "", utf8);
        }
    }

    public void Refresh()
    {
        lock (_gate)
        {
            foreach (var slug in _contexts.Keys.ToList()) UnloadLocked(slug);
        }
    }

    // ---- trust-on-first-use consent store -----------------------------------------------
    //
    // There is no in-process sandbox on modern .NET: a plugin is full-trust code. The
    // shippable control is consent + fail-closed identity: user widgets load only after
    // the user trusted that exact content hash (gallery Place prompts once per hash);
    // changed content returns to untrusted and windows refuse to load it until re-placed.
    // Built-in (App) widgets ship with the app and are implicitly trusted.

    private string TrustFilePath => Path.Combine(SettingsService.AppDataDir, "NativeTrust.json");

    private Dictionary<string, string> TrustMap()
    {
        lock (_gate)
        {
            if (_trust is not null) return _trust;
            try
            {
                if (File.Exists(TrustFilePath))
                {
                    var map = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                        File.ReadAllText(TrustFilePath, Encoding.UTF8));
                    if (map is not null)
                    {
                        _trust = new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
                        return _trust;
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning($"Native trust store unreadable, starting empty: {ex.Message}");
            }
            _trust = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return _trust;
        }
    }

    private void SaveTrustLocked()
    {
        try
        {
            Directory.CreateDirectory(SettingsService.AppDataDir);
            File.WriteAllText(TrustFilePath,
                System.Text.Json.JsonSerializer.Serialize(_trust, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning($"Native trust store save failed: {ex.Message}");
        }
    }

    public bool IsTrusted(NativeWidgetInfo widget)
    {
        try
        {
            if (widget.Source == NativeWidgetSource.App) return true;
            var hash = GetContentHash(widget);
            if (hash is null) return false;
            lock (_gate) return TrustMap().TryGetValue(widget.Slug, out var trusted) && trusted == hash;
        }
        catch { return false; }
    }

    public void Trust(NativeWidgetInfo widget)
    {
        try
        {
            var hash = GetContentHash(widget);
            if (hash is null) return;
            lock (_gate)
            {
                TrustMap()[widget.Slug] = hash;
                SaveTrustLocked();
            }
            Serilog.Log.Information($"Native widget trusted: {widget.Slug} ({hash[..12]})");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning($"Native trust record failed: {ex.Message}");
        }
    }

    public void Forget(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return;
        lock (_gate)
        {
            if (TrustMap().Remove(slug)) SaveTrustLocked();
        }
    }

    public Task<string?> GenerateThumbnailAsync(NativeWidgetInfo widget, int width = 480, int height = 270, bool force = false)
    {
        // No async work inside (single offscreen frame); the Task shape mirrors the web
        // path so gallery code stays uniform. Must run on the UI thread (STA).
        return Task.FromResult(GenerateThumbnail(widget, width, height, force));
    }

    private string? GenerateThumbnail(NativeWidgetInfo widget, int width, int height, bool force)
    {
        try
        {
            if (widget.LoadError is not null) return null;
            // Rendering executes plugin code: trusted content only (same gate as hosting).
            if (!IsTrusted(widget)) return null;
            // Never write into the app install dir: built-in widgets render into the
            // shared %AppData% thumbnail cache, user widgets next to their manifest.
            string thumbPath = widget.Source == NativeWidgetSource.App
                ? Path.Combine(SettingsService.AppDataDir, "WidgetThumbnails", widget.Slug + ".png")
                : Path.Combine(widget.FolderPath,
                    string.IsNullOrWhiteSpace(widget.Manifest.Thumbnail) ? "thumbnail.png" : widget.Manifest.Thumbnail!);
            if (!force && File.Exists(thumbPath)) return thumbPath;
            width = Math.Clamp(width, 16, 1024);
            height = Math.Clamp(height, 16, 1024);

            INativeWidget plugin;
            try { plugin = CreateInstance(GetAssemblyPath(widget), widget); }
            catch { return null; }
            try
            {
                FrameworkElement visual;
                try { visual = plugin.Visual; }
                catch { return null; }
                if (widget.Manifest.SupportsTheme)
                {
                    try { plugin.ApplyTheme(ResolveTheme()); } catch { }
                }
                // Offscreen layout at the target size: never parented, never visible.
                visual.Measure(new Size(width, height));
                visual.Arrange(new Rect(0, 0, width, height));
                visual.UpdateLayout();
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                Directory.CreateDirectory(Path.GetDirectoryName(thumbPath)!);
                if (File.Exists(thumbPath)) File.Delete(thumbPath);
                using var stream = File.Create(thumbPath);
                encoder.Save(stream);
                Serilog.Log.Information($"Native widget thumbnail: {widget.Slug} -> {thumbPath}");
                return thumbPath;
            }
            finally { try { plugin.Dispose(); } catch { } }
        }
        catch { return null; }
    }

    private string? ResolveTheme()
    {
        string? global = null;
        try { global = _settings.UserSettings.DefaultWebWidgetsTheme?.Trim().ToLowerInvariant(); } catch { }
        if (global == "dark") return "dark";
        if (global == "light") return "light";
        try
        {
            var app = ApplicationThemeManager.GetAppTheme();
            if (app == ApplicationTheme.Dark) return "dark";
            if (app == ApplicationTheme.Light) return "light";
            return ApplicationThemeManager.GetSystemTheme() == SystemTheme.Dark ? "dark" : "light";
        }
        catch { return null; }
    }

    public string? GetContentHash(NativeWidgetInfo widget)
    {
        try
        {
            // Assembly mode: hash the exact DLL bytes about to load.
            if (!string.IsNullOrWhiteSpace(widget.Manifest.Assembly))
            {
                var explicit_ = Path.Combine(widget.FolderPath, widget.Manifest.Assembly!);
                if (File.Exists(explicit_)) return HashFile(explicit_);
            }
            var dlls = Directory.EnumerateFiles(widget.FolderPath, "*.dll", SearchOption.TopDirectoryOnly).ToList();
            var sources = Directory.EnumerateFiles(widget.FolderPath, "*.cs", SearchOption.TopDirectoryOnly).ToList();
            if (sources.Count > 0) return ComputeSourceHash(widget.FolderPath);
            if (dlls.Count == 1) return HashFile(dlls[0]);
            // Ambiguous or missing: ResolveAssembly reports the actionable error.
            return null;
        }
        catch { return null; }
    }

    private static string HashFile(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(sha.ComputeHash(stream));
    }

    /// <summary>Content hash for a source folder: file names + bytes + SDK version.
    /// Shared by the trust check and the compile cache so both agree on identity.</summary>
    private static string ComputeSourceHash(string folder)
    {
        var sources = Directory.EnumerateFiles(folder, "*.cs", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        using var sha = SHA256.Create();
        void Feed(byte[] bytes) => sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        foreach (var file in sources)
        {
            Feed(Encoding.UTF8.GetBytes(Path.GetFileName(file) + "\0"));
            Feed(File.ReadAllBytes(file));
            Feed([(byte)0]);
        }
        foreach (var xaml in Directory.EnumerateFiles(folder, "*.xaml", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            Feed(Encoding.UTF8.GetBytes(Path.GetFileName(xaml) + "\0"));
            Feed(File.ReadAllBytes(xaml));
            Feed([(byte)0]);
        }
        // The SDK's ModuleVersionId, NOT its assembly version. The version comes from
        // MinVer/git tags, so it does not change for an uncommitted SDK edit: a rebuilt SDK
        // with different IL kept the same key and the cache served plugin DLLs compiled
        // against the previous ABI, which then failed at load with MissingMethodException.
        // With deterministic builds (the SDK default) the MVID is a content hash of the
        // compilation — stable across identical rebuilds, different the moment the SDK's IL
        // changes — which is exactly the identity a compile cache wants. Empty for dynamic
        // modules, hence the fallback.
        var sdkAssembly = typeof(INativeWidget).Assembly;
        var sdkId = sdkAssembly.ManifestModule.ModuleVersionId;
        Feed(Encoding.UTF8.GetBytes(sdkId == Guid.Empty
            ? "sdk:" + sdkAssembly.GetName().Version
            : "sdk:" + sdkId));
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexStringLower(sha.Hash!);
    }

    /// <summary>Resolves the plugin assembly, compiling sources first when needed.
    /// Thread-agnostic but BLOCKING (compile can take seconds) — call off the UI thread.</summary>
    public string GetAssemblyPath(NativeWidgetInfo widget)
    {
        if (widget.LoadError is not null)
            throw new NativeWidgetLoadException(widget.Slug, widget.LoadError);
        try
        {
            return ResolveAssembly(widget);
        }
        catch (NativeWidgetLoadException ex)
        {
            Serilog.Log.Warning(ex, $"Native widget resolve failed: {widget.Slug}");
            throw;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, $"Native widget resolve failed: {widget.Slug}");
            throw new NativeWidgetLoadException(widget.Slug, ex.Message, ex);
        }
    }

    /// <summary>Loads the assembly, resolves the widget type and instantiates it. MUST run
    /// on an STA/UI thread: plugin constructors build WPF visuals, and constructing them
    /// on an MTA thread throws (surfaced by Activator as TargetInvocationException).
    /// Keep constructors fast — this runs on the UI thread by design.</summary>
    public INativeWidget CreateInstance(string assemblyPath, NativeWidgetInfo widget)
    {
        if (widget.LoadError is not null)
            throw new NativeWidgetLoadException(widget.Slug, widget.LoadError);
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new NativeWidgetLoadException(widget.Slug,
                "CreateInstance must run on the UI (STA) thread. Resolve the assembly path " +
                "off-thread first, then instantiate on the UI thread.");
        try
        {
            var alc = GetOrLoadContext(widget, assemblyPath);
            var type = ResolveWidgetType(alc, assemblyPath, widget);
            var instance = Activator.CreateInstance(type);
            if (instance is not INativeWidget plugin)
                throw new NativeWidgetLoadException(widget.Slug, $"Type '{type.FullName}' does not implement INativeWidget.");
            Serilog.Log.Information($"Native widget instantiated: {widget.Slug} ({type.FullName})");
            return plugin;
        }
        catch (NativeWidgetLoadException ex)
        {
            Serilog.Log.Warning(ex, $"Native widget load failed: {widget.Slug}");
            throw;
        }
        catch (Exception ex)
        {
            if (IsAbiMismatch(ex))
            {
                EvictStaleBuild(assemblyPath, widget, ex);
                Serilog.Log.Warning(
                    $"Native widget '{widget.Slug}' was built against a different WidgetSdk and its cached " +
                    $"compile has been discarded; the next load rebuilds it from source. This is a cache-key " +
                    "miss, not a bug in the widget.");
            }
            else
            {
                Serilog.Log.Warning(ex, $"Native widget load failed: {widget.Slug}");
            }
            throw new NativeWidgetLoadException(widget.Slug, ex.Message, ex);
        }
    }

    /// <summary>True for the failure shapes that mean "this DLL was compiled against a
    /// different WidgetSdk", as opposed to the widget itself throwing. These are the CLR's
    /// late-binding failures, so they surface at the first call the new SDK no longer offers
    /// — typically inside the plugin constructor. See the cached-clock incident: a rebuilt SDK
    /// with an unchanged assembly version kept the old cache key and the widget died with
    /// <c>MissingMethodException</c> naming the overload that had changed shape.</summary>
    private static bool IsAbiMismatch(Exception ex)
    {
        // Scan the whole wrapper chain: the failure usually arrives wrapped in a
        // TargetInvocationException from the plugin constructor, which is where the first
        // call into the changed overload happens. Depth-capped so a self-referencing chain
        // cannot spin.
        int depth = 0;
        for (Exception? e = ex; e is not null && depth < 16; e = e.InnerException, depth++)
        {
            if (e is MissingMethodException or MissingFieldException
                       or TypeLoadException or FileLoadException) return true;
        }
        return false;
    }

    /// <summary>Drops a cached build that cannot bind to the current SDK: unload its collectible
    /// context and delete the dll/pdb, so the next <see cref="GetAssemblyPath"/> recompiles from
    /// source instead of serving the same broken bytes forever. Best-effort — a failure here is
    /// not worth masking the original load error.</summary>
    private void EvictStaleBuild(string assemblyPath, NativeWidgetInfo widget, Exception cause)
    {
        try
        {
            UnloadLocked(widget.Slug);
            string? dir = Path.GetDirectoryName(assemblyPath);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

            // Belt and braces: make sure this really is a cache directory we own before
            // deleting anything under it.
            var root = Path.GetFullPath(NativeCacheRoot);
            if (!Path.GetFullPath(dir).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                // Not ours to delete - the prebuilt DLL of an app widget, which lives in the
                // install folder and may well be read-only. Remember the verdict instead so
                // ResolveAssembly stops offering it and compiles from the sources beside it.
                // Without this the widget would fail on every single launch, forever: the stale
                // bytes can never be replaced because we are not allowed to overwrite them.
                if (HasSources(widget))
                {
                    lock (_gate) { _prebuiltDisabled.Add(widget.Slug); }
                    Serilog.Log.Warning(
                        $"Native widget '{widget.Slug}' ships a prebuilt assembly that does not match this " +
                        $"build ({cause.GetType().Name}); falling back to compiling its sources. Rebuild the " +
                        "widget prebuild output (Maktaby.WidgetPrebuild) to fix this permanently.");
                }
                return;
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
            {
                try { File.Delete(file); } catch { }
            }
            try { Directory.Delete(dir, recursive: true); } catch { }
            Serilog.Log.Information($"Native widget cache evicted: {widget.Slug} ({cause.GetType().Name})");
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, $"Native widget cache eviction failed: {widget.Slug}");
        }
    }

    /// <summary>
    /// Drops the source-compile cache of a widget that now loads a prebuilt assembly.
    /// </summary>
    /// <remarks>
    /// Installs that predate prebuilt app widgets carry a
    /// <c>NativeCache/&lt;slug&gt;/&lt;hash&gt;/plugin.dll</c> per widget, compiled on first use.
    /// Nothing ever deletes those now: the widget no longer compiles from source, so
    /// <c>PruneStaleBuilds</c> - which only runs after a successful compile - never fires for it.
    /// Without this they accumulate forever, and a stale DLL sitting in the cache is actively
    /// misleading when diagnosing a load problem.
    /// </remarks>
    private void EvictSupersededCache(NativeWidgetInfo widget)
    {
        try
        {
            lock (_gate)
            {
                if (!_supersededCleaned.Add(widget.Slug)) return;
            }

            string dir = Path.Combine(NativeCacheRoot, widget.Slug);
            if (!Directory.Exists(dir)) return;

            Directory.Delete(dir, recursive: true);
            Serilog.Log.Information(
                $"Native widget cache superseded by the prebuilt assembly and removed: {widget.Slug}");
        }
        catch (Exception ex)
        {
            // Pure housekeeping. A cache we failed to tidy must never block loading the widget.
            Serilog.Log.Debug(ex, $"Superseded cache cleanup failed: {widget.Slug}");
        }
    }

    private static bool HasSources(NativeWidgetInfo widget)
    {
        try
        {
            return Directory.EnumerateFiles(widget.FolderPath, "*.cs", SearchOption.AllDirectories).Any();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Legacy single-call shape (resolve + instantiate). Requires STA for the
    /// same reason as <see cref="CreateInstance(string, NativeWidgetInfo)"/>; prefer the
    /// split for UI responsiveness.</summary>
    public INativeWidget CreateInstance(NativeWidgetInfo widget) =>
        CreateInstance(GetAssemblyPath(widget), widget);

    private static string? ResolveThumbnail(string folder, string? name, NativeWidgetSource source)
    {
        try
        {
            var candidate = Path.Combine(folder, string.IsNullOrWhiteSpace(name) ? "thumbnail.png" : name!);
            if (File.Exists(candidate)) return candidate;
            var fallback = Path.Combine(folder, "thumbnail.png");
            if (!string.Equals(candidate, fallback, StringComparison.OrdinalIgnoreCase) && File.Exists(fallback))
                return fallback;
            // Built-ins live in the read-only install dir: generated thumbnails land in
            // the shared %AppData% cache instead (same convention as web widgets).
            if (source == NativeWidgetSource.App)
            {
                var cached = Path.Combine(SettingsService.AppDataDir, "WidgetThumbnails",
                    Path.GetFileName(folder) + ".png");
                if (File.Exists(cached)) return cached;
            }
        }
        catch { }
        return null;
    }

    // ---- assembly resolution (explicit DLL vs compiled sources) ---------------------------

    private string ResolveAssembly(NativeWidgetInfo widget)
    {
        var folder = widget.FolderPath;
        List<string> getSources() => Directory.EnumerateFiles(folder, "*.cs", SearchOption.TopDirectoryOnly).ToList();

        bool prebuiltUsable;
        lock (_gate) { prebuiltUsable = !_prebuiltDisabled.Contains(widget.Slug); }

        if (prebuiltUsable && !string.IsNullOrWhiteSpace(widget.Manifest.Assembly))
        {
            var explicit_ = Path.Combine(folder, widget.Manifest.Assembly!);
            if (File.Exists(explicit_))
            {
                EvictSupersededCache(widget);
                return explicit_;
            }

            // "assembly" names a build artifact, so it can legitimately be absent: a fresh clone
            // that has not run the prebuilder, or a `dotnet run` from bin before it. Throwing
            // here would take the widget out of the gallery on a machine that is merely
            // un-built, when the sources sitting next to it would compile perfectly well.
            var sources1 = getSources();
            if (sources1.Count > 0)
            {
                Serilog.Log.Information(
                    $"Native widget '{widget.Slug}': assembly '{widget.Manifest.Assembly}' is missing, " +
                    "compiling from the sources in the folder instead.");
                return CompileSources(widget, sources1);
            }
            throw new NativeWidgetLoadException(widget.Slug, $"Assembly '{widget.Manifest.Assembly}' not found.");
        }

        // A prebuilt assembly that already proved it cannot bind (see EvictStaleBuild) is
        // skipped from here on, and the sources beside it take over.
        var sources = getSources();
        if (!prebuiltUsable && !string.IsNullOrWhiteSpace(widget.Manifest.Assembly) && sources.Count > 0)
        {
            return CompileSources(widget, sources);
        }

        if (sources.Count > 0) return CompileSources(widget, sources);
        var dlls = Directory.EnumerateFiles(folder, "*.dll", SearchOption.TopDirectoryOnly).ToList();
        if (dlls.Count == 1) return dlls[0];
        if (dlls.Count == 0)
            throw new NativeWidgetLoadException(widget.Slug, "No plugin DLL and no .cs sources. Add 'assembly', a single .dll, or sources.");
        throw new NativeWidgetLoadException(widget.Slug, $"Ambiguous: {dlls.Count} DLLs. Name one via 'assembly' in widget.json.");
    }

    private PluginLoadContext GetOrLoadContext(NativeWidgetInfo widget, string assemblyPath)
    {
        lock (_gate)
        {
            string key = widget.Slug + "|" + assemblyPath;
            if (_contexts.TryGetValue(key, out var existing)) return existing;
            var alc = new PluginLoadContext(Path.GetDirectoryName(assemblyPath)!);
            try
            {
                // Force the load now so failures surface here with the slug attached.
                alc.LoadFromAssemblyPath(assemblyPath);
            }
            catch (Exception ex)
            {
                try { alc.Unload(); } catch { }
                throw new NativeWidgetLoadException(widget.Slug, $"Assembly load failed: {ex.Message}", ex);
            }
            _contexts[key] = alc;
            return alc;
        }
    }

    private static Type ResolveWidgetType(PluginLoadContext alc, string assemblyPath, NativeWidgetInfo widget)
    {
        Assembly assembly;
        try
        {
            assembly = alc.LoadFromAssemblyName(AssemblyName.GetAssemblyName(assemblyPath));
        }
        catch (Exception ex)
        {
            throw new NativeWidgetLoadException(widget.Slug, $"Assembly load failed: {ex.Message}", ex);
        }
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t is not null).ToArray()!;
            foreach (var loaderEx in ex.LoaderExceptions.Where(e => e is not null))
                Serilog.Log.Warning($"Native widget '{widget.Slug}' type load: {loaderEx!.Message}");
        }
        var candidates = types
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(INativeWidget).IsAssignableFrom(t))
            .ToList();
        if (!string.IsNullOrWhiteSpace(widget.Manifest.Type))
        {
            var named = candidates.FirstOrDefault(t =>
                string.Equals(t.FullName, widget.Manifest.Type, StringComparison.Ordinal) ||
                string.Equals(t.Name, widget.Manifest.Type, StringComparison.Ordinal));
            if (named is null)
                throw new NativeWidgetLoadException(widget.Slug,
                    $"Type '{widget.Manifest.Type}' not found or does not implement INativeWidget. " +
                    $"Reference Maktaby.WidgetSdk {typeof(INativeWidget).Assembly.GetName().Version} (host contracts).");
            return named;
        }
        if (candidates.Count == 1) return candidates[0];
        if (candidates.Count == 0)
            throw new NativeWidgetLoadException(widget.Slug,
                "No INativeWidget implementation found. Reference Maktaby.WidgetSdk " +
                $"{typeof(INativeWidget).Assembly.GetName().Version} (host contracts) and implement INativeWidget " +
                "(or derive NativeWidgetControl).");
        throw new NativeWidgetLoadException(widget.Slug,
            $"Ambiguous: {candidates.Count} INativeWidget types ({string.Join(", ", candidates.Select(t => t.FullName))}). " +
            "Name one via 'type' in widget.json.");
    }

    private void UnloadLocked(string slug)
    {
        foreach (var key in _contexts.Keys.Where(k => k.StartsWith(slug + "|", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            try { _contexts[key].Unload(); } catch { }
            _contexts.Remove(key);
        }
    }

    // ---- source compilation (hashed cache) -------------------------------------------------

    /// <summary>Compiles the widget's sources into the content-hash cache and returns the DLL
    /// path. The compile itself is <see cref="NativeWidgetCompiler"/> in Maktaby.Shared, shared
    /// with the build-time prebuilder; this method owns the cache (key, hit, prune) only.</summary>
    private string CompileSources(NativeWidgetInfo widget, List<string> sources)
    {
        sources.Sort(StringComparer.OrdinalIgnoreCase);
        string hash = ComputeSourceHash(widget.FolderPath);
        string dir = Path.Combine(NativeCacheRoot, widget.Slug, hash);
        string dllPath = Path.Combine(dir, NativeWidgetCompiler.PluginFileName);
        if (File.Exists(dllPath))
        {
            Serilog.Log.Information($"Native widget cache hit: {widget.Slug} ({hash[..12]})");
            return dllPath;
        }
        Serilog.Log.Information($"Compiling native widget: {widget.Slug} ({sources.Count} files)");

        // The compile itself lives in Maktaby.Shared so the build-time prebuilder produces byte-
        // for-byte the same plugin this path would; see NativeWidgetCompiler for why that must
        // not be two copies.
        var errors = NativeWidgetCompiler.Compile(new NativeWidgetCompiler.Request(
            widget.Slug, widget.FolderPath, sources, dllPath));
        if (errors.Count > 0)
        {
            throw new NativeWidgetLoadException(widget.Slug, "Compile failed: " + string.Join(" | ", errors));
        }
        Serilog.Log.Information($"Native widget compiled: {widget.Slug} -> {dllPath}");
        PruneStaleBuilds(widget.Slug, dir);
        return dllPath;
    }

    /// <summary>Deletes sibling hash directories for a widget once it has just compiled.
    /// A key change (SDK rebuild, source edit) leaves the previous build behind forever,
    /// because nothing else ever revisits it. Age-guarded so a compile running concurrently
    /// for another target cannot have its half-written directory deleted out from under it —
    /// compiles take seconds, so anything older than a few minutes is certainly orphaned.</summary>
    private void PruneStaleBuilds(string slug, string currentDir)
    {
        try
        {
            string root = Path.Combine(NativeCacheRoot, slug);
            if (!Directory.Exists(root)) return;
            var cutoff = DateTime.UtcNow.AddMinutes(-5);
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                if (string.Equals(dir, currentDir, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) > cutoff) continue;
                    Directory.Delete(dir, recursive: true);
                    Serilog.Log.Debug($"Native widget cache pruned: {slug}/{Path.GetFileName(dir)}");
                }
                catch { }
            }
        }
        catch { }
    }
    private static string SanitizeSlug(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "widget";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in name.Trim())
        {
            if (invalid.Contains(c) || c == ' ') sb.Append('_');
            else sb.Append(c);
        }
        var s = sb.ToString();
        if (s.Length > 64) s = s[..64];
        return string.IsNullOrWhiteSpace(s) ? "widget" : s;
    }

    /// <summary>Loads the widget's own langs/*.xlf against the active app language.
    /// See <see cref="INativeWidgetService.LoadLocalization"/>.</summary>
    public IWidgetLocalization LoadLocalization(NativeWidgetInfo widget, string? activeLanguageCode, bool hostRightToLeft)
    {
        var loc = new WidgetLocalization();
        try
        {
            var langsFolder = Path.Combine(widget.FolderPath, "langs");
            loc.Initialize(langsFolder, activeLanguageCode ?? "en", hostRightToLeft);
        }
        catch
        {
            // Leave the instance in its default (empty) state: keys fall back to defaults,
            // flow follows the host. A broken/missing langs/ must never block a widget.
        }
        return loc;
    }

    /// <summary>Collectible per-plugin load context. Shared/host assemblies resolve from
    /// the default context first (unifying WidgetSdk + framework types); plugin-private
    /// DLLs resolve from the plugin folder.</summary>
    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly string _dir;

        public PluginLoadContext(string dir) : base($"NativeWidget:{Path.GetFileName(dir)}", isCollectible: true)
        {
            _dir = dir;
            Resolving += OnResolving;
        }

        private Assembly? OnResolving(AssemblyLoadContext context, AssemblyName name)
        {
            try
            {
                var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a =>
                    string.Equals(a.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase));
                if (loaded is not null) return loaded;
                var candidate = Path.Combine(_dir, name.Name + ".dll");
                if (File.Exists(candidate)) return LoadFromAssemblyPath(candidate);
            }
            catch { }
            return null;
        }
    }
}
