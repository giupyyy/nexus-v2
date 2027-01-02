using System.IO;
using System.Text.Json;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class SettingsService
{
    private const string SettingsKey = "app_settings_v1";
    private const string LegacyObsPasswordKey = "obs_ws_password_dpapi";
    private readonly DatabaseService _db;
    private readonly JsonSerializerOptions _jsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public AppSettings Current { get; private set; }

    public SettingsService(DatabaseService db)
    {
        _db = db;
        // Remove legacy OBS secret from previous versions (OBS integration removed completely).
        _db.DeleteSetting(LegacyObsPasswordKey);
        Current = Load();
    }

    /// <summary>Read the settings again from the database (for example after restoring a backup).</summary>
    public void Reload()
    {
        Current = Load();
    }

    private AppSettings BuildDefaults()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // Replays are optional. Use the Unreal replay folder only when it exists on this PC.
        var candidateReplays = Path.Combine(localAppData, "FortniteGame", "Saved", "Demos");
        var defaultReplayFolder = Directory.Exists(candidateReplays) ? candidateReplays : string.Empty;
        var defaultArchive = Path.Combine(_db.DataDirectory, "Replays");

        Directory.CreateDirectory(defaultArchive);

        return new AppSettings
        {
            ReplaySourceFolder = defaultReplayFolder,
            ArchiveFolder = defaultArchive,
            BackupFolder = string.Empty,
            AutoImportReplays = false,
            ReplayMirrorFolder = string.Empty,
            ReplayMirrorAutoSync = true,
            ArchiveGuardEnabled = true,
            ClipFolders = new List<string>(),
            ClipsEnabled = true,
            ClipAutoLink = true,
            ClipAutoMatchWindowMinutes = 15,
            ConfirmStopSession = true,
            DefaultGameMode = "Standard",
            TrackAllGamesWhenEnabled = false
        };
    }

    private AppSettings Load()
    {
        var raw = _db.GetSetting(SettingsKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            var defaults = BuildDefaults();
            Save(defaults);
            return defaults;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<AppSettings>(raw, _jsonOpts) ?? BuildDefaults();
            loaded.ClipFolders ??= new List<string>();
            loaded.ClipFolderCovers ??= new Dictionary<string, string>();
            loaded.SkippedUpdateVersion ??= string.Empty;
            loaded.BackupFolder ??= string.Empty;
            loaded.ReplayMirrorFolder ??= string.Empty;
            // Clips are always available; a folder must still be chosen before anything is scanned.
            loaded.ClipsEnabled = true;
            if (string.IsNullOrWhiteSpace(loaded.ArchiveFolder))
                loaded.ArchiveFolder = Path.Combine(_db.DataDirectory, "Replays");
            Directory.CreateDirectory(loaded.ArchiveFolder);
            loaded.ClipAutoMatchWindowMinutes = Math.Clamp(loaded.ClipAutoMatchWindowMinutes, 1, 180);
            return loaded;
        }
        catch
        {
            return BuildDefaults();
        }
    }

    public AppSettings Save(AppSettings settings)
    {
        settings.ClipFolders = (settings.ClipFolders ?? new List<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var cleanedCovers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in settings.ClipFolderCovers ?? new Dictionary<string, string>())
        {
            var folder = (pair.Key ?? string.Empty).Trim();
            var clip = (pair.Value ?? string.Empty).Trim();
            if (folder.Length > 0 && clip.Length > 0) cleanedCovers[folder] = clip;
        }
        settings.ClipFolderCovers = cleanedCovers;
        settings.ClipAutoMatchWindowMinutes = Math.Clamp(settings.ClipAutoMatchWindowMinutes, 1, 180);
        settings.BackupFolder = (settings.BackupFolder ?? string.Empty).Trim();
        settings.ReplayMirrorFolder = (settings.ReplayMirrorFolder ?? string.Empty).Trim();

        // Clips are always on. Without a valid folder the clip library stays empty.
        settings.ClipsEnabled = true;

        if (!string.IsNullOrWhiteSpace(settings.ArchiveFolder))
        {
            Directory.CreateDirectory(settings.ArchiveFolder);
        }

        _db.SetSetting(SettingsKey, JsonSerializer.Serialize(settings, _jsonOpts));
        Current = settings;
        return Current;
    }

    public bool HasValidClipFolders() =>
        Current.ClipFolders.Any(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f));
}
