using System.Globalization;
using System.Text.Json;
using Nexus.App.Models;

namespace Nexus.App.Services.Tracking.Parsers;

/// <summary>Parses HenrikDev Valorant API responses (v2 account, v4 matches). Pure functions, no I/O.</summary>
public static class ValorantParser
{
    public sealed class AccountInfo
    {
        public string Puuid { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public string Region { get; set; } = string.Empty;
    }

    public static AccountInfo? ParseAccount(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            var info = new AccountInfo
            {
                Puuid = Str(data, "puuid"),
                Name = Str(data, "name"),
                Tag = Str(data, "tag"),
                Region = Str(data, "region")
            };
            return string.IsNullOrWhiteSpace(info.Puuid) ? null : info;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Returns the error message of an API error body, or null.</summary>
    public static string? ExtractErrorMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in errors.EnumerateArray())
                {
                    if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                        return msg.GetString();
                    if (e.ValueKind == JsonValueKind.String) return e.GetString();
                }
            }
            if (root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                return m.GetString();
        }
        catch { }
        return null;
    }

    public static string? GetMatchId(string matchJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(matchJson);
            if (doc.RootElement.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object)
            {
                var id = Str(meta, "match_id");
                return string.IsNullOrWhiteSpace(id) ? null : id;
            }
        }
        catch { }
        return null;
    }

    public static bool IsCompleted(string matchJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(matchJson);
            if (doc.RootElement.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object &&
                meta.TryGetProperty("is_completed", out var c))
            {
                return c.ValueKind == JsonValueKind.True;
            }
        }
        catch { }
        return false;
    }

    public static string? GetStartedAt(string matchJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(matchJson);
            if (doc.RootElement.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object)
            {
                var s = Str(meta, "started_at");
                if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                    return dto.UtcDateTime.ToString("O");
            }
        }
        catch { }
        return null;
    }

    /// <summary>Builds a tracked match from one v4 match object. Returns null when the player is not in the match.</summary>
    public static TrackedMatch? ParseMatch(string matchJson, string puuid, string fallbackName, string fallbackTag)
    {
        try
        {
            using var doc = JsonDocument.Parse(matchJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("metadata", out var meta) || meta.ValueKind != JsonValueKind.Object) return null;

            var matchId = Str(meta, "match_id");
            if (string.IsNullOrWhiteSpace(matchId)) return null;

            string mapName = string.Empty;
            if (meta.TryGetProperty("map", out var map) && map.ValueKind == JsonValueKind.Object) mapName = Str(map, "name");

            string queueName = string.Empty;
            if (meta.TryGetProperty("queue", out var queue) && queue.ValueKind == JsonValueKind.Object)
            {
                queueName = Str(queue, "name");
                if (string.IsNullOrWhiteSpace(queueName)) queueName = Str(queue, "id");
            }

            int? duration = null;
            if (meta.TryGetProperty("game_length_in_ms", out var gl) && gl.ValueKind == JsonValueKind.Number)
            {
                var ms = gl.GetDouble();
                if (ms > 0) duration = (int)Math.Round(ms / 1000.0);
            }

            DateTime started = DateTime.UtcNow;
            var startedRaw = Str(meta, "started_at");
            if (DateTimeOffset.TryParse(startedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                started = dto.UtcDateTime;

            if (!root.TryGetProperty("players", out var players) || players.ValueKind != JsonValueKind.Array) return null;

            JsonElement? me = null;
            foreach (var p in players.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object) continue;
                var pPuuid = Str(p, "puuid");
                if (!string.IsNullOrEmpty(puuid) && string.Equals(pPuuid, puuid, StringComparison.OrdinalIgnoreCase))
                {
                    me = p;
                    break;
                }
                if (string.IsNullOrEmpty(puuid) &&
                    string.Equals(Str(p, "name"), fallbackName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Str(p, "tag"), fallbackTag, StringComparison.OrdinalIgnoreCase))
                {
                    me = p;
                    break;
                }
            }
            if (me == null) return null;
            var player = me.Value;

            var teamId = Str(player, "team_id");
            var agent = string.Empty;
            if (player.TryGetProperty("agent", out var agentEl) && agentEl.ValueKind == JsonValueKind.Object) agent = Str(agentEl, "name");

            int? kills = null, deaths = null, assists = null, damage = null, score = null;
            int? headshots = null, bodyshots = null, legshots = null, damageReceived = null;
            if (player.TryGetProperty("stats", out var stats) && stats.ValueKind == JsonValueKind.Object)
            {
                kills = Int(stats, "kills");
                deaths = Int(stats, "deaths");
                assists = Int(stats, "assists");
                score = Int(stats, "score");
                headshots = Int(stats, "headshots");
                bodyshots = Int(stats, "bodyshots");
                legshots = Int(stats, "legshots");
                if (stats.TryGetProperty("damage", out var dmg) && dmg.ValueKind == JsonValueKind.Object)
                {
                    damage = Int(dmg, "dealt");
                    damageReceived = Int(dmg, "received");
                }
            }

            bool? win = null;
            int? placement = null, roundsWon = null, roundsLost = null;
            if (root.TryGetProperty("teams", out var teams) && teams.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in teams.EnumerateArray())
                {
                    if (t.ValueKind != JsonValueKind.Object) continue;
                    if (!string.Equals(Str(t, "team_id"), teamId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (t.TryGetProperty("won", out var wonEl) && (wonEl.ValueKind == JsonValueKind.True || wonEl.ValueKind == JsonValueKind.False))
                        win = wonEl.GetBoolean();
                    if (t.TryGetProperty("placement", out var plEl) && plEl.ValueKind == JsonValueKind.Number && plEl.TryGetInt32(out var pl) && pl > 0)
                        placement = pl;
                    if (t.TryGetProperty("rounds", out var roundsEl) && roundsEl.ValueKind == JsonValueKind.Object)
                    {
                        roundsWon = Int(roundsEl, "won");
                        roundsLost = Int(roundsEl, "lost");
                    }
                    break;
                }
            }

            var extra = new Dictionary<string, double>();
            void AddExtra(string key, int? value)
            {
                if (value.HasValue) extra[key] = value.Value;
            }
            AddExtra("headshots", headshots);
            AddExtra("bodyshots", bodyshots);
            AddExtra("legshots", legshots);
            AddExtra("damageTaken", damageReceived);
            AddExtra("roundsWon", roundsWon);
            AddExtra("roundsLost", roundsLost);

            return new TrackedMatch
            {
                Game = GameCatalog.Valorant,
                ExternalId = matchId,
                Mode = queueName,
                Map = mapName,
                Agent = agent,
                Kills = kills,
                Deaths = deaths,
                Assists = assists,
                Damage = damage,
                Placement = placement,
                Score = score,
                Extra = extra,
                Win = win,
                DurationSeconds = duration,
                StartedAtUtc = started.ToString("O"),
                EndedAtUtc = duration.HasValue ? started.AddSeconds(duration.Value).ToString("O") : null,
                Source = "auto",
                Label = string.Join(" · ", new[] { agent, mapName }.Where(s => !string.IsNullOrWhiteSpace(s)))
            };
        }
        catch
        {
            return null;
        }
    }

    private static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? string.Empty : string.Empty;

    private static int? Int(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number) return null;
        if (el.TryGetInt32(out var i)) return i;
        return (int)Math.Round(el.GetDouble());
    }
}
