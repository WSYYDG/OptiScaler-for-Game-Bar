using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

[Collection("FrameGenPresetsCache")]
public class InstallPresetTests
{
    [Fact]
    public void Preset_sets_the_chosen_upscaler_fsr4_preset_and_frame_generation()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "install-preset-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game");
        Directory.CreateDirectory(game);
        try
        {
            var ini = Path.Combine(game, "OptiScaler.ini");
            File.WriteAllText(ini,
                "[Upscalers]\r\nDx11Upscaler = auto\r\nDx12Upscaler = auto\r\nVulkanUpscaler = auto\r\n" +
                "[FSR]\r\nFsr4Preset = auto\r\n" +
                "[FrameGen]\r\nEnabled = auto\r\nFGInput = auto\r\nFGOutput = auto\r\nFGNvngxReplacement = auto\r\n" +
                "[OptiFG]\r\nHUDFix = auto\r\nHUDLimit = auto\r\nHUDFixImmediate = auto\r\n" +
                "[Hotfix]\r\nDisableOverlays = auto\r\n");
            var manifest = new InstallManifest
            {
                GameName = "Test Game",
                ProxyName = "winmm.dll",
                ExeName = "Game.exe",
            };
            manifest.Save(game);
            var scan = new GameScan
            {
                Game = new GameEntry(GameSource.Manual, "preset-test", "Test Game", game),
                ExeDir = game,
                ExeName = "Game.exe",
                Upscalers = new List<string> { "DLSS", "FSR 3.1" },
                FrameGen = new FrameGenSupport(false, false, false),
                State = GameState.Ready,
            };
            var settings = new AppSettings
            {
                PresetUpscaler = "fsr",
                PresetFsr4 = "quality",
                PresetFrameGen = "fsr",
            };

            InstallPreset.Apply(game, scan, manifest, settings);

            Assert.Equal("ffx", IniFile.Get(ini, "Upscalers", "Dx12Upscaler"));
            Assert.Equal("ffx_12", IniFile.Get(ini, "Upscalers", "Dx11Upscaler"));
            Assert.Equal("ffx_12", IniFile.Get(ini, "Upscalers", "VulkanUpscaler"));
            Assert.Equal("1", IniFile.Get(ini, "FSR", "Fsr4Preset"));
            Assert.Equal("true", IniFile.Get(ini, "FrameGen", "Enabled"));
            Assert.Equal("upscaler", IniFile.Get(ini, "FrameGen", "FGInput"));
            Assert.Equal("fsrfg", IniFile.Get(ini, "FrameGen", "FGOutput"));
            Assert.True(InstallManifest.TryLoad(game)!.FrameGen.Enabled);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Auto_preset_picks_dlss_and_leaves_other_presets_alone()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "install-preset-auto-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game");
        Directory.CreateDirectory(game);
        try
        {
            var ini = Path.Combine(game, "OptiScaler.ini");
            File.WriteAllText(ini, "[Upscalers]\r\nDx12Upscaler = auto\r\n[FSR]\r\nFsr4Preset = auto\r\n" +
                                   "[FrameGen]\r\nEnabled = auto\r\nFGInput = auto\r\nFGOutput = auto\r\n");
            var manifest = new InstallManifest { GameName = "Test Game", ProxyName = "winmm.dll" };
            manifest.Save(game);
            var scan = new GameScan
            {
                Game = new GameEntry(GameSource.Manual, "preset-auto", "Test Game", game),
                ExeDir = game,
                ExeName = "Game.exe",
                Upscalers = new List<string> { "DLSS" },
            };

            InstallPreset.Apply(game, scan, manifest, new AppSettings());

            Assert.Equal("dlss", IniFile.Get(ini, "Upscalers", "Dx12Upscaler"));
            Assert.Equal("auto", IniFile.Get(ini, "FSR", "Fsr4Preset"));
            Assert.Equal("auto", IniFile.Get(ini, "FrameGen", "Enabled"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("DLSS,FSR 3.1", "dlss")]
    [InlineData("DLSS,XeSS", "dlss")]
    [InlineData("FSR 3.1", "fsr")]
    [InlineData("XeSS", "xess")]
    [InlineData("", null)]
    public void Auto_upscaler_uses_dlss_then_fsr_then_xess_and_falls_back_to_auto(string upscalers, string? expected)
    {
        var scan = new GameScan
        {
            Game = new GameEntry(GameSource.Manual, "auto-upscaler", "Test Game", "."),
            Upscalers = upscalers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        };
        Assert.Equal(expected, InstallPreset.AutoUpscaler(scan));
    }
}
