using System.Text.Json.Nodes;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private ObsClipService? _obsClipService;
    private ObsClipService ObsClips => _obsClipService ??= new ObsClipService(_db);

    // Routes: obs:status, obs:configure, obs:test, obs:saveClip
    private object ObsStatusAction() => ObsClips.GetStatus();

    private object ObsConfigureAction(JsonObject? p)
    {
        var enabled = GetBool(p, "enabled");
        string? host = p?.ContainsKey("host") == true ? GetString(p, "host") : null;
        var port = GetInt(p, "port");
        var password = GetStringOrNull(p, "password");
        var clearPassword = GetBool(p, "clearPassword") ?? false;
        return ObsClips.SaveConfig(enabled, host, port, password, clearPassword);
    }

    private object ObsTestAction(JsonObject? p = null) => ObsClips.TestConnection();

    private object ObsSaveClipAction(JsonObject? p = null)
    {
        var result = ObsClips.SaveReplayBuffer();
        if (!result.Ok) return result;
        try
        {
            var clips = _clips.ScanAndRefresh(_settings.Current.ClipAutoLink);
            result.IndexedClips = clips.Count;
            result.Message = $"{result.Message} Clip library now has {clips.Count} clip(s).";
        }
        catch (Exception ex)
        {
            result.Message = $"{result.Message} Clips could not be rescanned: {ex.Message}";
        }
        return result;
    }
}
