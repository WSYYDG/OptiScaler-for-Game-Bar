namespace RalFsrHelper.Core;

/// <summary>
/// Setups the OptiScaler community has worked out for specific games, applied automatically. Keyed by the game's exe
/// name. Loader: the OptiScaler file name to install as (when it's free in the folder). Tip: a line for the game card.
/// </summary>
public static class GameRules
{
    private sealed record Rule(string Loader, Func<string?> Tip);

    private static readonly Dictionary<string, Rule> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        // OptiScaler wiki, Red Dead Redemption II: works as winmm.dll or version.dll (dxgi.dll crashes it at startup),
        // with FSR 2 inputs on DirectX 12. Vulkan, the game's default, needs an ASI-loader setup the widget doesn't do.
        ["RDR2.exe"] = new Rule("winmm.dll", Rdr2Tip),
        // Enshrouded (Vulkan, Steam): skipped dxgi.dll on a ROG Ally X and loaded winmm.dll (2026-11-02). OptiScaler's
        // Compatibility List: DLSS input. The game only lists DLSS after a restart with its upscaler off.
        ["enshrouded.exe"] = new Rule("winmm.dll", () =>
            "Enshrouded 里把超分选成 DLSS。如果列表里没有 DLSS，先把超分关掉，重启游戏，再选 DLSS。"),
        // OptiScaler wiki, Doom The Dark Ages: winmm.dll. As dxgi.dll (the Game Pass exe can't be read, so the widget
        // fell back to it) OptiScaler loaded but the game hung at its splash screen on a ROG Ally X (2026-11-16).
        ["DOOMTheDarkAges.exe"] = new Rule("winmm.dll", () => null),
    };

    /// <summary>
    /// Games OptiScaler can't run in yet, by exe name: installs are refused with the reason, and an existing install
    /// keeps its Uninstall button. Remove an entry once a nightly fixes the game.
    /// </summary>
    private static readonly Dictionary<string, string> NotWorkingGames = new(StringComparer.OrdinalIgnoreCase)
    {
        // ROG Ally X, 2026-11-16, Nov 16 nightly, Game Pass: OptiScaler's log stops 0.1 s into startup, right after it
        // loads amdvkffx64.dll (the widget's copy, and the AMD driver's with ours renamed), as dxgi.dll and winmm.dll.
        // The game never gets past its splash screen. Reported to OptiScaler.
        ["DOOMTheDarkAges.exe"] = "DOOM: The Dark Ages",
    };

    /// <summary>Why OptiScaler can't go in this game yet (one line for the card), or null.</summary>
    public static string? NotWorking(string? exeName, bool installed = false) =>
        exeName is not null && NotWorkingGames.TryGetValue(Path.GetFileName(exeName), out var game)
            ? $"OptiScaler 在 {game} 里还启动不了，游戏会卡在启动画面。 " +
              (installed ? "先卸载 OptiScaler 才能玩。" : "先用游戏自带的超分吧。")
            : null;

    /// <summary>The loader name a game needs, or null for the default order.</summary>
    public static string? LoaderFor(string? exeName) =>
        exeName is not null && Rules.TryGetValue(Path.GetFileName(exeName), out var r) ? r.Loader : null;

    /// <summary>A setup tip for the game card (starting with a space), or "".</summary>
    public static string TipFor(string? exeName)
    {
        if (exeName is null || !Rules.TryGetValue(Path.GetFileName(exeName), out var r)) return "";
        try { return r.Tip() is { Length: > 0 } tip ? " " + tip : ""; }
        catch { return ""; }
    }

    private static string? Rdr2Tip()
    {
        var settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Rockstar Games", "Red Dead Redemption 2", "Settings", "system.xml");
        var vulkan = File.Exists(settings) &&
                     File.ReadAllText(settings).Contains("kSettingAPI_Vulkan", StringComparison.OrdinalIgnoreCase);
        return vulkan
            ? "《荒野大镖客 2》现在用的是 Vulkan，和 OptiScaler 一起会崩。进游戏设置 → 图形 → 高级设置，把图形 API " +
              "改成 DirectX 12，再把超分选成 FSR 2。"
            : "《荒野大镖客 2》里用 DirectX 12，并把超分选成 FSR 2。";
    }
}
