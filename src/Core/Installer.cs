namespace RalFsrHelper.Core;

/// <summary>
/// Installs OptiScaler plus the FSR 4 files into a game's exe folder with the Lite settings pre-set,
/// and removes them again. Every change is recorded in the manifest before the next one is made,
/// so a failed install can always be rolled back.
/// </summary>
public static class Installer
{
    public static InstallManifest Install(GameScan scan, OptiPackage opti, Fsr4Set fsr4, AppSettings settings,
        InstallConfig.OverlayLook? overlayLook = null, string? preferredLoader = null)
    {
        var exeDir = scan.ExeDir ?? throw new InvalidOperationException("这个游戏没有可用的 exe 文件夹。");
        if (!fsr4.IsUsable) throw new InvalidOperationException("请先导入 FSR 4 文件。");
        if (InstallManifest.TryLoad(exeDir) is not null) throw new InvalidOperationException("已经安装过了。");

        var proxy = PickProxyName(exeDir, scan.ExeName, scan.Game.Source, preferredLoader);
        var manifest = new InstallManifest
        {
            GameKey = scan.Game.Key,
            Source = scan.Game.Source.ToString(),
            GameName = scan.Game.Name,
            ProxyName = proxy,
            ExeName = Path.GetFileName(scan.ExeName ?? ""),
            OptiBuild = opti.Build,
            Fsr4Version = fsr4.VersionLabel,
            InstallMode = "lite",
        };

        try
        {
            Directory.CreateDirectory(InstallManifest.MetaDir(exeDir));
            manifest.Save(exeDir);

            // 1. OptiScaler package, with OptiScaler.dll renamed to the proxy name.
            PlacePackage(opti, exeDir, proxy, manifest);
            SaveIniBaseline(exeDir, opti);

            // 2. FSR 4 driver files into the OptiScaler subfolder (v10 layout).
            var sub = InstallConfig.OptiSubfolder;
            if (fsr4.Dx12 is not null)
                PlaceFile(fsr4.Dx12.Path, exeDir, Path.Combine(sub, InstallConfig.Dx12Fsr4File), manifest);
            if (fsr4.Vulkan is not null)
                PlaceFile(fsr4.Vulkan.Path, exeDir, Path.Combine(sub, InstallConfig.VulkanFsr4File), manifest);

            // 3. Settings that replace the in-game menu steps.
            var ini = Path.Combine(exeDir, "OptiScaler.ini");
            if (!manifest.CreatedFiles.Contains("OptiScaler.ini", StringComparer.OrdinalIgnoreCase))
            {
                // Package had no ini: track the one we are about to create.
                RecordNewFile(exeDir, "OptiScaler.ini", manifest);
            }
            IniFile.SetValues(ini, InstallConfig.Base(fsr4.Vulkan is not null)
                .Concat(InstallConfig.Overlay(settings.ShowResolutionOverlay, overlayLook, settings.OverlayPosition))
                .Concat(InstallConfig.Watermark(settings.ShowFsr4Watermark)));

            manifest.InstalledAt = DateTime.Now;
            manifest.Save(exeDir);
            AutoOptiPatcher(scan, opti, exeDir, manifest);
            manifest = InstallManifest.TryLoad(exeDir) ?? manifest;
            InstallPreset.Apply(exeDir, scan, manifest, AppSettings.Load());
            Log.Info($"Installed into {exeDir} as {proxy} (OptiScaler {opti.Build}, FSR 4 {manifest.Fsr4Version})");
            return manifest;
        }
        catch (Exception ex)
        {
            Log.Error($"Install failed for {scan.Game.Name}, rolling back", ex);
            try { Uninstall(exeDir, manifest); }
            catch (Exception rollbackEx) { Log.Error("Rollback failed", rollbackEx); }
            throw;
        }
    }

    /// <summary>
    /// Installs the chosen OptiScaler build exactly as the package comes: no FSR 4 files are required and its own
    /// OptiScaler.ini is kept instead of writing the FSR 4.1.2 Lite preset. Everything else (proxy selection, backup,
    /// manifest, rollback) is the same as the Lite install.
    /// </summary>
    public static InstallManifest InstallStandard(GameScan scan, OptiPackage opti, string? preferredLoader = null)
    {
        var exeDir = scan.ExeDir ?? throw new InvalidOperationException("这个游戏没有可用的 exe 文件夹。");
        if (InstallManifest.TryLoad(exeDir) is not null) throw new InvalidOperationException("已经安装过了。");

        var proxy = PickProxyName(exeDir, scan.ExeName, scan.Game.Source, preferredLoader);
        var manifest = new InstallManifest
        {
            GameKey = scan.Game.Key,
            Source = scan.Game.Source.ToString(),
            GameName = scan.Game.Name,
            ProxyName = proxy,
            ExeName = Path.GetFileName(scan.ExeName ?? ""),
            OptiBuild = opti.Build,
            InstallMode = "standard",
        };

        try
        {
            Directory.CreateDirectory(InstallManifest.MetaDir(exeDir));
            manifest.Save(exeDir);
            PlacePackage(opti, exeDir, proxy, manifest);
            SaveIniBaseline(exeDir, opti);

            manifest.InstalledAt = DateTime.Now;
            manifest.Save(exeDir);
            AutoOptiPatcher(scan, opti, exeDir, manifest);
            manifest = InstallManifest.TryLoad(exeDir) ?? manifest;
            InstallPreset.Apply(exeDir, scan, manifest, AppSettings.Load());
            Log.Info($"Installed into {exeDir} as {proxy} (OptiScaler {opti.Build}, standard mode)");
            return manifest;
        }
        catch (Exception ex)
        {
            Log.Error($"Install failed for {scan.Game.Name}, rolling back", ex);
            try { Uninstall(exeDir, manifest); }
            catch (Exception rollbackEx) { Log.Error("Rollback failed", rollbackEx); }
            throw;
        }
    }

