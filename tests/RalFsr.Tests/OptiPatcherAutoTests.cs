using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

public class OptiPatcherAutoTests
{
    [Fact]
    public void A_dlss_only_game_gets_a_local_OptiPatcher_from_the_package()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "patcher-auto-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game");
        var opti = Path.Combine(root, "opti");
        var patcherDir = Path.Combine(opti, "「插件」OptiPatcher v0.42「2026-12-14」");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(patcherDir);
        try
        {
            File.WriteAllText(Path.Combine(game, "Game.exe"), "fake");
            File.WriteAllText(Path.Combine(opti, "OptiScaler.dll"), "proxy");
            File.WriteAllText(Path.Combine(opti, "OptiScaler.ini"), "[Upscalers]\r\nDx12Upscaler = auto\r\n");
            File.WriteAllText(Path.Combine(patcherDir, "OptiPatcher.asi"), "patcher");

            var scan = new GameScan
            {
                Game = new GameEntry(GameSource.Manual, "patcher-auto-" + Guid.NewGuid().ToString("N"), "DLSS Only Game", game),
                ExeDir = game,
                ExeName = "Game.exe",
                Upscalers = new List<string> { "DLSS" },
                State = GameState.Ready,
            };
            Assert.True(GameScan.NeedsOptiPatcher(scan));

            var manifest = Installer.InstallStandard(scan, new OptiPackage("build-with-patcher", opti), "winmm.dll");
            var saved = InstallManifest.TryLoad(game)!;
            Assert.True(saved.OptiPatcherWanted);
            Assert.Equal("v0.42", saved.OptiPatcherVersion);
            Assert.True(File.Exists(Path.Combine(game, saved.OptiPatcherFile)));
            Assert.Equal("patcher", File.ReadAllText(Path.Combine(game, saved.OptiPatcherFile)));

            Installer.Uninstall(game);
            Assert.False(File.Exists(Path.Combine(game, saved.OptiPatcherFile)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void A_game_with_its_own_fsr_alternative_is_not_marked_for_OptiPatcher()
    {
        var scan = new GameScan
        {
            Game = new GameEntry(GameSource.Manual, "patcher-auto-fsr", "Mixed Game", "."),
            Upscalers = new List<string> { "DLSS", "FSR 3.1" },
        };
        Assert.False(GameScan.NeedsOptiPatcher(scan));
    }

    [Fact]
    public void An_nvidia_game_never_needs_OptiPatcher()
    {
        var scan = new GameScan
        {
            Game = new GameEntry(GameSource.Manual, "patcher-auto-nvidia", "DLSS Only Game", "."),
            Upscalers = new List<string> { "DLSS" },
            IsNvidia = true,
        };
        Assert.False(GameScan.NeedsOptiPatcher(scan));
    }
}
