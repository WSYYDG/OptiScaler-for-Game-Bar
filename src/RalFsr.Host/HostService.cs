using System.Diagnostics;
using System.Text.Json;
using RalFsrHelper.Core;

namespace RalFsrHelper.Host;

/// <summary>
/// Everything the widget asks for. Each command returns one JSON string. Long work (the OptiScaler download)
/// runs in the background and is reported through "state", so no request blocks the widget.
/// </summary>
public sealed class HostService
{
    // FSR 4 driver-file auto-download is not part of this batch yet: it stays manual/import.
    private const bool Fsr4AutoDownload = false;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly DeviceInfo _device = DeviceCheck.Detect();
    private readonly AppSettings _settings = AppSettings.Load();
    private OptiPackage? _opti;
    private RefPackage? _ref = REFrameworkSource.Cached();
    private OptiPatcherFile? _op = OptiPatcherSource.Cached();

    // Widget self-update: the newest release when it's newer than this one, and a one-time message after an update.
    private (string Tag, Version Version)? _widgetUpdate;
    private Task? _widgetUpdateCheck;
    private bool _widgetUpdating;
    private int? _widgetUpdatePercent;
    private bool _widgetUpdateFailed;
    private string? _widgetUpdateMessage = SelfUpdate.TakeResult();
    private string _optiStatus = "";
    private DateTime _optiStartedAt = DateTime.MinValue;
    private Task? _optiTask;
    private static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan UpdateLookEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan AutoUpdateLookEvery = TimeSpan.FromMinutes(5);
    private DateTime _autoUpdateLookedAt = DateTime.MinValue;
    private Task? _autoUpdateTask;
    private Task? _fsr4Task;
    private string _fsr4Status = "";
    private DateTime _fsr4StartedAt;

    private bool _settingsReapplied;
    private bool _compatRefreshStarted;

    private List<GameEntry>? _catalog;
    private DateTime _catalogAt;

    /// <summary>The last game found under the overlay, keyed by its exe folder, so install acts on exactly what was shown.</summary>
    private readonly Dictionary<string, GameScan> _seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Process id of the game under the overlay, by exe folder, for reading its graphics API at install.</summary>
    private readonly Dictionary<string, int> _seenPid = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Folder scans are cached: the widget polls every couple of seconds for the live badge, and walking a large game
    /// folder that often would cost battery. Install and remove clear the entry.
    /// </summary>
    private readonly Dictionary<string, (GameScan Scan, DateTime At)> _scanCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan ScanCacheTime = TimeSpan.FromMinutes(2);

    public HostService()
    {
        AppPaths.Ensure();
        GameWatcher.FolderChanged += dir =>
        {
            lock (_scanCache) _scanCache.Remove(dir);
            lock (_seen)
            {
                _seen.Remove(dir);
                _seenPid.Remove(dir);
            }
        };
        _opti = SelectOptiVersion(AllOptiVersions(), _settings.LocalOptiBuild);
        if (_opti is not null) _settings.LocalOptiBuild = _opti.Build;
    }

