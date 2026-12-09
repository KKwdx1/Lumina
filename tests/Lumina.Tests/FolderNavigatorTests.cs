using System.IO;
using Lumina.Models;
using Lumina.Services;
using Xunit;

namespace Lumina.Tests;

public class FolderNavigatorTests : IDisposable
{
    private readonly string _tempDir;

    public FolderNavigatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LuminaTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }

    private string CreateFile(string name, int sizeBytes = 10, DateTime? lastWriteUtc = null)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, new byte[sizeBytes]);
        if (lastWriteUtc.HasValue)
            File.SetLastWriteTimeUtc(path, lastWriteUtc.Value);
        return path;
    }

    [Fact]
    public void LoadFromPath_NaturalSortsAndSelectsTargetFile()
    {
        CreateFile("img10.jpg");
        var img2 = CreateFile("img2.jpg");
        CreateFile("img1.jpg");
        CreateFile("ignored.mp3");

        using var nav = new FolderNavigator();
        bool loaded = nav.LoadFromPath(img2, SortMode.NaturalName);

        Assert.True(loaded);
        Assert.Equal(3, nav.Count);
        Assert.Equal(["img1.jpg", "img2.jpg", "img10.jpg"], nav.Items.Select(x => x.FileName).ToArray());
        Assert.Equal(1, nav.CurrentIndex);
        Assert.Equal("img2.jpg", nav.CurrentItem?.FileName);
    }

    [Fact]
    public void MoveNextAndMovePrevious_WrapAroundWithNotifications()
    {
        var f1 = CreateFile("a.jpg");
        CreateFile("b.jpg");

        using var nav = new FolderNavigator();
        var wraps = new List<string>();
        nav.WrapNotification += msg => wraps.Add(msg);
        nav.LoadFromPath(f1, SortMode.NaturalName);

        Assert.Equal("b.jpg", nav.MoveNext()?.FileName);
        Assert.Empty(wraps);

        Assert.Equal("a.jpg", nav.MoveNext()?.FileName);
        Assert.Single(wraps);

        Assert.Equal("b.jpg", nav.MovePrevious()?.FileName);
        Assert.Equal(2, wraps.Count);
    }

    [Fact]
    public void SetSortMode_FileSizeDesc_PreservesSelectedItem()
    {
        var small = CreateFile("small.jpg", 10);
        CreateFile("large.jpg", 500);
        CreateFile("mid.jpg", 100);

        using var nav = new FolderNavigator();
        nav.LoadFromPath(small, SortMode.NaturalName);
        nav.SetSortMode(SortMode.FileSizeDesc);

        Assert.Equal(["large.jpg", "mid.jpg", "small.jpg"], nav.Items.Select(x => x.FileName).ToArray());
        Assert.Equal("small.jpg", nav.CurrentItem?.FileName);
        Assert.Equal(2, nav.CurrentIndex);
    }

    [Fact]
    public void RemoveCurrentAndAdvance_HandlesMiddleLastAndEmpty()
    {
        var f1 = CreateFile("1.jpg");
        CreateFile("2.jpg");
        CreateFile("3.jpg");

        using var nav = new FolderNavigator();
        nav.LoadFromPath(f1, SortMode.NaturalName);
        nav.SelectIndex(1); // 2.jpg

        var afterMiddle = nav.RemoveCurrentAndAdvance();
        Assert.Equal("3.jpg", afterMiddle?.FileName);

        var afterLast = nav.RemoveCurrentAndAdvance();
        Assert.Equal("1.jpg", afterLast?.FileName);

        var afterEmpty = nav.RemoveCurrentAndAdvance();
        Assert.Null(afterEmpty);
        Assert.Equal(-1, nav.CurrentIndex);
    }

    [Fact]
    public void GetPreloadNeighbors_ReturnsOnlyImagesWithinRadius()
    {
        var f1 = CreateFile("1.jpg");
        CreateFile("2.mp4");
        CreateFile("3.png");
        CreateFile("4.jpg");

        using var nav = new FolderNavigator();
        nav.LoadFromPath(f1, SortMode.NaturalName);

        var neighbors = nav.GetPreloadNeighbors(radius: 1);
        Assert.Single(neighbors);
        Assert.Equal("4.jpg", neighbors[0].FileName);
    }
}
