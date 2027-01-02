using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class CustomizationService
{
    private const string CustomizationKey = "app_customization_v1";
    private const string ProfileKey = "app_profile_v1";
    private static readonly Regex HexColor = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".svg"
    };
    private static readonly HashSet<string> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        "obsidian", "arctic", "crimson", "violet", "emerald", "daylight", "custom"
    };
    private static readonly HashSet<string> DensityValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "compact", "comfortable", "spacious"
    };
    private static readonly HashSet<string> FontPairings = new(StringComparer.OrdinalIgnoreCase)
    {
        "modern", "tactical", "technical"
    };
    private static readonly HashSet<string> BackgroundPatterns = new(StringComparer.OrdinalIgnoreCase)
    {
        "aurora", "none", "grid", "dots", "diagonal"
    };

    public const string BackgroundImageUrl = "https://nexus-media.local/bg";
    private static readonly Regex WallpaperFilePattern = new("^[a-z0-9-]+\\.svg$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static string WallpapersDirectory =>
        Path.Combine(AppContext.BaseDirectory, "wwwroot", "assets", "wallpapers");

    /// <summary>
    /// Cache-safe URL for one background image. A different path gives a different URL, so the
    /// WebView always loads the newly chosen image instead of reusing the old one.
    /// </summary>
    public static string BackgroundImageUrlFor(string? path)
    {
        var clean = (path ?? string.Empty).Trim();
        if (clean.Length == 0) return string.Empty;
        uint hash = 5381;
        foreach (var ch in clean) hash = unchecked((uint)((int)(hash * 33) ^ ch));
        return $"{BackgroundImageUrl}?v={ToBase36(hash)}";
    }

    private static string ToBase36(uint value)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (value == 0) return "0";
        var chars = new Stack<char>();
        while (value > 0)
        {
            chars.Push(digits[(int)(value % 36)]);
            value /= 36;
        }
        return new string(chars.ToArray());
    }

    /// <summary>
    /// Turns a saved background value into a real image file path, or empty when unusable.
    /// Bundled wallpapers are found again if the app folder moved after an update.
    /// </summary>
    public static string ResolveBackgroundImagePath(string? raw)
    {
        var path = (raw ?? string.Empty).Trim();
        if (path.Length == 0) return string.Empty;

        if (path.StartsWith("wallpaper:", StringComparison.OrdinalIgnoreCase))
        {
            var id = path["wallpaper:".Length..].Trim().ToLowerInvariant();
            if (id.EndsWith(".svg", StringComparison.Ordinal)) id = id[..^4];
            if (id.Length == 0 || !Regex.IsMatch(id, "^[a-z0-9-]+$")) return string.Empty;
            var bundledById = Path.Combine(WallpapersDirectory, id + ".svg");
            return File.Exists(bundledById) ? bundledById : string.Empty;
        }

        if (File.Exists(path) && ImageExtensions.Contains(Path.GetExtension(path)))
            return path;

        // Bundled gallery wallpaper saved with an older install folder.
        var fileName = Path.GetFileName(path);
        if (WallpaperFilePattern.IsMatch(fileName))
        {
            var bundled = Path.Combine(WallpapersDirectory, fileName);
            if (File.Exists(bundled)) return bundled;
        }
        return string.Empty;
    }

    private readonly DatabaseService _db;
    private readonly JsonSerializerOptions _jsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public CustomizationService(DatabaseService db)
    {
        _db = db;
    }

    public CustomizationSettings Load()
    {
        var raw = _db.GetSetting(CustomizationKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            var defaults = CustomizationSettings.CreateDefault();
            Save(defaults);
            return defaults;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<CustomizationSettings>(raw, _jsonOpts)
                         ?? CustomizationSettings.CreateDefault();
            return Sanitize(loaded);
        }
        catch
        {
            return Sanitize(CustomizationSettings.CreateDefault());
        }
    }

    public CustomizationSettings Save(CustomizationSettings input)
    {
        var clean = Sanitize(input);
        _db.SetSetting(CustomizationKey, JsonSerializer.Serialize(clean, _jsonOpts));
        return clean;
    }

    public CustomizationSettings Reset() =>
        Save(CustomizationSettings.CreateDefault());

    public CustomizationSettings Import(string json)
    {
        var parsed = JsonSerializer.Deserialize<CustomizationSettings>(json, _jsonOpts)
                     ?? throw new InvalidOperationException("Customization file is empty or invalid.");
        return Save(parsed);
    }

    public string Export() =>
        JsonSerializer.Serialize(Load(), new JsonSerializerOptions(_jsonOpts) { WriteIndented = true });

    public ProfileInfo LoadProfile()
    {
        var raw = _db.GetSetting(ProfileKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            var defaults = ProfileInfo.CreateDefault();
            SaveProfile(defaults);
            return defaults;
        }

        try
        {
            return SanitizeProfile(JsonSerializer.Deserialize<ProfileInfo>(raw, _jsonOpts)
                                   ?? ProfileInfo.CreateDefault());
        }
        catch
        {
            return ProfileInfo.CreateDefault();
        }
    }

    public ProfileInfo SaveProfile(ProfileInfo input)
    {
        var clean = SanitizeProfile(input);
        _db.SetSetting(ProfileKey, JsonSerializer.Serialize(clean, _jsonOpts));
        return clean;
    }

    public bool HasValidBackgroundImage(CustomizationSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.BackgroundImagePath) &&
        ResolveBackgroundImagePath(settings.BackgroundImagePath).Length > 0;

    public string? GetBackgroundImagePath()
    {
        var current = Load();
        var resolved = ResolveBackgroundImagePath(current.BackgroundImagePath);
        return resolved.Length > 0 ? resolved : null;
    }

    public CustomizationSettings Sanitize(CustomizationSettings input)
    {
        var result = CustomizationSettings.CreateDefault();

        result.Preset = Presets.Contains(input.Preset ?? "") ? input.Preset! : "custom";
        result.AccentColor = ValidHex(input.AccentColor, result.AccentColor);
        result.Accent2Color = ValidHex(input.Accent2Color, result.Accent2Color);
        result.BackgroundColor = ValidHex(input.BackgroundColor, result.BackgroundColor);
        result.CardColor = ValidHex(input.CardColor, result.CardColor);
        result.FontPairing = FontPairings.Contains(input.FontPairing ?? "") ? input.FontPairing!.ToLowerInvariant() : "modern";
        result.BackgroundPattern = BackgroundPatterns.Contains(input.BackgroundPattern ?? "") ? input.BackgroundPattern!.ToLowerInvariant() : "aurora";
        result.Glow = input.Glow;
        result.FontScale = Math.Round(Math.Clamp(input.FontScale, 0.85, 1.30), 2);
        result.Density = DensityValues.Contains(input.Density ?? "") ? input.Density!.ToLowerInvariant() : "comfortable";
        result.CornerRadius = Math.Clamp(input.CornerRadius, 0, 22);
        result.Transparency = Math.Clamp(input.Transparency, 0, 35);
        result.Animations = input.Animations;
        result.AnimTransitions = input.AnimTransitions;
        result.AnimHover = input.AnimHover;
        result.AnimPulse = input.AnimPulse;
        result.AnimBackground = input.AnimBackground;
        result.PauseWhenUnfocused = input.PauseWhenUnfocused;
        result.BackgroundBlur = Math.Clamp(input.BackgroundBlur, 0, 24);
        result.AdaptiveBackground = input.AdaptiveBackground;

        var bgPath = ResolveBackgroundImagePath(input.BackgroundImagePath);
        result.BackgroundImagePath = bgPath;
        result.BackgroundDim = Math.Clamp(input.BackgroundDim, 0, 90);
        if (!string.IsNullOrEmpty(result.BackgroundImagePath))
        {
            // Readability guard: never allow a nearly transparent background image.
            result.BackgroundDim = Math.Max(result.BackgroundDim, 25);
        }
        result.BackgroundImageUrl = BackgroundImageUrlFor(result.BackgroundImagePath);

        // Dashboard widgets: keep canonical set, apply user order/span/visibility.
        // Layouts saved before dashboard version 3 reset once to the current defaults (adds Career & Goals).
        result.DashboardVersion = 3;
        var useSavedLayout = input.DashboardVersion >= 3;
        var widgetMap = useSavedLayout
            ? (input.DashboardWidgets ?? new List<WidgetLayout>())
                .Where(w => w != null && !string.IsNullOrWhiteSpace(w.Id))
                .GroupBy(w => w.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, WidgetLayout>(StringComparer.OrdinalIgnoreCase);

        result.DashboardWidgets = CustomizationSettings.DefaultWidgets
            .Select((w, idx) =>
            {
                var user = useSavedLayout ? widgetMap.GetValueOrDefault(w.Id) : null;
                return new WidgetLayout
                {
                    Id = w.Id,
                    Visible = user?.Visible ?? w.Visible,
                    Span = Math.Clamp(user?.Span ?? w.Span, 1, 2),
                    Order = user?.Order ?? idx
                };
            })
            .OrderBy(w => w.Order)
            .ToList();

        return result;
    }

    private static ProfileInfo SanitizeProfile(ProfileInfo input)
    {
        return new ProfileInfo
        {
            DisplayName = Trim(input.DisplayName, 32),
            AvatarDataUrl = CleanAvatarDataUrl(input.AvatarDataUrl)
        };
    }

    private static string CleanAvatarDataUrl(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.Length == 0 || value.Length > 700_000) return string.Empty;
        var comma = value.IndexOf(',');
        if (comma < 0) return string.Empty;
        var header = value[..comma].ToLowerInvariant();
        if (header != "data:image/png;base64" && header != "data:image/jpeg;base64" && header != "data:image/webp;base64")
            return string.Empty;
        var payload = value[(comma + 1)..];
        if (payload.Length == 0 || payload.Length % 4 != 0) return string.Empty;
        foreach (var ch in payload)
        {
            if (!(char.IsLetterOrDigit(ch) || ch == '+' || ch == '/' || ch == '=')) return string.Empty;
        }
        return header + "," + payload;
    }

    private static string ValidHex(string? value, string fallback) =>
        !string.IsNullOrWhiteSpace(value) && HexColor.IsMatch(value.Trim())
            ? value.Trim().ToUpperInvariant()
            : fallback;

    private static string Trim(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim()[..Math.Min(value.Trim().Length, max)];
}
