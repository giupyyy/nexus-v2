using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Nexus.App.Models;

namespace Nexus.App.Services.Tracking;

/// <summary>Reads/saves per-game tracking configuration and handles the local GSI config files for CS2 and Dota 2.</summary>
public sealed class GameConfigService
{
    private readonly TrackingRepository _store;
    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public GameConfigService(TrackingRepository store)
    {
        _store = store;
    }

    public TrackingConfigRecord GetRecord(string game) => _store.GetConfig(game);

    public T GetTyped<T>(string game) where T : new()
    {
        var rec = _store.GetConfig(game);
        try
        {
            return JsonSerializer.Deserialize<T>(string.IsNullOrWhiteSpace(rec.ConfigJson) ? "{}" : rec.ConfigJson, JsonOpts) ?? new T();
        }
        catch
        {
            return new T();
        }
    }

    public string GetSecret(string game) => SecretProtector.Unprotect(_store.GetConfig(game).SecretProtected);

    public void Save(TrackingConfigRecord rec)
    {
        rec.UpdatedAtUtc = DateTime.UtcNow.ToString("O");
        _store.SaveConfig(rec);
    }

    // ---------- GSI config files (CS2 / Dota 2) ----------

    public static string Cs2CfgContent(string token, int port) => $$"""
        "NEXUS CS2 Integration"
        {
          "uri" "http://127.0.0.1:{{port}}"
          "timeout" "5.0"
          "buffer" "0.1"
          "throttle" "0.5"
          "heartbeat" "30.0"
          "auth"
          {
            "token" "{{token}}"
          }
          "data"
          {
            "provider" "1"
            "map" "1"
            "round" "1"
            "player_id" "1"
            "player_state" "1"
            "player_match_stats" "1"
          }
        }
        """;

    public static string Dota2CfgContent(string token, int port) => $$"""
        "NEXUS Dota 2 Integration"
        {
          "uri" "http://127.0.0.1:{{port}}/"
          "timeout" "5.0"
          "buffer" "0.1"
          "throttle" "0.5"
          "heartbeat" "30.0"
          "auth"
          {
            "token" "{{token}}"
          }
          "data"
          {
            "provider" "1"
            "map" "1"
            "player" "1"
            "hero" "1"
          }
        }
        """;

    public static string ResolveCs2CfgFile(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        input = input.Trim().TrimEnd('\\', '/');
        if (input.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)) return input;