    /// <summary>
    /// Takes over an OptiScaler installation this app didn't make. Its loader(s)/ini are moved to a temporary folder,
    /// the chosen install runs, then those originals are copied into .ralfsr\backup and added to BackedUpFiles. So an
    /// uninstall brings the old manual install back byte for byte. On failure the moved files are put back.
    /// </summary>
    public static InstallManifest InstallAdoptingManual(GameScan scan, OptiPackage opti, Fsr4Set? fsr4,
        AppSettings settings, bool standard, InstallConfig.OverlayLook? overlayLook = null, bool backupOld = true)
    {
        var exeDir = scan.ExeDir ?? throw new InvalidOperationException("这个游戏没有可用的 exe 文件夹。");
        if (InstallManifest.TryLoad(exeDir) is not null) throw new InvalidOperationException("已经安装过了。");
        var manual = GameAnalyzer.ManualOptiScalerFiles(exeDir);
        if (manual.Count == 0) throw new InvalidOperationException("没找到手动安装的 OptiScaler。");

        var oldLoader = manual
            .Select(Path.GetFileName)
            .FirstOrDefault(n => InstallConfig.ProxyNames.Contains(n!, StringComparer.OrdinalIgnoreCase));
        var stage = Path.Combine(Path.GetTempPath(), "ralfsr-adopt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var moved = new List<string>();
        try
        {
            foreach (var rel in manual)
            {
                File.Move(Path.Combine(exeDir, rel), Path.Combine(stage, rel));
                moved.Add(rel);
            }

            var manifest = standard
                ? InstallStandard(scan, opti, oldLoader)
                : Install(scan, opti, fsr4 ?? throw new InvalidOperationException("请先导入 FSR 4.1.2 文件。"),
                    settings, overlayLook, oldLoader);

            if (backupOld)
            {
                var backupRoot = InstallManifest.BackupDir(exeDir);
                Directory.CreateDirectory(backupRoot);
                foreach (var rel in moved)
                {
                    var target = Path.Combine(backupRoot, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(Path.Combine(stage, rel), target, overwrite: true);
                }
                foreach (var rel in moved)
                    if (!manifest.BackedUpFiles.Contains(rel, StringComparer.OrdinalIgnoreCase))
                        manifest.BackedUpFiles.Add(rel);
                manifest.Save(exeDir);
            }
            Log.Info($"Took over manual OptiScaler in {exeDir}: installed {opti.Build}, " +
                     $"{(standard ? "standard" : "lite")} mode, backup={backupOld}");
            return manifest;
        }
        catch
        {
            try
            {
                if (InstallManifest.TryLoad(exeDir) is not null) Uninstall(exeDir);
            }
            catch (Exception rollbackEx)
            {
                Log.Error("Takeover rollback failed", rollbackEx);
            }
            foreach (var rel in moved)
            {
                var source = Path.Combine(stage, rel);
                if (!File.Exists(source)) continue;
                var target = Path.Combine(exeDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(source, target, overwrite: true);
            }
            throw;
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
            catch (Exception ex) { Log.Warn($"Couldn't delete takeover staging folder {stage}: {ex.Message}"); }
        }
    }

    private static void PlacePackage(OptiPackage opti, string exeDir, string proxy, InstallManifest manifest)
    {
        foreach (var source in Directory.GetFiles(opti.Dir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(opti.Dir, source);
            if (InstallConfig.SkipPackageFiles.Contains(Path.GetFileName(rel), StringComparer.OrdinalIgnoreCase)) continue;
            if (Path.GetFileName(rel).StartsWith("!!", StringComparison.Ordinal)) continue; // readme stubs

            if (rel.Equals("OptiScaler.dll", StringComparison.OrdinalIgnoreCase)) rel = proxy;
            PlaceFile(source, exeDir, rel, manifest);
        }
    }

    /// <summary>Stores the package's own ini as the baseline for the next three-way merge.</summary>
    private static void SaveIniBaseline(string exeDir, OptiPackage opti)
    {
        var source = Path.Combine(opti.Dir, "OptiScaler.ini");
        if (File.Exists(source))
            File.Copy(source, InstallManifest.IniBaselinePath(exeDir), overwrite: true);
    }

    public static void Uninstall(string exeDir, InstallManifest? manifest = null)
    {
        manifest ??= InstallManifest.TryLoad(exeDir) ?? throw new InvalidOperationException("找不到安装记录。");

        // A missing original means restoring the folder is impossible. Stop before changing anything (and before the
        // .ralfsr folder would be removed) rather than reporting a clean uninstall that lost the player's files.
        var backupRoot = InstallManifest.BackupDir(exeDir);
        var missingBackups = manifest.BackedUpFiles
            .Where(rel => !File.Exists(InstallManifest.ResolveUnder(backupRoot, rel))).ToList();
        if (missingBackups.Count > 0)
            throw new IOException("原始文件备份缺失，停止卸载，备份记录已保留：" + string.Join(", ", missingBackups));

        // Frame generation's Unreal Engine.ini line lives outside the game folder, so it's taken out separately.
        if (!FrameGen.UndoEngineIni(manifest.FrameGen))
            throw new IOException("Engine.ini 仍被占用，卸载未完成，备份已保留。");

        foreach (var rel in manifest.CreatedFiles)
        {
            DeleteFile(InstallManifest.ResolveUnder(exeDir, rel));
        }

        // Files OptiScaler writes while running.
        DeleteFile(Path.Combine(exeDir, "OptiScaler.log"));

        // REFramework writes its config, logs and a reframework folder (where players also put their own mods) after
        // installation. Don't delete that runtime data here: it can contain the player's files. Only the dinput8.dll
        // we installed is removed above via CreatedFiles; the game's next run starts without REFramework.
        if (manifest.REFrameworkVersion.Length > 0 && REFrameworkArtifacts(exeDir).Any())
            Log.Info($"Kept REFramework runtime files in {exeDir} after uninstall");

        // OptiPatcher's plugins folder, when OptiScaler made it and nothing else is in it (its .asi went with
        // CreatedFiles above). A plugins folder with the player's own files stays.
        if (manifest.OptiPatcherMadePluginsDir && manifest.OptiPatcherFile.Length > 0)
        {
            var plugins = Path.Combine(exeDir, Path.GetDirectoryName(manifest.OptiPatcherFile)!);
            if (Directory.Exists(plugins) && !Directory.EnumerateFileSystemEntries(plugins).Any()) Directory.Delete(plugins);
        }

        foreach (var rel in manifest.CreatedDirs.OrderByDescending(d => d.Length))
        {
            var dir = InstallManifest.ResolveUnder(exeDir, rel);
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
            else if (Directory.Exists(dir))
                Log.Info($"Kept {dir}: it still has files");
        }

        foreach (var rel in manifest.BackedUpFiles)
        {
            var backup = InstallManifest.ResolveUnder(backupRoot, rel);
            var target = InstallManifest.ResolveUnder(exeDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(backup, target, overwrite: true);
        }

        var meta = InstallManifest.MetaDir(exeDir);
        if (Directory.Exists(meta)) Directory.Delete(meta, recursive: true);
        Log.Info($"Removed install from {exeDir}");
    }

    /// <summary>
    /// Copies newly imported FSR 4 files over the ones in a Lite install. Files the app does not own are backed up
    /// first; the manifest/ini/file changes roll back together if a later file cannot be written.
    /// Returns false if the game has the files locked (it's running).
    /// </summary>
    public static bool RefreshFsr4(string exeDir, Fsr4Set fsr4)
    {
        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null) return true;
        // Standard installs keep the package exactly as it came. They never own FSR 4 driver files, even if the
        // user later imports them for a Lite game on the same PC.
        if (!manifest.InstallMode.Equals("lite", StringComparison.OrdinalIgnoreCase)) return true;

        var manifestBefore = File.ReadAllBytes(InstallManifest.PathFor(exeDir));
        var ini = Path.Combine(exeDir, "OptiScaler.ini");
        var iniBefore = File.Exists(ini) ? File.ReadAllBytes(ini) : null;
        var originals = new List<(string Path, byte[]? Before)>();
        try
        {
            foreach (var (file, name) in new[] { (fsr4.Dx12, InstallConfig.Dx12Fsr4File), (fsr4.Vulkan, InstallConfig.VulkanFsr4File) })
            {
                if (file is null) continue;
                var rel = Path.Combine(InstallConfig.OptiSubfolder, name);
                var target = Path.Combine(exeDir, rel);
                originals.Add((target, File.Exists(target) ? File.ReadAllBytes(target) : null));
                // PlaceFile backs up a same-named file the app does not own before replacing it.
                PlaceFile(file.Path, exeDir, rel, manifest);
            }
            // A newly imported Vulkan file switches Vulkan games to the native path.
            if (File.Exists(ini)) IniFile.SetValues(ini, new[] { InstallConfig.VulkanUpscaler(fsr4.Vulkan is not null) });

            manifest.Fsr4Version = fsr4.VersionLabel;
            manifest.Save(exeDir);
            return true;
        }
        catch (Exception ex)
        {
            foreach (var (path, before) in originals.AsEnumerable().Reverse())
            {
                try { if (before is null) { if (File.Exists(path)) File.Delete(path); } else File.WriteAllBytes(path, before); }
                catch (Exception restoreEx) { Log.Error($"Couldn't roll back FSR 4 file {path}", restoreEx); }
            }
            try
            {
                if (iniBefore is not null) File.WriteAllBytes(ini, iniBefore);
                else if (File.Exists(ini)) File.Delete(ini);
                File.WriteAllBytes(InstallManifest.PathFor(exeDir), manifestBefore);
            }
            catch (Exception restoreEx) { Log.Error($"Couldn't roll back FSR 4 refresh in {exeDir}", restoreEx); }
            Log.Warn($"FSR 4 refresh skipped for {exeDir}: {ex.Message}");
            if (ex is IOException) return false;
            throw;
        }
    }

    /// <summary>
    /// Cleans up a standard install that 1.1.89's FSR 4 import had copied driver files into (RefreshFsr4 did not
    /// check InstallMode). Only deletes copies the app recorded in CreatedFiles, so a player's own file is left alone.
    /// Fsr4Version is the marker set by that bad refresh; a standard install without it is left untouched.
    /// </summary>
    public static bool RemoveLeakedFsr4FromStandard(string exeDir)
    {
        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null ||
            manifest.InstallMode.Equals("lite", StringComparison.OrdinalIgnoreCase) ||
            manifest.Fsr4Version.Length == 0) return false;

        foreach (var name in new[] { InstallConfig.Dx12Fsr4File, InstallConfig.VulkanFsr4File })
        {
            var rel = Path.Combine(InstallConfig.OptiSubfolder, name);
            var tracked = manifest.CreatedFiles.FirstOrDefault(f => f.Equals(rel, StringComparison.OrdinalIgnoreCase));
            if (tracked is null) continue;
            var path = InstallManifest.ResolveUnder(exeDir, tracked);
            if (File.Exists(path)) File.Delete(path);
            manifest.CreatedFiles.Remove(tracked);
        }
        manifest.Fsr4Version = "";
        manifest.Save(exeDir);
        return true;
    }

    /// <summary>Changes only the overlay keys in an installed game's ini.</summary>
    public static void ApplyOverlay(string exeDir, bool on, InstallConfig.OverlayLook? look = null, string position = "topleft")
    {
        var ini = Path.Combine(exeDir, "OptiScaler.ini");
        if (File.Exists(ini)) IniFile.SetValues(ini, InstallConfig.Overlay(on, look, position));
    }

    /// <summary>
    /// Turns on the two info-level log keys the widget needs to read live resolution and active-confirmation state.
    /// Standard installs otherwise keep the package default (LogToFile auto = false). No-op when already on.
    /// </summary>
    public static void EnableDiagnosticLog(string exeDir)
    {
        var ini = Path.Combine(exeDir, "OptiScaler.ini");
        if (!File.Exists(ini)) return;
        if (string.Equals(IniFile.Get(ini, "Log", "LogToFile"), "true", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(IniFile.Get(ini, "Log", "LogLevel"), "2", StringComparison.OrdinalIgnoreCase)) return;
        IniFile.SetValues(ini, new[]
        {
            new InstallConfig.IniValue("Log", "LogToFile", "true"),
            new InstallConfig.IniValue("Log", "LogLevel", "2"),
        });
    }

    private static readonly Dictionary<string, bool> KnownKeys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when an OptiScaler DLL reads the given ini key (its name is in the DLL). Lets newer settings, such as
    /// FpsOverlayFontSize, be used only with builds that have them. Remembered per file, size and date.
    /// </summary>
    public static bool OptiReadsKey(string dllPath, string key)
    {
        try
        {
            var info = new FileInfo(dllPath);
            if (!info.Exists) return false;
            var id = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{key}";
            lock (KnownKeys)
                if (KnownKeys.TryGetValue(id, out var known)) return known;

            var needle = System.Text.Encoding.ASCII.GetBytes(key);
            var found = File.ReadAllBytes(dllPath).AsSpan().IndexOf(needle) >= 0;
            lock (KnownKeys) KnownKeys[id] = found;
            return found;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Sets this game's render resolution (OptiScaler's upscale ratio override) and remembers it.</summary>
    public static void ApplyRenderScale(string exeDir, string key)
    {
        if (InstallConfig.RenderScales.All(r => r.Key != key)) key = "game";
        var manifest = InstallManifest.TryLoad(exeDir);
        if (manifest is null) return;

        var ini = Path.Combine(exeDir, "OptiScaler.ini");
        if (File.Exists(ini)) IniFile.SetValues(ini, InstallConfig.RenderScale(key));

        if (manifest.RenderScale != key)
        {
            manifest.RenderScale = key;
            manifest.Save(exeDir);
        }
    }

    /// <summary>
    /// Writes a game's frame generation settings into OptiScaler.ini, and adds or removes the Unreal Engine.ini fix: only
    /// for OptiFG in Unreal games that offer DLSS, where OptiScaler's wiki says dilated motion vectors smear.
    /// </summary>
    public static void ApplyFrameGen(string exeDir, InstallManifest manifest, bool unrealWithDlss)
    {
        var fg = manifest.FrameGen;
        var wantEngineIni = fg.Enabled && fg.Input == FrameGen.OptiFg && unrealWithDlss;
        if (wantEngineIni) FrameGen.ApplyEngineIni(exeDir, fg);
        else if (!FrameGen.UndoEngineIni(fg))
            throw new IOException("Engine.ini 仍被占用，无法撤销帧生成修正。请关闭游戏后再试。");
        manifest.Save(exeDir);

        var ini = Path.Combine(exeDir, "OptiScaler.ini");
        if (File.Exists(ini)) IniFile.SetValues(ini, FrameGen.IniValues(fg));
    }

    /// <summary>Frame generation fully off, with the Engine.ini fix taken out. The player's choices stay remembered.</summary>
    public static void TurnOffFrameGen(string exeDir, InstallManifest manifest)
    {
        manifest.FrameGen.Enabled = false;
        if (!FrameGen.UndoEngineIni(manifest.FrameGen))
            throw new IOException("Engine.ini 仍被占用，无法撤销帧生成修正。请关闭游戏后再试。");
        var ini = Path.Combine(exeDir, "OptiScaler.ini");
        if (File.Exists(ini)) IniFile.SetValues(ini, FrameGen.IniValues(manifest.FrameGen));
    }

    /// <summary>Changes only the watermark key in an installed game's ini.</summary>
    public static void ApplyWatermark(string exeDir, bool on)
    {
        var ini = Path.Combine(exeDir, "OptiScaler.ini");
        if (File.Exists(ini)) IniFile.SetValues(ini, InstallConfig.Watermark(on));
    }

    /// <summary>
    /// Renames OptiScaler's loader to another name the game doesn't already use. Some games, often Game Pass ones,
    /// ignore one name and load another. Names the game's exe loads at startup come first, since Windows always looks
    /// for those in the game's folder. Automatic switches skip every name the game already ignored and return null when
    /// none is left; the manual button starts over once all were tried. Frame generation settings stay as they are:
    /// OptiScaler never ran under the old name, so they can't be what stopped it.
    /// </summary>
    public static string? SwitchProxy(string exeDir, bool automatic = false)
    {
        var manifest = InstallManifest.TryLoad(exeDir) ?? throw new InvalidOperationException("这里没装 OptiScaler。");
        var manifestPath = InstallManifest.PathFor(exeDir);
        var manifestBefore = File.ReadAllBytes(manifestPath);
        if (!manifest.TriedLoaders.Contains(manifest.ProxyName, StringComparer.OrdinalIgnoreCase))
            manifest.TriedLoaders.Add(manifest.ProxyName);

        var free = OrderForExe(exeDir, manifest.ExeName)
            .Where(n => !n.Equals(manifest.ProxyName, StringComparison.OrdinalIgnoreCase))
            .Where(n => !File.Exists(Path.Combine(exeDir, n)))
            .ToList();
        var next = free.FirstOrDefault(n => !manifest.TriedLoaders.Contains(n, StringComparer.OrdinalIgnoreCase));
        if (next is null && !automatic)
        {
            // Every name was tried: the manual button goes round again, after the current one.
            var names = InstallConfig.ProxyNames;
            var start = Array.FindIndex(names, n => n.Equals(manifest.ProxyName, StringComparison.OrdinalIgnoreCase));
            next = Enumerable.Range(1, names.Length).Select(i => names[(start + i + names.Length) % names.Length])
                .FirstOrDefault(free.Contains);
            if (next is null) throw new InvalidOperationException("游戏已经用掉了所有可用的注入 DLL 名字。");
        }
        if (next is null)
        {
            manifest.Save(exeDir);
            return null;
        }

        var from = Path.Combine(exeDir, manifest.ProxyName);
        if (!File.Exists(from))
            throw new InvalidOperationException("当前 OptiScaler 加载文件不见了：" + manifest.ProxyName);
        var to = Path.Combine(exeDir, next);
        File.Move(from, to);

        var index = manifest.CreatedFiles.FindIndex(f => f.Equals(manifest.ProxyName, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) manifest.CreatedFiles[index] = next; else manifest.CreatedFiles.Add(next);
        manifest.ProxyName = next;
        manifest.InstalledAt = DateTime.Now; // the next launch counts as "after the change"
        try
        {
            manifest.Save(exeDir);
        }
        catch
        {
            try { if (File.Exists(to) && !File.Exists(from)) File.Move(to, from); }
            catch (Exception ex) { Log.Error($"Couldn't move {to} back to {from}", ex); }
            try { File.WriteAllBytes(manifestPath, manifestBefore); } catch (Exception ex) { Log.Error("Couldn't restore manifest after loader switch", ex); }
            throw;
        }
        Log.Info($"Switched OptiScaler loader in {exeDir} to {next} ({(automatic ? "automatic" : "button")}, " +
                 $"ignored: {string.Join(", ", manifest.TriedLoaders)})");
        return next;
    }

    /// <summary>Changes the loader to one the player picked. It must be a supported name that is free in the folder;
    /// an existing game/mod DLL is never overwritten.</summary>
    public static string SetProxy(string exeDir, string loader)
    {
        var manifest = InstallManifest.TryLoad(exeDir) ?? throw new InvalidOperationException("这里没装 OptiScaler。");
        var manifestPath = InstallManifest.PathFor(exeDir);
        var manifestBefore = File.ReadAllBytes(manifestPath);
        var wanted = InstallConfig.ProxyNames.FirstOrDefault(n => n.Equals(loader, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException("OptiScaler 不支持这个注入方式名。");
        if (wanted.Equals(manifest.ProxyName, StringComparison.OrdinalIgnoreCase)) return wanted;

        var target = Path.Combine(exeDir, wanted);
        if (File.Exists(target))
            throw new InvalidOperationException(wanted + " 已经在游戏文件夹里，没覆盖它。");
        var current = Path.Combine(exeDir, manifest.ProxyName);
        if (!File.Exists(current))
            throw new InvalidOperationException("当前 OptiScaler 加载文件不见了：" + manifest.ProxyName);

        File.Move(current, target);
        var index = manifest.CreatedFiles.FindIndex(f => f.Equals(manifest.ProxyName, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) manifest.CreatedFiles[index] = wanted; else manifest.CreatedFiles.Add(wanted);
        manifest.ProxyName = wanted;
        manifest.InstalledAt = DateTime.Now;
        try
        {
            manifest.Save(exeDir);
        }
        catch
        {
            try { if (File.Exists(target) && !File.Exists(current)) File.Move(target, current); }
            catch (Exception ex) { Log.Error($"Couldn't move {target} back to {current}", ex); }
            try { File.WriteAllBytes(manifestPath, manifestBefore); } catch (Exception ex) { Log.Error("Couldn't restore manifest after loader change", ex); }
            throw;
        }
        Log.Info($"Set OptiScaler loader in {exeDir} to {wanted} (manual)");
        return wanted;
    }

    /// <summary>
    /// Loader names in the order to try for this exe: names the exe imports (Windows loads those from the game folder
    /// at startup, before anything else can skip it) first, then the usual order.
    /// </summary>
    private static IEnumerable<string> OrderForExe(string exeDir, string? exeName)
    {
        var imports = ImportsOf(exeDir, exeName);
        return InstallConfig.ProxyNames.Where(n => imports.Dlls.Contains(n))
            .Concat(InstallConfig.ProxyNames.Where(n => !imports.Dlls.Contains(n)));
    }

    private static ExeImports ImportsOf(string exeDir, string? exeName) =>
        string.IsNullOrEmpty(exeName) ? new ExeImports() : ExeImports.Read(Path.Combine(exeDir, Path.GetFileName(exeName)));

    /// <summary>
    /// Brings an installed game up to a newer OptiScaler build: copies the package's files over the old ones, keeping the
    /// game's loader name. OptiScaler.ini is never replaced, so the game keeps its settings (render resolution, loader,
    /// FSR 2 inputs); the FSR 4 files aren't part of the package and stay as they are. Files the game shipped itself are
    /// backed up first, exactly like a fresh install, so Uninstall still restores the folder byte for byte.
    /// The game must not be running. Returns false when it was already on this build.
    /// </summary>
    public static bool UpdateOpti(string exeDir, OptiPackage opti, bool allowOptiPatcher = true)
    {
        var manifest = InstallManifest.TryLoad(exeDir) ?? throw new InvalidOperationException("这里没装 OptiScaler。");
        if (manifest.OptiBuild.Equals(opti.Build, StringComparison.OrdinalIgnoreCase)) return false;

        var undoDir = Path.Combine(Path.GetTempPath(), "ralfsr-update-undo-" + Guid.NewGuid().ToString("N"));
        var undo = new List<(string Target, string? Copy)>();
        void Snapshot(string target)
        {
            if (undo.Any(u => u.Target.Equals(target, StringComparison.OrdinalIgnoreCase))) return;
            if (File.Exists(target))
            {
                Directory.CreateDirectory(undoDir);
                var copy = Path.Combine(undoDir, undo.Count.ToString());
                File.Copy(target, copy, overwrite: true);
                undo.Add((target, copy));
            }
            else undo.Add((target, null));
        }
        try
        {
            Snapshot(InstallManifest.PathFor(exeDir));
            foreach (var source in Directory.GetFiles(opti.Dir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(opti.Dir, source);
                var name = Path.GetFileName(rel);
                if (InstallConfig.SkipPackageFiles.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (name.StartsWith("!!", StringComparison.Ordinal)) continue;
                if (rel.Equals("OptiScaler.ini", StringComparison.OrdinalIgnoreCase)) continue; // keep the game's settings

                if (rel.Equals("OptiScaler.dll", StringComparison.OrdinalIgnoreCase)) rel = manifest.ProxyName;
                Snapshot(InstallManifest.ResolveUnder(exeDir, rel));
                PlaceFile(source, exeDir, rel, manifest);
            }

            // OptiScaler.ini is not copied above. Merge it key by key so new defaults and new keys arrive without
            // throwing away what the player changed. If no baseline is known (older install whose old package is gone),
            // leave the current ini alone, exactly as earlier versions did.
            var currentIni = Path.Combine(exeDir, "OptiScaler.ini");
            var nextIni = Path.Combine(opti.Dir, "OptiScaler.ini");
            if (File.Exists(currentIni) && File.Exists(nextIni))
            {
                var baselinePath = InstallManifest.IniBaselinePath(exeDir);
                Snapshot(baselinePath);
                if (!File.Exists(baselinePath))
                {
                    var old = OptiVersionCatalog.Find(manifest.OptiBuild);
                    var oldIni = old is null ? null : Path.Combine(old.Dir, "OptiScaler.ini");
                    if (oldIni is not null && File.Exists(oldIni))
                        File.Copy(oldIni, baselinePath, overwrite: true);
                }

                if (File.Exists(baselinePath))
                {
                    var merged = IniThreeWayMerge.Merge(
                        File.ReadAllText(baselinePath), File.ReadAllText(currentIni), File.ReadAllText(nextIni));
                    File.Copy(currentIni, Path.Combine(InstallManifest.MetaDir(exeDir), "OptiScaler.ini.before-update"), true);
                    Snapshot(currentIni);
                    File.WriteAllText(currentIni, merged.Text);
                    Log.Info($"Merged OptiScaler.ini in {exeDir}: kept {merged.KeptUser} custom value(s), " +
                             $"took {merged.AdoptedNew} new default(s), added {merged.AddedNew} new key(s), " +
                             $"dropped {merged.RemovedOld} removed key(s)");
                }
                else
                {
                    Log.Warn($"OptiScaler.ini in {exeDir} was left as it was: no baseline for {manifest.OptiBuild}");
                }
                SaveIniBaseline(exeDir, opti);
            }

            var previous = manifest.OptiBuild;
            manifest.OptiBuild = opti.Build;
            manifest.Save(exeDir);
            Log.Info($"Updated OptiScaler in {exeDir}: {previous} -> {opti.Build}");
            if (manifest.OptiPatcherWanted && allowOptiPatcher &&
                !string.Equals((AppSettings.Load().PresetOptiPatcher ?? "auto").Trim(), "off",
                    StringComparison.OrdinalIgnoreCase))
            {
                var op = OptiPatcherSource.FindLocal(opti.Dir);
                if (op is not null)
                {
                    try { AddOptiPatcher(exeDir, op); }
                    catch (Exception ex) { Log.Warn($"Couldn't add OptiPatcher in {exeDir}: {ex.Message}"); }
                }
            }
            return true;
        }
        catch
        {
            // Put every target back in reverse order (including files that did not exist before, which get deleted).
            for (var i = undo.Count - 1; i >= 0; i--)
            {
                var (target, copy) = undo[i];
                try
                {
                    if (copy is not null) File.Copy(copy, target, overwrite: true);
                    else DeleteFile(target);
                }
                catch (Exception restoreEx) { Log.Error($"Update rollback couldn't restore {target}", restoreEx); }
            }
            throw;
        }
        finally
        {
            try { if (Directory.Exists(undoDir)) Directory.Delete(undoDir, recursive: true); } catch { }
        }
    }

    private static void AutoOptiPatcher(GameScan scan, OptiPackage opti, string exeDir, InstallManifest manifest)
    {
        // OptiPatcher's job is to expose DLSS on AMD. NVIDIA already has DLSS, so never add it there (even if the
        // OptiPatcher preset is "on" or the compatibility list marks ✨).
        if (scan.IsNvidia) return;
        var choice = (AppSettings.Load().PresetOptiPatcher ?? "auto").Trim().ToLowerInvariant();
        if (choice == "off")
        {
            Log.Info($"OptiPatcher preset is off for {exeDir}");
            return;
        }
        if (choice != "on" && !GameScan.NeedsOptiPatcher(scan)) return;
        manifest.OptiPatcherWanted = true;
        manifest.Save(exeDir);
        var op = OptiPatcherSource.FindLocal(opti.Dir);
        if (op is null)
        {
            Log.Info($"OptiPatcher is wanted in {exeDir} but no local OptiPatcher.asi was found");
            return;
        }
        try { AddOptiPatcher(exeDir, op); }
        catch (Exception ex) { Log.Warn($"Couldn't add OptiPatcher in {exeDir}: {ex.Message}"); }
    }

    public enum RefResult { Installed, Updated, AlreadyCurrent, GameHasOwnDinput8 }

    /// <summary>
    /// Adds (or refreshes) REFramework's dinput8.dll next to the game exe, tracked in the manifest like every other file.
    /// If the game already has a dinput8.dll that OptiScaler didn't put there (the player's own REFramework or another
    /// mod), it's left alone.
    /// </summary>
    public static RefResult AddREFramework(string exeDir, RefPackage pkg)
    {
        var manifest = InstallManifest.TryLoad(exeDir) ?? throw new InvalidOperationException("这里没装 OptiScaler。");
        const string name = "dinput8.dll";
        var ours = manifest.CreatedFiles.Contains(name, StringComparer.OrdinalIgnoreCase);
        if (!ours && File.Exists(Path.Combine(exeDir, name))) return RefResult.GameHasOwnDinput8;
        if (ours && manifest.REFrameworkVersion.Equals(pkg.Version, StringComparison.OrdinalIgnoreCase))
        {
            HideREFrameworkMenuAtStartup(exeDir, manifest);
            return RefResult.AlreadyCurrent;
        }

        if (!ours)
            manifest.REFrameworkPreexisting = REFrameworkArtifacts(exeDir).Select(p => Path.GetFileName(p)).ToList();
        PlaceFile(pkg.DllPath, exeDir, name, manifest);
        var result = manifest.REFrameworkVersion.Length == 0 ? RefResult.Installed : RefResult.Updated;
        manifest.REFrameworkVersion = pkg.Version;
        manifest.Save(exeDir);
        HideREFrameworkMenuAtStartup(exeDir, manifest);
        Log.Info($"REFramework {pkg.Version} {(result == RefResult.Installed ? "added to" : "updated in")} {exeDir}");
        return result;
    }

    /// <summary>
    /// REFramework opens its menu on every launch by default. Its config (re2_fw_config.txt next to the exe, the same name
    /// for every game) can make it start closed: with RememberMenuState on it restores the saved MenuOpen state at launch.
    /// Only written for configs OptiScaler owns, never one the player already had; Insert still opens the menu.
    /// Call only while the game isn't running (REFramework saves its own config while it runs).
    /// </summary>
    private static void HideREFrameworkMenuAtStartup(string exeDir, InstallManifest manifest)
    {
        const string configName = "re2_fw_config.txt";
        if (manifest.REFrameworkPreexisting.Contains(configName, StringComparer.OrdinalIgnoreCase)) return;
        var path = Path.Combine(exeDir, configName);
        try
        {
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
            var changed = false;
            foreach (var (key, value) in new[] { ("REFrameworkConfig_RememberMenuState", "true"), ("REFrameworkConfig_MenuOpen", "false") })
            {
                var i = lines.FindIndex(l => l.StartsWith(key + "=", StringComparison.Ordinal));
                var line = $"{key}={value}";
                if (i < 0) { lines.Add(line); changed = true; }
                else if (lines[i] != line) { lines[i] = line; changed = true; }
            }
            if (changed) File.WriteAllLines(path, lines);
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't set REFramework's menu to start closed in {exeDir}: {ex.Message}");
        }
    }

    /// <summary>REFramework's runtime files next to the exe: the reframework folder, *_fw_config/log files, its log.</summary>
    private static IEnumerable<string> REFrameworkArtifacts(string exeDir)
    {
        if (!Directory.Exists(exeDir)) yield break;
        var dir = Path.Combine(exeDir, "reframework");
        if (Directory.Exists(dir)) yield return dir;
        foreach (var file in Directory.GetFiles(exeDir))
        {
            var n = Path.GetFileName(file);
            if (System.Text.RegularExpressions.Regex.IsMatch(n, @"^(re\d*_?framework.*|[a-z0-9]+_fw_(config|log).*)\.(txt|log|json)$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                yield return file;
        }
    }

    /// <summary>
    /// The loader name to install as, the first of these that's free in the folder:
    /// 1. the name a game needs (GameRules, e.g. winmm.dll for Red Dead Redemption 2);
    /// 2. the name that worked last time this game was installed (LoaderMemory);
    /// 3. for Game Pass games whose exe doesn't import dxgi.dll (they often skip it), a name the exe does import;
    /// 4. the usual order, dxgi.dll first. If the game ignores it, the game watcher switches by itself.
    /// </summary>
    public static string PickProxyName(string exeDir, string? exeName = null, GameSource source = GameSource.Manual,
        string? preferredLoader = null)
    {
        bool Free(string n) => !File.Exists(Path.Combine(exeDir, n));

        if (!string.IsNullOrWhiteSpace(preferredLoader))
        {
            var chosen = InstallConfig.ProxyNames.FirstOrDefault(n => n.Equals(preferredLoader.Trim(), StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException("OptiScaler 不支持这个注入方式名。");
            if (!Free(chosen))
            throw new InvalidOperationException(chosen + " 已在游戏文件夹里，没覆盖它。请换一个注入方式名。");
            return chosen;
        }

        if (GameRules.LoaderFor(exeName) is { } wanted && Free(wanted)) return wanted;
        if (LoaderMemory.Recall(exeName) is { } remembered && Free(remembered)) return remembered;

        if (source == GameSource.Xbox)
        {
            var imports = ImportsOf(exeDir, exeName);
            if (!imports.Dlls.Contains("dxgi.dll") &&
                InstallConfig.ProxyNames.FirstOrDefault(n => imports.Dlls.Contains(n) && Free(n)) is { } imported)
            {
                Log.Info($"{exeName} doesn't import dxgi.dll; starting with {imported}, which it does");
                return imported;
            }
        }

        return InstallConfig.ProxyNames.FirstOrDefault(Free)
                     ?? throw new InvalidOperationException("所有 OptiScaler 能用的文件名都已被占用。");
    }

    private static void PlaceFile(string source, string exeDir, string rel, InstallManifest manifest)
    {
        var target = InstallManifest.ResolveUnder(exeDir, rel);
        EnsureDirs(exeDir, Path.GetDirectoryName(rel), manifest);

        if (File.Exists(target))
        {
            if (!manifest.CreatedFiles.Contains(rel, StringComparer.OrdinalIgnoreCase) &&
                !manifest.BackedUpFiles.Contains(rel, StringComparer.OrdinalIgnoreCase))
            {
                var backup = Path.Combine(InstallManifest.BackupDir(exeDir), rel);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(target, backup, overwrite: true);
                manifest.BackedUpFiles.Add(rel);
                manifest.Save(exeDir);
            }
        }
        else
        {
            RecordNewFile(exeDir, rel, manifest);
        }

        File.Copy(source, target, overwrite: true);
    }

    private static void RecordNewFile(string exeDir, string rel, InstallManifest manifest)
    {
        if (manifest.CreatedFiles.Contains(rel, StringComparer.OrdinalIgnoreCase)) return;
        manifest.CreatedFiles.Add(rel);
        manifest.Save(exeDir);
    }

    private static void EnsureDirs(string exeDir, string? relDir, InstallManifest manifest)
    {
        if (string.IsNullOrEmpty(relDir)) return;
        var parts = relDir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var current = "";
        foreach (var part in parts)
        {
            current = current.Length == 0 ? part : Path.Combine(current, part);
            var full = Path.Combine(exeDir, current);
            if (Directory.Exists(full)) continue;
            Directory.CreateDirectory(full);
            manifest.CreatedDirs.Add(current);
            manifest.Save(exeDir);
        }
    }

    public const string OptiPatcherName = "OptiPatcher.asi";

    /// <summary>
    /// Where OptiPatcher goes in a game: the plugins folder OptiScaler reads ASI plugins from. OptiScaler v10 looks in
    /// "plugins" under its OptiDllPath, which is the OptiScaler folder next to the exe when that exists (OptiScaler's
    /// dllmain.cpp: PluginPath defaults to MainDllPath\plugins); older installs without it use the exe folder's plugins.
    /// </summary>
    public static string OptiPatcherRel(string exeDir) =>
        Directory.Exists(Path.Combine(exeDir, InstallConfig.OptiSubfolder))
            ? Path.Combine(InstallConfig.OptiSubfolder, "plugins", OptiPatcherName)
            : Path.Combine("plugins", OptiPatcherName);

    public static readonly InstallConfig.IniValue LoadAsiPlugins = new("Plugins", "LoadAsiPlugins", "true");

    /// <summary>
    /// Adds OptiPatcher to a game OptiScaler set up, brings it to another release, or puts it back when it's gone
    /// (a game update or file check removed it). Turns on LoadAsiPlugins in OptiScaler.ini. Tracked in the manifest so
    /// uninstall removes it, and its plugins folder if OptiScaler made it and it's empty. A player's own
    /// OptiPatcher.asi in that folder is left as is. Returns true when the file was added or replaced.
    /// The game must not be running.
    /// </summary>
    public static bool AddOptiPatcher(string exeDir, OptiPatcherFile op)
    {
        var manifest = InstallManifest.TryLoad(exeDir) ?? throw new InvalidOperationException("这里没装 OptiScaler。");
        var rel = manifest.OptiPatcherFile.Length > 0 ? manifest.OptiPatcherFile : OptiPatcherRel(exeDir);
        var target = Path.Combine(exeDir, rel);
        var ini = Path.Combine(exeDir, "OptiScaler.ini");
        var ours = manifest.CreatedFiles.Contains(rel, StringComparer.OrdinalIgnoreCase);

        if (File.Exists(target) && (!ours || manifest.OptiPatcherVersion.Equals(op.Tag, StringComparison.Ordinal)))
        {
            // Current, or the player's own copy: only make sure OptiScaler loads it.
            if (File.Exists(ini)) IniFile.SetValues(ini, new[] { LoadAsiPlugins });
            return false;
        }

        var plugins = Path.GetDirectoryName(target)!;
        if (!Directory.Exists(plugins))
        {
            Directory.CreateDirectory(plugins);
            if (!ours) manifest.OptiPatcherMadePluginsDir = true;
        }
        if (!ours) manifest.CreatedFiles.Add(rel);
        manifest.OptiPatcherFile = rel;
        manifest.Save(exeDir); // recorded before the file lands, so a failed copy still uninstalls cleanly

        File.Copy(op.AsiPath, target, overwrite: true);
        if (File.Exists(ini)) IniFile.SetValues(ini, new[] { LoadAsiPlugins });
        var previous = manifest.OptiPatcherVersion;
        manifest.OptiPatcherVersion = op.Tag;
        manifest.Save(exeDir);
        Log.Info(!ours ? $"OptiPatcher {op.Tag} added to {exeDir} ({rel})"
            : previous == op.Tag ? $"OptiPatcher {op.Tag} put back in {exeDir}"
            : $"OptiPatcher in {exeDir}: {previous} -> {op.Tag}");
        return true;
    }

    private static void DeleteFile(string path)
    {
        if (!File.Exists(path)) return;
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
    }
}