    public Task<string> HandleAsync(string cmd, IReadOnlyDictionary<string, string> args)
    {
        try
        {
            lock (InstallRegistry.FileGate)
            {
                object result = cmd switch
                {
                    "state" => State(Arg(args, "targetName"), Arg(args, "targetIsGame") == "true"),
                    "prepare" => Prepare(),
                    "selectOpti" => SelectOpti(Arg(args, "build") ?? ""),
                    "updateFsr4" => Fsr4AutoDownload ? StartFsr4Download(force: true) : Fail("FSR 4 自动下载还没启用。请手动导入文件。"),
                    "install" => Install(Arg(args, "exeDir") ?? "", Arg(args, "loader") ?? "", Arg(args, "mode") ?? "lite",
                        Arg(args, "allowAntiCheat") == "true"),
                    "reinstall" => Reinstall(Arg(args, "exeDir") ?? "", Arg(args, "mode") ?? ""),
                    "updateGame" => UpdateGame(Arg(args, "exeDir") ?? "", Arg(args, "mode") ?? ""),
                    "adoptManual" => AdoptManual(Arg(args, "exeDir") ?? "", Arg(args, "mode") ?? "standard",
                        Arg(args, "allowAntiCheat") == "true", Arg(args, "backupOld") != "false"),
                    "remove" => Remove(Arg(args, "exeDir") ?? ""),
                    "removeOnExit" => RemoveOnExit(Arg(args, "exeDir") ?? "", Arg(args, "on") == "true"),
                    "removeAll" => RemoveAll(),
                    "import" => Import(Arg(args, "paths") ?? "", Arg(args, "allowUnverified") == "true"),
                    "overlay" => Overlay(Arg(args, "on") == "true"),
                    "overlaySize" => OverlaySize(Arg(args, "value") ?? InstallConfig.DefaultOverlaySize),
                    "overlayPosition" => OverlayPosition(Arg(args, "value") ?? "topleft"),
                    "watermark" => Watermark(Arg(args, "on") == "true"),
                    "hideDeviceNote" => HideDeviceNote(),
                    "notify" => Notify(Arg(args, "on") == "true"),
                    "renderScale" => RenderScale(Arg(args, "exeDir") ?? "", Arg(args, "value") ?? "game"),
                    "frameGen" => FrameGenCommand(Arg(args, "exeDir") ?? "", Arg(args, "what") ?? "", Arg(args, "value") ?? ""),
                    "switchLoader" => SwitchLoader(Arg(args, "exeDir") ?? ""),
                    "setLoader" => SetLoader(Arg(args, "exeDir") ?? "", Arg(args, "loader") ?? ""),
                    "addManualGame" => AddManualGame(Arg(args, "path") ?? ""),
                    "importOpti" => ImportOpti(Arg(args, "path") ?? ""),
                    "updateAll" => UpdateAll(),
                    "updateWidget" => UpdateWidget(),
                    "supportReport" => CreateSupportReport(Arg(args, "exeDir"), Arg(args, "gameName"), Arg(args, "cardText")),
                    "widgetOpened" => WidgetOpened(),
                    "checkWidgetUpdate" => CheckWidgetUpdate(),
                    "autoUpdate" => SetAutoUpdate(Arg(args, "on") == "true"),
                    "preset" => SetPreset(Arg(args, "what") ?? "", Arg(args, "value") ?? ""),
                    _ => Fail($"未知命令：{cmd}"),
                };
                return Task.FromResult(JsonSerializer.Serialize(result, Json));
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Error($"{cmd} denied", ex);
            return Task.FromResult(JsonSerializer.Serialize(Fail(
                "Windows 不让访问游戏文件夹。检查一下文件夹是不是只读，或者把游戏挪到你自己有权限的库里。"), Json));
        }
        catch (Exception ex)
        {
            Log.Error($"{cmd} failed", ex);
            return Task.FromResult(JsonSerializer.Serialize(Fail(ex.Message), Json));
        }
    }

    public static string ErrorJson(string message) => JsonSerializer.Serialize(Fail(message), Json);

    // ---------------------------------------------------------------- state

    private object State(string? targetName, bool targetIsGame)
    {
        // Which processes are running, looked up once for this whole refresh (the Installed list, the card), and only if
        // something asks.
        var running = new Lazy<List<string>>(ForegroundGame.RunningPaths);

        // Automatic game updates are retried every few minutes while the widget stays open, so a game that was running
        // when a new build arrived is updated once it closes.
        if (DateTime.Now - _autoUpdateLookedAt > AutoUpdateLookEvery)
        {
            _autoUpdateLookedAt = DateTime.Now;
            StartAutoUpdate();
        }

        // Widget self-update: look for a newer release in the background. SelfUpdate caches its answer for hours.
        if (_widgetUpdateCheck is null or { IsCompleted: true } && !_widgetUpdating)
            _widgetUpdateCheck = Task.Run(async () => _widgetUpdate = await SelfUpdate.CheckAsync());

        // OptiScaler's community compatibility list (includes which games get OptiPatcher): once a day, in the
        // background. Without this download the widget can't see OptiPatcher entries at all.
        if (!_compatRefreshStarted)
        {
            _compatRefreshStarted = true;
            _ = Task.Run(CompatList.RefreshAsync);
            _ = Task.Run(FrameGenPresets.RefreshAsync);
            // REFramework, for RE Engine games that need it: kept current in the background, once a day.
            _ = Task.Run(async () => { var pkg = await REFrameworkSource.EnsureLatestAsync(); if (pkg is not null) _ref = pkg; });
            // OptiPatcher, once a game has needed it: a newer release looked for at most once a day.
            _ = Task.Run(async () => { var op = await OptiPatcherSource.UpdateAsync(); if (op is not null) _op = op; });
        }

        // Versions from the local library plus the one OptiScalerSource downloaded (if any).
        var optiVersions = AllOptiVersions();
        if (_opti is not null && !optiVersions.Any(v => string.Equals(v.Build, _opti.Build, StringComparison.OrdinalIgnoreCase)))
            _opti = null;
        if (_opti is null) _opti = SelectOptiVersion(optiVersions, _settings.LocalOptiBuild);
        if (_opti is null)
        {
            _optiStatus = "未找到本地 OptiScaler 版本。请把完整包解压到 " + LocalOptiSource.Root;
        }
        else
        {
            _optiStatus = _opti.DisplayName;
            if (!string.Equals(_settings.LocalOptiBuild, _opti.Build, StringComparison.OrdinalIgnoreCase))
            {
                _settings.LocalOptiBuild = _opti.Build;
                _settings.Save();
            }
        }

        // OptiScaler can write its own settings back to OptiScaler.ini when a game closes. Re-apply the widget's
        // overlay and watermark choices to every installed game that isn't running, once per widget session,
        // so they're right before each game's next launch.
        if (!_settingsReapplied)
        {
            _settingsReapplied = true;
            foreach (var dir in InstallRegistry.Load())
            {
                if (ForegroundGame.AnyRunningFrom(dir, running.Value)) continue;
                try
                {
                    Installer.ApplyOverlay(dir, _settings.ShowResolutionOverlay, OverlayLookFor(dir), _settings.OverlayPosition);
                    Installer.ApplyWatermark(dir, _settings.ShowFsr4Watermark);
                    if (InstallManifest.TryLoad(dir) is InstallManifest { InstallMode: "standard" })
                        Installer.EnableDiagnosticLog(dir);
                    if (InstallManifest.TryLoad(dir) is { InstallMode: "lite", REFrameworkVersion.Length: 0 })
                        RefreshREFramework(dir); // retry a failed REFramework download when auto-update is off
                    // Before 1.1.33 the widget forced Quality (1.5x) on games it saw at full resolution. The game's own
                    // setting does that job (after a resolution change, in Forza Horizon 6), so those go back to it once.
                    if (InstallManifest.TryLoad(dir) is { AutoFixedNativeAA: true } fixedManifest)
                    {
                        if (fixedManifest.RenderScale == "quality") fixedManifest.RenderScale = "game";
                        fixedManifest.AutoFixedNativeAA = false;
                        fixedManifest.Save(dir);
                        Log.Info($"Render resolution back to the game's own setting in {dir}");
                    }
                    Installer.ApplyRenderScale(dir, InstallManifest.TryLoad(dir)?.RenderScale ?? "game");
                    // Frame generation too, so a setting OptiScaler wrote back can't leave it on (or off) by surprise. Only
                    // in games where the player has used the switch: frame generation set up by hand in OptiScaler's own
                    // menu is left alone until then.
                    if (InstallManifest.TryLoad(dir) is { FrameGen.Input.Length: > 0 } fgManifest &&
                        File.Exists(Path.Combine(dir, "OptiScaler.ini")))
                        IniFile.SetValues(Path.Combine(dir, "OptiScaler.ini"), FrameGen.IniValues(fgManifest.FrameGen));
                }
                catch (Exception ex)
                {
                    Log.Warn($"Couldn't re-apply settings in {dir}: {ex.Message}");
                }
            }
        }
        // 1.1.89 could copy FSR 4 driver files into a standard install via a later import. Standard installs never
        // own those files: remove the copies the app recorded, once the game is not holding them open.
        foreach (var dir in InstallRegistry.Load())
        {
            if (ForegroundGame.AnyRunningFrom(dir, running.Value)) continue;
            try
            {
                if (Installer.RemoveLeakedFsr4FromStandard(dir))
                {
                    Log.Info($"Removed FSR 4 files that 1.1.89 had copied into the standard install: {dir}");
                    Forget(dir);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not clean FSR 4 files from the standard install {dir}: {ex.Message}");
            }
        }
        // Games set to uninstall when they close, in case the watcher wasn't running when they did.
        foreach (var dir in GameWatcher.FinishPendingUninstalls()) Forget(dir);
        var fsr4 = Fsr4Library.Load();
        var game = CurrentGame(targetName, targetIsGame, running);

        var installed = InstallRegistry.Load().Select(dir =>
        {
            var m = InstallManifest.TryLoad(dir);
            return new
            {
                name = m?.GameName ?? Path.GetFileName(dir),
                exeDir = dir,
                running = ForegroundGame.AnyRunningFrom(dir, running.Value),
                outdated = IsOutdated(m),
                build = OptiPackage.Label(m?.OptiBuild ?? ""),
            };
        }).OrderBy(i => i.name, StringComparer.OrdinalIgnoreCase).ToList();
        var updatesAvailable = installed.Count(i => i.outdated);

        return new
        {
            ok = true,
            device = new
            {
                summary = _device.Summary,
                supported = _device.CanInstall,
                nvidia = _device.IsNvidia,
                showNote = _device.Support != DeviceSupport.Supported && !NoteHidden,
                // Informational notes (official driver, experimental) can be hidden; "needs AMD graphics" can't.
                canHideNote = _device.CanInstall,
                officialDriver = _device.Support == DeviceSupport.OfficialDriver,
                experimental = _device.Support == DeviceSupport.Experimental,
                message = _device.Message,
                gameBarHint = _device.GameBarHint,
            },
            updatesAvailable,
            widget = new
            {
                version = SelfUpdate.Display(SelfUpdate.Installed),
                update = _widgetUpdate is { } u ? SelfUpdate.Display(u.Version) : "",
                updating = _widgetUpdating,
                percent = _widgetUpdatePercent ?? -1,
                failed = _widgetUpdateFailed,
                message = _widgetUpdateMessage ?? "",
            },
            autoUpdate = _settings.AutoUpdateGames,
            preset = new
            {
                upscaler = _settings.PresetUpscaler,
                fsr4 = _settings.PresetFsr4,
                frameGen = _settings.PresetFrameGen,
                optiPatcher = _settings.PresetOptiPatcher,
            },
            overlaySize = _settings.OverlaySize,
            overlayPosition = _settings.OverlayPosition,
            opti = new
            {
                ready = _opti is not null,
                build = _opti?.Build ?? "",
                status = _optiTask is { IsCompleted: false } ? _optiStatus : (_opti is null ? _optiStatus : _opti.DisplayName),
                busy = _optiTask is { IsCompleted: false },
                versions = optiVersions.Select(v => new { build = v.Build, label = v.DisplayName }).ToList(),
                versionsRoot = LocalOptiSource.Root,
            },
            fsr4 = new
            {
                busy = _fsr4Task is not null && !_fsr4Task.IsCompleted,
                status = string.IsNullOrEmpty(_fsr4Status) && !fsr4.IsUsable
                    ? "还没有 FSR 4.1.2 文件。请手动导入。"
                    : _fsr4Status,
                ready = fsr4.IsUsable,
                version = fsr4.VersionLabel,
                verified = fsr4.Dx12?.Signature == SignatureCheck.AmdVerified,
                hasVulkan = fsr4.Vulkan is not null,
            },
            overlay = _settings.ShowResolutionOverlay,
            watermark = _settings.ShowFsr4Watermark,
            notify = _settings.NotifyWhenActive,
            game,
            installed,
        };
    }

    private object? CurrentGame(string? targetName, bool targetIsGame, Lazy<List<string>> running)
    {
        var window = ForegroundGame.Find();
        if (window is null) return null;

        var exe = window.ExePath;
        var exeDir = Path.GetDirectoryName(exe)!;

        var scan = CachedScan(exeDir) ?? ScanGame(exe, exeDir, targetName, targetIsGame);
        if (scan is null) return null; // not a game

        lock (_seen)
        {
            _seen[exeDir] = scan;
            _seenPid[exeDir] = window.ProcessId;
        }

        // Read the module list and the 2 MB log once for this State refresh; live status, the graphics API and the
        // frame-generation status all use the same snapshot instead of re-reading each every 2 seconds.
        var modules = LoadedModules.List(window.ProcessId);
        var logText = LoadedModules.ReadOptiLog(exeDir);
        var live = scan.Manifest is not null
            ? LoadedModules.Check(window.ProcessId, exeDir, scan.Manifest, modules, logText)
            : new LoadedModules.Status(LoadedModules.Stage.None, "");

        // Auto-fix: a game on "Game decides" that's rendering at full resolution isn't upscaling at all (Forza
        // Horizon 6 stays on Native AA whatever its preset says). Switch it to Quality once; an explicit picker
        // choice, including Native AA, is never overridden.
        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest?.InstallMode == "standard")
        {
            try { Installer.EnableDiagnosticLog(exeDir); }
            catch (Exception ex) { Log.Warn($"Couldn't enable the diagnostic log in {exeDir}: {ex.Message}"); }
        }

        // The game's window height sizes its overlay. Remember it, and re-size the overlay when it changes (a new
        // resolution, or the handheld docked to a TV), ready for the next launch.
        if (manifest is not null && window.ClientHeight >= 360 && Math.Abs(window.ClientHeight - manifest.ScreenHeight) > 8)
        {
            try
            {
                manifest.ScreenHeight = window.ClientHeight;
                manifest.Save(exeDir);
                Installer.ApplyOverlay(exeDir, _settings.ShowResolutionOverlay, OverlayLookFor(exeDir), _settings.OverlayPosition);
                Forget(exeDir);
                Log.Info($"{manifest.GameName} draws at {window.ClientHeight} px tall; overlay sized for it");
            }
            catch (Exception ex) { Log.Warn($"Couldn't resize the overlay in {exeDir}: {ex.Message}"); }
        }
        // The game is rendering at full resolution even though OptiScaler is running. Often the game simply hasn't
        // applied its upscaler preset yet: Forza Horizon 6 keeps the full-size upscaler it created at startup until its
        // display resolution changes. Switching resolution once (and back) makes it set the upscaler up again.
        var nativeOnly = live.Stage == LoadedModules.Stage.Active && live.AtFullResolution;
        var overrideNote = nativeOnly
            ? "游戏正在以原始分辨率渲染，OptiScaler 还没开始超分。请进游戏把渲染分辨率改一次再改回来。"
            : "";

        var compat = CompatList.Find(scan.Game.Name, scan.ExeName);
        // Frame generation is for DirectX 12 games. Vulkan games load d3d12.dll once OptiScaler runs, which let
        // Enshrouded through before 1.1.30; there OptiFG made the game load AMD's own FSR 4 file, without the Lite model.
        var api = LoadedModules.GraphicsApi(modules, logText);
        if (api == "Vulkan" && manifest is { FrameGen.Enabled: true })
        {
            try
            {
                Installer.TurnOffFrameGen(exeDir, manifest);
                manifest.Save(exeDir);
                Forget(exeDir);
                Log.Info($"Frame generation turned off in {scan.Game.Name}: Vulkan game");
                Toasts.Show($"已关闭 {scan.Game.Name} 的帧生成",
                    "帧生成是给 DirectX 12 游戏用的，这个 Vulkan 游戏开着它会让 OptiScaler 加载不了。请重启游戏。");
            }
            catch (Exception ex) { Log.Warn($"Couldn't turn off frame generation in {exeDir} for Vulkan: {ex.Message}"); }
        }
        var frameGen = api == "DX12" && manifest is not null
            ? FrameGenJson(scan, manifest, window.ProcessId, live, logText)
            : null;
        var nothingToUpgrade = GameScan.NothingToUpgrade(scan.State, CompatList.IsLoaded, compat is not null, api);
        var notWorking = GameRules.NotWorking(scan.ExeName, installed: scan.State == GameState.Installed);
        var suggestedLoader = manifest?.ProxyName;
        if (string.IsNullOrEmpty(suggestedLoader))
        {
            try { suggestedLoader = Installer.PickProxyName(exeDir, scan.ExeName, scan.Game.Source); }
            catch { suggestedLoader = "dxgi.dll"; }
        }
        var loaderChoices = InstallConfig.ProxyNames.Select(n => new
        {
            name = n,
            available = (manifest is not null && n.Equals(manifest.ProxyName, StringComparison.OrdinalIgnoreCase)) ||
                        !File.Exists(Path.Combine(exeDir, n)),
        }).ToList();

        var pendingReinstall = manifest?.PendingReinstallMode ?? "";
        var pendingUpdate = manifest?.PendingUpdateBuild ?? "";
        var pendingTakeover = scan.State == GameState.ManualOptiScaler ? ManualTakeoverRequest.Find(exeDir) : null;
        var stateText = notWorking ?? (nothingToUpgrade ? GameScan.NothingToUpgradeText : StateText(scan) + REFrameworkText(scan, compat) + OptiPatcherText(scan, compat) + GameRules.TipFor(scan.ExeName));
        if (pendingReinstall.Length > 0)
            stateText += $" 关闭 {scan.Game.Name} 后，小组件会自动按「" +
                         $"{(pendingReinstall == "standard" ? "标准模式" : "FSR 4.1.2 Lite")}」模式重装 OptiScaler。";
        if (pendingUpdate.Length > 0)
            stateText += $" 关闭 {scan.Game.Name} 后，小组件会自动更新 OptiScaler 到 {OptiPackage.Label(pendingUpdate)}。";
        if (pendingTakeover is not null)
            stateText += $" 关闭 {scan.Game.Name} 后，小组件会自动以「" +
                         $"{(pendingTakeover.Mode == "standard" ? "标准模式" : "FSR 4.1.2 Lite")}」模式接管手动 OptiScaler。";

        return new
        {
            name = scan.Game.Name,
            overrideNote,
            compat = compat is null ? null : new
            {
                status = compat.Status.ToString(),
                text = CompatText(compat),
            },
            optiPatcher = new
            {
                listLoaded = CompatList.IsLoaded,
                listed = compat is not null,
                supported = compat?.OptiPatcher == true,
                needed = GameScan.NeedsOptiPatcher(scan),
                installed = manifest?.OptiPatcherVersion ?? "",
                present = File.Exists(Path.Combine(exeDir, Installer.OptiPatcherRel(exeDir))),
                preset = _settings.PresetOptiPatcher,
                applicable = !scan.IsNvidia,
            },
            source = scan.Game.SourceLabel,
            exeDir,
            exeName = Path.GetFileName(exe),
            state = scan.State.ToString(),
            stateText,
            antiCheat = scan.AntiCheat ?? "",
            canInstall = scan.State is GameState.Ready or GameState.NoUpscalerFound && !nothingToUpgrade && notWorking is null,
            installed = scan.State == GameState.Installed,
            installMode = manifest?.InstallMode ?? "lite",
            upscalers = scan.Upscalers,
            renderScale = manifest?.RenderScale ?? scan.Manifest?.RenderScale ?? "game",
            resolutionText = live.HasResolution
                ? (live.RenderHeight > 0 && live.DisplayHeight > 0
                    ? $"渲染 {live.RenderWidth}x{live.RenderHeight} → 输出 {live.DisplayWidth}x{live.DisplayHeight}"
                    : $"渲染宽度 {live.RenderWidth} → 输出宽度 {live.DisplayWidth}")
                : "",
            // The same sizes as numbers, for the card's render to output readout and bar.
            renderWidth = live.RenderWidth,
            renderHeight = live.RenderHeight,
            displayWidth = live.DisplayWidth,
            displayHeight = live.DisplayHeight,
            renderScales = InstallConfig.RenderScales.Select(r => new { key = r.Key, label = r.Label }).ToList(),
            optiBuild = manifest is null ? "" : OptiPackage.Label(manifest.OptiBuild),
            optiOutdated = IsOutdated(manifest),
            canSwitchLoader = live.Stage == LoadedModules.Stage.NotLoaded,
            // The card's game is normally the one being played, whose files are locked: uninstall waits for it to close.
            running = manifest is not null && ForegroundGame.AnyRunningFrom(exeDir, running.Value),
            removeOnExit = manifest?.RemoveOnExit ?? false,
            pendingReinstallMode = pendingReinstall,
            pendingTakeoverMode = pendingTakeover?.Mode ?? "",
            loaderName = suggestedLoader,
            loaderChoices = loaderChoices,
            activeStage = live.Stage.ToString(),
            activeText = ActiveText(live, scan.Game.Name, manifest?.TriedLoaders.Count > 0, GameScan.UpscalerToPick(scan.Upscalers)),
            frameGen,
        };
    }

    /// <summary>
    /// The Experimental frame generation section: only for DirectX 12 games with OptiScaler installed (games with
    /// anti-cheat never get an install). Null hides the section.
    /// </summary>
    private static object? FrameGenJson(GameScan scan, InstallManifest? manifest, int pid, LoadedModules.Status live, string logText)
    {
        if (manifest is null) return null;
        var fg = manifest.FrameGen;
        var preset = FrameGenPresets.Find(scan.Game.Name);
        var input = fg.Input.Length > 0 ? fg.Input : preset?.InputFor(scan.Game.Source) ?? scan.FrameGen.Input;
        var running = fg.Enabled && live.Stage is LoadedModules.Stage.Active or LoadedModules.Stage.WaitingForFsr
            ? FrameGen.ActiveOutput(logText)
            : "";
        return new
        {
            ownFsrFg = scan.FrameGen.HasOwnFsrFg,
            input,
            enabled = fg.Enabled,
            output = fg.Output,
            hudFix = fg.HudFix,
            hudLimit = fg.HudLimit,
            immediate = fg.Immediate,
            engineIni = fg.EngineIniPath.Length > 0,
            presetNote = preset is null ? "" : (preset.Note.Length > 0 ? preset.Note + " " : "") + preset.SourceText,
            hudFixWarning = input == FrameGen.OptiFg && FrameGenPresets.HudFixIncompatible(scan.Game.Name)
                ? "OptiScaler 的 HUD 修复在这个游戏里不起作用，菜单可能会重影。"
                : "",
            activeText = running.Length > 0 ? $"帧生成已生效（{running}）" : "",
            restartText = RestartText(fg, pid),
        };
    }

    /// <summary>
    /// The amber "restart" line: shown while the running game started before the last frame generation change, since
    /// OptiScaler only reads these settings at launch. Empty once the game has been restarted.
    /// </summary>
    private static string RestartText(FrameGenSettings fg, int pid)
    {
        if (fg.ChangedAt is not { } changed) return "";
        DateTime started;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            started = p.StartTime;
        }
        catch
        {
            return ""; // can't tell when the game started
        }
        if (started >= changed) return "";
        return fg.LastChange switch
        {
            "on" => "重启游戏后才会开启帧生成。",
            "off" => "重启游戏后才会关闭帧生成。",
            _ => "重启游戏后新设置才会生效。",
        };
    }

