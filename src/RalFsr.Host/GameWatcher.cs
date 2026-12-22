using System.Diagnostics;
using RalFsrHelper.Core;

namespace RalFsrHelper.Host;

/// <summary>
/// Watches for running games that have OptiScaler installed and sends one notification per launch: when Lite is
/// confirmed active, or when it isn't running (FSR 3 fallback, the driver's own file loaded). Checks every 5
/// seconds, using only the process list and each game's loaded DLLs and OptiScaler.log.
/// </summary>
public sealed class GameWatcher
{
    private sealed class Tracked
    {
        public required string Dir { get; init; }
        public required string Game { get; init; }
        public LoadedModules.Stage Stage { get; set; } = LoadedModules.Stage.None;
        public DateTime StageSince { get; set; } = DateTime.UtcNow;
        public bool Notified { get; set; }
        public bool LoaderRemembered { get; set; }
    }

    private static readonly string[] GraphicsDlls = { "dxgi.dll", "d3d11.dll", "d3d12.dll", "vulkan-1.dll" };

    private const string ManualFix = "打开小组件，点「换个注入方式」后重启游戏。";

    /// <summary>All watcher toasts obey the widget's "notify when active" setting.</summary>
    private static void Toast(string title, params string[] lines)
    {
        if (AppSettings.Load().NotifyWhenActive) Toasts.Show(title, lines);
    }

    /// <summary>
    /// The game ignored OptiScaler's loader name. When that's certain (this is the game's own exe, it has started its
    /// graphics, and no other process from its folder loaded OptiScaler), rename the loader to the next likely name so
    /// the next launch works, with no button to press. Otherwise, or with no name left, just tell the player.
    /// </summary>
    private static void SwitchLoaderOrTell(int pid, string exePath, string dir, InstallManifest manifest, string game)
    {
        var exe = Path.GetFileName(exePath);
        if (manifest.ExeName.Length > 0 && !manifest.ExeName.Equals(exe, StringComparison.OrdinalIgnoreCase))
            return; // a launcher or helper from the game's folder, not the game itself
        if (ProxyLoadedElsewhere(dir, manifest.ProxyName))
            return; // another process from the folder runs OptiScaler: this one is a helper

        var rendering = LoadedModules.List(pid).Any(m => GraphicsDlls.Contains(Path.GetFileName(m), StringComparer.OrdinalIgnoreCase));
        if (!rendering)
        {
            Log.Info($"{exe} didn't load {manifest.ProxyName} and has no graphics loaded yet; not switching");
            Toast($"OptiScaler 没在 {game} 里加载", ManualFix);
            return;
        }

        string? next;
        try { next = Installer.SwitchProxy(dir, automatic: true); }
        catch (Exception ex)
        {
            Log.Warn($"Automatic loader switch failed in {dir}: {ex.Message}");
            Toast($"OptiScaler 没在 {game} 里加载", ManualFix);
            return;
        }

        if (next is not null)
            Toast($"重启 {game} 完成设置",
                "游戏跳过了 OptiScaler，小组件已自动换一种方式设置。重启游戏即可使用。");
        else
            Toast($"OptiScaler 无法在 {game} 中加载",
                "游戏把所有 OptiScaler 加载方式都跳过了。请在小组件里卸载这个游戏的 OptiScaler。");
    }

