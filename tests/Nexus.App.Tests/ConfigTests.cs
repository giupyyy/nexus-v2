using System.IO;
using System.Text;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class ConfigTests
{
    [Fact]
    public void Secret_Is_Encrypted_And_Roundtrips()
    {
        const string key = "HDEV-super-secret-key-123456789";
        var protectedValue = SecretProtector.Protect(key);
        Assert.NotEqual(key, protectedValue);
        Assert.DoesNotContain(key, protectedValue);
        Assert.Equal(key, SecretProtector.Unprotect(protectedValue));
        Assert.True(SecretProtector.CanUnprotect(protectedValue));
        Assert.Equal(8, SecretProtector.Mask(key).Length);
        Assert.DoesNotContain("s", SecretProtector.Mask(key));
    }

    [Fact]
    public void Secret_Empty_And_Garbage_Are_Safe()
    {
        Assert.Equal(string.Empty, SecretProtector.Protect(string.Empty));
        Assert.Equal(string.Empty, SecretProtector.Unprotect(string.Empty));
        Assert.Equal(string.Empty, SecretProtector.Unprotect("not-base64!!"));
        Assert.Equal(string.Empty, SecretProtector.Unprotect(Convert.ToBase64String(Encoding.UTF8.GetBytes("garbage"))));
        Assert.False(SecretProtector.CanUnprotect("garbage"));
    }

    [Fact]
    public void Cs2_CfgContent_Contains_Uri_Token_And_Data()
    {
        var content = GameConfigService.Cs2CfgContent("tok123", GameCatalog.Cs2GsiPort);
        Assert.Contains("\"uri\" \"http://127.0.0.1:36541\"", content);
        Assert.Contains("\"token\" \"tok123\"", content);
        Assert.Contains("\"player_match_stats\" \"1\"", content);
        Assert.Contains("\"map\" \"1\"", content);
    }

    [Fact]
    public void Dota2_CfgContent_Contains_Uri_Token_And_Data()
    {
        var content = GameConfigService.Dota2CfgContent("tok456", GameCatalog.Dota2GsiPort);
        Assert.Contains("\"uri\" \"http://127.0.0.1:36542/\"", content);
        Assert.Contains("\"token\" \"tok456\"", content);
        Assert.Contains("\"player\" \"1\"", content);
        Assert.Contains("\"hero\" \"1\"", content);
    }

    [Fact]
    public void Cs2_Path_Resolution_Finds_Cfg_Folder_From_Game_Root()
    {
        var root = Path.Combine(Path.GetTempPath(), "nexus-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfgDir = Path.Combine(root, "game", "csgo", "cfg");
            Directory.CreateDirectory(cfgDir);
            var resolved = GameConfigService.ResolveCs2CfgFile(root);
            Assert.Equal(Path.Combine(cfgDir, "gamestate_integration_nexus.cfg"), resolved);

            // Direct cfg folder also works.
            Assert.Equal(resolved, GameConfigService.ResolveCs2CfgFile(cfgDir));
            // A full file path is kept as-is.
            Assert.Equal(resolved, GameConfigService.ResolveCs2CfgFile(resolved));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Dota2_Path_Resolution_Finds_Gsi_Folder_From_Game_Root()
    {
        var root = Path.Combine(Path.GetTempPath(), "nexus-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var gsiDir = Path.Combine(root, "game", "dota", "cfg", "gamestate_integration");
            Directory.CreateDirectory(gsiDir);
            var resolved = GameConfigService.ResolveDota2CfgFile(root);
            Assert.Equal(Path.Combine(gsiDir, "gamestate_integration_nexus.cfg"), resolved);
            Assert.Equal(resolved, GameConfigService.ResolveDota2CfgFile(gsiDir));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void WriteCfgFile_Writes_Utf8_Without_Bom_And_Remove_Only_Removes_Nexus_File()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexus-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var nexusFile = Path.Combine(dir, "gamestate_integration_nexus.cfg");
            var otherFile = Path.Combine(dir, "other.cfg");
            File.WriteAllText(otherFile, "keep me");

            GameConfigService.WriteCfgFile(nexusFile, "content");
            var bytes = File.ReadAllBytes(nexusFile);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.True(GameConfigService.CfgFileExists(nexusFile));

            Assert.False(GameConfigService.RemoveCfgFile(otherFile));
            Assert.True(File.Exists(otherFile));

            Assert.True(GameConfigService.RemoveCfgFile(nexusFile));
            Assert.False(File.Exists(nexusFile));
            Assert.False(GameConfigService.RemoveCfgFile(nexusFile));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
