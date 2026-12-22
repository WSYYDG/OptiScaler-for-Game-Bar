using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

public class IniMergeTests
{
    [Fact]
    public void A_three_way_merge_keeps_changed_values_and_takes_new_defaults_for_untouched_keys()
    {
        const string baseline =
            "[A]\r\nK1 = auto\r\nK2 = auto\r\nK3 = 1\r\n[F]\r\nG = auto\r\nOld = 1\r\n";
        const string current =
            "[A]\r\nK1 = dlss\r\nK2 = auto\r\nK3 = 1\r\n[F]\r\nG = fsrfg\r\nOld = 1\r\n";
        const string next =
            "[A]\r\n; a new comment from the package\r\nK1 = auto\r\nK2 = fsr2\r\nK3 = 1\r\nNew = on\r\n" +
            "[F]\r\nG = auto\r\n";

        var result = IniThreeWayMerge.Merge(baseline, current, next);

        Assert.Contains("K1 = dlss", result.Text);              // changed by the user: kept
        Assert.Contains("K2 = fsr2", result.Text);              // untouched: new default
        Assert.Contains("K3 = 1", result.Text);
        Assert.Contains("G = fsrfg", result.Text);              // changed: kept
        Assert.Contains("New = on", result.Text);               // new key from the new package
        Assert.Contains("; a new comment from the package", result.Text);
        Assert.DoesNotContain("Old", result.Text);              // removed by the new package
        Assert.Equal(2, result.KeptUser);
        Assert.Equal(2, result.AdoptedNew);
        Assert.Equal(1, result.AddedNew);
        Assert.Equal(1, result.RemovedOld);
    }

    [Fact]
    public void A_key_the_user_removed_is_not_turned_back_on()
    {
        const string baseline = "[A]\r\nKeep = 1\r\nRemoveMe = 1\r\n";
        const string current = "[A]\r\nKeep = 1\r\n";
        const string next = "[A]\r\nKeep = 1\r\nRemoveMe = 2\r\n";

        var result = IniThreeWayMerge.Merge(baseline, current, next);

        Assert.Contains("Keep = 1", result.Text);
        Assert.DoesNotContain("RemoveMe", result.Text);
    }

    [Fact]
    public void A_three_way_merge_keeps_keys_and_sections_the_user_added()
    {
        const string baseline = "[A]\r\nKeep = 1\r\n";
        const string current = "[A]\r\nKeep = 1\r\nMyKey = on\r\n[Mod]\r\nOwnSetting = 7\r\n";
        const string next = "[A]\r\nKeep = 2\r\nNew = yes\r\n";

        var result = IniThreeWayMerge.Merge(baseline, current, next);

        Assert.Contains("Keep = 2", result.Text);
        Assert.Contains("New = yes", result.Text);
        Assert.Contains("MyKey = on", result.Text);
        Assert.Contains("[Mod]", result.Text);
        Assert.Contains("OwnSetting = 7", result.Text);
    }

    [Fact]
    public void A_top_level_user_key_stays_above_the_first_section()
    {
        const string baseline = "[A]\nX = 1\n";
        const string current = "MyKey = on\n[A]\nX = 1\n";
        const string next = "[A]\nX = 2\n";

        var result = IniThreeWayMerge.Merge(baseline, current, next);

        var top = result.Text.IndexOf("MyKey = on", StringComparison.Ordinal);
        var section = result.Text.IndexOf("[A]", StringComparison.Ordinal);
        Assert.True(top >= 0 && section > top, result.Text);
        Assert.Contains("X = 2", result.Text);
    }

    [Fact]
    public void UpdateOpti_merges_the_ini_and_stores_the_new_baseline()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "ini-update-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game");
        var oldOpti = Path.Combine(root, "old");
        var newOpti = Path.Combine(root, "new");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(oldOpti);
        Directory.CreateDirectory(newOpti);
        try
        {
            const string oldIni = "[Dx12]\r\nUpscaler = auto\r\nKeepMe = auto\r\n";
            const string newIni = "[Dx12]\r\nUpscaler = auto\r\nKeepMe = new-default\r\nNewKey = on\r\n";
            File.WriteAllText(Path.Combine(game, "Game.exe"), "fake");
            File.WriteAllText(Path.Combine(oldOpti, "OptiScaler.dll"), "old");
            File.WriteAllText(Path.Combine(oldOpti, "OptiScaler.ini"), oldIni);
            File.WriteAllText(Path.Combine(newOpti, "OptiScaler.dll"), "new");
            File.WriteAllText(Path.Combine(newOpti, "OptiScaler.ini"), newIni);

            var scan = new GameScan
            {
                Game = new GameEntry(GameSource.Manual, "ini-update-" + Guid.NewGuid().ToString("N"), "Game", game),
                ExeDir = game,
                ExeName = "Game.exe",
            };
            Installer.InstallStandard(scan, new OptiPackage("build-one", oldOpti), "winmm.dll");
            Assert.Equal(oldIni, File.ReadAllText(InstallManifest.IniBaselinePath(game)));

            // The player changes one value and leaves the rest at the old defaults.
            File.WriteAllText(Path.Combine(game, "OptiScaler.ini"),
                "[Dx12]\r\nUpscaler = dlss\r\nKeepMe = auto\r\n");

            Assert.True(Installer.UpdateOpti(game, new OptiPackage("build-two", newOpti)));
            var merged = File.ReadAllText(Path.Combine(game, "OptiScaler.ini"));
            Assert.Contains("Upscaler = dlss", merged);
            Assert.Contains("KeepMe = new-default", merged);
            Assert.Contains("NewKey = on", merged);
            Assert.Equal(newIni, File.ReadAllText(InstallManifest.IniBaselinePath(game)));
            Assert.Equal("build-two", InstallManifest.TryLoad(game)!.OptiBuild);
            Assert.True(File.Exists(Path.Combine(InstallManifest.MetaDir(game), "OptiScaler.ini.before-update")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
