using System.IO;
using System.Text;
using Nexus.App.Models;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ClipDataToolsTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dataDir;
    private readonly string _clipsDir;
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly ClipLibraryService _clips;

    public ClipDataToolsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-clip-data-tools-" + Guid.NewGuid().ToString("N"));
        _dataDir = Path.Combine(_dir, "data");
        _clipsDir = Path.Combine(_dir, "clips");
        Directory.CreateDirectory(_clipsDir);
        _db = new DatabaseService(_dataDir);
        _settings = new SettingsService(_db);
        _settings.Current.ClipFolders = new List<string> { _clipsDir };
        _settings.Save(_settings.Current);
        _clips = new ClipLibraryService(_db, _settings);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string WriteClipFile(string subfolder, string name, string content)
    {
        var folder = string.IsNullOrWhiteSpace(subfolder) ? _clipsDir : Path.Combine(_clipsDir, subfolder);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
        return path;
    }

    [Fact]
    public void Folder_Cover_Validates_Folder_Persists_And_Clears()
    {
        var path = WriteClipFile("Fortnite", "cover.mp4", "fortnite-cover-content");
        _clips.ScanAndRefresh(autoLink: false);
        var clip = _db.GetClips().Single(c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Fortnite", clip.FolderGroup);

        _clips.SetFolderCover("Fortnite", clip.Id);
        var covers = _clips.GetFolderCovers();
        Assert.Single(covers);
        Assert.Equal(clip.Id, covers["Fortnite"]);

        // Cover choice survives a fresh settings load from the database.
        var reloadedSettings = new SettingsService(new DatabaseService(_dataDir));
        Assert.Equal(clip.Id, reloadedSettings.Current.ClipFolderCovers["Fortnite"]);

        // Folder lookup is case-insensitive and does not create duplicate keys.
        _clips.SetFolderCover("fortnite", clip.Id);
        covers = _clips.GetFolderCovers();
        Assert.Single(covers);
        Assert.Equal(clip.Id, covers["Fortnite"]);

        Assert.Throws<InvalidOperationException>(() => _clips.SetFolderCover("Roblox", clip.Id));
        Assert.Throws<InvalidOperationException>(() => _clips.SetFolderCover("Fortnite", "missing-clip-id"));

        _clips.SetFolderCover("Fortnite", null);
        Assert.Empty(_clips.GetFolderCovers());

        // Empty folder names are ignored.
        _clips.SetFolderCover("   ", clip.Id);
        Assert.Empty(_clips.GetFolderCovers());
    }

    [Fact]
    public void Remove_From_Index_Deletes_Only_Index_Row_And_Scan_Skips_Excluded_Path()
    {
        var path = WriteClipFile("Fortnite", "hidden.mp4", "hidden-clip-content");
        _clips.ScanAndRefresh(autoLink: false);
        var clip = _db.GetClips().Single(c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase));
        _clips.SetFolderCover("Fortnite", clip.Id);

        Assert.True(_clips.RemoveClipFromIndex(clip.Id));
        Assert.True(File.Exists(path), "Removing a clip from the index must never delete the clip file.");
        Assert.DoesNotContain(_db.GetClips(), c => string.Equals(c.Id, clip.Id, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(path, _db.GetClipExclusions());
        Assert.Contains(_clips.GetHiddenClips(), c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(_clips.GetFolderCovers());
        Assert.False(_clips.RemoveClipFromIndex("does-not-exist"));

        // Rescans keep the removed copy out of the index, but the file stays on disk.
        _clips.ScanAndRefresh(autoLink: false);
        Assert.DoesNotContain(_db.GetClips(), c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(_clips.GetAllWithSuggestions());
        Assert.True(File.Exists(path));

        // The exclusion is stored in the database for later scans.
        var reopened = new DatabaseService(_dataDir);
        Assert.Contains(path, reopened.GetClipExclusions());

        Assert.Equal(1, _clips.RestoreHiddenClips());
        Assert.Empty(_clips.GetHiddenClips());
        Assert.Empty(_db.GetClipExclusions());

        _clips.ScanAndRefresh(autoLink: false);
        Assert.Contains(_db.GetClips(), c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Duplicate_Groups_List_Every_Copy_And_Choose_One_Primary()
    {
        var bytes = "same-duplicate-video-content";
        var pathA = WriteClipFile("Fortnite", "dup-a.mp4", bytes);
        var pathB = WriteClipFile("Roblox", "dup-b.mp4", bytes);
        WriteClipFile("Fortnite", "unique.mp4", "different-video-content");

        _clips.ScanAndRefresh(autoLink: false);
        var groups = _clips.GetDuplicateGroups();
        Assert.Single(groups);
        var group = groups[0];
        Assert.Equal(2, group.Copies.Count);
        Assert.Equal(2, group.Copies.Select(c => c.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(group.Copies, c => string.Equals(c.FilePath, pathA, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(group.Copies, c => string.Equals(c.FilePath, pathB, StringComparison.OrdinalIgnoreCase));

        var primary = group.Copies.Single(c => string.Equals(c.Id, group.PrimaryClipId, StringComparison.OrdinalIgnoreCase));
        var other = group.Copies.Single(c => !string.Equals(c.Id, group.PrimaryClipId, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, primary.DuplicateCount);
        Assert.Equal(primary.Id, other.DuplicateOfClipId);
        Assert.All(group.Copies, c => Assert.Contains("nexus-media.local/clip?id=", c.MediaUrl));
        Assert.Equal(group.PrimaryClipId, group.Copies[0].Id);

        // The normal library view still shows one clip for the duplicate group.
        Assert.Equal(2, _clips.GetAllWithSuggestions().Count);
    }
}
