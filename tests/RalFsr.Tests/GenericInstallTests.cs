using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

public class GenericInstallTests
{
    private const string PackageIni = "[OptiScaler]\r\nDx12Upscaler=dlss\r\n";

    private static GameScan ScanFor(string gameDir) => new()
    {
        Game = new GameEntry(GameSource.Manual, "standard-test-" + Guid.NewGuid().ToString("N"), "Test Game", gameDir),
        ExeDir = gameDir,
        ExeName = "Game.exe",
        Upscalers = new List<string> { "DLSS" },
    };

    private static string NewTempDir(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ralfsr-tests", name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string MakePackage(string root, string ini = PackageIni)
    {
        var opti = Path.Combine(root, "opti");
        Directory.CreateDirectory(opti);
        File.WriteAllText(Path.Combine(opti, "OptiScaler.dll"), "proxy bytes");
        File.WriteAllText(Path.Combine(opti, "OptiScaler.ini"), ini);
        File.WriteAllText(Path.Combine(opti, "marker.txt"), "package file");
        return opti;
    }

    [Fact]
    public void Standard_install_needs_no_fsr4_and_keeps_the_package_ini()
    {
        var root = NewTempDir("standard-install");
        var game = Path.Combine(root, "game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "Game.exe"), "fake exe");
        var opti = MakePackage(root);
        try
        {
            var manifest = Installer.InstallStandard(ScanFor(game), new OptiPackage("TestBuild", opti), "winmm.dll");

            Assert.Equal("standard", manifest.InstallMode);
            Assert.Equal("", manifest.Fsr4Version);
            Assert.Equal("winmm.dll", manifest.ProxyName);
            Assert.Equal("proxy bytes", File.ReadAllText(Path.Combine(game, "winmm.dll")));
            Assert.Equal(PackageIni, File.ReadAllText(Path.Combine(game, "OptiScaler.ini")));
            Assert.Equal("package file", File.ReadAllText(Path.Combine(game, "marker.txt")));
            Assert.False(File.Exists(Path.Combine(game, "OptiScaler.dll")));
            Assert.False(Directory.Exists(Path.Combine(game, "OptiScaler")));
            Assert.Equal("standard", InstallManifest.TryLoad(game)!.InstallMode);

            Installer.Uninstall(game);
            Assert.False(File.Exists(Path.Combine(game, "winmm.dll")));
            Assert.False(File.Exists(Path.Combine(game, "OptiScaler.ini")));
            Assert.False(Directory.Exists(Path.Combine(game, ".ralfsr")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Standard_install_backs_up_a_preexisting_ini_and_uninstall_restores_it()
    {
        var root = NewTempDir("standard-restore");
        var game = Path.Combine(root, "game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "Game.exe"), "fake exe");
        const string original = "[OptiScaler]\r\nDx12Upscaler=fsr4\r\n";
        File.WriteAllText(Path.Combine(game, "OptiScaler.ini"), original);
        var opti = MakePackage(root);
        try
        {
            var manifest = Installer.InstallStandard(ScanFor(game), new OptiPackage("TestBuild", opti), "winmm.dll");
            Assert.Equal(PackageIni, File.ReadAllText(Path.Combine(game, "OptiScaler.ini")));
            Assert.Contains("OptiScaler.ini", manifest.BackedUpFiles);

            Installer.Uninstall(game);
            Assert.Equal(original, File.ReadAllText(Path.Combine(game, "OptiScaler.ini")));
            Assert.False(File.Exists(Path.Combine(game, "winmm.dll")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void A_manifest_from_before_install_mode_existed_reads_as_lite()
    {
        var game = NewTempDir("legacy-manifest");
        try
        {
            Directory.CreateDirectory(InstallManifest.MetaDir(game));
            File.WriteAllText(InstallManifest.PathFor(game), "{\"FormatVersion\":1,\"GameName\":\"Old\"}");
            Assert.Equal("lite", InstallManifest.TryLoad(game)!.InstallMode);
        }
        finally
        {
            Directory.Delete(game, true);
        }
    }

    [Fact]
    public void A_manifest_with_a_path_escaping_the_game_folder_is_rejected()
    {
        var game = NewTempDir("unsafe-manifest");
        try
        {
            var manifest = new InstallManifest { GameName = "Old", ProxyName = "dxgi.dll" };
            manifest.CreatedFiles.Add(@"..\outside.txt");
            manifest.Save(game);
            Assert.Null(InstallManifest.TryLoad(game));
        }
        finally
        {
            Directory.Delete(game, true);
        }
    }

    [Fact]
    public void A_manifest_cannot_point_EngineIniCreatedDir_at_an_unrelated_folder()
    {
        var root = NewTempDir("manifest-engine-dir");
        var project = "RalFsrTestProject-" + Guid.NewGuid().ToString("N");
        var game = Path.Combine(root, project, "Binaries", "Win64");
        Directory.CreateDirectory(game);
        try
        {
            var expected = FrameGen.EngineIniPath(game);
            Assert.NotNull(expected);
            var manifest = new InstallManifest { GameName = "X", ProxyName = "dxgi.dll" };
            manifest.FrameGen.EngineIniPath = expected!;
            manifest.FrameGen.EngineIniCreatedDir = Path.Combine(Path.GetTempPath(), "an-unrelated-folder");
            manifest.Save(game);
            Assert.Null(InstallManifest.TryLoad(game));

            manifest.FrameGen.EngineIniCreatedDir =
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), project);
            manifest.Save(game);
            Assert.NotNull(InstallManifest.TryLoad(game));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Switching_a_missing_loader_does_not_silently_change_the_manifest()
    {
        var game = NewTempDir("missing-loader");
        try
        {
            new InstallManifest { GameName = "G", ProxyName = "dxgi.dll" }.Save(game);
            Assert.Throws<InvalidOperationException>(() => Installer.SwitchProxy(game, automatic: true));
            Assert.Equal("dxgi.dll", InstallManifest.TryLoad(game)!.ProxyName);
        }
        finally
        {
            Directory.Delete(game, true);
        }
    }
}
