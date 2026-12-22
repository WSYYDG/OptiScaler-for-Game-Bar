using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

public class RefreshFsr4Tests
{
    private static string NewTempDir(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ralfsr-tests", name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static Fsr4Set MakeFsr4(string root)
    {
        var folder = Path.Combine(root, "fsr4");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, InstallConfig.Dx12Fsr4File);
        File.WriteAllText(file, "new FSR 4 driver file");
        return new Fsr4Set(new Fsr4File(file, "2.4.0.4370", SignatureCheck.AmdVerified), null);
    }

    [Fact]
    public void RefreshFsr4_leaves_a_standard_install_alone()
    {
        var root = NewTempDir("refresh-fsr4-standard");
        var game = Path.Combine(root, "game");
        Directory.CreateDirectory(game);
        try
        {
            var manifest = new InstallManifest
            {
                GameName = "Standard Game",
                ProxyName = "dxgi.dll",
                OptiBuild = "TestBuild",
                InstallMode = "standard",
            };
            manifest.Save(game);
            var before = File.ReadAllText(InstallManifest.PathFor(game));

            Assert.True(Installer.RefreshFsr4(game, MakeFsr4(root)));

            Assert.False(File.Exists(Path.Combine(game, InstallConfig.OptiSubfolder, InstallConfig.Dx12Fsr4File)));
            var after = InstallManifest.TryLoad(game)!;
            Assert.Equal("standard", after.InstallMode);
            Assert.Equal("", after.Fsr4Version);
            Assert.DoesNotContain(InstallConfig.Dx12Fsr4File, after.CreatedFiles);
            Assert.Equal(before, File.ReadAllText(InstallManifest.PathFor(game)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void RefreshFsr4_still_updates_a_lite_install()
    {
        var root = NewTempDir("refresh-fsr4-lite");
        var game = Path.Combine(root, "game");
        Directory.CreateDirectory(game);
        try
        {
            var manifest = new InstallManifest
            {
                GameName = "Lite Game",
                ProxyName = "dxgi.dll",
                OptiBuild = "TestBuild",
                InstallMode = "lite",
            };
            manifest.Save(game);

            Assert.True(Installer.RefreshFsr4(game, MakeFsr4(root)));

            var copied = Path.Combine(game, InstallConfig.OptiSubfolder, InstallConfig.Dx12Fsr4File);
            Assert.Equal("new FSR 4 driver file", File.ReadAllText(copied));
            var after = InstallManifest.TryLoad(game)!;
            Assert.Equal("2.4.0.4370", after.Fsr4Version);
            Assert.Contains(Path.Combine(InstallConfig.OptiSubfolder, InstallConfig.Dx12Fsr4File), after.CreatedFiles);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void RefreshFsr4_backs_up_an_existing_file_the_app_does_not_own()
    {
        var root = NewTempDir("refresh-fsr4-untracked");
        var game = Path.Combine(root, "game");
        var opti = Path.Combine(game, InstallConfig.OptiSubfolder);
        Directory.CreateDirectory(opti);
        var dx = Path.Combine(opti, InstallConfig.Dx12Fsr4File);
        try
        {
            File.WriteAllText(dx, "player's old file");
            new InstallManifest
            {
                GameName = "Lite Game",
                ProxyName = "dxgi.dll",
                OptiBuild = "TestBuild",
                InstallMode = "lite",
            }.Save(game);

            Assert.True(Installer.RefreshFsr4(game, MakeFsr4(root)));

            Assert.Equal("new FSR 4 driver file", File.ReadAllText(dx));
            var after = InstallManifest.TryLoad(game)!;
            var rel = Path.Combine(InstallConfig.OptiSubfolder, InstallConfig.Dx12Fsr4File);
            Assert.Contains(rel, after.BackedUpFiles);
            Assert.Equal("player's old file",
                File.ReadAllText(Path.Combine(InstallManifest.BackupDir(game), rel)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void RefreshFsr4_rolls_back_the_first_file_if_the_second_copy_fails()
    {
        var root = NewTempDir("refresh-fsr4-rollback");
        var game = Path.Combine(root, "game");
        var opti = Path.Combine(game, InstallConfig.OptiSubfolder);
        Directory.CreateDirectory(opti);
        var dx = Path.Combine(opti, InstallConfig.Dx12Fsr4File);
        var ini = Path.Combine(game, "OptiScaler.ini");
        try
        {
            File.WriteAllText(dx, "old dx file");
            File.WriteAllText(ini, "[Upscalers]\nVulkanUpscaler = auto\n");
            var manifest = new InstallManifest
            {
                GameName = "Lite Game",
                ProxyName = "dxgi.dll",
                OptiBuild = "TestBuild",
                InstallMode = "lite",
                Fsr4Version = "1.0.0.0",
            };
            var rel = Path.Combine(InstallConfig.OptiSubfolder, InstallConfig.Dx12Fsr4File);
            manifest.CreatedFiles.Add(rel);
            manifest.Save(game);
            var beforeManifest = File.ReadAllText(InstallManifest.PathFor(game));
            var beforeIni = File.ReadAllText(ini);

            var set = MakeFsr4(root);
            var missing = Path.Combine(root, "missing-vulkan.dll");
            var broken = new Fsr4Set(set.Dx12,
                new Fsr4File(missing, "2.4.0.4370", SignatureCheck.AmdVerified));

            Assert.False(Installer.RefreshFsr4(game, broken));

            Assert.Equal("old dx file", File.ReadAllText(dx));
            Assert.Equal(beforeIni, File.ReadAllText(ini));
            Assert.Equal(beforeManifest, File.ReadAllText(InstallManifest.PathFor(game)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Removing_leaked_fsr4_from_standard_deletes_only_recorded_driver_files()
    {
        var root = NewTempDir("clean-leaked-fsr4");
        var game = Path.Combine(root, "game");
        var opti = Path.Combine(game, InstallConfig.OptiSubfolder);
        Directory.CreateDirectory(opti);
        var dx = Path.Combine(opti, InstallConfig.Dx12Fsr4File);
        var vk = Path.Combine(opti, InstallConfig.VulkanFsr4File);
        var keep = Path.Combine(game, "keep.bin");
        try
        {
            File.WriteAllText(dx, "leaked DX12 file");
            File.WriteAllText(vk, "leaked Vulkan file");
            File.WriteAllText(keep, "user file");
            var manifest = new InstallManifest
            {
                GameName = "Standard Game",
                ProxyName = "dxgi.dll",
                InstallMode = "standard",
                Fsr4Version = "2.4.0.4370",
            };
            manifest.CreatedFiles.Add(Path.Combine(InstallConfig.OptiSubfolder, InstallConfig.Dx12Fsr4File));
            manifest.CreatedFiles.Add(Path.Combine(InstallConfig.OptiSubfolder, InstallConfig.VulkanFsr4File));
            manifest.CreatedFiles.Add("keep.bin");
            manifest.Save(game);

            Assert.True(Installer.RemoveLeakedFsr4FromStandard(game));

            Assert.False(File.Exists(dx));
            Assert.False(File.Exists(vk));
            Assert.True(File.Exists(keep));
            var after = InstallManifest.TryLoad(game)!;
            Assert.Equal("standard", after.InstallMode);
            Assert.Equal("", after.Fsr4Version);
            Assert.DoesNotContain(InstallConfig.Dx12Fsr4File, after.CreatedFiles);
            Assert.DoesNotContain(InstallConfig.VulkanFsr4File, after.CreatedFiles);
            Assert.Contains("keep.bin", after.CreatedFiles);
            Assert.False(Installer.RemoveLeakedFsr4FromStandard(game));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Removing_leaked_fsr4_never_deletes_a_file_the_app_did_not_record()
    {
        var root = NewTempDir("clean-untracked-fsr4");
        var game = Path.Combine(root, "game");
        var opti = Path.Combine(game, InstallConfig.OptiSubfolder);
        Directory.CreateDirectory(opti);
        var dx = Path.Combine(opti, InstallConfig.Dx12Fsr4File);
        try
        {
            File.WriteAllText(dx, "user's own file");
            var manifest = new InstallManifest
            {
                GameName = "Standard Game",
                ProxyName = "dxgi.dll",
                InstallMode = "standard",
                Fsr4Version = "2.4.0.4370",
            };
            manifest.Save(game);

            Assert.True(Installer.RemoveLeakedFsr4FromStandard(game));
            Assert.True(File.Exists(dx));
            Assert.Equal("", InstallManifest.TryLoad(game)!.Fsr4Version);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Removing_leaked_fsr4_does_not_touch_a_lite_install()
    {
        var root = NewTempDir("clean-fsr4-lite");
        var game = Path.Combine(root, "game");
        var opti = Path.Combine(game, InstallConfig.OptiSubfolder);
        Directory.CreateDirectory(opti);
        var dx = Path.Combine(opti, InstallConfig.Dx12Fsr4File);
        try
        {
            File.WriteAllText(dx, "lite file");
            var manifest = new InstallManifest
            {
                GameName = "Lite Game",
                ProxyName = "dxgi.dll",
                InstallMode = "lite",
                Fsr4Version = "2.4.0.4370",
            };
            manifest.CreatedFiles.Add(Path.Combine(InstallConfig.OptiSubfolder, InstallConfig.Dx12Fsr4File));
            manifest.Save(game);

            Assert.False(Installer.RemoveLeakedFsr4FromStandard(game));
            Assert.True(File.Exists(dx));
            Assert.Equal("2.4.0.4370", InstallManifest.TryLoad(game)!.Fsr4Version);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
