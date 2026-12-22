using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

public class UninstallSafetyTests
{
    [Fact]
    public void Uninstall_keeps_REFramework_runtime_files_and_player_mods()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "reframework-keep-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game");
        var mods = Path.Combine(game, "reframework", "autorun");
        Directory.CreateDirectory(mods);
        try
        {
            var mod = Path.Combine(mods, "MyMod.lua");
            var config = Path.Combine(game, "re2_fw_config.txt");
            var loader = Path.Combine(game, "dxgi.dll");
            File.WriteAllText(mod, "player mod");
            File.WriteAllText(config, "player setting");
            File.WriteAllText(loader, "our loader");
            var manifest = new InstallManifest
            {
                GameName = "RE Test",
                ProxyName = "dxgi.dll",
                InstallMode = "standard",
                REFrameworkVersion = "nightly-1",
            };
            manifest.CreatedFiles.Add("dxgi.dll");
            manifest.Save(game);

            Installer.Uninstall(game, manifest);

            Assert.False(File.Exists(loader));      // our installed loader is removed
            Assert.True(File.Exists(mod));          // player's REFramework mod is kept
            Assert.True(File.Exists(config));       // runtime config is kept too
            Assert.False(Directory.Exists(InstallManifest.MetaDir(game)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
