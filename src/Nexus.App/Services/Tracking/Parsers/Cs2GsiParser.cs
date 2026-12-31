using System.Text.Json;

namespace Nexus.App.Services.Tracking.Parsers;

public sealed class Cs2Payload
{
    public string AuthToken { get; set; } = string.Empty;
    public string ProviderName { get; set; } = string.Empty;
    public bool HasMap { get; set; }
    public string MapName { get; set; } = string.Empty;
    public string MapMode { get; set; } = string.Empty;
    public string Phase { get; set; } = string.Empty;
    public string RoundPhase { get; set; } = string.Empty;
    public int? CtScore { get; set; }
    public int? TScore { get; set; }
    public bool HasPlayer { get; set; }
    public string PlayerTeam { get; set; } = string.Empty;
    public string PlayerName { get; set; } = string.Empty;
    public string SteamId { get; set; } = string.Empty;
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public int? Mvps { get; set; }
    public int? Score { get; set; }
}

/// <summary>Parses the official CS2 Game State Integration JSON payload.</summary>
public static class Cs2GsiParser
{
    public static Cs2Payload? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var p = new Cs2Payload();

            if (root.TryGetProperty("auth", out var auth) && auth.ValueKind == JsonValueKind.Object)
                p.AuthToken = Str(auth, "token");

            if (root.TryGetProperty("provider", out var provider) && provider.ValueKind == JsonValueKind.Object)
                p.ProviderName = Str(provider, "name");

            if (root.TryGetProperty("map", out var map) && map.ValueKind == JsonValueKind.Object)
            {
                p.HasMap = true;
                p.MapName = Str(map, "name");
                p.MapMode = Str(map, "mode");
                p.Phase = Str(map, "phase");
                if (map.TryGetProperty("team_ct", out var ct) && ct.ValueKind == JsonValueKind.Object) p.CtScore = Int(ct, "score");
                if (map.TryGetProperty("team_t", out var t) && t.ValueKind == JsonValueKind.Object) p.TScore = Int(t, "score");
            }

            if (root.TryGetProperty("round", out var round) && round.ValueKind == JsonValueKind.Object)
                p.RoundPhase = Str(round, "phase");

            if (root.TryGetProperty("player", out var player) && player.ValueKind == JsonValueKind.Object)
            {
                p.HasPlayer = true;
                p.PlayerTeam = Str(player, "team");
                p.PlayerName = Str(player, "name");
                p.SteamId = Str(player, "steamid");
                if (player.TryGetProperty("match_stats", out var ms) && ms.ValueKind == JsonValueKind.Object)
                {
                    p.Kills = Int(ms, "kills");
                    p.Deaths = Int(ms, "deaths");
                    p.Assists = Int(ms, "assists");
                    p.Mvps = Int(ms, "mvps");
                    p.Score = Int(ms, "score");
                }
            }

            return p;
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

public sealed class DotaPayload
{
    public string AuthToken { get; set; } = string.Empty;
    public int? AppId { get; set; }
    public bool HasMap { get; set; }
    public string MapName { get; set; } = string.Empty;
    public string MatchId { get; set; } = string.Empty;
    public string GameState { get; set; } = string.Empty;
    public string WinTeam { get; set; } = string.Empty;
    public int? ClockTime { get; set; }
    public int? GameTime { get; set; }
    public int? RadiantScore { get; set; }
    public int? DireScore { get; set; }
    public bool HasPlayer { get; set; }
    public string PlayerName { get; set; } = string.Empty;
    public string SteamId { get; set; } = string.Empty;
    public string TeamName { get; set; } = string.Empty;
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public int? LastHits { get; set; }
    public int? Denies { get; set; }
    public int? Gpm { get; set; }
    public int? Xpm { get; set; }
    public int? HeroDamage { get; set; }
    public int? NetWorth { get; set; }
    public string HeroName { get; set; } = string.Empty;
    public int? HeroLevel { get; set; }
}

/// <summary>Parses the official Dota 2 Game State Integration JSON payload (player view).</summary>
public static class Dota2GsiParser
{
    public static DotaPayload? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var p = new DotaPayload();

            if (root.TryGetProperty("auth", out var auth) && auth.ValueKind == JsonValueKind.Object)
                p.AuthToken = Str(auth, "token");

            if (root.TryGetProperty("provider", out var provider) && provider.ValueKind == JsonValueKind.Object)
                p.AppId = Int(provider, "appid");

            if (root.TryGetProperty("map", out var map) && map.ValueKind == JsonValueKind.Object)
            {
                p.HasMap = true;
                p.MapName = Str(map, "name");
                p.MatchId = Str(map, "matchid");
                p.GameState = Str(map, "game_state");
                p.WinTeam = Str(map, "win_team");
                p.ClockTime = Int(map, "clock_time");
                p.GameTime = Int(map, "game_time");
                p.RadiantScore = Int(map, "radiant_score");
                p.DireScore = Int(map, "dire_score");
            }

            if (root.TryGetProperty("player", out var player) && player.ValueKind == JsonValueKind.Object)
            {
                // Normal (playing) payload: flat player object. Spectator payload nests player0 under team2/team3.
                JsonElement? src = null;
                if (player.TryGetProperty("steamid", out _) || player.TryGetProperty("kills", out _))
                {
                    src = player;
                }
                else
                {
                    foreach (var teamKey in new[] { "team2", "team3" })
                    {
                        if (!player.TryGetProperty(teamKey, out var teamObj) || teamObj.ValueKind != JsonValueKind.Object) continue;
                        foreach (var prop in teamObj.EnumerateObject())
                        {
                            if (prop.Value.ValueKind == JsonValueKind.Object)
                            {
                                src = prop.Value;
                                break;
                            }
                        }
                        if (src != null) break;
                    }
                }

                if (src != null)
                {
                    var pl = src.Value;
                    p.HasPlayer = true;
                    p.PlayerName = Str(pl, "name");
                    p.SteamId = Str(pl, "steamid");
                    p.TeamName = Str(pl, "team_name");
                    p.Kills = Int(pl, "kills");
                    p.Deaths = Int(pl, "deaths");
                    p.Assists = Int(pl, "assists");
                    p.LastHits = Int(pl, "last_hits");
                    p.Denies = Int(pl, "denies");
                    p.Gpm = Int(pl, "gpm");
                    p.Xpm = Int(pl, "xpm");
                    p.HeroDamage = Int(pl, "hero_damage");
                    p.NetWorth = Int(pl, "net_worth");
                }
            }

            if (root.TryGetProperty("hero", out var hero) && hero.ValueKind == JsonValueKind.Object)
            {
                p.HeroName = Str(hero, "name");
                p.HeroLevel = Int(hero, "level");
            }

            return p;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Turns "npc_dota_hero_queenofpain" into "Queenofpain" (display name only).</summary>
    public static string HeroDisplayName(string heroName)
    {
        if (string.IsNullOrWhiteSpace(heroName)) return string.Empty;
        var name = heroName.StartsWith("npc_dota_hero_", StringComparison.OrdinalIgnoreCase)
            ? heroName["npc_dota_hero_".Length..]
            : heroName;
        if (string.IsNullOrEmpty(name)) return string.Empty;
        return char.ToUpperInvariant(name[0]) + name[1..].Replace('_', ' ');
    }

    private static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? string.Empty : string.Empty;

    private static int? Int(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number)
            return el.TryGetInt32(out var i) ? i : (int)Math.Round(el.GetDouble());
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var s)) return s;
        return null;
    }
}
