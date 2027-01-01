using System.Text;
using System.Text.Json;

namespace Nexus.App.Services.Tracking.Parsers;

public sealed record RlEvent(string EventName, JsonElement Data);

/// <summary>
/// Parser helpers for the official Rocket League Stats API (local TCP socket, port 49123).
/// The game streams concatenated JSON objects with no delimiter. "Data" arrives as a JSON-encoded
/// string on current builds and as a nested object in the published examples; both are accepted.
/// </summary>
public static class RlStatsParser
{
    /// <summary>Removes and returns every complete top-level JSON object from the buffer.</summary>
    public static List<string> DrainObjects(StringBuilder buffer, int maxObjects = 500)
    {
        var result = new List<string>();
        while (result.Count < maxObjects)
        {
            var text = buffer.ToString();
            int start = text.IndexOf('{');
            if (start < 0)
            {
                buffer.Clear();
                break;
            }
            if (start > 0) buffer.Remove(0, start);
            text = buffer.ToString();
            int end = FindObjectEnd(text);
            if (end < 0) break;
            result.Add(text[..(end + 1)]);
            buffer.Remove(0, end + 1);
        }
        // Guard against runaway garbage in the stream.
        if (buffer.Length > 8 * 1024 * 1024) buffer.Clear();
        return result;
    }

    /// <summary>Returns the index of the closing brace of the first object, or -1 when it is incomplete.</summary>
    public static int FindObjectEnd(string text)
    {
        int depth = 0;
        bool inString = false;
        bool escape = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') { inString = true; continue; }
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    /// <summary>Decodes one envelope { "Event": "...", "Data": object | string }. Returns null on garbage.</summary>
    public static RlEvent? ParseEvent(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("Event", out var ev) || ev.ValueKind != JsonValueKind.String) return null;
            var name = ev.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name)) return null;

            JsonElement data = default;
            if (root.TryGetProperty("Data", out var d))
            {
                if (d.ValueKind == JsonValueKind.String)
                {
                    var inner = d.GetString();
                    if (string.IsNullOrWhiteSpace(inner))
                    {
                        using var empty = JsonDocument.Parse("{}");
                        data = empty.RootElement.Clone();
                    }
                    else
                    {
                        using var innerDoc = JsonDocument.Parse(inner);
                        data = innerDoc.RootElement.Clone();
                    }
                }
                else if (d.ValueKind == JsonValueKind.Object)
                {
                    data = d.Clone();
                }
            }
            if (data.ValueKind == JsonValueKind.Object) return new RlEvent(name, data);

            using var fallback = JsonDocument.Parse("{}");
            return new RlEvent(name, fallback.RootElement.Clone());
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Human name for the documented Rocket League playlist ids. Unknown ids stay "Playlist N".</summary>
    public static string PlaylistName(int playlistId) => playlistId switch
    {
        1 => "Duel 1v1",
        2 => "Doubles 2v2",
        3 => "Standard 3v3",
        4 => "Chaos 4v4",
        6 => "Private Match",
        10 => "Ranked Duel 1v1",
        11 => "Ranked Doubles 2v2",
        12 => "Ranked Standard 3v3",
        13 => "Rumble",
        27 => "Hoops",
        28 => "DropShot",
        29 => "Snow Day",
        _ => playlistId > 0 ? $"Playlist {playlistId}" : string.Empty
    };

    /// <summary>Turns an arena asset name (e.g. "Stadium_P", "Park_Night_P") into a readable map name.</summary>
    public static string ArenaName(string? arena)
    {
        var s = (arena ?? string.Empty).Trim();
        if (s.Length == 0) return string.Empty;
        if (s.EndsWith("_P", StringComparison.OrdinalIgnoreCase)) s = s[..^2];
        var sb = new StringBuilder(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '_') { sb.Append(' '); continue; }
            if (i > 0 && char.IsUpper(c) && char.IsLower(s[i - 1]) && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }
}
