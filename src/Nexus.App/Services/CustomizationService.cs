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
        File.Exists(settings.BackgroundImagePath) &&
        ImageExtensions.Contains(Path.GetExtension(settings.BackgroundImagePath));

    public string? GetBackgroundImagePath()
    {
        var current = Load();
        return HasValidBackgroundImage(current) ? current.BackgroundImagePath : null;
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

        var bgPath = (input.BackgroundImagePath ?? string.Empty).Trim();
        result.BackgroundImagePath = HasValidBackgroundImage(new CustomizationSettings { BackgroundImagePath = bgPath })
            ? bgPath
            : string.Empty;
        result.BackgroundDim = Math.Clamp(input.BackgroundDim, 0, 90);
        if (!string.IsNullOrEmpty(result.BackgroundImagePath))
        {
            // Readability guard: never allow a nearly transparent background image.
            result.BackgroundDim = Math.Max(result.BackgroundDim, 25);
        }
        result.BackgroundImageUrl = HasValidBackgroundImage(result) ? BackgroundImageUrl : string.Empty;

        result.SidebarCollapsed = input.SidebarCollapsed;

        // Legacy orders (before Info moved to the pinned footer and Compare existed) reset to the
        // default order. Otherwise keep the user's order and slot missing entries in at their natural place.
        var incomingOrder = input.SidebarOrder ?? new List<string>();
        var legacyOrder = incomingOrder.Count == 0
            || incomingOrder.Contains("info", StringComparer.OrdinalIgnoreCase)
            || !incomingOrder.Contains("compare", StringComparer.OrdinalIgnoreCase);
        var known = new HashSet<string>(CustomizationSettings.DefaultSidebarOrder, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        if (!legacyOrder)
        {
            foreach (var id in incomingOrder)
            {
                if (!string.IsNullOrWhiteSpace(id) && known.Contains(id) &&
                    !ordered.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    ordered.Add(id.ToLowerInvariant());
                }
            }
        }
        var defaults = CustomizationSettings.DefaultSidebarOrder;
        for (var idx = 0; idx < defaults.Length; idx++)
        {
            var id = defaults[idx];
            if (ordered.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
            var insertAt = ordered.Count;
            for (var j = idx + 1; j < defaults.Length; j++)
            {
                var pos = ordered.FindIndex(x => string.Equals(x, defaults[j], StringComparison.OrdinalIgnoreCase));
                if (pos >= 0) { insertAt = pos; break; }
            }
            ordered.Insert(insertAt, id);
        }
        result.SidebarOrder = ordered;

        // Settings can NEVER be hidden.
        result.HiddenNav = (input.HiddenNav ?? new List<string>())
            .Where(id => known.Contains(id ?? ""))
            .Select(id => id!.ToLowerInvariant())
            .Where(id => id != "settings")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Dashboard widgets: keep canonical set, apply user order/span/visibility.
        // Layouts saved before dashboard version 2 reset once to the multi-game defaults.
        result.DashboardVersion = 2;
        var useSavedLayout = input.DashboardVersion >= 2;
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
