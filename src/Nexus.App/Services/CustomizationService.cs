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
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"
    };
    private static readonly HashSet<string> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        "obsidian", "arctic", "crimson", "violet", "emerald", "daylight", "custom"
    };
    private static readonly HashSet<string> DensityValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "compact", "comfortable", "spacious"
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
        result.BackgroundColor = ValidHex(input.BackgroundColor, result.BackgroundColor);
        result.CardColor = ValidHex(input.CardColor, result.CardColor);
        result.FontScale = Math.Round(Math.Clamp(input.FontScale, 0.85, 1.30), 2);
        result.Density = DensityValues.Contains(input.Density ?? "") ? input.Density!.ToLowerInvariant() : "comfortable";
        result.CornerRadius = Math.Clamp(input.CornerRadius, 0, 22);
        result.Transparency = Math.Clamp(input.Transparency, 0, 35);
        result.Animations = input.Animations;
        result.BackgroundBlur = Math.Clamp(input.BackgroundBlur, 0, 24);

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

        // Sidebar order: canonical defaults first, then any valid extras, deduplicated.
        var known = new HashSet<string>(CustomizationSettings.DefaultSidebarOrder, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        foreach (var id in input.SidebarOrder ?? new List<string>())
        {
            if (!string.IsNullOrWhiteSpace(id) && known.Contains(id) &&
                !ordered.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                ordered.Add(id.ToLowerInvariant());
            }
        }
        foreach (var id in CustomizationSettings.DefaultSidebarOrder)
        {
            if (!ordered.Contains(id, StringComparer.OrdinalIgnoreCase)) ordered.Add(id);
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
        var widgetMap = (input.DashboardWidgets ?? new List<WidgetLayout>())
            .Where(w => w != null && !string.IsNullOrWhiteSpace(w.Id))
            .GroupBy(w => w.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        result.DashboardWidgets = CustomizationSettings.DefaultWidgets
            .Select((w, idx) =>
            {
                var user = widgetMap.GetValueOrDefault(w.Id);
                return new WidgetLayout
                {
                    Id = w.Id,
                    Visible = user?.Visible ?? true,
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
            DisplayName = Trim(input.DisplayName, 48),
            Tagline = Trim(input.Tagline, 90),
            Bio = Trim(input.Bio, 600),
            DiscordUrl = CleanUrl(input.DiscordUrl) ?? ProfileInfo.CreateDefault().DiscordUrl,
            GitHubUrl = CleanUrl(input.GitHubUrl) ?? ProfileInfo.CreateDefault().GitHubUrl,
            Links = (input.Links ?? new List<ProfileLink>())
                .Where(l => l != null)
                .Take(12)
                .Select(l => new ProfileLink
                {
                    Label = Trim(l.Label, 40),
                    Url = CleanUrl(l.Url) ?? string.Empty
                })
                .Where(l => !string.IsNullOrEmpty(l.Label) && !string.IsNullOrEmpty(l.Url))
                .ToList()
        };
    }

    public static string? CleanUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var value = raw.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrWhiteSpace(uri.Host)) return null;
        return uri.ToString();
    }

    private static string ValidHex(string? value, string fallback) =>
        !string.IsNullOrWhiteSpace(value) && HexColor.IsMatch(value.Trim())
            ? value.Trim().ToUpperInvariant()
            : fallback;

    private static string Trim(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim()[..Math.Min(value.Trim().Length, max)];
}