    private static bool ProxyLoadedElsewhere(string dir, string proxy)
    {
        var prefix = dir.TrimEnd('\\') + "\\";
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                var path = ForegroundGame.ProcessPath(p.Id);
                if (path is null || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                // The Windows copy of the same name (System32\dxgi.dll) doesn't count, only OptiScaler's.
                if (LoadedModules.List(p.Id).Any(m => Path.GetFileName(m).Equals(proxy, StringComparison.OrdinalIgnoreCase) &&
                                                      !m.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
        }
        return false;
    }

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>Active but not yet confirmed by the log: notify anyway after this long.</summary>
    private static readonly TimeSpan ActiveGrace = TimeSpan.FromSeconds(20);

    /// <summary>A problem state has to persist this long before it's reported (the game may still be starting).</summary>
    private static readonly TimeSpan ProblemGrace = TimeSpan.FromSeconds(30);

    private readonly Dictionary<int, Tracked> _tracked = new();

    public DateTime LastGameSeen { get; private set; } = DateTime.MinValue;

    /// <summary>Raised after a background pending reinstall changed a game folder, so state caches can be dropped.</summary>
    public static event Action<string>? FolderChanged;

    /// <summary>Runs until <paramref name="keepRunning"/> returns false.</summary>
    public async Task RunAsync(Func<GameWatcher, bool> keepRunning)
    {
        Log.Info("Game watcher started");
        while (keepRunning(this))
        {
            // Scans run on the thread pool, never on the message-loop thread, so the loop always answers Windows.
            try { await Task.Run(() => { lock (InstallRegistry.FileGate) Tick(); }).ConfigureAwait(false); }
            catch (Exception ex) { Log.Warn($"Watcher tick failed: {ex.Message}"); }
            await Task.Delay(Interval).ConfigureAwait(false);
        }
        Log.Info("Game watcher stopped");
    }

    private void Tick()
    {
        var dirs = InstallRegistry.Load();
        if (dirs.Count == 0) { _tracked.Clear(); FinishPendingTakeovers(); return; }

        var alive = new HashSet<int>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                var path = ForegroundGame.ProcessPath(p.Id);
                if (path is null) continue;
                var dir = dirs.FirstOrDefault(d =>
                    path.StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
                if (dir is null) continue;

                alive.Add(p.Id);
                LastGameSeen = DateTime.UtcNow;
                var manifest = InstallManifest.TryLoad(dir);
                if (manifest is null) continue;

                if (!_tracked.TryGetValue(p.Id, out var t))
                    _tracked[p.Id] = t = new Tracked { Dir = dir, Game = manifest.GameName };
                if (t.Notified) continue;

                var status = LoadedModules.Check(p.Id, dir, manifest);
                if (!t.LoaderRemembered && manifest.TriedLoaders.Count > 0 && status.Stage is LoadedModules.Stage.WaitingForFsr
                        or LoadedModules.Stage.Active or LoadedModules.Stage.NotLite or LoadedModules.Stage.Fsr3Fallback)
                {
                    // A switched loader just worked: start with it if the game is ever installed again.
                    LoaderMemory.Remember(manifest.ExeName.Length > 0 ? manifest.ExeName : Path.GetFileName(path), manifest.ProxyName);
                    t.LoaderRemembered = true;
                }
                if (status.Stage != t.Stage)
                {
                    t.Stage = status.Stage;
                    t.StageSince = DateTime.UtcNow;
                }
                var held = DateTime.UtcNow - t.StageSince;

                switch (status.Stage)
                {
                    case LoadedModules.Stage.Active when status.Confirmed || held >= ActiveGrace:
                        Toast("OptiScaler 已生效",
                            $"{t.Game} · {status.Api}",
                            status.HasResolution ? ResolutionLine(status) : "");
                        t.Notified = true;
                        break;

                    case LoadedModules.Stage.NotLite when held >= ProblemGrace:
                        Toast($"OptiScaler 没在 {t.Game} 里运行",
                            status.Detail.Contains("DriverStore", StringComparison.OrdinalIgnoreCase)
                                ? "FSR 4 由 AMD 驱动加载，没有 Lite 模型。请重启游戏。"
                                : "FSR 4 从另一份副本加载，没有 Lite 模型。打开小组件看详情。");
                        t.Notified = true;
                        break;

                    case LoadedModules.Stage.NotLoaded when held >= ProblemGrace:
                        SwitchLoaderOrTell(p.Id, path, dir, manifest, t.Game);
                        t.Notified = true;
                        break;

                    case LoadedModules.Stage.Fsr3Fallback when held >= ProblemGrace:
                        Toast($"OptiScaler 没在 {t.Game} 里运行",
                            "游戏正在用 FSR 3。打开小组件，从这个游戏卸载，再重新安装并重启游戏。");
                        t.Notified = true;
                        break;
                }
            }
        }

        foreach (var gone in _tracked.Keys.Where(id => !alive.Contains(id)).ToList()) _tracked.Remove(gone);
        FinishPendingUninstalls();
        FinishPendingReinstalls();
        FinishPendingUpdates();
        FinishPendingTakeovers();
    }

    private static readonly object UninstallGate = new();

    /// <summary>
    /// Uninstalls from every game the player set to "uninstall when the game closes" that no longer has a process
    /// running from its folder, with a notification for each. Returns the folders it restored.
    /// </summary>
    public static List<string> FinishPendingUninstalls()
    {
        var done = new List<string>();
        lock (UninstallGate)
        {
            foreach (var dir in InstallRegistry.Load())
            {
                var manifest = InstallManifest.TryLoad(dir);
                if (manifest is not { RemoveOnExit: true } || ForegroundGame.AnyRunningFrom(dir)) continue;
                try
                {
                    Installer.Uninstall(dir, manifest);
                    InstallRegistry.Remove(dir);
                    done.Add(dir);
                    FolderChanged?.Invoke(dir);
                    Log.Info($"Uninstalled from {manifest.GameName} after it closed");
                    Toast($"已从 {manifest.GameName} 卸载", "游戏文件夹已恢复原样。");
                }
                catch (Exception ex)
                {
                    Log.Warn($"Uninstall after close failed in {dir}: {ex.Message}");
                }
            }
        }
        return done;
    }

    /// <summary>
    /// Reinstalls (possibly switching Lite/standard) games whose pending change was saved while they were running and
    /// which no longer have a process in their folder. Uses the build selected when the user asked for it.
    /// </summary>
    public static List<string> FinishPendingReinstalls()
    {
        var done = new List<string>();
        lock (UninstallGate)
        {
            foreach (var dir in InstallRegistry.Load())
            {
                var manifest = InstallManifest.TryLoad(dir);
                if (manifest is null || manifest.PendingReinstallMode.Length == 0) continue;
                if (ForegroundGame.AnyRunningFrom(dir)) continue;

                var mode = manifest.PendingReinstallMode;
                var standard = string.Equals(mode, "standard", StringComparison.OrdinalIgnoreCase);
                var opti = OptiVersionCatalog.Find(manifest.PendingReinstallBuild);
                if (opti is null)
                {
                    Log.Warn($"Pending reinstall in {dir}: build {manifest.PendingReinstallBuild} is no longer in the local versions folder");
                    manifest.PendingReinstallMode = "";
                    manifest.PendingReinstallBuild = "";
                    manifest.Save(dir);
                    Toast($"无法重新安装 {manifest.GameName} 的 OptiScaler",
                        "所选版本已经不在版本库里了。");
                    continue;
                }
                var device = DeviceCheck.Detect();
                var fsr4 = Fsr4Library.Load();
                if (DeviceCheck.InstallModeBlockedReason(device, standard, fsr4.IsUsable) is { } blocked)
                {
                    Log.Warn($"Pending reinstall in {dir} blocked: {blocked}");
                    manifest.PendingReinstallMode = "";
                    manifest.PendingReinstallBuild = "";
                    manifest.Save(dir);
                    Toast($"无法重新安装 {manifest.GameName} 的 OptiScaler", blocked);
                    continue;
                }

                try
                {
                    var source = Enum.TryParse<GameSource>(manifest.Source, ignoreCase: true, out var parsed)
                        ? parsed
                        : GameSource.Manual;
                    var entry = new GameEntry(source, manifest.GameKey, manifest.GameName, dir)
                    {
                        ExePath = manifest.ExeName.Length > 0 ? Path.Combine(dir, manifest.ExeName) : null,
                    };
                    var proxy = manifest.ProxyName;

                    Installer.Uninstall(dir, manifest);
                    // Analyze *after* uninstall: the scan now reflects the folder we are actually installing into
                    // (Upscalers/FrameGen/AntiCheat included). A hand-built GameScan would make the "auto" upscaler
                    // preset and DLSS-only OptiPatcher decisions see an empty game.
                    var scan = GameAnalyzer.Analyze(entry);
                    scan.IsNvidia = device.IsNvidia;
                    if (standard) Installer.InstallStandard(scan, opti, proxy);
                    else Installer.Install(scan, opti, fsr4, AppSettings.Load(), null, proxy);
                    try
                    {
                        if (standard) Installer.EnableDiagnosticLog(dir);
                        else ApplyPendingLiteExtras(dir, scan, manifest.PendingReinstallApi);
                    }
                    catch (Exception ex) { Log.Warn($"Couldn't apply post-install settings in {dir}: {ex.Message}"); }
                    done.Add(dir);
                    Log.Info($"Reinstalled {manifest.GameName} after it closed: {mode} mode, {opti.Build}");
                    Toast($"已重新安装 {manifest.GameName} 的 OptiScaler",
                        $"现在是{(standard ? "标准" : " FSR 4.1.2 Lite ")}模式。启动游戏后生效。");
                    FolderChanged?.Invoke(dir);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Pending reinstall after close failed in {dir}: {ex.Message}");
                    try
                    {
                        var current = InstallManifest.TryLoad(dir);
                        if (current is not null)
                        {
                            current.PendingReinstallMode = "";
                            current.PendingReinstallBuild = "";
                            current.Save(dir);
                        }
                    }
                    catch (Exception saveEx) { Log.Warn($"Couldn't clear pending reinstall in {dir}: {saveEx.Message}"); }
                    Toast($"无法重新安装 {manifest.GameName} 的 OptiScaler",
                        "打开小组件重试；详情看 helper.log。");
                    FolderChanged?.Invoke(dir);
                }
            }
        }
        return done;
    }

    /// <summary>Applies a same-mode OptiScaler update queued while a game was running, once it has closed.</summary>
    public static List<string> FinishPendingUpdates()
    {
        var done = new List<string>();
        lock (UninstallGate)
        {
            foreach (var dir in InstallRegistry.Load())
            {
                var manifest = InstallManifest.TryLoad(dir);
                if (manifest is null || manifest.PendingUpdateBuild.Length == 0) continue;
                if (ForegroundGame.AnyRunningFrom(dir)) continue;
                var opti = OptiVersionCatalog.Find(manifest.PendingUpdateBuild);
                if (opti is null)
                {
                    manifest.PendingUpdateBuild = "";
                    manifest.Save(dir);
                    Toast($"无法更新 {manifest.GameName} 的 OptiScaler", "所选版本已经不在版本库里了。");
                    continue;
                }
                try
                {
                    var updated = Installer.UpdateOpti(dir, opti, allowOptiPatcher: !DeviceCheck.Detect().IsNvidia);
                    var after = InstallManifest.TryLoad(dir);
                    if (after is null)
                    {
                        Log.Warn($"Pending update in {dir}: the manifest couldn't be read after the update; retry next tick.");
                        continue;
                    }
                    if (after.InstallMode.Equals("standard", StringComparison.OrdinalIgnoreCase))
                    {
                        try { Installer.EnableDiagnosticLog(dir); }
                        catch (Exception ex) { Log.Warn($"Couldn't enable the diagnostic log in {dir}: {ex.Message}"); }
                    }
                    after.PendingUpdateBuild = "";
                    after.Save(dir);
                    done.Add(dir);
                    Log.Info(updated
                        ? $"Updated {after.GameName} after it closed to {opti.Build}"
                        : $"{after.GameName} was already on {opti.Build}; pending update cleared");
                    Toast(updated ? $"已将 {after.GameName} 更新到 {opti.DisplayName}" : $"{after.GameName} 已是最新版本",
                        updated ? "关闭游戏后自动更新，OptiScaler.ini 设置已保留。" : "无需更新。");
                    FolderChanged?.Invoke(dir);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Pending update after close failed in {dir}: {ex.Message}");
                    try
                    {
                        var current = InstallManifest.TryLoad(dir);
                        if (current is not null)
                        {
                            current.PendingUpdateBuild = "";
                            current.Save(dir);
                        }
                    }
                    catch (Exception saveEx) { Log.Warn($"Couldn't clear the pending update in {dir}: {saveEx.Message}"); }
                    Toast($"更新 {manifest.GameName} 的 OptiScaler 失败", "打开小组件重试；详情看 helper.log。");
                    FolderChanged?.Invoke(dir);
                }
            }
        }
        return done;
    }

    /// <summary>
    /// Applies "take over the manual OptiScaler after this game closes" requests. Kept separate from the install
    /// manifest because a manual install has no manifest yet.
    /// </summary>
    public static List<string> FinishPendingTakeovers()
    {
        var done = new List<string>();
        lock (UninstallGate)
        {
            foreach (var request in ManualTakeoverRequest.Load().ToList())
            {
                if (ForegroundGame.AnyRunningFrom(request.ExeDir)) continue;
                if (InstallManifest.TryLoad(request.ExeDir) is not null)
                {
                    ManualTakeoverRequest.Remove(request.ExeDir); // already installed some other way
                    continue;
                }

                var standard = string.Equals(request.Mode, "standard", StringComparison.OrdinalIgnoreCase);
                var opti = OptiVersionCatalog.Find(request.Build);
                if (opti is null)
                {
                    Log.Warn($"Pending takeover in {request.ExeDir}: build {request.Build} is no longer in the local versions folder");
                    ManualTakeoverRequest.Remove(request.ExeDir);
                    Toast($"无法接管 {request.GameName} 的 OptiScaler",
                        "所选版本已经不在版本库里了。");
                    continue;
                }
                var device = DeviceCheck.Detect();
                var fsr4 = Fsr4Library.Load();
                if (DeviceCheck.InstallModeBlockedReason(device, standard, fsr4.IsUsable) is { } blocked)
                {
                    Log.Warn($"Pending takeover in {request.ExeDir} blocked: {blocked}");
                    ManualTakeoverRequest.Remove(request.ExeDir);
                    Toast($"无法接管 {request.GameName} 的 OptiScaler", blocked);
                    continue;
                }

                try
                {
                    var source = Enum.TryParse<GameSource>(request.Source, ignoreCase: true, out var parsed)
                        ? parsed
                        : GameSource.Manual;
                    var entry = new GameEntry(source, request.GameKey, request.GameName, request.ExeDir)
                    {
                        ExePath = request.ExeName.Length > 0 ? Path.Combine(request.ExeDir, request.ExeName) : null,
                    };
                    // Do not hand-build a GameScan: Analyze fills in Upscalers/FrameGen/AntiCheat, which the auto
                    // upscaler preset and OptiPatcher decisions need.
                    var scan = GameAnalyzer.Analyze(entry);
                    scan.IsNvidia = device.IsNvidia;

                    Installer.InstallAdoptingManual(scan, opti, fsr4, AppSettings.Load(), standard, null, request.BackupOld);
                    InstallRegistry.Add(request.ExeDir);
                    ManualTakeoverRequest.Remove(request.ExeDir);
                    try
                    {
                        if (standard) Installer.EnableDiagnosticLog(request.ExeDir);
                        else ApplyPendingLiteExtras(request.ExeDir, scan, request.Api);
                    }
                    catch (Exception ex) { Log.Warn($"Couldn't apply post-install settings in {request.ExeDir}: {ex.Message}"); }
                    done.Add(request.ExeDir);
                    Log.Info($"Took over manual OptiScaler in {request.ExeDir} after it closed: " +
                             $"{(standard ? "standard" : "lite")} mode, {opti.Build}");
                    Toast($"已接管 {request.GameName} 的 OptiScaler",
                        $"现在是{(standard ? "标准" : " FSR 4.1.2 Lite ")}模式。启动游戏后生效。");
                    FolderChanged?.Invoke(request.ExeDir);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Pending takeover after close failed in {request.ExeDir}: {ex.Message}");
                    ManualTakeoverRequest.Remove(request.ExeDir);
                    Toast($"无法接管 {request.GameName} 的 OptiScaler",
                        "打开小组件重试；详情看 helper.log。");
                    FolderChanged?.Invoke(request.ExeDir);
                }
            }
        }
        return done;
    }

    /// <summary>The Lite post-install steps a normal HostService.Install also does. The watcher can only use the
    /// cached REFramework (no blocking download inside a watcher tick), and the API seen when the game was running.</summary>
    private static void ApplyPendingLiteExtras(string exeDir, GameScan scan, string? api)
    {
        var compat = CompatList.Find(scan.Game.Name, scan.ExeName);
        if (CompatList.NeedsREFramework(compat, scan.ExeName) && REFrameworkSource.Cached() is { } pkg)
        {
            try
            {
                Installer.AddREFramework(exeDir, pkg);
                IniFile.SetValues(Path.Combine(exeDir, "OptiScaler.ini"),
                    new[] { new InstallConfig.IniValue("Menu", "ShortcutKey", "0x24") });
            }
            catch (Exception ex) { Log.Warn($"Couldn't add REFramework after a pending install in {exeDir}: {ex.Message}"); }
        }
        var fsr2 = InstallConfig.Fsr2Inputs(api, scan.Upscalers.Contains("FSR 2"), scan.State == GameState.NoUpscalerFound);
        if (fsr2.Count > 0)
        {
            try
            {
                IniFile.SetValues(Path.Combine(exeDir, "OptiScaler.ini"), fsr2);
                Log.Info($"FSR 2 input settings after a pending install for {scan.Game.Name} ({api ?? "unknown API"}): " +
                         string.Join(", ", fsr2.Select(v => $"{v.Key}={v.Value}")));
            }
            catch (Exception ex) { Log.Warn($"Couldn't set FSR 2 inputs after a pending install in {exeDir}: {ex.Message}"); }
        }
    }

    private static string ResolutionLine(LoadedModules.Status s) =>
        s.RenderHeight > 0 && s.DisplayHeight > 0
            ? $"渲染 {s.RenderWidth}x{s.RenderHeight} → 输出 {s.DisplayWidth}x{s.DisplayHeight}"
            : $"渲染宽度 {s.RenderWidth} → 输出宽度 {s.DisplayWidth}";
}
