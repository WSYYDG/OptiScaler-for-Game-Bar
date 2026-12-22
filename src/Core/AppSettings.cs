using System.Text.Json;

namespace RalFsrHelper.Core;

public sealed class AppSettings
{
    /// <summary>Shows OptiScaler's FPS overlay with the live render to output resolution.</summary>
    public bool ShowResolutionOverlay { get; set; }

    /// <summary>
    /// Retired: AMD's on-screen FSR 4 watermark. Notifications replace it, and the switch is gone from the widget,
    /// so it's always off (an older setting of true is ignored and cleared on load).
    /// </summary>
    public bool ShowFsr4Watermark { get; set; }

    /// <summary>A notification when OptiScaler is confirmed active (or isn't running) in a game. Starts with Windows.</summary>
    public bool NotifyWhenActive { get; set; } = true;

    /// <summary>
    /// Update installed games to each new OptiScaler build automatically (games that aren't running; each keeps its own
    /// settings). Off by default: the widget offers "Update N games" and a notification instead.
    /// </summary>
    public bool AutoUpdateGames { get; set; }

    /// <summary>Folder name in AppPaths.OptiVersions that was last selected from the local version list.</summary>
    public string LocalOptiBuild { get; set; } = "";

    /// <summary>
    /// Pre-install preset: auto, fsr, dlss or xess. Auto picks DLSS first, then FSR, then XeSS from the game's
    /// detected upscalers/compatibility inputs; leaves OptiScaler's own auto when none is known.
    /// </summary>
    public string PresetUpscaler { get; set; } = "auto";
    /// <summary>Pre-install preset: auto or 0..5 for Fsr4Preset.</summary>
    public string PresetFsr4 { get; set; } = "auto";
    /// <summary>Pre-install preset: auto, off, fsr or xess (FSR frame generation or XeSS frame generation output).</summary>
    public string PresetFrameGen { get; set; } = "auto";
    /// <summary>Pre-install preset for OptiPatcher: auto (compatibility list / DLSS-only), on or off.</summary>
    public string PresetOptiPatcher { get; set; } = "auto";

    /// <summary>Size of the in-game FPS and resolution overlay: small, medium, large (default), xlarge, huge or max.</summary>
    public string OverlaySize { get; set; } = InstallConfig.DefaultOverlaySize;

    /// <summary>
    /// 2 from 1.1.31, when sizes became a share of the game's screen (the old Maximum is about the new Large). Settings
    /// from before go back to the default size once, since the same names now mean different sizes.
    /// </summary>
    public int OverlaySizeVersion { get; set; }

    /// <summary>
    /// The player picked the overlay size themselves. Until then the default applies, which also moves anyone whose
    /// settings saved the earlier default ("medium") without them choosing it.
    /// </summary>
    public bool OverlaySizeChosen { get; set; }

    /// <summary>Corner for the in-game overlay: topleft (default), topright, bottomleft or bottomright.</summary>
    public string OverlayPosition { get; set; } = "topleft";

    /// <summary>The OptiScaler build the "updates ready" notification was last shown for, so it's shown once per build.</summary>
    public string LastUpdateNoticeBuild { get; set; } = "";

    /// <summary>
    /// The device notice the player hid (its exact text), such as the ROG Xbox Ally's note about ASUS's preview driver.
    /// Only informational notes can be hidden; a different text shows again.
    /// </summary>
    public string HiddenDeviceNote { get; set; } = "";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new();
                loaded.ShowFsr4Watermark = false; // retired setting, see above
                if (loaded.OverlaySizeVersion < 2) loaded.OverlaySizeChosen = false;
                loaded.OverlaySizeVersion = 2;
                if (!loaded.OverlaySizeChosen) loaded.OverlaySize = InstallConfig.DefaultOverlaySize; // unless the player chose one
                return loaded;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Settings unreadable, using defaults: {ex.Message}");
        }
        return new AppSettings { OverlaySizeVersion = 2 };
    }

    public void Save()
    {
        lock (SaveGate)
        {
            AppPaths.Ensure();
            AtomicFile.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, Json));
        }
    }

    private static readonly object SaveGate = new();
}