        string[] rels = { "", "cfg", "csgo/cfg", "game/csgo/cfg", "Counter-Strike Global Offensive/game/csgo/cfg", "common/Counter-Strike Global Offensive/game/csgo/cfg" };
        foreach (var rel in rels)
        {
            var dir = rel.Length == 0 ? input : Path.Combine(input, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(dir)) continue;
            if (rel.Length == 0 && !dir.EndsWith("cfg", StringComparison.OrdinalIgnoreCase) && !File.Exists(Path.Combine(dir, "game.cfg"))) continue;
            return Path.Combine(dir, "gamestate_integration_nexus.cfg");
        }
        return Path.Combine(input, "gamestate_integration_nexus.cfg");
    }

    public static string ResolveDota2CfgFile(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        input = input.Trim().TrimEnd('\\', '/');
        if (input.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)) return input;

        string[] rels =
        {
            "game/dota/cfg/gamestate_integration",
            "dota 2 beta/game/dota/cfg/gamestate_integration",
            "common/dota 2 beta/game/dota/cfg/gamestate_integration",
            "game/dota/cfg",
            "dota 2 beta/game/dota/cfg",
            "common/dota 2 beta/game/dota/cfg"
        };
        foreach (var rel in rels)
        {
            var dir = Path.Combine(input, rel.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(dir)) return Path.Combine(dir, "gamestate_integration_nexus.cfg");
        }
        if (Directory.Exists(input))
        {
            var name = Path.GetFileName(input);
            if (string.Equals(name, "gamestate_integration", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "cfg", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(input, "gamestate_integration_nexus.cfg");
        }
        return Path.Combine(input, "gamestate_integration_nexus.cfg");
    }

    /// <summary>Writes a game config file after the UI has asked the user. Returns the written path.</summary>
    public static string WriteCfgFile(string cfgFile, string content)
    {
        var dir = Path.GetDirectoryName(cfgFile);
        if (string.IsNullOrWhiteSpace(dir)) throw new InvalidOperationException("The config file path is not valid.");
        if (!Directory.Exists(dir)) throw new InvalidOperationException($"The folder does not exist: {dir}");
        try
        {
            File.WriteAllText(cfgFile, content, new UTF8Encoding(false));
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Windows denied write access to {cfgFile}. Close the game and try again, or run NEXUS as administrator.");
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException($"Could not write {cfgFile}: {ex.Message} Close the game and try again.");
        }
        return cfgFile;
    }

    public static bool RemoveCfgFile(string cfgFile)
    {
        if (string.IsNullOrWhiteSpace(cfgFile)) return false;
        var resolved = Path.GetFullPath(cfgFile);
        if (!resolved.EndsWith("gamestate_integration_nexus.cfg", StringComparison.OrdinalIgnoreCase)) return false;
        if (!File.Exists(resolved)) return false;
        File.Delete(resolved);
        return true;
    }

    public static bool CfgFileExists(string cfgFile) =>
        !string.IsNullOrWhiteSpace(cfgFile) && File.Exists(cfgFile);

    // ---------- Game folder detection (Steam library folders) ----------

    public static List<string> GetSteamLibraries()
    {
        var libs = new List<string>();
        try
        {
            var steamPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                var normalized = steamPath.Replace('/', Path.DirectorySeparatorChar);
                if (!libs.Contains(normalized, StringComparer.OrdinalIgnoreCase)) libs.Add(normalized);
                var vdf = Path.Combine(normalized, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    var text = File.ReadAllText(vdf);
                    foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
                    {
                        var p = m.Groups[1].Value.Replace(@"\\", @"\").Replace('/', Path.DirectorySeparatorChar);
                        if (!string.IsNullOrWhiteSpace(p) && !libs.Contains(p, StringComparer.OrdinalIgnoreCase)) libs.Add(p);
                    }
                }
            }
        }
        catch { }
        try
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var defaultLib = Path.Combine(pf, "Steam");
            if (Directory.Exists(defaultLib) && !libs.Contains(defaultLib, StringComparer.OrdinalIgnoreCase)) libs.Add(defaultLib);
        }
        catch { }
        return libs;
    }

    public static string? DetectCs2CfgFile()
    {
        foreach (var lib in GetSteamLibraries())
        {
            var cfgDir = Path.Combine(lib, "steamapps", "common", "Counter-Strike Global Offensive", "game", "csgo", "cfg");
            if (Directory.Exists(cfgDir)) return Path.Combine(cfgDir, "gamestate_integration_nexus.cfg");
        }
        return null;
    }

    public static string? DetectDota2CfgFile()
    {
        foreach (var lib in GetSteamLibraries())
        {
            var dir = Path.Combine(lib, "steamapps", "common", "dota 2 beta", "game", "dota", "cfg", "gamestate_integration");
            if (Directory.Exists(dir)) return Path.Combine(dir, "gamestate_integration_nexus.cfg");
        }
        return null;
    }

    // ---------- Rocket League official Stats API (TAStatsAPI.ini / DefaultStatsAPI.ini) ----------

    public const string RlIniSection = "TAGame.MatchStatsExporter_TA";
    private static readonly (string Key, string Value)[] RlKeys =
    {
        ("PacketSendRate", "5"),
        ("Port", GameCatalog.RlStatsPort.ToString()),
        ("WebPort", "49124")
    };

    /// <summary>Ini text that turns on the local Stats API. Keeps other sections and keys intact.</summary>
    public static string MergeRlIni(string existing, bool enabled = true)
    {
        var lines = string.IsNullOrWhiteSpace(existing)
            ? new List<string>()
            : existing.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);

        int sectionStart = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Trim().Equals($"[{RlIniSection}]", StringComparison.OrdinalIgnoreCase)) { sectionStart = i; break; }
        }
        if (sectionStart < 0)
        {
            if (lines.Count > 0) lines.Add(string.Empty);
            lines.Add($"[{RlIniSection}]");
            foreach (var (key, value) in RlKeys) lines.Add($"{key}={(key == "PacketSendRate" && !enabled ? "0" : value)}");
            return string.Join("\r\n", lines) + "\r\n";
        }

        int sectionEnd = lines.Count;
        for (int i = sectionStart + 1; i < lines.Count; i++)
        {
            if (lines[i].TrimStart().StartsWith('[')) { sectionEnd = i; break; }
        }

        foreach (var (key, value) in RlKeys)
        {
            var newValue = key == "PacketSendRate" && !enabled ? "0" : value;
            bool found = false;
            for (int i = sectionStart + 1; i < sectionEnd; i++)
            {
                var line = lines[i];
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                if (!line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                lines[i] = $"{key}={newValue}";
                found = true;
                break;
            }
            if (!found)
            {
                lines.Insert(sectionEnd, $"{key}={newValue}");
                sectionEnd++;
            }
        }
        return string.Join("\r\n", lines) + "\r\n";
    }

    public static string ResolveRlIniFile(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        input = input.Trim().TrimEnd('\\', '/');
        if (input.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) return input;

        var sep = Path.DirectorySeparatorChar;
        var sub = input.Replace('/', sep).Replace('\\', sep);
        var candidates = new List<string>
        {
            Path.Combine(sub, "TAGame", "Config"),
            Path.Combine(sub, "Config"),
            sub
        };
        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir)) continue;
            var ta = Path.Combine(dir, "TAStatsAPI.ini");
            if (File.Exists(ta)) return ta;
            var def = Path.Combine(dir, "DefaultStatsAPI.ini");
            if (File.Exists(def)) return def;
            // Prefer the TAGame/Config folder when it exists; otherwise the first existing folder.
            if (dir == candidates[0] || string.Equals(Path.GetFileName(dir), "Config", StringComparison.OrdinalIgnoreCase))
                return ta;
            if (!Directory.Exists(candidates[0]) && !Directory.Exists(candidates[1])) return ta;
        }
        for (int i = 0; i < candidates.Count; i++)
            if (Directory.Exists(candidates[i])) return Path.Combine(candidates[i], "TAStatsAPI.ini");
        return Path.Combine(sub, "TAGame", "Config", "TAStatsAPI.ini");
    }

    public static string? DetectRlIniFile()
    {
        var roots = new List<string>();
        foreach (var lib in GetSteamLibraries())
            roots.Add(Path.Combine(lib, "steamapps", "common", "rocketleague"));
        try
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrWhiteSpace(pf)) roots.Add(Path.Combine(pf, "Epic Games", "rocketleague"));
            if (!string.IsNullOrWhiteSpace(pfx86)) roots.Add(Path.Combine(pfx86, "Epic Games", "rocketleague"));
        }
        catch { }
        foreach (var root in roots)
        {
            var cfgDir = Path.Combine(root, "TAGame", "Config");
            if (!Directory.Exists(cfgDir)) continue;
            return ResolveRlIniFile(root);
        }
        return null;
    }

    /// <summary>True when the ini exists and enables the Stats API on our local port.</summary>
    public static bool RlIniConfigured(string iniFile)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(iniFile) || !File.Exists(iniFile)) return false;
            bool inSection = false;
            bool hasPort = false;
            bool hasRate = false;
            foreach (var raw in File.ReadLines(iniFile))
            {
                var line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inSection = line[1..^1].Trim().Equals(RlIniSection, StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inSection) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var val = line[(eq + 1)..].Trim();
                if (key.Equals("Port", StringComparison.OrdinalIgnoreCase) && val == GameCatalog.RlStatsPort.ToString()) hasPort = true;
                if (key.Equals("PacketSendRate", StringComparison.OrdinalIgnoreCase) &&
                    double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rate) && rate > 0) hasRate = true;
            }
            return hasPort && hasRate;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Game root folder shown in the wizard when the user picks a path (for RL: the folder above TAGame).</summary>
    public static string RlFolderFromIni(string iniFile)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(iniFile)) return string.Empty;
            var dir = Path.GetDirectoryName(iniFile);
            if (string.IsNullOrWhiteSpace(dir)) return string.Empty;
            var name = Path.GetFileName(dir);
            if (name.Equals("Config", StringComparison.OrdinalIgnoreCase))
            {
                var tagame = Directory.GetParent(dir)?.FullName;
                if (!string.IsNullOrWhiteSpace(tagame) && Path.GetFileName(tagame).Equals("TAGame", StringComparison.OrdinalIgnoreCase))
                    return Directory.GetParent(tagame)?.FullName ?? tagame;
            }
            return dir;
        }
        catch { return string.Empty; }
    }
}
