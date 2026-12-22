using System.Text.Json;

namespace RalFsrHelper.Core;

/// <summary>
/// Written to .ralfsr\manifest.json next to the game exe. Lists every file the app added or replaced,
/// so Remove puts the folder back exactly as it was.
/// </summary>
public sealed class InstallManifest
{
    public int FormatVersion { get; set; } = 1;
    public string GameKey { get; set; } = "";
    public string Source { get; set; } = "";
    public string GameName { get; set; } = "";
    public string ProxyName { get; set; } = "";
    /// <summary>
    /// "lite" = the FSR 4.1.2 Lite preset and driver files were installed; "standard" = the OptiScaler package was
    /// installed exactly as it came. Older manifests have no field, so they read as "lite".
    /// </summary>
    public string InstallMode { get; set; } = "lite";

    /// <summary>The game exe the install was made for (file name). "" in installs from before 1.1.30.</summary>
    public string ExeName { get; set; } = "";

    /// <summary>Loader names this game was seen ignoring, in order. The automatic switch never goes back to one.</summary>
    public List<string> TriedLoaders { get; set; } = new();

    /// <summary>
    /// The player asked to uninstall while the game was running (its files are locked then). The helper uninstalls as
    /// soon as no process from the game's folder is left.
    /// </summary>
    public bool RemoveOnExit { get; set; }

    /// <summary>When set ("standard" or "lite"), the watcher uninstalls and reinstalls this game after it closes. "" = no pending reinstall.</summary>
    public string PendingReinstallMode { get; set; } = "";
    public string PendingReinstallBuild { get; set; } = "";
    /// <summary>Graphics API seen when the pending reinstall was queued ("" = unknown). Used for the FSR 2 inputs
    /// that a normal Lite install would have set after the game had closed.</summary>
    public string PendingReinstallApi { get; set; } = "";
    /// <summary>OptiScaler build for the same-mode update requested while the game was running. "" = none.</summary>
    public string PendingUpdateBuild { get; set; } = "";

    /// <summary>The game window's height in pixels when last seen (0 = not seen yet). The overlay is sized from it.</summary>
    public int ScreenHeight { get; set; }
    public string OptiBuild { get; set; } = "";
    public string Fsr4Version { get; set; } = "";
    public DateTime InstalledAt { get; set; } = DateTime.Now;

    /// <summary>Render resolution choice for this game, a key from InstallConfig.RenderScales.</summary>
    public string RenderScale { get; set; } = "game";

    /// <summary>Set by versions before 1.1.33, which forced Quality on games stuck at full resolution. Cleared (and the
    /// render resolution handed back to the game) the next time the widget opens.</summary>
    public bool AutoFixedNativeAA { get; set; }

    /// <summary>REFramework nightly installed alongside OptiScaler ("" = none). Its dinput8.dll is in CreatedFiles.</summary>
    public string REFrameworkVersion { get; set; } = "";

    /// <summary>REFramework's runtime files and folders that already existed before install, so uninstall leaves them.</summary>
    public List<string> REFrameworkPreexisting { get; set; } = new();

    /// <summary>OptiPatcher release installed alongside OptiScaler ("" = none). Its .asi is in CreatedFiles.</summary>
    public string OptiPatcherVersion { get; set; } = "";

    /// <summary>This game was detected as needing OptiPatcher; updates should try to add a local copy if it is missing.</summary>
    public bool OptiPatcherWanted { get; set; }

    /// <summary>Where OptiPatcher.asi went, relative to the exe folder (OptiScaler\plugins\OptiPatcher.asi in v10).</summary>
    public string OptiPatcherFile { get; set; } = "";

    /// <summary>The plugins folder didn't exist before OptiPatcher; uninstall removes it if it's empty.</summary>
    public bool OptiPatcherMadePluginsDir { get; set; }

    /// <summary>The Experimental frame generation option for this game (off unless the player turned it on).</summary>
    public FrameGenSettings FrameGen { get; set; } = new();

