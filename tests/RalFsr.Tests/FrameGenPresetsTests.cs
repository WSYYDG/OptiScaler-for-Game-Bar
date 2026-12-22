using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

[Collection("FrameGenPresetsCache")]
public class FrameGenPresetsTests
{
    [Fact]
    public void A_malformed_cached_preset_file_is_ignored_instead_of_throwing()
    {
        Directory.CreateDirectory(AppPaths.Root);
        var path = Path.Combine(AppPaths.Root, "framegen-presets.json");
        var old = File.Exists(path) ? File.ReadAllText(path) : null;
        try
        {
            FrameGenPresets.ResetForTests();
            File.WriteAllText(path,
                "{\"version\":2,\"hudFixIncompatible\":null," +
                "\"games\":[{\"name\":\"Game\",\"aliases\":null}]}");
            var ex = Record.Exception(() => FrameGenPresets.Find("a game nobody has"));
            Assert.Null(ex);
        }
        finally
        {
            if (old is null) File.Delete(path);
            else File.WriteAllText(path, old);
            FrameGenPresets.ResetForTests();
        }
    }
}
