using System.Text.Json;

namespace Nexus.App.Services.Tracking.Parsers;

public sealed class LolPayload
{
    public string SummonerName { get; set; } = string.Empty;
    public string RiotId { get; set; } = string.Empty;
    public string Champion { get; set; } = string.Empty;
    public string Team { get; set; } = string.Empty;
    public int? Level { get; set; }
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public int? CreepScore { get; set; }
    public int? WardScore { get; set; }
    public string GameMode { get; set; } = string.Empty;
    public double GameTime { get; set; }
    public string MapName { get; set; } = string.Empty;
    public bool GameEnded { get; set; }
    public bool? Win { get; set; }
}

/// <summary>Parses the official League of Legends Live Client Data API (allgamedata).</summary>
public static class LolLiveParser
{
    public static string? GetActiveSummonerName(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("activePlayer", out var ap) && ap.ValueKind == JsonValueKind.Object)
            {
                var name = Str(ap, "summonerName");
                if (!string.IsNullOrWhiteSpace(name)) return name;
                var riot = Str(ap, "riotIdGameName");
                if (!string.IsNullOrWhiteSpace(riot)) return riot;
            }
        }
        catch { }
        return null;
    }

    public static LolPayload? Parse(string json, string? summonerName = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            string activeName = string.Empty;
            if (root.TryGetProperty("activePlayer", out var ap) && ap.ValueKind == JsonValueKind.Object)
            {
                activeName = Str(ap, "summonerName");
                if (string.IsNullOrWhiteSpace(activeName)) activeName = Str(ap, "riotIdGameName");
            }
            var wanted = !string.IsNullOrWhiteSpace(summonerName) ? summonerName! : activeName;

            if (!root.TryGetProperty("gameData", out var gd) || gd.ValueKind != JsonValueKind.Object) return null;

            var payload = new LolPayload
            {
                GameMode = Str(gd, "gameMode"),
                MapName = Str(gd, "mapName")
            };
            if (gd.TryGetProperty("gameTime", out var gt) && gt.ValueKind == JsonValueKind.Number)
                payload.GameTime = gt.GetDouble();

            JsonElement? me = null;
            if (root.TryGetProperty("allPlayers", out var all) && all.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in all.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    var pName = Str(p, "summonerName");
                    var pRiot = Str(p, "riotIdGameName");
                    var isBot = p.TryGetProperty("isBot", out var botEl) && botEl.ValueKind == JsonValueKind.True;
                    if (!string.IsNullOrWhiteSpace(wanted) &&
                        (string.Equals(pName, wanted, StringComparison.OrdinalIgnoreCase) || string.Equals(pRiot, wanted, StringComparison.OrdinalIgnoreCase)))
                    {
                        me = p;
                        break;
                    }
                    if (string.IsNullOrWhiteSpace(wanted) && !isBot && me == null) me = p;
                }
            }
            if (me == null) return null;
            var player = me.Value;

            payload.SummonerName = Str(player, "summonerName");
            payload.RiotId = Str(player, "riotId");
            payload.Champion = Str(player, "championName");
            payload.Team = Str(player, "team");
            if (player.TryGetProperty("level", out var lvl) && lvl.ValueKind == JsonValueKind.Number && lvl.TryGetInt32(out var lv)) payload.Level = lv;

            if (player.TryGetProperty("scores", out var scores) && scores.ValueKind == JsonValueKind.Object)
            {
                payload.Kills = Int(scores, "kills");
                payload.Deaths = Int(scores, "deaths");
                payload.Assists = Int(scores, "assists");
                payload.CreepScore = Int(scores, "creepScore");
                payload.WardScore = Int(scores, "wardScore");
            }

            if (root.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.Object &&
                events.TryGetProperty("Events", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var ev in list.EnumerateArray())
                {
                    if (ev.ValueKind != JsonValueKind.Object) continue;
                    if (!string.Equals(Str(ev, "EventName"), "GameEnd", StringComparison.OrdinalIgnoreCase)) continue;
                    payload.GameEnded = true;
                    var result = Str(ev, "Result");
                    if (result.StartsWith("W", StringComparison.OrdinalIgnoreCase)) payload.Win = true;
                    else if (result.StartsWith("L", StringComparison.OrdinalIgnoreCase) || result.StartsWith("F", StringComparison.OrdinalIgnoreCase)) payload.Win = false;
                }
            }

            return payload;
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
        return el.TryGetInt32(out var i) ? i : (int)Math.Round(el.GetDouble());
    }
}
