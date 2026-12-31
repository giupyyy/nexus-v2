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

    /// <summary>Writes a GSI config file after the UI has asked the user. Returns the written path.</summary>
    public static string WriteCfgFile(string cfgFile, string content)
    {
        var dir = Path.GetDirectoryName(cfgFile);
        if (string.IsNullOrWhiteSpace(dir)) throw new InvalidOperationException("The config file path is not valid.");
        if (!Directory.Exists(dir)) throw new InvalidOperationException($"The folder does not exist: {dir}");
        File.WriteAllText(cfgFile, content, new UTF8Encoding(false));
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
}
