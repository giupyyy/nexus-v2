using System.Text.Json;

namespace Nexus.App.Services.Tracking.Parsers;

public sealed class FortniteParseResult
{
    public bool Ok { get; set; }
    public string Mode { get; set; } = string.Empty;
    public string? Error { get; set; }
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public int? Damage { get; set; }
    public int? Placement { get; set; }
    public int? TotalPlayers { get; set; }
    public int? DurationSeconds { get; set; }
    public double? Accuracy { get; set; }
    public bool? Won { get; set; }
    public string PlayerName { get; set; } = string.Empty;
    public string Playlist { get; set; } = string.Empty;
}

/// <summary>Reads the JSON line printed by the replay worker process.</summary>
public static class FortniteResultParser
{
    public static FortniteParseResult? Parse(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        // The worker prints exactly one JSON line; take the last non-empty line that starts with '{'.
        var line = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("{", StringComparison.Ordinal));
        if (line == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            return new FortniteParseResult
            {
                Ok = Bool(r, "ok") ?? false,
                Mode = Str(r, "mode"),
                Error = Str(r, "error"),
                Kills = Int(r, "kills"),
                Deaths = Int(r, "deaths"),
                Assists = Int(r, "assists"),
                Damage = Int(r, "damage"),
                Placement = Int(r, "placement"),
                TotalPlayers = Int(r, "totalPlayers"),
                DurationSeconds = Int(r, "durationSeconds"),
                Accuracy = Dbl(r, "accuracy"),
                Won = Bool(r, "won"),
                PlayerName = Str(r, "playerName"),
                Playlist = Str(r, "playlist")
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
        return el.TryGetInt32(out var i) ? i : (int)Math.Round(el.GetDouble());
    }

    private static double? Dbl(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number) return null;
        return el.GetDouble();
    }

    private static bool? Bool(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.True) return true;
        if (el.ValueKind == JsonValueKind.False) return false;
        return null;
    }
}
