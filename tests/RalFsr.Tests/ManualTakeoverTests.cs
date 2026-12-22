using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

public class ManualTakeoverTests
{
    [Fact]
    public void A_pending_takeover_request_round_trips_by_game_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "takeover-request-" + Guid.NewGuid().ToString("N"));
        try
        {
            ManualTakeoverRequest.Schedule(new ManualTakeoverRequest
            {
                ExeDir = dir,
                ExeName = "Game.exe",
                GameName = "Test Game",
                GameKey = "key",
                Source = "Manual",
                Mode = "lite",
                Build = "some-build",
            });
            var found = ManualTakeoverRequest.Find(dir);
            Assert.NotNull(found);
            Assert.Equal("lite", found!.Mode);
            Assert.Equal("some-build", found.Build);
            Assert.True(found.BackupOld);
            ManualTakeoverRequest.Remove(dir);
            Assert.Null(ManualTakeoverRequest.Find(dir));
        }
        finally
        {
            ManualTakeoverRequest.Remove(dir);
        }
    }

    [Fact]
    public void Takeover_backs_up_the_manual_ini_and_uninstall_restores_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "takeover-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game");
        var opti = Path.Combine(root, "opti");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(opti);
        const string original = "[OptiScaler]\r\nDx12Upscaler=fsr4-old-manual\r\n";
        const string packageIni = "[OptiScaler]\r\nDx12Upscaler=dlss\r\n";
        try
        {
            File.WriteAllText(Path.Combine(game, "Game.exe"), "fake exe");
            File.WriteAllText(Path.Combine(game, "OptiScaler.ini"), original);
            File.WriteAllText(Path.Combine(opti, "OptiScaler.dll"), "new proxy bytes");
            File.WriteAllText(Path.Combine(opti, "OptiScaler.ini"), packageIni);

            var scan = new GameScan
            {
                Game = new GameEntry(GameSource.Manual, "takeover-test-" + Guid.NewGuid().ToString("N"), "Test Game", game),
                ExeDir = game,
                ExeName = "Game.exe",
                Upscalers = new List<string> { "DLSS" },
                State = GameState.ManualOptiScaler,
            };

            Assert.Contains("OptiScaler.ini", GameAnalyzer.ManualOptiScalerFiles(game));

            var manifest = Installer.InstallAdoptingManual(
                scan, new OptiPackage("TestBuild", opti), fsr4: null, new AppSettings(), standard: true);

            Assert.Equal("standard", manifest.InstallMode);
            Assert.Contains("OptiScaler.ini", manifest.BackedUpFiles);
            Assert.Equal(packageIni, File.ReadAllText(Path.Combine(game, "OptiScaler.ini")));
            Assert.Equal(original,
                File.ReadAllText(Path.Combine(InstallManifest.BackupDir(game), "OptiScaler.ini")));

            Installer.Uninstall(game);
            Assert.Equal(original, File.ReadAllText(Path.Combine(game, "OptiScaler.ini")));
            Assert.False(File.Exists(Path.Combine(game, "dxgi.dll")));
            Assert.Contains("OptiScaler.ini", GameAnalyzer.ManualOptiScalerFiles(game));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Takeover_without_backup_does_not_keep_or_restore_the_manual_files()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "takeover-nobackup-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game");
        var opti = Path.Combine(root, "opti");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(opti);
        try
        {
            File.WriteAllText(Path.Combine(game, "Game.exe"), "fake exe");
            File.WriteAllText(Path.Combine(game, "OptiScaler.ini"), "[OptiScaler]\r\nDx12Upscaler=fsr4-old-manual\r\n");
            File.WriteAllText(Path.Combine(opti, "OptiScaler.dll"), "new proxy bytes");
            File.WriteAllText(Path.Combine(opti, "OptiScaler.ini"), "[OptiScaler]\r\nDx12Upscaler=dlss\r\n");

            var scan = new GameScan
            {
                Game = new GameEntry(GameSource.Manual, "takeover-test-" + Guid.NewGuid().ToString("N"), "Test Game", game),
                ExeDir = game,
                ExeName = "Game.exe",
                Upscalers = new List<string> { "DLSS" },
                State = GameState.ManualOptiScaler,
            };

            var manifest = Installer.InstallAdoptingManual(
                scan, new OptiPackage("TestBuild", opti), fsr4: null, new AppSettings(), standard: true,
                overlayLook: null, backupOld: false);

            Assert.Empty(manifest.BackedUpFiles);
            Assert.False(Directory.Exists(InstallManifest.BackupDir(game)));
            Installer.Uninstall(game);
            Assert.False(File.Exists(Path.Combine(game, "OptiScaler.ini")));
            Assert.False(File.Exists(Path.Combine(game, "OptiScaler.dll")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