    /// <summary>
    /// The frame generation switch and its options. Every change is written straight into OptiScaler.ini; OptiScaler
    /// reads it when the game starts, hence "Restart the game to apply."
    /// </summary>
    private object FrameGenCommand(string exeDir, string what, string value)
    {
        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null) return Fail("这个游戏还没装 OptiScaler。");
        GameScan? scan;
        lock (_seen) _seen.TryGetValue(exeDir, out scan);
        if (scan is null) return Fail("请在游戏运行时重新打开小组件，再试一次。");
        if (scan.FrameGen.HasOwnFsrFg) return Fail("这个游戏自带 FSR 帧生成：直接到游戏画面设置里打开它就行。");

        var fg = manifest.FrameGen;
        var preset = FrameGenPresets.Find(scan.Game.Name);
        switch (what)
        {
            case "enabled":
                fg.Enabled = value == "true";
                if (fg.Enabled)
                {
                    // The first time in this game, start from its recommended settings (its preset, else the defaults).
                    if (fg.Input.Length == 0) fg.ApplyRecommended(preset);
                    // The input is picked each time it's turned on: the preset's choice, else from the game's files.
                    fg.Input = preset?.InputFor(scan.Game.Source) ?? scan.FrameGen.Input;
                }
                break;
            case "output":
                fg.Output = value == FrameGen.XessOutput ? FrameGen.XessOutput : FrameGen.FsrOutput;
                break;
            case "hudFix":
                fg.HudFix = value == "true";
                break;
            case "hudLimit":
                fg.HudLimit = Math.Clamp(fg.HudLimit + (int.TryParse(value, out var step) ? Math.Sign(step) : 0),
                    FrameGen.MinHudLimit, FrameGen.MaxHudLimit);
                break;
            case "immediate":
                fg.Immediate = value == "true";
                break;
            case "reset":
                fg.ApplyRecommended(preset);
                break;
            default:
                return Fail("不认识的帧生成设置。");
        }
        fg.ChangedAt = DateTime.Now;
        fg.LastChange = what == "enabled" ? (fg.Enabled ? "on" : "off") : "settings";

