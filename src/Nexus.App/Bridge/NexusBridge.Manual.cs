using System.Text.Json.Nodes;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private ManualTrackingService? _manualTrackingService;
    private ManualTrackingService ManualTracking => _manualTrackingService ??= new ManualTrackingService(_db, _settings);

    private object ManualGamesAction() => new { games = ManualTrackingService.GetSupportedGames() };

    private object ManualCreateAction(JsonObject? p)
    {
        if (p == null) throw new InvalidOperationException("Missing manual match data.");
        var request = new ManualMatchRequest
        {
            SessionId = GetStringOrNull(p, "sessionId"),
            SessionName = GetStringOrNull(p, "sessionName"),
            Game = GetString(p, "game"),
            Label = GetStringOrNull(p, "label"),
            Map = GetStringOrNull(p, "map"),
            Agent = GetStringOrNull(p, "agent"),
            Placement = GetInt(p, "placement"),
            Eliminations = GetInt(p, "eliminations"),
            Deaths = GetInt(p, "deaths"),
            Assists = GetInt(p, "assists"),
            DamageDealt = GetInt(p, "damageDealt"),
            DurationMinutes = GetInt(p, "durationMinutes"),
            Notes = GetString(p, "notes"),
            Tags = ManualTags(p),
            Win = GetBool(p, "win")
        };
        var result = ManualTracking.Create(request);
        try { _tracking.OnSessionChanged(); } catch { }
        try { Emit("sessions:changed", new { }); } catch { }
        return result;
    }

    private static string ManualTags(JsonObject? p)
    {
        if (p != null && p["tags"] is JsonArray arr)
        {
            var parts = new List<string>();
            foreach (var item in arr)
            {
                try
                {
                    var value = item?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(value)) parts.Add(value.Trim());
                }
                catch { }
            }
            return string.Join(", ", parts);
        }
        return GetString(p, "tags").Trim();
    }
}
