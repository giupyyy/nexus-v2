using System.Text.Json;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class ObsClipTests : IDisposable
{
    private readonly string _dir;
    private readonly DatabaseService _db;

    public ObsClipTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-obs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _db = new DatabaseService(Path.Combine(_dir, "data"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Defaults_Are_Local_And_Disabled()
    {
        var service = new ObsClipService(_db);
        var status = service.GetStatus();
        Assert.False(status.Enabled);
        Assert.False(status.Configured);
        Assert.False(status.HasPassword);
        Assert.Equal("127.0.0.1", status.Host);
        Assert.Equal(4455, status.Port);
        var json = JsonSerializer.Serialize(status, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }).ToLowerInvariant();
        Assert.Contains("\"haspassword\":false", json);
        Assert.DoesNotContain("\"password\":", json);
    }

    [Fact]
    public void Auth_String_Matches_OBS_WebSocket_v5_Algorithm()
    {
        var auth = ObsClipService.BuildAuthString("supersecretpassword", "salt", "challenge");
        Assert.Equal("mIHHpjpK6WDg6ZJBtVx3D2nKe13YKJYtVx9NBIlEt6g=", auth);
        Assert.NotEqual(auth, ObsClipService.BuildAuthString("wrong", "salt", "challenge"));
    }

    [Fact]
    public void Identify_Payload_Has_RpcVersion_And_Optional_Authentication()
    {
        var plain = ObsClipService.BuildIdentifyPayload(null, null, null);
        using (var doc = JsonDocument.Parse(plain))
        {
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("op").GetInt32());
            Assert.Equal(1, root.GetProperty("d").GetProperty("rpcVersion").GetInt32());
            Assert.False(root.GetProperty("d").TryGetProperty("authentication", out _));
        }

        var auth = ObsClipService.BuildIdentifyPayload("secret", "challenge", "salt");
        using (var doc = JsonDocument.Parse(auth))
        {
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("op").GetInt32());
            Assert.Equal(ObsClipService.BuildAuthString("secret", "salt", "challenge"),
                root.GetProperty("d").GetProperty("authentication").GetString());
        }
    }

    [Fact]
    public void Request_Json_Uses_OBS_Op6_And_RequestId()
    {
        using var doc = JsonDocument.Parse(ObsClipService.BuildRequestJson("SaveReplayBuffer", "nexus-1"));
        var root = doc.RootElement;
        Assert.Equal(6, root.GetProperty("op").GetInt32());
        var d = root.GetProperty("d");
        Assert.Equal("SaveReplayBuffer", d.GetProperty("requestType").GetString());
        Assert.Equal("nexus-1", d.GetProperty("requestId").GetString());
        Assert.False(d.TryGetProperty("requestData", out _));
    }

    [Fact]
    public void Config_Encrypts_Password_And_Keeps_It_When_Password_Is_Blank()
    {
        var service = new ObsClipService(_db);
        var saved = service.SaveConfig(true, "localhost", 4460, "my-obs-password", clearPassword: false);
        Assert.True(saved.Enabled);
        Assert.True(saved.Configured);
        Assert.True(saved.HasPassword);
        Assert.Equal("localhost", saved.Host);
        Assert.Equal(4460, saved.Port);

        var stored = _db.GetSetting(ObsClipService.PasswordKey) ?? string.Empty;
        Assert.NotEqual(string.Empty, stored);
        Assert.DoesNotContain("my-obs-password", stored);
        Assert.Equal("my-obs-password", SecretProtector.Unprotect(stored));
        Assert.Equal("my-obs-password", service.LoadConfig().Password);

        var kept = service.SaveConfig(null, null, null, null, clearPassword: false);
        Assert.True(kept.Enabled);
        Assert.True(kept.HasPassword);
        Assert.Equal("localhost", kept.Host);
        Assert.Equal(4460, kept.Port);

        var changed = service.SaveConfig(false, "ws://127.0.0.1/", 4455, "", clearPassword: false);
        Assert.False(changed.Enabled);
        Assert.Equal("127.0.0.1", changed.Host);
        Assert.True(changed.HasPassword);

        var cleared = service.SaveConfig(null, null, null, null, clearPassword: true);
        Assert.False(cleared.HasPassword);
        Assert.Equal(string.Empty, service.LoadConfig().Password);
    }

    [Fact]
    public void Config_Validation_Rejects_Bad_Port_And_Host()
    {
        var service = new ObsClipService(_db);
        Assert.Throws<InvalidOperationException>(() => service.SaveConfig(true, "127.0.0.1", 0, null, false));
        Assert.Throws<InvalidOperationException>(() => service.SaveConfig(true, "127.0.0.1", 70000, null, false));
        Assert.Throws<InvalidOperationException>(() => service.SaveConfig(true, "   ", 4455, null, false));
        Assert.Throws<InvalidOperationException>(() => service.SaveConfig(true, "https://example.com", 4455, null, false));
    }

    [Fact]
    public void Save_Replay_Is_Blocked_When_Obs_Clip_Saving_Is_Off()
    {
        var service = new ObsClipService(_db);
        var result = service.SaveReplayBuffer();
        Assert.False(result.Ok);
        Assert.Contains("off", result.Message, StringComparison.OrdinalIgnoreCase);
    }
}
