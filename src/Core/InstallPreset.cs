namespace RalFsrHelper.Core;

/// <summary>
/// The basic settings chosen before an install: an upscaler input, an FSR 4 preset and an optional frame generation
/// output. It only writes keys the selected package's ini actually has and reuses the existing frame generation code.
/// </summary>
public static class InstallPreset
{
    public const string Auto = "auto";

    public static void Apply(string exeDir, GameScan scan, InstallManifest manifest, AppSettings settings)
    {
        var ini = Path.Combine(exeDir, "OptiScaler.ini");
        if (!File.Exists(ini)) return;

        var values = new List<InstallConfig.IniValue>();
        var up = (settings.PresetUpscaler ?? Auto).Trim().ToLowerInvariant();
        if (up == Auto)
            up = AutoUpscaler(scan) ?? Auto;
        if (up is "fsr" or "dlss" or "xess")
        {
            var dx12 = up switch { "fsr" => "ffx", "dlss" => "dlss", _ => "xess" };
            var dx11 = up switch { "fsr" => "ffx_12", "dlss" => "dlss_12", _ => "xess_12" };
            var vk = up switch { "fsr" => "ffx_12", "dlss" => "dlss", _ => "xess" };
            AddIfPresent(values, ini, "Upscalers", "Dx12Upscaler", dx12);
            AddIfPresent(values, ini, "Upscalers", "Dx11Upscaler", dx11);
            AddIfPresent(values, ini, "Upscalers", "VulkanUpscaler", vk);
        }

        var fsr4 = (settings.PresetFsr4 ?? Auto).Trim().ToLowerInvariant();
        var presetValue = fsr4 switch
        {
            "nativeaa" => "0", "quality" => "1", "balanced" => "2",
            "performance" => "3", "drs" => "4", "ultra" => "5",
            _ => fsr4.Length == 1 && fsr4[0] is >= '0' and <= '5' ? fsr4 : "",
        };
        if (presetValue.Length > 0) AddIfPresent(values, ini, "FSR", "Fsr4Preset", presetValue);

        if (values.Count > 0) IniFile.SetValues(ini, values);

        var fgMode = (settings.PresetFrameGen ?? Auto).Trim().ToLowerInvariant();
        if (fgMode == "off")
        {
            Installer.TurnOffFrameGen(exeDir, manifest);
            manifest.Save(exeDir);
        }
        else if (fgMode is "fsr" or "xess")
        {
            if (scan.FrameGen.HasOwnFsrFg)
            {
                Log.Info($"Frame generation preset not applied in {exeDir}: the game has its own FSR frame generation");
                return;
            }
            var preset = FrameGenPresets.Find(scan.Game.Name);
            var fg = manifest.FrameGen;
            fg.Enabled = true;
            fg.ApplyRecommended(preset);
            fg.Output = fgMode == "xess" ? FrameGen.XessOutput : FrameGen.FsrOutput;
            fg.Input = preset?.InputFor(scan.Game.Source) ?? scan.FrameGen.Input;
            fg.ChangedAt = DateTime.Now;
            fg.LastChange = "on";
            Installer.ApplyFrameGen(exeDir, manifest, scan.IsUnreal && scan.Upscalers.Contains("DLSS"));
            Log.Info($"Frame generation preset for {scan.Game.Name}: input {fg.Input}, output {fg.Output}");
        }
    }

    private static void AddIfPresent(List<InstallConfig.IniValue> values, string ini, string section, string key, string value)
    {
        if (IniFile.Get(ini, section, key) is not null) values.Add(new InstallConfig.IniValue(section, key, value));
    }

    /// <summary>
    /// The upscaler input "自动" should choose for this game: DLSS first, then FSR, then XeSS. Uses the upscaler DLLs
    /// actually found in the install plus the community compatibility list's inputs. Returns null (leave OptiScaler's
    /// own auto) when neither source names a known input.
    /// </summary>
    public static string? AutoUpscaler(GameScan scan)
    {
        var known = new List<string>(scan.Upscalers);
        try
        {
            var compat = CompatList.Find(scan.Game.Name, scan.ExeName);
            if (compat is not null) known.AddRange(compat.Inputs);
        }
        catch { /* the list is optional; the game's own files are enough */ }

        bool Has(string prefix) => known.Any(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (Has("DLSS")) return "dlss";
        if (Has("FSR") || Has("FFX")) return "fsr";
        if (Has("XeSS")) return "xess";
        return null;
    }
}
