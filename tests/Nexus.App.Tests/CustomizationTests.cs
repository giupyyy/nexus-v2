using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class CustomizationTests
{
    [Fact]
    public void Background_Url_Changes_With_Path_And_Is_Stable_For_Same_Path()
    {
        var a1 = CustomizationService.BackgroundImageUrlFor(@"C:\wallpapers\dusk.svg");
        var a2 = CustomizationService.BackgroundImageUrlFor(@"C:\wallpapers\dusk.svg");
        var b = CustomizationService.BackgroundImageUrlFor(@"C:\wallpapers\aurora.svg");

        Assert.StartsWith("https://nexus-media.local/bg?v=", a1);
        Assert.Equal(a1, a2);
        Assert.NotEqual(a1, b);
        Assert.Equal(string.Empty, CustomizationService.BackgroundImageUrlFor(""));
    }

    [Fact]
    public void Background_Url_Uses_Lowercase_Base36_Hash()
    {
        // Same algorithm as backgroundImageUrlFor() in customization.js.
        var url = CustomizationService.BackgroundImageUrlFor("dusk");
        Assert.Equal("https://nexus-media.local/bg?v=yis758", url);
    }

    [Fact]
    public void Resolve_Background_Path_Accepts_Only_Real_Image_Files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexus-cust-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var png = Path.Combine(dir, "photo.png");
            File.WriteAllBytes(png, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            var txt = Path.Combine(dir, "notes.txt");
            File.WriteAllText(txt, "not an image");

            Assert.Equal(png, CustomizationService.ResolveBackgroundImagePath(png));
            Assert.Equal(string.Empty, CustomizationService.ResolveBackgroundImagePath(txt));
            Assert.Equal(string.Empty, CustomizationService.ResolveBackgroundImagePath(Path.Combine(dir, "missing.png")));
            Assert.Equal(string.Empty, CustomizationService.ResolveBackgroundImagePath("wallpaper:../../secret.svg"));
            Assert.Equal(string.Empty, CustomizationService.ResolveBackgroundImagePath(""));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Bundled_Wallpaper_Is_Found_By_Token_And_By_Old_Installed_Path()
    {
        var baseDir = AppContext.BaseDirectory;
        var wpDir = Path.Combine(baseDir, "wwwroot", "assets", "wallpapers");
        var madeDir = !Directory.Exists(wpDir);
        Directory.CreateDirectory(wpDir);
        var file = Path.Combine(wpDir, "dusk.svg");
        var madeFile = !File.Exists(file);
        if (madeFile) File.WriteAllText(file, "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        try
        {
            Assert.Equal(file, CustomizationService.ResolveBackgroundImagePath("wallpaper:dusk"));
            Assert.Equal(file, CustomizationService.ResolveBackgroundImagePath(@"C:\OldInstall\NEXUS\wwwroot\assets\wallpapers\dusk.svg"));
        }
        finally
        {
            if (madeFile) { try { File.Delete(file); } catch { } }
            if (madeDir) { try { Directory.Delete(Path.Combine(baseDir, "wwwroot"), true); } catch { } }
        }
    }
}