        if (fg.Enabled)
            Installer.ApplyFrameGen(exeDir, manifest, scan.IsUnreal && scan.Upscalers.Contains("DLSS"));
        else
        {
            Installer.TurnOffFrameGen(exeDir, manifest);
            manifest.Save(exeDir);
        }
        Forget(exeDir);
        Log.Info($"Frame generation for {manifest.GameName}: {(fg.Enabled ? "on" : "off")}, input {fg.Input}, output {fg.Output}, " +
                 $"HUDFix {fg.HudFix} limit {fg.HudLimit}, Immediate Capture {fg.Immediate}, Engine.ini {(fg.EngineIniPath.Length > 0 ? fg.EngineIniPath : "unchanged")}");
        return new { ok = true, message = what == "reset" ? "已恢复推荐设置。重启游戏后生效。" : "重启游戏后生效。" };
    }

    private GameScan? CachedScan(string exeDir)
    {
        lock (_scanCache)
        {
            return _scanCache.TryGetValue(exeDir, out var hit) && DateTime.Now - hit.At < ScanCacheTime ? hit.Scan : null;
        }
    }

    /// <summary>Full folder scan of the running game. Null when the program doesn't look like a game.</summary>
    private GameScan? ScanGame(string exe, string exeDir, string? targetName, bool targetIsGame)
    {
        var match = MatchCatalog(exe);
        var root = match?.InstallRoot ?? GuessRoot(exeDir);

        // Only treat it as a game if a launcher knows it, Game Bar says so, or the folder looks like one.
        if (match is null && !targetIsGame && !LooksLikeGame(root)) return null;

        var name = match?.Name
                   ?? (targetIsGame && !string.IsNullOrWhiteSpace(targetName) ? targetName : null)
                   ?? ProductName(exe)
                   ?? Path.GetFileNameWithoutExtension(exe);

        var entry = new GameEntry(match?.Source ?? GameSource.Manual, match?.Key ?? $"running:{exe.ToLowerInvariant()}", name, root)
        {
            SteamAppId = match?.SteamAppId,
            ExePath = exe,
        };

        var scan = GameAnalyzer.Analyze(entry);
        scan.IsNvidia = _device.IsNvidia;
        lock (_scanCache) _scanCache[exeDir] = (scan, DateTime.Now);
        return scan;
    }

    private static string ActiveText(LoadedModules.Status live, string game, bool loaderSwitched, string pick) => live.Stage switch
    {
        LoadedModules.Stage.Active => live.Confirmed
            ? $"OptiScaler 运行中（{live.Api}）"
            : $"OptiScaler 已加载（{live.Api}）",
        LoadedModules.Stage.NotLite when live.Detail.Contains("DriverStore", StringComparison.OrdinalIgnoreCase) =>
            "检测到 FSR 4，但不是 Lite：游戏先加载了 AMD 驱动的 FSR 4 文件。" +
            "请重启游戏；如果再次出现，此游戏暂时不兼容 Lite 文件。",
        LoadedModules.Stage.NotLite when live.Detail.Length > 0 && !live.Detail.Contains('\\') =>
            $"OptiScaler 未运行：{live.Detail}。",
        LoadedModules.Stage.NotLite => $"检测到 FSR 4，但不是 Lite：加载了 {live.Detail}。",
        LoadedModules.Stage.WaitingForFsr => $"OptiScaler 已运行。请在游戏画质设置里开启 {pick}。",
        LoadedModules.Stage.Fsr3Fallback =>
            "正在用 FSR 3，不是 FSR 4：游戏超分已启动，但 FSR 4 文件没加载。请卸载重装并重启游戏。",
        LoadedModules.Stage.NeedsRestart when loaderSwitched =>
            $"{game} 跳过了 OptiScaler，已换一种方式设置。请重启游戏。",
        LoadedModules.Stage.NeedsRestart => $"已安装。请重启 {game}。",
        LoadedModules.Stage.NotLoaded =>
            $"OptiScaler 没有在 {game} 中加载。小组件会在一分钟内换一种方式设置；" +
            "也可以现在点「切换注入方式」，然后重启游戏。",
        _ => "",
    };

    /// <summary>
    /// DLSS or XeSS files but no FSR files: the game's FSR is built into the exe (No Man's Sky does this, on Vulkan),
    /// which OptiScaler usually can't catch. Point the player at the options that work.
    /// </summary>
    private static string FsrTip(GameScan s) =>
        s.Upscalers.Count > 0 && !s.Upscalers.Any(u => u.StartsWith("FSR", StringComparison.Ordinal))
            ? " 在这个游戏里，请到画质设置选 " + string.Join(" 或 ", s.Upscalers) +
              "；如果它还有 FSR 选项，那个是游戏自带的，不一定走 OptiScaler。"
            : "";

    private static string REFrameworkText(GameScan s, CompatEntry? compat)
    {
        if (s.State is GameState.Ready or GameState.NoUpscalerFound && CompatList.NeedsREFramework(compat, s.ExeName))
            return " 此游戏需要 REFramework，小组件会一并安装。";
        if (s.State == GameState.Installed && s.Manifest?.REFrameworkVersion.Length > 0)
            return " 已安装 REFramework（此游戏需要）。在这里按 Home 打开 OptiScaler 菜单。";
        return "";
    }

    private static string OptiPatcherText(GameScan s, CompatEntry? compat) =>
        s.IsNvidia ? "" : GameScan.OptiPatcherTip(s.State, s.Upscalers, compat?.OptiPatcher == true,
            s.Manifest?.OptiPatcherVersion.Length > 0);

    /// <summary>One line on the game card: the upscaler inputs that work, or a warning for "not working" entries.</summary>
    private static string CompatText(CompatEntry e) => e.Status switch
    {
        CompatStatus.NotWorking => "OptiScaler 社区：此游戏不工作。",
        CompatStatus.Mixed => "OptiScaler 社区：此游戏评价不一。",
        _ when e.Inputs.Count > 0 => "可用：" + string.Join("、", e.Inputs),
        _ => "",
    };

    private static string StateText(GameScan s)
    {
        var xboxNote = s.Game.Source == GameSource.Xbox
            ? " Xbox Game Pass 游戏：如果它跳过 OptiScaler，小组件会自动换方式设置。"
            : "";
        return s.State switch
        {
            GameState.Ready => $"已找到 {string.Join("、", s.Upscalers)}，可以安装。{FsrTip(s)}{xboxNote}",
            GameState.NoUpscalerFound =>
                "没找到超分文件。很多游戏自带 FSR 2/3，小组件会让 OptiScaler 去搜索（启动会稍慢）。" +
                $"安装后重启，在画质设置里开启 FSR。FSR 1 无法升级。{xboxNote}",
            GameState.AntiCheat => $"检测到 {s.AntiCheat}。注入 OptiScaler 可能导致封号；如仍要安装，请确认风险提示。",
            GameState.Installed => s.Manifest?.InstallMode == "standard"
                ? "已安装（普通模式）。"
                : "已安装（FSR 4.1.2 Lite）。",
            GameState.ManualOptiScaler =>
                (s.AntiCheat is not null
                    ? $"检测到手动安装的 OptiScaler，同时检测到 {s.AntiCheat}（反作弊）。继续接管有封号风险。"
                    : "检测到手动安装的 OptiScaler。") +
                "点下面的按钮：可选是否备份旧文件，再用所选版本和模式安装。",
            _ => "找不到这个游戏的程序文件。",
        };
    }

    // ---------------------------------------------------------------- commands

    /// <summary>Local library versions plus the latest package OptiScalerSource downloaded (if there is one).</summary>
    private static List<OptiPackage> AllOptiVersions()
    {
        return OptiVersionCatalog.All();
    }

    private static OptiPackage? SelectOptiVersion(List<OptiPackage> versions, string? build)
    {
        if (versions.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(build))
        {
            var wanted = versions.FirstOrDefault(v => v.Build.Equals(build.Trim(), StringComparison.OrdinalIgnoreCase));
            if (wanted is not null) return wanted;
        }
        return versions[0];
    }

    private object Prepare()
    {
        if (_optiTask is { IsCompleted: false }) return new { ok = true };
        _optiStartedAt = DateTime.Now;
        _optiStatus = _opti is null ? "正在获取 OptiScaler…" : "正在检查 OptiScaler 更新…";
        var progress = new Progress<string>(s => _optiStatus = s);
        _optiTask = Task.Run(async () =>
        {
            try
            {
                var pkg = await OptiScalerSource.EnsureLatestAsync(progress);
                if (pkg is not null)
                {
                    var changed = _opti is null ||
                                  !string.Equals(_opti.Build, pkg.Build, StringComparison.OrdinalIgnoreCase);
                    // Automatic game updates mean "switch to the newest build". With that off, keep the user's chosen
                    // version selected; the downloaded build just joins the version list for them to pick.
                    if (_opti is null || _settings.AutoUpdateGames)
                    {
                        _opti = pkg;
                        _settings.LocalOptiBuild = pkg.Build;
                        _settings.Save();
                    }
                    _optiStatus = _opti?.DisplayName ?? pkg.DisplayName;
                    if (changed)
                    {
                        if (_settings.AutoUpdateGames) StartAutoUpdate();
                        else if (!_settings.LastUpdateNoticeBuild.Equals(pkg.Build, StringComparison.OrdinalIgnoreCase))
                        {
                            _settings.LastUpdateNoticeBuild = pkg.Build;
                            _settings.Save();
                            Toasts.Show("发现新的 OptiScaler 版本",
                                $"{pkg.DisplayName} 已下载，可在「更多设置」的版本下拉中选择。");
                        }
                    }
                }
                else if (_opti is null)
                {
                    _optiStatus = "没有可用的 OptiScaler 版本。请把完整包解压到 " + LocalOptiSource.Root;
                }
            }
            catch (Exception ex)
            {
                Log.Error("OptiScaler update check failed", ex);
                if (_opti is null)
                    _optiStatus = "获取 OptiScaler 失败：" + OptiScalerSource.Describe(ex) + "。请重试或手动导入。";
            }
            finally
            {
                _optiTask = null;
            }
        });
        return new { ok = true };
    }

    private object SelectOpti(string build)
    {
        if (string.IsNullOrWhiteSpace(build))
            return Fail("还没选本地 OptiScaler 版本。");

        var pkg = AllOptiVersions()
            .FirstOrDefault(p => p.Build.Equals(build.Trim(), StringComparison.OrdinalIgnoreCase));
        if (pkg is null)
            return Fail("找不到这个 OptiScaler 版本了。");

        _opti = pkg;
        _optiStatus = pkg.DisplayName;
        _settings.LocalOptiBuild = pkg.Build;
        _settings.Save();

        var outdated = InstallRegistry.Load().Count(dir => IsOutdated(InstallManifest.TryLoad(dir)));
        return new
        {
            ok = true,
            message = $"已选择 {pkg.DisplayName}，以后新安装和更新会用它。" +
                      (outdated > 0 ? $" 有 {outdated} 个已安装游戏可以更新。" : ""),
        };
    }

    private object SetLoader(string exeDir, string loader)
    {
        if (string.IsNullOrWhiteSpace(exeDir) || string.IsNullOrWhiteSpace(loader))
            return Fail("缺少游戏目录或注入方式名。");
        if (!InstallConfig.ProxyNames.Contains(loader, StringComparer.OrdinalIgnoreCase))
            return Fail("OptiScaler 不支持这个注入方式。");

        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null) return Fail("请先给这个游戏安装 OptiScaler。");
        if (manifest.ProxyName.Equals(loader, StringComparison.OrdinalIgnoreCase))
            return new { ok = true, message = $"这个游戏已经在用 {loader}。" };
        if (ForegroundGame.AnyRunningFrom(exeDir))
            return Fail("改注入方式前，请先关掉游戏。");
        if (File.Exists(Path.Combine(exeDir, loader)))
            return Fail($"{loader} 已经被游戏（或别的 mod）占用了，没有覆盖它，请换一个注入方式。");

        Installer.SetProxy(exeDir, loader);
        Forget(exeDir);
        return new { ok = true, message = $"注入方式已改成 {loader}。重启 {manifest.GameName} 后生效。" };
    }

    private object AddManualGame(string path)
    {
        path = (path ?? "").Trim().Trim('"');
        var exeDir = Path.IsPathRooted(path) ? Path.GetDirectoryName(path) : null;
        if (string.IsNullOrWhiteSpace(exeDir) || !File.Exists(path) ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Fail("请选游戏自己的 .exe 文件，不是文件夹。");

        if (ForegroundGame.IsProtectedAppPath(exeDir) ||
            exeDir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
            return Fail("这是 Windows 或 Xbox 应用，不是游戏。");

        var entry = ManualGames.Add(path);
        _catalog = null;
        Forget(exeDir);
        return new { ok = true, message = $"已添加 {entry.Name}。已记住这个 exe；请在游戏运行时打开小组件。" };
    }

    /// <summary>
    /// Adds a user-supplied OptiScaler package (zip, 7z or an extracted folder) to the local versions library and makes
    /// it the selected build. The package must contain OptiScaler.dll at its top or in a nested folder.
    /// </summary>
    private object ImportOpti(string path)
    {
        path = (path ?? "").Trim().Trim('"');
        if (string.IsNullOrEmpty(path)) return Fail("没有选择 OptiScaler 包。");
        var isDir = Directory.Exists(path);
        var isArchive = File.Exists(path) &&
            (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase));
        if (!isDir && !isArchive) return Fail("请选择 .zip、.7z 压缩包或已经解压的文件夹。");

        var root = LocalOptiSource.Root;
        Directory.CreateDirectory(root);
        // On this UWP setup, files created directly under LocalCache's versions folder can't be opened again
        // (ERROR_APPX_FILE_NOT_ENCRYPTED). The existing versions there are junctions to the real data folder, so keep
        // new versions in that same folder and put a junction in versions.
        var storeRoot = ExistingVersionStore(root) ?? root;
        Directory.CreateDirectory(storeRoot);
        var build = OptiBuildName(path, isDir);
        if (string.IsNullOrEmpty(build)) return Fail("读不到版本名。");
        var dest = Path.Combine(storeRoot, build);
        var link = Path.Combine(root, build);
        if (Directory.Exists(dest) || Directory.Exists(link))
            return Fail($"版本库里已经有同名版本「{build}」。请改名后再选，或直接选那个版本。");

        var temp = Path.Combine(Path.GetTempPath(), "ralfsr-opti-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            var search = path;
            if (isArchive)
            {
                Directory.CreateDirectory(temp);
                ArchiveUtil.ExtractAll(path, temp);
                search = temp;
            }

            var pkgRoot = FindOptiRoot(search);
            if (pkgRoot is null)
                return Fail("没找到 OptiScaler.dll。请选完整的 OptiScaler 包，不是单独的 DLL。");

            var fullRoot = Path.GetFullPath(root);
            if (Path.GetFullPath(pkgRoot).StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                return Fail("不能从版本库自身导入。");

            CopyDirectory(pkgRoot, dest);
            if (!string.Equals(storeRoot, root, StringComparison.OrdinalIgnoreCase) &&
                !MakeJunction(link, dest))
            {
                throw new IOException("创建版本目录 junction 失败。");
            }
            var package = new OptiPackage(build, dest);
            _opti = package;
            _optiStatus = package.DisplayName;
            _settings.LocalOptiBuild = build;
            _settings.Save();
            return new
            {
                ok = true,
                message = $"已添加并设为默认：{package.DisplayName}。" +
                          "下次安装、重装或更新会使用它；要更新已装游戏，点「更新 N 个游戏到新版 OptiScaler」。",
            };
        }
        catch (Exception ex)
        {
            try
            {
                if (Directory.Exists(link) && (File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0)
                    Directory.Delete(link);
            }
            catch { }
            try { if (Directory.Exists(dest)) Directory.Delete(dest, true); } catch { }
            Log.Error("OptiScaler version import failed", ex);
            return Fail("导入失败：" + ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    /// <summary>The actual data folder behind an existing versions junction.</summary>
    private static string? ExistingVersionStore(string versionsRoot)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(versionsRoot))
            {
                try
                {
                    var info = new DirectoryInfo(dir);
                    var target = info.LinkTarget;
                    if (string.IsNullOrEmpty(target)) continue;
                    var parent = Path.GetDirectoryName(
                        Path.TrimEndingDirectorySeparator(target.Trim()));
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) return Path.GetFullPath(parent);
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    private static bool MakeJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = System.Diagnostics.Process.Start(psi);
        if (process is null) return false;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit(15000);
        if (process.ExitCode != 0) Log.Warn("Couldn't create version junction: " + error.Trim());
        return process.ExitCode == 0 && Directory.Exists(link);
    }

    /// <summary>Use the Juij date form when the path has one, otherwise the sanitized archive/folder name.</summary>
    private static string OptiBuildName(string path, bool isDir)
    {
        var date = System.Text.RegularExpressions.Regex.Match(path, @"20\d{2}-\d{2}-\d{2}");
        if (date.Success && (path.Contains("Juij", StringComparison.OrdinalIgnoreCase) || path.Contains("汉化")))
            return "Juij汉化-" + date.Value;

        var raw = isDir
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path))
            : Path.GetFileNameWithoutExtension(path);
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
        if (cleaned.Length > 48) cleaned = cleaned[..48].Trim();
        return cleaned.Length == 0 ? "OptiScaler-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") : cleaned;
    }

    private static string? FindOptiRoot(string dir, int depth = 3)
    {
        if (File.Exists(Path.Combine(dir, "OptiScaler.dll"))) return dir;
        if (depth <= 0) return null;
        try
        {
            foreach (var sub in Directory.GetDirectories(dir))
            {
                var found = FindOptiRoot(sub, depth - 1);
                if (found is not null) return found;
            }
        }
        catch (Exception ex) { Log.Warn("Couldn't search OptiScaler package: " + ex.Message); }
        return null;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (var sub in Directory.GetDirectories(source))
        {
            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
            CopyDirectory(sub, Path.Combine(destination, Path.GetFileName(sub)));
        }
    }

    /// <summary>
    /// Runs the FSR 4 download in the background and reports progress through "state". After new files land,
    /// every installed game gets them too.
    /// </summary>
    private object StartFsr4Download(bool force)
    {
        if (_fsr4Task is { IsCompleted: false }) return new { ok = true, message = "正在下载。" };

        var progress = new Progress<string>(s => _fsr4Status = s);
        _fsr4StartedAt = DateTime.Now;
        _fsr4Task = Task.Run(async () =>
        {
            var result = await Fsr4Download.EnsureAsync(progress, force);
            if (result.Changed)
            {
                var set = Fsr4Library.Load();
                foreach (var dir in InstallRegistry.Load()) Installer.RefreshFsr4(dir, set);
            }
            _fsr4Status = result.Problem is null ? "" : result.Problem + " Retrying in a minute.";
        });
        return new { ok = true, message = force ? "正在检查新的 FSR 4 文件…" : "" };
    }

    private object Install(string exeDir, string loader = "", string mode = "lite", bool allowAntiCheat = false)
    {
        var standard = string.Equals(mode, "standard", StringComparison.OrdinalIgnoreCase);
        if (!_device.CanInstall) return Fail(_device.Message);
        if (_opti is null) return Fail("还没选 OptiScaler 版本。请先把完整包放进版本库并选一个。");
        var fsr4 = Fsr4Library.Load();
        if (!standard && DeviceCheck.LiteModeBlockedReason(_device, fsr4.IsUsable) is { } blocked) return Fail(blocked);

        GameScan? scan;
        lock (_seen) _seen.TryGetValue(exeDir, out scan);
        if (scan is null) return Fail("请在游戏运行时重新打开小组件，再安装。");

        // Last line of defence: never put OptiScaler next to a launcher or a Microsoft app (the Xbox app broke when it
        // was treated as a game on the ROG Xbox Ally X).
        if (ForegroundGame.IsProtectedAppPath(exeDir) || exeDir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
            return Fail("这是 Windows 或 Xbox 应用，不是游戏，不能装 OptiScaler。");
        if (InstallFolders.IsUnsafe(exeDir))
            return Fail("这不是游戏自己的文件夹，不能装 OptiScaler。");
        if (scan.State == GameState.AntiCheat)
        {
            if (!allowAntiCheat) return Fail(StateText(scan));
        }
        else if (scan.State is not (GameState.Ready or GameState.NoUpscalerFound))
        {
            return Fail(StateText(scan));
        }
        if (GameRules.NotWorking(scan.ExeName) is { } notWorking) return Fail(notWorking);

        int pid;
        lock (_seen) _seenPid.TryGetValue(exeDir, out pid);
        var api = pid > 0 ? LoadedModules.GraphicsApi(pid, exeDir) : null;
        if (GameScan.NothingToUpgrade(scan.State, CompatList.IsLoaded, CompatList.Find(scan.Game.Name, scan.ExeName) is not null, api))
            return Fail(GameScan.NothingToUpgradeText);

        if (standard)
        {
            var generic = Installer.InstallStandard(scan, _opti, loader);
            Installer.EnableDiagnosticLog(exeDir);
            InstallRegistry.Add(exeDir);
            Forget(exeDir);
            return new
            {
                ok = true,
                message = $"已将 {_opti.DisplayName} 安装到 {scan.Game.Name}（{generic.ProxyName}）。" +
                          "重启游戏后按 Insert 打开 OptiScaler 菜单进行设置。",
            };
        }

        Installer.Install(scan, _opti, fsr4, _settings, OverlayLookFor(exeDir), loader);
        InstallRegistry.Add(exeDir);

        var refNote = ApplyLiteExtras(exeDir, scan, api);
        Forget(exeDir);
        return new
        {
            ok = true,
            message = $"已安装。重启 {scan.Game.Name}，然后在画面设置里打开 {GameScan.UpscalerToPick(scan.Upscalers)}。" + refNote +
                      "OptiScaler 会自动加载，不需要进菜单设置。",
        };
    }

    /// <summary>
    /// Takes over an OptiScaler install this app did not make: back up its detector files, install the chosen local
    /// version in the chosen mode, and let Uninstall put the manual install back.
    /// </summary>
    private object AdoptManual(string exeDir, string mode, bool allowAntiCheat = false, bool backupOld = true)
    {
        if (!_device.CanInstall) return Fail(_device.Message);
        if (_opti is null) return Fail("还没选本地 OptiScaler 版本。请先把完整包放进版本库并选一个。");

        GameScan? scan;
        lock (_seen) _seen.TryGetValue(exeDir, out scan);
        if (scan is null) return Fail("请重新打开游戏，在小组件里再点一次接管。");
        if (scan.State != GameState.ManualOptiScaler) return Fail(StateText(scan));
        if (scan.AntiCheat is not null && !allowAntiCheat)
            return Fail($"检测到 {scan.AntiCheat}。接管可能有封号风险，已阻止；如仍要继续，请确认风险提示。");

        var standard = string.Equals(mode, "standard", StringComparison.OrdinalIgnoreCase);
        var fsr4 = Fsr4Library.Load();
        if (!standard && DeviceCheck.LiteModeBlockedReason(_device, fsr4.IsUsable) is { } blocked) return Fail(blocked);

        if (ForegroundGame.AnyRunningFrom(exeDir))
        {
            ManualTakeoverRequest.Schedule(new ManualTakeoverRequest
            {
                ExeDir = exeDir,
                ExeName = scan.ExeName ?? "",
                GameName = scan.Game.Name,
                GameKey = scan.Game.Key,
                Source = scan.Game.Source.ToString(),
                Mode = standard ? "standard" : "lite",
                Build = _opti.Build,
                Api = LastKnownApi(exeDir) ?? "",
                BackupOld = backupOld,
            });
            Forget(exeDir);
            Log.Info($"Takeover after {scan.Game.Name} closes: {(standard ? "standard" : "lite")} mode, {_opti.Build}, backup={backupOld}");
            return new
            {
                ok = true,
                message = $"{scan.Game.Name} 正在运行。关闭游戏后，小组件会自动以「{(standard ? "标准模式" : "FSR 4.1.2 Lite")}」" +
                          $"接管手动 OptiScaler，使用 {_opti.DisplayName}。" +
                          (backupOld ? "接管前会备份旧文件。" : "接管不备份旧文件。"),
            };
        }

        try
        {
            var manifest = Installer.InstallAdoptingManual(scan, _opti, fsr4, _settings, standard, OverlayLookFor(exeDir), backupOld);
            InstallRegistry.Add(exeDir);
            ManualTakeoverRequest.Remove(exeDir);
            ApplyPostInstallExtras(exeDir, scan, standard, LastKnownApi(exeDir));
            Forget(exeDir);
            Log.Info($"Took over manual OptiScaler in {exeDir}: {_opti.Build}, {(standard ? "standard" : "lite")} mode, backup={backupOld}");
            var backupNote = backupOld
                ? "旧的手动版已备份，卸载小组件安装时会还原。"
                : "没有备份旧的手动版，卸载后不会自动还原。";
            return new
            {
                ok = true,
                message = $"已接管 {scan.Game.Name} 的手动 OptiScaler，安装了 {_opti.DisplayName} " +
                          $"（{(standard ? "标准模式" : "FSR 4.1.2 Lite")}）。重启游戏后生效。{backupNote}",
            };
        }
        catch (Exception ex)
        {
            Log.Error("Manual takeover failed", ex);
            return Fail("接管手动 OptiScaler 失败：" + ex.Message);
        }
    }

    /// <summary>
    /// The "更新" button: a same-mode version change goes through UpdateOpti and its three-way INI merge, so the
    /// player's settings survive. Choosing another install mode still needs a reinstall, which resets settings.
    /// </summary>
    private object UpdateGame(string exeDir, string mode = "")
    {
        if (!_device.CanInstall) return Fail(_device.Message);
        if (_opti is null) return Fail("还没选本地 OptiScaler 版本。请先把完整包放进版本库并选一个。");

        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null) return Fail("这个游戏还没装 OptiScaler。");
        if (string.IsNullOrWhiteSpace(mode)) mode = manifest.InstallMode;
        var standard = string.Equals(mode, "standard", StringComparison.OrdinalIgnoreCase);
        if (!standard && DeviceCheck.LiteModeBlockedReason(_device, Fsr4Library.Load().IsUsable) is { } blocked) return Fail(blocked);

        var sameMode = standard == manifest.InstallMode.Equals("standard", StringComparison.OrdinalIgnoreCase);
        if (!sameMode) return Reinstall(exeDir, mode);

        if (manifest.OptiBuild.Equals(_opti.Build, StringComparison.OrdinalIgnoreCase))
            return new { ok = true, message = "已经是最新版本了。" };
        if (ForegroundGame.AnyRunningFrom(exeDir))
        {
            manifest.PendingUpdateBuild = _opti.Build;
            manifest.PendingReinstallMode = "";
            manifest.Save(exeDir);
            Forget(exeDir);
            Log.Info($"Update after {manifest.GameName} closes: {_opti.Build}");
            return new
            {
                ok = true,
                message = $"{manifest.GameName} 正在运行。关闭游戏后会自动更新到 {_opti.DisplayName}；OptiScaler.ini 的设置会保留。",
            };
        }

        try
        {
            if (!Installer.UpdateOpti(exeDir, _opti, allowOptiPatcher: !_device.IsNvidia))
                return new { ok = true, message = "已经是最新版本了。" };
            // A queued update/reinstall from while the game was running must not survive this immediate update:
            // otherwise a later watcher tick would apply the queued build and roll the version backwards.
            var after = InstallManifest.TryLoad(exeDir);
            if (after is not null)
            {
                after.PendingUpdateBuild = "";
                after.PendingReinstallMode = "";
                after.PendingReinstallBuild = "";
                after.PendingReinstallApi = "";
                after.Save(exeDir);
            }
            RefreshOptiPatcher(exeDir);
            Forget(exeDir);
            return new
            {
                ok = true,
                message = $"已更新到 {_opti.DisplayName}。OptiScaler.ini 已逐项合并：你的设置保留，新版默认补上。",
            };
        }
        catch (Exception ex)
        {
            Log.Error($"Update failed for {exeDir}", ex);
            return Fail("更新失败：" + ex.Message);
        }
    }

    /// <summary>Switches an existing install to the selected mode (and build) by restoring the pre-install folder first.</summary>
    private object Reinstall(string exeDir, string mode = "")
    {
        if (!_device.CanInstall) return Fail(_device.Message);
        if (_opti is null) return Fail("还没选本地 OptiScaler 版本。请先把完整包放进版本库并选一个。");

        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null) return Fail("这个游戏还没装 OptiScaler。");
        if (string.IsNullOrWhiteSpace(mode)) mode = manifest.InstallMode;

        var standard = string.Equals(mode, "standard", StringComparison.OrdinalIgnoreCase);
        var fsr4 = Fsr4Library.Load();
        if (!standard && DeviceCheck.LiteModeBlockedReason(_device, fsr4.IsUsable) is { } blocked) return Fail(blocked);

        GameScan? scan;
        lock (_seen) _seen.TryGetValue(exeDir, out scan);
        if (scan?.AntiCheat is not null)
            return Fail($"检测到 {scan.AntiCheat}（反作弊）。切换模式要先卸载再重装；请先在游戏卡片点「卸载」，" +
                        "再点「安装」并在风险提示里确认。");

        if (ForegroundGame.AnyRunningFrom(exeDir))
        {
            manifest.PendingReinstallMode = standard ? "standard" : "lite";
            manifest.PendingReinstallBuild = _opti.Build;
            manifest.PendingReinstallApi = LastKnownApi(exeDir) ?? "";
            manifest.PendingUpdateBuild = "";
            manifest.RemoveOnExit = false;
            manifest.Save(exeDir);
            Forget(exeDir);
            Log.Info($"Reinstall after {manifest.GameName} closes: {mode} mode, {_opti.Build}");
            return new
            {
                ok = true,
                message = $"{manifest.GameName} 正在运行。关闭游戏后，小组件会自动卸载并按" +
                          $"「{(standard ? "标准模式" : "FSR 4.1.2 Lite")}」重装 {_opti.DisplayName}。",
            };
        }

        if (scan is null) return Fail("请在游戏运行时重新打开小组件，再重装。");

        try
        {
            Installer.Uninstall(exeDir, manifest);
        }
        catch (Exception ex)
        {
            Log.Error("Reinstall: could not remove old install", ex);
            return Fail("无法移除已有安装：" + ex.Message);
        }
        InstallRegistry.Remove(exeDir);
        Forget(exeDir);

        var refreshed = GameAnalyzer.Analyze(scan.Game);
        refreshed.IsNvidia = _device.IsNvidia;
        lock (_seen) _seen[exeDir] = refreshed;
        lock (_scanCache) _scanCache[exeDir] = (refreshed, DateTime.Now);
        if (refreshed.State == GameState.ManualOptiScaler)
        {
            // The default takeover backup was just restored. Continue switching mode by taking over that restored
            // manual copy; backupOld:false stops it from being stacked as a second backup.
            try
            {
                Installer.InstallAdoptingManual(refreshed, _opti, fsr4, _settings, standard,
                    OverlayLookFor(exeDir), backupOld: false);
                InstallRegistry.Add(exeDir);
                ApplyPostInstallExtras(exeDir, refreshed, standard, LastKnownApi(exeDir));
                Forget(exeDir);
                return new
                {
                    ok = true,
                    message = $"已按「{(standard ? "标准模式" : "FSR 4.1.2 Lite")}」重新接管并重装 {refreshed.Game.Name}。",
                };
            }
            catch (Exception ex)
            {
                Log.Error("Reinstall: could not adopt the restored manual install", ex);
                return Fail("旧安装已还原成手动版，但重新接管失败：" + ex.Message);
            }
        }
        if (refreshed.State is not (GameState.Ready or GameState.NoUpscalerFound))
            return Fail("旧安装已移除，但现在没法重装：" + StateText(refreshed));

        return Install(exeDir, manifest.ProxyName, standard ? "standard" : "lite");
    }

    private object Remove(string exeDir)
    {
        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null)
        {
            InstallRegistry.Remove(exeDir);
            return new { ok = true, message = "已经卸载过了。" };
        }
        if (ForegroundGame.AnyRunningFrom(exeDir))
        {
            return Fail($"请先关闭 {manifest.GameName}。游戏运行时 Windows 会锁住 OptiScaler 的文件，现在没法卸载。");
        }

        Installer.Uninstall(exeDir, manifest);
        InstallRegistry.Remove(exeDir);
        Forget(exeDir);
        return new { ok = true, message = $"已从 {manifest.GameName} 卸载，文件夹已恢复原样。" };
    }

    /// <summary>Uninstall from a running game as soon as it closes (or cancel that). Closed already: uninstall now.</summary>
    private object RemoveOnExit(string exeDir, bool on)
    {
        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null) return Fail("这个游戏还没装 OptiScaler。");
        if (on && !ForegroundGame.AnyRunningFrom(exeDir)) return Remove(exeDir);

        manifest.RemoveOnExit = on;
        if (on)
        {
            manifest.PendingReinstallMode = "";
            manifest.PendingReinstallBuild = "";
        }
        manifest.Save(exeDir);
        Forget(exeDir);
        Log.Info($"Uninstall when {manifest.GameName} closes: {on}");
        return new
        {
            ok = true,
            message = on
                ? $"关闭 {manifest.GameName} 后会自动卸载 OptiScaler。"
                : $"OptiScaler 会继续留在 {manifest.GameName} 里。",
        };
    }

    /// <summary>
    /// First half of "Uninstall OptiScaler": restores every game folder the widget touched.
    /// Running games are skipped, since their files are locked. The widget then opens Windows' uninstall page.
    /// </summary>
    private object RemoveAll()
    {
        var removed = new List<string>();
        var skipped = new List<string>();
        var failed = new List<string>();

        foreach (var dir in InstallRegistry.Load())
        {
            var manifest = InstallManifest.TryLoad(dir);
            var name = manifest?.GameName ?? Path.GetFileName(dir);
            if (manifest is null)
            {
                InstallRegistry.Remove(dir);
                continue;
            }
            if (ForegroundGame.AnyRunningFrom(dir))
            {
                skipped.Add(name);
                continue;
            }
            try
            {
                Installer.Uninstall(dir, manifest);
                InstallRegistry.Remove(dir);
                Forget(dir);
                removed.Add(name);
            }
            catch (Exception ex)
            {
                Log.Error($"Remove failed for {name}", ex);
                failed.Add(name);
            }
        }

        var leftOver = skipped.Concat(failed).ToList();
        string message;
        if (leftOver.Count > 0)
        {
            message = (skipped.Count > 0 ? $"请先关闭 {string.Join("、", skipped)}。" : "") +
                      (failed.Count > 0 ? $"这几个还原失败：{string.Join("、", failed)}。" : "") +
                      "然后再次点「卸载 OptiScaler」。";
        }
        else
        {
            message = removed.Count == 0
                ? "没有需要清理的游戏。"
                : $"已从 {removed.Count} 个游戏里移除，文件夹都恢复原样了。";
        }

        return new { ok = leftOver.Count == 0, removed = removed.Count, readyToUninstall = leftOver.Count == 0, message };
    }

    private object Import(string pathList, bool allowUnverified)
    {
        var paths = pathList.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var temp = Path.Combine(Path.GetTempPath(), "RalFsr4Import");
        try
        {
            var found = Fsr4Library.FindCandidates(paths, temp);
            if (found.Count == 0)
            {
                return Fail("选的内容里没找到 FSR 4 文件。请选择 Official_RDNA2_and_APUs_amdxcffx64.7z，" +
                            "或者里面的 amdxcffx64.dll。");
            }

            var problems = new List<string>();
            foreach (var c in found)
            {
                if (c.Signature != SignatureCheck.AmdVerified)
                    problems.Add($"{c.FileName} 不是带签名的 AMD 驱动文件，或者签名后被改过。");
                if (Fsr4Library.IsOlderThanMinimum(c))
                    problems.Add($"{c.FileName} 的版本是 {c.Version}，未知或低于 FSR 4.1.2 (2.4.0.4370)，可能没有 Lite。");
            }

            if (problems.Count > 0 && !allowUnverified)
            {
                return new { ok = false, needsConfirm = true, message = string.Join(" ", problems) + " 仍然导入吗？" };
            }

            Fsr4Library.Store(found);
            var set = Fsr4Library.Load();

            var skipped = InstallRegistry.Load().Where(dir => !Installer.RefreshFsr4(dir, set)).ToList();
            var note = skipped.Count == 0 ? "" : $" 有 {skipped.Count} 个游戏正在运行，关掉再重新打开小组件后它们会用上新文件。";
            return new { ok = true, message = $"FSR 4 文件已导入（{set.VersionLabel}）。{note}" };
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { /* temp cleanup only */ }
        }
    }

    /// <summary>
    /// The overlay settings for one game: the player's size as a share of that game's window height (remembered from
    /// the last time it ran under Game Bar, else the screen's height), using FpsOverlayFontSize when the game's
    /// OptiScaler build reads it. See InstallConfig.OverlayLookFor.
    /// </summary>
    private InstallConfig.OverlayLook OverlayLookFor(string exeDir)
    {
        var manifest = InstallManifest.TryLoad(exeDir);
        var height = manifest is { ScreenHeight: > 0 } ? manifest.ScreenHeight : ScreenProbe.Get().HeightPx;
        var dll = manifest is null ? (_opti is null ? "" : Path.Combine(_opti.Dir, "OptiScaler.dll")) : Path.Combine(exeDir, manifest.ProxyName);
        return InstallConfig.OverlayLookFor(_settings.OverlaySize, height, Installer.OptiReadsKey(dll, "FpsOverlayFontSize"));
    }

    /// <summary>Apply an ini setting to every installed game. A locked/readonly game must not stop the others or
    /// turn the already-saved global setting into a false "all done"; return names that failed for the message.</summary>
    private List<string> ApplyToInstalled(Action<string> apply)
    {
        var failed = new List<string>();
        foreach (var dir in InstallRegistry.Load())
        {
            try { apply(dir); }
            catch (Exception ex)
            {
                failed.Add(InstallManifest.TryLoad(dir)?.GameName ?? Path.GetFileName(dir));
                Log.Warn($"Couldn't apply a setting in {dir}: {ex.Message}");
            }
        }
        return failed;
    }

    private static string FailedSuffix(List<string> failed) =>
        failed.Count == 0 ? "" : $" 有 {failed.Count} 个游戏未能更新：{string.Join("、", failed)}。关掉游戏后可再试。";

    private object OverlaySize(string size)
    {
        if (!InstallConfig.OverlaySizes.Any(s => s.Key == size)) return Fail("不认识的叠加层大小。");
        _settings.OverlaySize = size;
        _settings.OverlaySizeChosen = true;
        _settings.Save();
        var failed = ApplyToInstalled(dir =>
            Installer.ApplyOverlay(dir, _settings.ShowResolutionOverlay, OverlayLookFor(dir), _settings.OverlayPosition));
        var label = InstallConfig.OverlaySizes.First(s => s.Key == size).Label;
        return new { ok = failed.Count == 0, message = $"叠加层大小：{label}。重启游戏后生效。" + FailedSuffix(failed) };
    }

    private object OverlayPosition(string position)
    {
        if (!InstallConfig.OverlayPositions.Any(p => p.Key == position)) return Fail("不认识的叠加层位置。");
        _settings.OverlayPosition = position;
        _settings.Save();
        var failed = ApplyToInstalled(dir =>
            Installer.ApplyOverlay(dir, _settings.ShowResolutionOverlay, OverlayLookFor(dir), position));
        var label = InstallConfig.OverlayPositions.First(p => p.Key == position).Label;
        return new { ok = failed.Count == 0, message = $"叠加层移到了 {label}。重启游戏后生效。" + FailedSuffix(failed) };
    }

    private object Overlay(bool on)
    {
        _settings.ShowResolutionOverlay = on;
        _settings.Save();
        var failed = ApplyToInstalled(dir =>
            Installer.ApplyOverlay(dir, on, OverlayLookFor(dir), _settings.OverlayPosition));
        return new
        {
            ok = failed.Count == 0,
            message = on
                ? "已开启叠加层。重启游戏后就能看到 FPS 和渲染分辨率。" + FailedSuffix(failed)
                : "叠加层已关闭，下次启动游戏起不显示。" + FailedSuffix(failed),
        };
    }

    private string? LastKnownApi(string exeDir)
    {
        int pid;
        lock (_seen) _seenPid.TryGetValue(exeDir, out pid);
        return pid > 0 ? LoadedModules.GraphicsApi(pid, exeDir) : null;
    }

    /// <summary>The Lite extras a normal Install does after the files land: REFramework when the compatibility list
    /// needs it, and the FSR 2 input switches for this game's graphics API. Shared with immediate manual takeover.</summary>
    private string ApplyLiteExtras(string exeDir, GameScan scan, string? api)
    {
        // Capcom RE Engine games the OptiScaler community says need REFramework get it too.
        var refNote = "";
        var compatEntry = CompatList.Find(scan.Game.Name, scan.ExeName);
        if (CompatList.NeedsREFramework(compatEntry, scan.ExeName))
            refNote = AddREFramework(exeDir);
        // FSR 2 games: pick OptiScaler's FSR 2 input settings for this game's graphics API.
        var fsr2 = InstallConfig.Fsr2Inputs(api, scan.Upscalers.Contains("FSR 2"), scan.State == GameState.NoUpscalerFound);
        if (fsr2.Count > 0)
        {
            IniFile.SetValues(Path.Combine(exeDir, "OptiScaler.ini"), fsr2);
            Log.Info($"FSR 2 input settings for {scan.Game.Name} ({api ?? "unknown API"}): " +
                     string.Join(", ", fsr2.Select(v => $"{v.Key}={v.Value}")));
        }
        return refNote;
    }

    /// <summary>After a successful adopt/reinstall: make the standard-mode or Lite post-install call, but never let
    /// a locked OptiScaler.ini turn a finished install into "failed" before InstallRegistry has recorded it.</summary>
    private void ApplyPostInstallExtras(string exeDir, GameScan scan, bool standard, string? api)
    {
        try
        {
            if (standard) Installer.EnableDiagnosticLog(exeDir);
            else ApplyLiteExtras(exeDir, scan, api);
        }
        catch (Exception ex) { Log.Warn($"Couldn't apply post-install settings in {exeDir}: {ex.Message}"); }
    }

    /// <summary>Adds REFramework to an installed game. Returns a sentence for the install message.</summary>
    private string AddREFramework(string exeDir)
    {
        RefPackage? pkg = _ref;
        if (pkg is null)
        {
            try { pkg = WaitNetwork(() => REFrameworkSource.EnsureLatestAsync()); }
            catch (Exception ex) { Log.Warn($"REFramework check timed out: {ex.Message}"); }
        }
        if (pkg is null) return "这个游戏需要 REFramework，但现在下载不到；小组件下次检查更新时会补上。 ";
        _ref = pkg;
        try
        {
            var result = Installer.AddREFramework(exeDir, pkg);

            // REFramework and OptiScaler both open their menus with Insert. Move OptiScaler's to Home in these games
            // (OptiScaler's previous default), so Insert opens only REFramework.
            IniFile.SetValues(Path.Combine(exeDir, "OptiScaler.ini"),
                new[] { new InstallConfig.IniValue("Menu", "ShortcutKey", "0x24") });

            return result switch
            {
                Installer.RefResult.GameHasOwnDinput8 => "这个游戏需要 REFramework，但已经有 dinput8.dll（REFramework 或别的 mod），所以没动它。这个游戏里 OptiScaler 菜单改用 Home 键打开。 ",
                _ => "这个游戏需要 REFramework，也一起装上了。Insert 打开 REFramework 菜单；OptiScaler 菜单改成 Home 键。 ",
            };
        }
        catch (Exception ex)
        {
            Log.Error("Adding REFramework failed", ex);
            return "这个游戏需要 REFramework，但添加失败；详情看日志。 ";
        }
    }

    /// <summary>Adds OptiPatcher to an installed game. Returns a sentence for the install message.</summary>
    private string AddOptiPatcher(string exeDir, IReadOnlyCollection<string> upscalers)
    {
        OptiPatcherFile? op = _op;
        if (op is null)
        {
            try { op = WaitNetwork(() => OptiPatcherSource.ForGameAsync()); }
            catch (Exception ex) { Log.Warn($"OptiPatcher check timed out: {ex.Message}"); }
        }
        if (op is null) return "这个游戏需要的 OptiPatcher（让 AMD 显卡也能开 DLSS）现在下载不到；小组件下次检查更新时会补上。 ";
        _op = op;
        try
        {
            Installer.AddOptiPatcher(exeDir, op);
            var other = GameScan.OtherUpscalers(upscalers);
            return other.Length == 0
                ? "也装上了 OptiPatcher，现在游戏设置里能选 DLSS 了。 "
                : $"也装上了 OptiPatcher，AMD 显卡现在能看到 DLSS；{other} 也会走 OptiScaler。 ";
        }
        catch (Exception ex)
        {
            Log.Error("Adding OptiPatcher failed", ex);
            return "这个游戏需要的 OptiPatcher（让 AMD 显卡也能开 DLSS）添加失败；详情看日志。 ";
        }
    }

    /// <summary>
    /// OptiPatcher in a set-up game the Compatibility List marks for it (not running): added to games set up before the
    /// widget had it, brought to a newer release, or put back when a game update removed it.
    /// </summary>
    private void RefreshOptiPatcher(string dir)
    {
        if (_device.IsNvidia) return;
        var choice = (_settings.PresetOptiPatcher ?? "auto").Trim().ToLowerInvariant();
        if (choice == "off") return;
        var m = InstallManifest.TryLoad(dir);
        if (m is null) return;
        if (m.OptiPatcherVersion.Length == 0 && choice != "on" &&
            CompatList.Find(m.GameName, m.ExeName)?.OptiPatcher != true) return;
        OptiPatcherFile? op = _op;
        if (op is null)
        {
            try { op = WaitNetwork(() => OptiPatcherSource.ForGameAsync()); }
            catch (Exception ex) { Log.Warn($"OptiPatcher check timed out: {ex.Message}"); }
        }
        if (op is null) return;
        _op = op;
        try { Installer.AddOptiPatcher(dir, op); }
        catch (Exception ex) { Log.Warn($"Couldn't update OptiPatcher in {dir}: {ex.Message}"); }
    }

    /// <summary>Brings REFramework up to the cached nightly in a game that has it from OptiScaler (not running),
    /// and retries adding it when a Lite game needs it but the first download failed.</summary>
    private void RefreshREFramework(string dir)
    {
        var m = InstallManifest.TryLoad(dir);
        if (_ref is null || m is null) return;
        var needed = m.REFrameworkVersion.Length == 0 &&
                     m.InstallMode.Equals("lite", StringComparison.OrdinalIgnoreCase) &&
                     CompatList.NeedsREFramework(CompatList.Find(m.GameName, m.ExeName), m.ExeName);
        if (m.REFrameworkVersion.Length == 0 && !needed) return;
        // Also run when REFramework is current: it keeps REFramework's menu set to start closed.
        try
        {
            Installer.AddREFramework(dir, _ref);
            IniFile.SetValues(Path.Combine(dir, "OptiScaler.ini"),
                new[] { new InstallConfig.IniValue("Menu", "ShortcutKey", "0x24") });
        }
        catch (Exception ex) { Log.Warn($"Couldn't update REFramework in {dir}: {ex.Message}"); }
    }

    /// <summary>
    /// The widget was just opened: look for a newer widget release if the last look is over 30 minutes old, so a new
    /// version shows up the next time anyone opens the widget instead of after the 6-hour background check.
    /// </summary>
    private object WidgetOpened()
    {
        if (!_widgetUpdating && _widgetUpdateCheck is null or { IsCompleted: true })
            _widgetUpdateCheck = Task.Run(async () =>
                _widgetUpdate = await SelfUpdate.CheckAsync(maxAge: SelfUpdate.CheckOnOpenEvery));
        return new { ok = true };
    }

    /// <summary>Builds the support report zip on the Desktop and shows it in File Explorer.</summary>
    private object CreateSupportReport(string? exeDir, string? gameName, string? cardText)
    {
        try
        {
            var game = !string.IsNullOrEmpty(exeDir)
                ? new SupportReport.GameContext(exeDir, gameName ?? "", cardText ?? "")
                : null;
            var zip = SupportReport.Create(_device, _opti, _settings, game);
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{zip}\"")
                {
                    UseShellExecute = true,
                });
            }
            catch { /* showing the file is a convenience */ }
            return new
            {
                ok = true,
                message = $"故障报告已保存到桌面：{Path.GetFileName(zip)}。发给 ROG Ally Life " +
                          "（Discord、邮箱或 GitHub issue）。里面只有日志和设置，已经去掉了你的用户名。",
            };
        }
        catch (Exception ex)
        {
            Log.Error("Support report failed", ex);
            return Fail($"创建故障报告失败：{ex.Message}");
        }
    }

    /// <summary>"Check for updates": asks GitHub now and says what it found.</summary>
    private object CheckWidgetUpdate()
    {
        if (_widgetUpdating) return new { ok = true, message = _widgetUpdateMessage ?? "正在更新…" };
        SelfUpdate.CheckResult outcome;
        try { outcome = WaitNetwork(() => SelfUpdate.CheckWithResultAsync(force: true)); }
        catch (TimeoutException) { return Fail("检查更新超时，请稍后再试。"); }
        if (!outcome.Ok) return Fail("检查更新失败：" + (outcome.Error ?? "网络错误") + "。请稍后再试。");
        _widgetUpdate = outcome.Newer;
        _widgetUpdateFailed = false;
        _widgetUpdateMessage = null;
        return new
        {
            ok = true,
            message = outcome.Newer is { } u
                ? $"发现新版本 {SelfUpdate.Display(u.Version)}，点「更新」安装。"
                : $"已是最新版本（{SelfUpdate.Display(SelfUpdate.Installed)}）。",
        };
    }

    /// <summary>Downloads the newest release and installs it, reporting each stage; the widget closes while it installs.</summary>
    private object UpdateWidget()
    {
        if (_widgetUpdate is not { } update) return Fail("已是最新版本，不需要更新。");
        if (_widgetUpdating) return new { ok = true, message = _widgetUpdateMessage ?? "正在更新…" };
        _widgetUpdating = true;
        _widgetUpdateFailed = false;
        _widgetUpdatePercent = 0;
        _widgetUpdateMessage = $"正在下载新版小组件 {SelfUpdate.Display(update.Version)}…";
        _ = Task.Run(async () =>
        {
            try
            {
                await SelfUpdate.RunUpdateAsync(update.Tag, p =>
                {
                    _widgetUpdateMessage = p.Message;
                    _widgetUpdatePercent = p.Percent;
                });
            }
            catch (Exception ex)
            {
                Log.Error("Widget update failed", ex);
                _widgetUpdateMessage = $"更新安装失败：{ex.Message}";
                _widgetUpdateFailed = true;
                _widgetUpdatePercent = null;
            }
            finally { _widgetUpdating = false; }
        });
        return new { ok = true, message = _widgetUpdateMessage };
    }

    private bool IsOutdated(InstallManifest? m) =>
        m is not null && _opti is not null && !m.OptiBuild.Equals(_opti.Build, StringComparison.OrdinalIgnoreCase);

    /// <summary>Brings every installed game that isn't running up to the current OptiScaler build.</summary>
    private object UpdateAll()
    {
        if (_opti is null) return Fail("OptiScaler 还在下载，稍等一下再试。");
        if (_autoUpdateTask is { IsCompleted: false })
            return new { ok = true, message = "已经在后台更新游戏了。" };
        int updated = 0, running = 0, failed = 0;
        foreach (var dir in InstallRegistry.Load())
        {
            if (ForegroundGame.AnyRunningFrom(dir)) { running++; continue; }
            try
            {
                RefreshREFramework(dir);
                RefreshOptiPatcher(dir);
                if (!IsOutdated(InstallManifest.TryLoad(dir))) continue;
                if (Installer.UpdateOpti(dir, _opti, allowOptiPatcher: !_device.IsNvidia)) updated++;
                Forget(dir);
            }
            catch (Exception ex)
            {
                failed++;
                Log.Error($"Update failed for {dir}", ex);
            }
        }

        var parts = new List<string>();
        if (updated > 0) parts.Add($"已将 {Games(updated)} 更新到 {_opti.DisplayName}，设置保留不变。");
        if (running > 0) parts.Add($"跳过了 {Games(running)}：游戏正在运行，关闭后再点更新。");
        if (failed > 0) parts.Add($"{Games(failed)} 更新失败；日志里有详情。");
        if (parts.Count == 0) parts.Add("所有游戏都是最新版本。");
        return new { ok = failed == 0, message = string.Join(" ", parts) };

        static string Games(int n) => n == 1 ? "1 个游戏" : $"{n} 个游戏";
    }

    private object SetPreset(string what, string value)
    {
        value = (value ?? "").Trim().ToLowerInvariant();
        switch (what.Trim().ToLowerInvariant())
        {
            case "upscaler":
                if (value is not ("auto" or "fsr" or "dlss" or "xess"))
                    return Fail("不认识的超分预设。");
                _settings.PresetUpscaler = value;
                break;
            case "fsr4":
                value = value switch
                {
                    "nativeaa" => "0", "quality" => "1", "balanced" => "2",
                    "performance" => "3", "drs" => "4", "ultra" => "5",
                    _ => value,
                };
                if (value != "auto" && !(value.Length == 1 && value[0] is >= '0' and <= '5'))
                    return Fail("不认识的 FSR 4 预设。");
                _settings.PresetFsr4 = value;
                break;
            case "framegen":
                if (value is not ("auto" or "off" or "fsr" or "xess"))
                    return Fail("不认识的帧生成预设。");
                _settings.PresetFrameGen = value;
                break;
            case "optipatcher":
                if (value is not ("auto" or "on" or "off"))
                    return Fail("不认识的 OptiPatcher 预设。");
                _settings.PresetOptiPatcher = value;
                break;
            default:
                return Fail("不认识的预设设置。");
        }
        _settings.Save();
        return new { ok = true, message = "预设已保存。下次安装或重装时使用。" };
    }

    private object SetAutoUpdate(bool on)
    {
        _settings.AutoUpdateGames = on;
        _settings.Save();
        if (on) StartAutoUpdate();
        return new
        {
            ok = true,
            message = on
                ? "已开启自动更新：新版本出现后会自动更新已装游戏，并保留设置。"
                : "已关闭自动更新。有新版本时可以在已装列表里点「更新」。",
        };
    }

    /// <summary>
    /// Updates every installed game that isn't running to the current OptiScaler build, in the background, then sends
    /// one notification per build. Does nothing when automatic updates are off or everything is current.
    /// </summary>
    private void StartAutoUpdate()
    {
        if (!_settings.AutoUpdateGames || _opti is null) return;
        if (_autoUpdateTask is { IsCompleted: false }) return;
        var opti = _opti;
        _autoUpdateTask = Task.Run(() =>
        {
            lock (InstallRegistry.FileGate)
            {
                var updated = 0;
                foreach (var dir in InstallRegistry.Load())
                {
                    try
                    {
                        if (ForegroundGame.AnyRunningFrom(dir)) continue;
                        RefreshREFramework(dir); // REFramework nightlies move independently of OptiScaler's
                        RefreshOptiPatcher(dir); // so do OptiPatcher's releases; also puts it back if it's gone
                        if (!IsOutdated(InstallManifest.TryLoad(dir))) continue;
                        if (Installer.UpdateOpti(dir, opti, allowOptiPatcher: !_device.IsNvidia)) updated++;
                        Forget(dir);
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"Automatic update failed for {dir}", ex);
                    }
                }
                if (updated == 0) return;
                Log.Info($"Automatically updated {updated} game(s) to {opti.Build}");
                if (!_settings.LastUpdateNoticeBuild.Equals(opti.Build, StringComparison.OrdinalIgnoreCase))
                {
                    _settings.LastUpdateNoticeBuild = opti.Build;
                    _settings.Save();
                    Toasts.Show("游戏已自动更新",
                        $"{(updated == 1 ? "1 个游戏" : $"{updated} 个游戏")} 现在使用 {opti.DisplayName}，设置保持不变。");
                }
            }
        });
    }

    /// <summary>One notification per new OptiScaler build when installed games are on an older one.</summary>
    private void NotifyUpdatesReady()
    {
        if (_opti is null || _settings.LastUpdateNoticeBuild.Equals(_opti.Build, StringComparison.OrdinalIgnoreCase)) return;
        var count = InstallRegistry.Load().Count(dir => IsOutdated(InstallManifest.TryLoad(dir)));
        if (count == 0) return;
        _settings.LastUpdateNoticeBuild = _opti.Build;
        _settings.Save();
        Toasts.Show("OptiScaler 更新已就绪",
            $"{(count == 1 ? "1 个游戏" : $"{count} 个游戏")} 可以更新到新版本，打开小组件点「更新」。");
    }

    private object SwitchLoader(string exeDir)
    {
        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null) return Fail("这个游戏还没装 OptiScaler。");
        var next = Installer.SwitchProxy(exeDir);
        Forget(exeDir);
        return new { ok = true, message = $"已换了一种注入方式（{next}）。重启 {manifest.GameName} 后生效。" };
    }

    private object RenderScale(string exeDir, string key)
    {
        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null) return Fail("这个游戏还没装 OptiScaler。");

        Installer.ApplyRenderScale(exeDir, key);
        Forget(exeDir); // the cached scan holds the old manifest
        var label = InstallConfig.RenderScales.FirstOrDefault(r => r.Key == key).Label ?? "由游戏决定";
        var running = ForegroundGame.AnyRunningFrom(exeDir);
        return new
        {
            ok = true,
            message = key == "game"
                ? $"{manifest.GameName} 改回用它自己的分辨率设置" + (running ? "，重启后生效。" : "。")
                : $"渲染分辨率设为 {label}" + (running ? $"。重启 {manifest.GameName} 后生效。" : "。"),
        };
    }

    /// <summary>The player hid this device's informational notice; it stays hidden until its text changes.</summary>
    private bool NoteHidden => _device.CanInstall && _settings.HiddenDeviceNote == _device.Message;

    private object HideDeviceNote()
    {
        if (!_device.CanInstall) return Fail("这条提示是在说明为什么不能安装，不能隐藏。");
        _settings.HiddenDeviceNote = _device.Message;
        _settings.Save();
        return new { ok = true, message = "提示已隐藏。" };
    }

    private object Notify(bool on)
    {
        _settings.NotifyWhenActive = on;
        _settings.Save();
        return new
        {
            ok = true,
            message = on
                ? "已开启通知：OptiScaler 在游戏里生效或没运行时，会通知你。"
                : "通知已关闭，后台监视也会停止。",
        };
    }

    private object Watermark(bool on)
    {
        _settings.ShowFsr4Watermark = on;
        _settings.Save();
        var failed = ApplyToInstalled(dir => Installer.ApplyWatermark(dir, on));
        return new
        {
            ok = failed.Count == 0,
            message = on
                ? "已开启水印。重启游戏后运行时就会看到 FSR 4 水印。" + FailedSuffix(failed)
                : "水印已关闭，下次启动游戏起不显示。" + FailedSuffix(failed),
        };
    }

    // ---------------------------------------------------------------- helpers

    private void Forget(string exeDir)
    {
        lock (_scanCache) _scanCache.Remove(exeDir);
    }

    private GameEntry? MatchCatalog(string exePath)
    {
        if (_catalog is null || DateTime.Now - _catalogAt > TimeSpan.FromMinutes(2))
        {
            _catalog = GameCatalog.GetAll();
            _catalogAt = DateTime.Now;
        }

        return _catalog
            .Where(g => exePath.StartsWith(g.InstallRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(g => g.InstallRoot.Length)
            .FirstOrDefault();
    }

    /// <summary>
    /// For Unreal games the exe sits in &lt;root&gt;\&lt;Project&gt;\Binaries\Win64 (Steam, Epic) or Binaries\WinGDK (Xbox app /
    /// Game Pass builds), so the game root is three levels up.
    /// </summary>
    private static string GuessRoot(string exeDir)
    {
        var dir = new DirectoryInfo(exeDir);
        if ((dir.Name.Equals("Win64", StringComparison.OrdinalIgnoreCase) ||
             dir.Name.Equals("WinGDK", StringComparison.OrdinalIgnoreCase)) &&
            dir.Parent?.Name.Equals("Binaries", StringComparison.OrdinalIgnoreCase) == true &&
            dir.Parent.Parent?.Parent is { } root)
        {
            return root.FullName;
        }
        return exeDir;
    }

    private static readonly string[] GameMarkers =
    {
        "steam_api64.dll", "UnityPlayer.dll", "GameAssembly.dll", "EOSSDK-Win64-Shipping.dll",
        "amd_fidelityfx_dx12.dll", "nvngx_dlss.dll", "libxess.dll", "galaxy64.dll", "uplay_r1_loader64.dll",
    };

    private static bool LooksLikeGame(string root)
    {
        if (Directory.Exists(Path.Combine(root, "Engine"))) return true;
        return GameAnalyzer.FilesUpTo(root, 3)
            .Any(f => GameMarkers.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase));
    }

    private static string? ProductName(string exe)
    {
        try
        {
            var n = FileVersionInfo.GetVersionInfo(exe).ProductName?.Trim();
            return string.IsNullOrEmpty(n) ? null : n;
        }
        catch
        {
            return null;
        }
    }


    private static string? Arg(IReadOnlyDictionary<string, string> args, string key) =>
        args.TryGetValue(key, out var v) ? v : null;

    /// <summary>
    /// Run an async network helper on a thread without the Host message-loop SynchronizationContext, and refuse to wait
    /// more than a few seconds for it. Prevents the request thread (and possibly the message loop) from hanging on a
    /// slow GitHub answer.
    /// </summary>
    private static T WaitNetwork<T>(Func<Task<T>> start, int seconds = 20) =>
        Task.Run(start).WaitAsync(TimeSpan.FromSeconds(seconds)).GetAwaiter().GetResult();

    private static object Fail(string message) => new { ok = false, message };
}
