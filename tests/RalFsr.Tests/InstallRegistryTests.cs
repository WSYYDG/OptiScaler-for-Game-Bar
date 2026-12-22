using System.Text.Json;
using RalFsrHelper.Core;
using RalFsrHelper.Host;
using Xunit;

namespace RalFsrHelper.Tests;

public class InstallRegistryTests
{
    private static string NewGame(string root, string name)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        new InstallManifest { GameName = name, ProxyName = "dxgi.dll" }.Save(dir);
        return dir;
    }

    [Fact]
    public void Add_and_remove_keep_entries_whose_manifest_cannot_be_read()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "registry-" + Guid.NewGuid().ToString("N"));
        var registry = Path.Combine(AppPaths.Root, "installs.json");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(AppPaths.Root);
        var a = NewGame(root, "A");
        var b = NewGame(root, "B");
        var c = NewGame(root, "C");
        try
        {
            File.WriteAllText(registry, JsonSerializer.Serialize(new[] { a, b }));
            File.WriteAllText(InstallManifest.PathFor(b), "{broken json");

            Assert.Equal(new[] { a }, InstallRegistry.Load());
            InstallRegistry.Add(c);

            var raw = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(registry))!;
            Assert.Contains(a, raw);
            Assert.Contains(b, raw); // unreadable right now, but must not be forgotten
            Assert.Contains(c, raw);

            InstallRegistry.Remove(a);
            raw = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(registry))!;
            Assert.DoesNotContain(a, raw);
            Assert.Contains(b, raw);
            Assert.Contains(c, raw);
        }
        finally
        {
            if (File.Exists(registry)) File.Delete(registry);
            Directory.Delete(root, true);
        }
    }
}