    /// <summary>Files the app created, relative to the exe folder.</summary>
    public List<string> CreatedFiles { get; set; } = new();

    /// <summary>Folders the app created, relative to the exe folder. Removed with everything inside them.</summary>
    public List<string> CreatedDirs { get; set; } = new();

    /// <summary>Game files the app replaced. A copy of each original sits in .ralfsr\backup.</summary>
    public List<string> BackedUpFiles { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string MetaDir(string exeDir) => Path.Combine(exeDir, InstallConfig.MetaFolder);
    public static string PathFor(string exeDir) => Path.Combine(MetaDir(exeDir), "manifest.json");
    public static string BackupDir(string exeDir) => Path.Combine(MetaDir(exeDir), "backup");
    /// <summary>The raw OptiScaler.ini that came with the installed package, before this app changed any values.</summary>
    public static string IniBaselinePath(string exeDir) => Path.Combine(MetaDir(exeDir), "OptiScaler.default.ini");

    public static InstallManifest? TryLoad(string exeDir)
    {
        var path = PathFor(exeDir);
        if (!File.Exists(path)) return null;
        try
        {
            var loaded = JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(path));
            if (loaded is null) return null;
            loaded.ValidatePaths(exeDir);
            return loaded;
        }
        catch (Exception ex)
        {
            Log.Warn($"Manifest unreadable at {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Rejects a manifest whose stored paths could step outside the game folder. All manifest paths are relative to
    /// exeDir; Engine.ini is the sole absolute path and must be exactly the one this game's layout computes.
    /// </summary>
    private void ValidatePaths(string exeDir)
    {
        if (ProxyName.Length > 0 && !InstallConfig.ProxyNames.Contains(ProxyName, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported loader name: {ProxyName}");
        foreach (var rel in CreatedFiles.Concat(CreatedDirs).Concat(BackedUpFiles))
            ResolveUnder(exeDir, rel);
        if (OptiPatcherFile.Length > 0) ResolveUnder(exeDir, OptiPatcherFile);
        if (TriedLoaders.Any(n => !InstallConfig.ProxyNames.Contains(n, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("Unsupported tried-loader name.");
        if (FrameGen.EngineIniPath.Length > 0)
        {
            var expected = RalFsrHelper.Core.FrameGen.EngineIniPath(exeDir);
            if (string.IsNullOrEmpty(expected) ||
                !string.Equals(Path.GetFullPath(FrameGen.EngineIniPath), Path.GetFullPath(expected),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Engine.ini path is outside this game's expected config folder.");
            if (FrameGen.EngineIniCreatedDir.Length > 0)
            {
                var local = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
                    .TrimEnd(Path.DirectorySeparatorChar);
                var created = Path.GetFullPath(FrameGen.EngineIniCreatedDir).TrimEnd(Path.DirectorySeparatorChar);
                var iniDir = Path.GetDirectoryName(Path.GetFullPath(FrameGen.EngineIniPath))!;
                if (!created.StartsWith(local + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    !(iniDir.Equals(created, StringComparison.OrdinalIgnoreCase) ||
                      iniDir.StartsWith(created + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Engine.ini created folder is outside this game's config folder.");
            }
        }
    }

    /// <summary>Resolve a manifest-relative path and refuse anything that lands outside <paramref name="root"/>.</summary>
    public static string ResolveUnder(string root, string rel)
    {
        if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel))
            throw new InvalidDataException($"Unsafe manifest path: {rel}");
        var rootWithSlash = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, rel));
        if (!full.StartsWith(rootWithSlash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Manifest path escapes the game folder: {rel}");
        return full;
    }

    public void Save(string exeDir)
    {
        Directory.CreateDirectory(MetaDir(exeDir));
        AtomicFile.WriteAllText(PathFor(exeDir), JsonSerializer.Serialize(this, Json));
    }
}
