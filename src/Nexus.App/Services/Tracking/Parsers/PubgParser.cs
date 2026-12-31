using System.Globalization;
using System.Text.Json;
using Nexus.App.Models;

namespace Nexus.App.Services.Tracking.Parsers;

/// <summary>Parses official PUBG API responses (players, seasons, season match list, match detail).</summary>
public static class PubgParser
{
    public sealed class PlayerInfo
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }

    public static PlayerInfo? ParsePlayer(string json, string fallbackName)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data)) return null;
            JsonElement? first = null;
            if (data.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in data.EnumerateArray()) { first = el; break; }
            }
            else if (data.ValueKind == JsonValueKind.Object)
            {
                first = data;
            }
            if (first == null || first.Value.ValueKind != JsonValueKind.Object) return null;
            var id = Str(first.Value, "id");
            if (string.IsNullOrWhiteSpace(id)) return null;
            var name = fallbackName;
            if (first.Value.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
            {
                var n = Str(attrs, "name");
                if (!string.IsNullOrWhiteSpace(n)) name = n;
            }
            return new PlayerInfo { Id = id, Name = name };
        }
        catch
        {
            return null;
        }
    }

    public static string? ParseCurrentSeasonId(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
            foreach (var s in data.EnumerateArray())
            {
                if (s.ValueKind != JsonValueKind.Object) continue;
                if (s.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object &&
                    attrs.TryGetProperty("isCurrentSeason", out var cur) && cur.ValueKind == JsonValueKind.True)
                {
                    var id = Str(s, "id");
                    return string.IsNullOrWhiteSpace(id) ? null : id;
                }
            }
        }
        catch { }
        return null;
    }

    public static List<string> ParseSeasonMatchIds(string json)
    {
        var result = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return result;
            if (!data.TryGetProperty("relationships", out var rel) || rel.ValueKind != JsonValueKind.Object) return result;
            if (!rel.TryGetProperty("matches", out var matches) || matches.ValueKind != JsonValueKind.Object) return result;
            if (!matches.TryGetProperty("data", out var list) || list.ValueKind != JsonValueKind.Array) return result;
            foreach (var m in list.EnumerateArray())
            {
                if (m.ValueKind == JsonValueKind.Object)
                {
                    var id = Str(m, "id");
                    if (!string.IsNullOrWhiteSpace(id)) result.Add(id);
                }
            }
        }
        catch { }
        return result;
    }

    public static string? ParseMatchType(string matchJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(matchJson);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
                return Str(attrs, "matchType");
        }
        catch { }
        return null;
    }

    /// <summary>Builds a tracked match when the player is a participant. Returns null otherwise.</summary>
    public static TrackedMatch? ParseMatch(string matchJson, string playerId, string playerName)
    {
        try
        {
            using var doc = JsonDocument.Parse(matchJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            var matchId = Str(data, "id");
            if (string.IsNullOrWhiteSpace(matchId)) return null;
            if (!data.TryGetProperty("attributes", out var attrs) || attrs.ValueKind != JsonValueKind.Object) return null;

            var gameMode = Str(attrs, "gameMode");
            var matchType = Str(attrs, "matchType");
            var mapName = Str(attrs, "mapName");
            int? matchDuration = null;
            if (attrs.TryGetProperty("duration", out var durEl) && durEl.ValueKind == JsonValueKind.Number)
                matchDuration = (int)Math.Round(durEl.GetDouble());

            DateTime endedAt = DateTime.UtcNow;
            var createdAtRaw = Str(attrs, "createdAt");
            if (DateTimeOffset.TryParse(createdAtRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                endedAt = dto.UtcDateTime;

            if (!root.TryGetProperty("included", out var included) || included.ValueKind != JsonValueKind.Array) return null;

            foreach (var inc in included.EnumerateArray())
            {
                if (inc.ValueKind != JsonValueKind.Object) continue;
                if (!string.Equals(Str(inc, "type"), "participant", StringComparison.OrdinalIgnoreCase)) continue;
                if (!inc.TryGetProperty("attributes", out var pAttrs) || pAttrs.ValueKind != JsonValueKind.Object) continue;
                if (!pAttrs.TryGetProperty("stats", out var stats) || stats.ValueKind != JsonValueKind.Object) continue;

                var pid = Str(stats, "playerId");
                var pname = Str(stats, "name");
                bool isMe = (!string.IsNullOrEmpty(playerId) && string.Equals(pid, playerId, StringComparison.OrdinalIgnoreCase)) ||
                            string.Equals(pname, playerName, StringComparison.OrdinalIgnoreCase);
                if (!isMe) continue;

                var kills = Int(stats, "kills");
                var assists = Int(stats, "assists");
                var winPlace = Int(stats, "winPlace");
                int? damage = null;
                if (stats.TryGetProperty("damageDealt", out var dmgEl) && dmgEl.ValueKind == JsonValueKind.Number)
                    damage = (int)Math.Round(dmgEl.GetDouble());
                int? timeSurvived = null;
                if (stats.TryGetProperty("timeSurvived", out var tsEl) && tsEl.ValueKind == JsonValueKind.Number)
                    timeSurvived = (int)Math.Round(tsEl.GetDouble());

                var duration = matchDuration ?? timeSurvived;
                var started = duration.HasValue ? endedAt.AddSeconds(-duration.Value) : endedAt;

                // PUBG has no deaths counter. A battle royale match the player did not win ends
                // with the player's death; winning means zero deaths (same rule as Fortnite).
                int? deaths = winPlace.HasValue ? (winPlace.Value == 1 ? 0 : 1) : null;

                var extra = new Dictionary<string, double>();
                void AddExtra(string key, double? value)
                {
                    if (value.HasValue) extra[key] = value.Value;
                }
                AddExtra("dbnos", Int(stats, "DBNOs"));
                AddExtra("headshotKills", Int(stats, "headshotKills"));
                AddExtra("killStreaks", Int(stats, "killStreaks"));
                AddExtra("longestKill", Dbl(stats, "longestKill"));
                AddExtra("killPlace", Int(stats, "killPlace"));
                AddExtra("boosts", Int(stats, "boosts"));
                AddExtra("heals", Int(stats, "heals"));
                AddExtra("revives", Int(stats, "revives"));
                AddExtra("weaponsAcquired", Int(stats, "weaponsAcquired"));
                AddExtra("vehicleDestroys", Int(stats, "vehicleDestroys"));
                AddExtra("roadKills", Int(stats, "roadKills"));
                AddExtra("teamKills", Int(stats, "teamKills"));
                AddExtra("timeSurvived", timeSurvived);
                var walk = Dbl(stats, "walkDistance");
                var ride = Dbl(stats, "rideDistance");
                var swim = Dbl(stats, "swimDistance");
                AddExtra("walkDistance", walk);
                AddExtra("rideDistance", ride);
                AddExtra("swimDistance", swim);
                if (walk.HasValue || ride.HasValue || swim.HasValue)
                    extra["distance"] = (walk ?? 0) + (ride ?? 0) + (swim ?? 0);

                return new TrackedMatch
                {
                    Game = GameCatalog.Pubg,
                    ExternalId = matchId,
                    Mode = gameMode,
                    Map = mapName,
                    Kills = kills,
                    Deaths = deaths,
                    Assists = assists,
                    Damage = damage,
                    Placement = winPlace,
                    Score = null,
                    Extra = extra,
                    Win = winPlace.HasValue ? winPlace.Value == 1 : null,
                    DurationSeconds = duration,
                    StartedAtUtc = started.ToString("O"),
                    EndedAtUtc = endedAt.ToString("O"),
                    Source = "auto",
                    Label = string.Join(" · ", new[] { gameMode, mapName }.Where(s => !string.IsNullOrWhiteSpace(s)))
                };
            }
        }
        catch { }
        return null;
    }

    private static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? string.Empty : string.Empty;

    private static int? Int(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number) return null;
        return el.TryGetInt32(out var i) ? i : (int)Math.Round(el.GetDouble());
    }

    private static double? Dbl(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number) return null;
        return el.GetDouble();
    }
}
