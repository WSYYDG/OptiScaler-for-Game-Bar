using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

public class MvpLocalLibraryTests
{
    [Fact]
    public void Local_versions_are_found_at_the_top_or_one_level_down_and_selected()
    {
        var id = Guid.NewGuid().ToString("N");
        var flat = Path.Combine(LocalOptiSource.Root, "test-flat-" + id);
        var nested = Path.Combine(LocalOptiSource.Root, "test-nested-" + id);
        var nestedRoot = Path.Combine(nested, "package");
        var empty = Path.Combine(LocalOptiSource.Root, "test-empty-" + id);
        Directory.CreateDirectory(flat);
        Directory.CreateDirectory(nestedRoot);
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(flat, "OptiScaler.dll"), "not a real dll");
        File.WriteAllText(Path.Combine(nestedRoot, "OptiScaler.dll"), "not a real dll");
        try
        {
            var versions = LocalOptiSource.Scan();
            Assert.Contains(versions, v => v.Build == "test-flat-" + id && v.Dir == flat);
            Assert.Contains(versions, v => v.Build == "test-nested-" + id && v.Dir == nestedRoot);
            Assert.DoesNotContain(versions, v => v.Build == "test-empty-" + id);

            var selected = LocalOptiSource.Select("test-flat-" + id);
            Assert.NotNull(selected);
            Assert.Equal(flat, selected!.Dir);
        }
        finally
        {
            Directory.Delete(flat, true);
            Directory.Delete(nested, true);
            Directory.Delete(empty, true);
        }
    }

    [Fact]
    public void A_chosen_loader_is_rejected_when_the_game_owns_that_dll()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "loader-pick-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "dxgi.dll"), "the game's own dxgi");
        try
        {
            Assert.Equal("winmm.dll", Installer.PickProxyName(dir, "SomeGame.exe", GameSource.Steam, "winmm.dll"));
            Assert.Throws<InvalidOperationException>(
                () => Installer.PickProxyName(dir, "SomeGame.exe", GameSource.Steam, "dxgi.dll"));
            Assert.NotEqual("dxgi.dll", Installer.PickProxyName(dir, "SomeGame.exe", GameSource.Steam));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
