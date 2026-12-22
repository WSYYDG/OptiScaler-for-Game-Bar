using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

public class FrameGenEngineIniTests
{
    private const string Key = "r.NGX.DLSS.DilateMotionVectors";

    [Fact]
    public void Undo_restores_the_value_the_player_had_before()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "engine-ini-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var ini = Path.Combine(root, "Engine.ini");
            File.WriteAllText(ini,
                "[SystemSettings]\r\n" + Key + "=1\r\nOther=keep\r\n" +
                "[OtherSection]\r\n" + Key + "=2\r\n");
            var s = new FrameGenSettings
            {
                EngineIniPath = ini,
                EngineIniHadKey = true,
                EngineIniOldValue = "1",
            };

            Assert.True(FrameGen.UndoEngineIni(s));

            Assert.Equal("1", IniFile.Get(ini, "SystemSettings", Key));
            Assert.Equal("2", IniFile.Get(ini, "OtherSection", Key));
            Assert.Equal("keep", IniFile.Get(ini, "SystemSettings", "Other"));
            Assert.Equal("", s.EngineIniPath);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Undo_removes_only_the_systemsettings_key_when_absent_before()
    {
        var root = Path.Combine(Path.GetTempPath(), "ralfsr-tests", "engine-ini-newkey-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var ini = Path.Combine(root, "Engine.ini");
            File.WriteAllText(ini,
                "[SystemSettings]\r\n" + Key + "=0\r\nOther=keep\r\n" +
                "[OtherSection]\r\n" + Key + "=2\r\n");
            var s = new FrameGenSettings { EngineIniPath = ini, EngineIniHadKey = false };

            Assert.True(FrameGen.UndoEngineIni(s));

            Assert.Null(IniFile.Get(ini, "SystemSettings", Key));
            Assert.Equal("2", IniFile.Get(ini, "OtherSection", Key));
            Assert.Equal("keep", IniFile.Get(ini, "SystemSettings", "Other"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
