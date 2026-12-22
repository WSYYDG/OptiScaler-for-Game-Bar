using System.Diagnostics;
using Xunit;

namespace RalFsrHelper.Tests;

public class InstallerScriptEncodingTests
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

    [Fact]
    public void Windows_PowerShell_51_can_parse_every_repository_script()
    {
        var checker = Path.Combine(FindRepoRoot(), "scripts", "check-ps51.ps1");
        Assert.True(File.Exists(checker));

        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-ExecutionPolicy");
        start.ArgumentList.Add("Bypass");
        start.ArgumentList.Add("-File");
        start.ArgumentList.Add(checker);

        using var process = Process.Start(start);
        Assert.NotNull(process);
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30000), "Windows PowerShell 5.1 parser check timed out.");
        Assert.True(process.ExitCode == 0, output + error);
    }
}
