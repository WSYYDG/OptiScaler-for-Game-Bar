using System.Text.RegularExpressions;
using Xunit;

namespace RalFsrHelper.Tests;

/// <summary>
/// HostService and GameWatcher cannot be loaded in this Core-only test project. These source-level wiring checks
/// guard the four HostService Lite entries and the two GameWatcher pending paths from losing the shared gate.
/// </summary>
public class LiteGateWiringTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "RALFsr4Lite.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repo root not found from " + AppContext.BaseDirectory);
    }

    private static string ReadSource(params string[] relativeParts) =>
        File.ReadAllText(Path.Combine(new[] { FindRepoRoot() }.Concat(relativeParts).ToArray()));

    [Fact]
    public void HostService_lite_entries_all_use_the_shared_gate()
    {
        var source = ReadSource("src", "RalFsr.Host", "HostService.cs");

        Assert.Equal(4, Regex.Matches(source, @"DeviceCheck\.LiteModeBlockedReason\(_device, ").Count);
        Assert.DoesNotContain(@"if (!standard && !fsr4.IsUsable)", source);
        Assert.DoesNotContain(@"if (!standard && !Fsr4Library.Load().IsUsable)", source);
        Assert.DoesNotContain(@"if (!standard && _device.IsNvidia)", source);
        Assert.Contains("Installer.RemoveLeakedFsr4FromStandard(dir)", source);
    }

    [Fact]
    public void Pending_paths_share_the_lite_post_install_steps()
    {
        var host = ReadSource("src", "RalFsr.Host", "HostService.cs");
        var watcher = ReadSource("src", "RalFsr.Host", "GameWatcher.cs");

        Assert.Equal(2, Regex.Matches(host, @"ApplyLiteExtras\(exeDir, scan, api\)").Count);
        Assert.Equal(2, Regex.Matches(host, @"ApplyPostInstallExtras\(exeDir, (scan|refreshed), standard, LastKnownApi\(exeDir\)\)").Count);
        Assert.Equal(2, Regex.Matches(host, @"LoadedModules\.GraphicsApi\(pid, exeDir\)").Count);
        Assert.Contains("ApplyPendingLiteExtras(dir, scan, manifest.PendingReinstallApi)", watcher);
        Assert.Contains("ApplyPendingLiteExtras(request.ExeDir, scan, request.Api)", watcher);
        Assert.Contains("LoadedModules.Check(window.ProcessId, exeDir, scan.Manifest, modules, logText)", host);
        Assert.Contains("LoadedModules.GraphicsApi(modules, logText)", host);
    }

    [Fact]
    public void GameWatcher_pending_paths_block_lite_on_nvidia()
    {
        var source = ReadSource("src", "RalFsr.Host", "GameWatcher.cs");

        Assert.Equal(2, Regex.Matches(source, @"DeviceCheck\.InstallModeBlockedReason\(device, standard, fsr4\.IsUsable\)").Count);
        Assert.Equal(2, Regex.Matches(source, @"scan\.IsNvidia = device\.IsNvidia;").Count);
    }

    [Fact]
    public void The_installer_script_hash_matches_its_self_update_pin()
    {
        var scriptPath = Path.Combine(FindRepoRoot(), "src", "Installer", "install.ps1");
        var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(scriptPath)));
        var selfUpdate = ReadSource("src", "RalFsr.Host", "SelfUpdate.cs");
        var pin = Regex.Match(selfUpdate, @"ExpectedInstallerSha256\s*=\s*""([0-9a-fA-F]{64})""");

        Assert.True(pin.Success);
        Assert.Equal(pin.Groups[1].Value, actual, ignoreCase: true);
        Assert.Contains("failed:", File.ReadAllText(scriptPath));
        Assert.Contains("throw", File.ReadAllText(scriptPath));
    }

    [Fact]
    public void Final_review_pending_regressions_are_closed()
    {
        var host = ReadSource("src", "RalFsr.Host", "HostService.cs");
        var watcher = ReadSource("src", "RalFsr.Host", "GameWatcher.cs");

        Assert.Contains("after.PendingUpdateBuild = \"\";", host);
        Assert.Contains("after.PendingReinstallApi = \"\";", host);
        Assert.Contains("ApplyPostInstallExtras(exeDir, refreshed, standard, LastKnownApi(exeDir));", host);
        Assert.DoesNotContain("TryLoad(dir) ?? manifest", watcher);
        Assert.Contains("current.PendingUpdateBuild = \"\";", watcher);
    }
}
