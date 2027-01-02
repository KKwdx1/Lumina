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

    [Fact]
    public async Task LoadFromPathAsync_FirstFrameFirst_SelectsTargetOnceAndPopulatesSortedList()
    {
        CreateFile("img10.jpg");
        var img2 = CreateFile("img2.jpg");
        CreateFile("img1.jpg");

        using var nav = new FolderNavigator();
        var changedItems = new List<string?>();
        nav.CurrentItemChanged += item => changedItems.Add(item?.FileName);

        bool loaded = await nav.LoadFromPathAsync(img2, SortMode.NaturalName);

        Assert.True(loaded);
        Assert.Equal(3, nav.Count);
        Assert.Equal(["img1.jpg", "img2.jpg", "img10.jpg"], nav.Items.Select(x => x.FileName).ToArray());
        Assert.Equal(1, nav.CurrentIndex);
        Assert.Equal("img2.jpg", nav.CurrentItem?.FileName);
        Assert.Single(changedItems);
        Assert.Equal("img2.jpg", changedItems[0]);
    }

    [Fact]
    public void GetPreloadNeighbors_DirectionAware_PrioritizesTravelDirection()
    {
        var f1 = CreateFile("1.jpg");
        CreateFile("2.jpg");
        CreateFile("3.jpg");
        CreateFile("4.jpg");
        CreateFile("5.jpg");

        using var nav = new FolderNavigator();
        nav.LoadFromPath(f1, SortMode.NaturalName);

        // Move forward to 2.jpg then 3.jpg (direction = +1)
        nav.MoveNext();
        nav.MoveNext();
        var forwardNeighbors = nav.GetPreloadNeighbors(radius: 2);
        Assert.Equal(["4.jpg", "5.jpg", "2.jpg"], forwardNeighbors.Select(x => x.FileName).ToArray());

        // Move backward to 2.jpg (direction = -1)
        nav.MovePrevious();
        var backwardNeighbors = nav.GetPreloadNeighbors(radius: 2);
        Assert.Equal(["1.jpg", "5.jpg", "3.jpg"], backwardNeighbors.Select(x => x.FileName).ToArray());
    }

    [Fact]
    public void BatchObservableCollection_ReplaceAll_EmitsSingleResetNotification()
    {
        var batch = new BatchObservableCollection<int>();
        var actions = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        batch.CollectionChanged += (_, e) => actions.Add(e.Action);

        batch.ReplaceAll([1, 2, 3, 4, 5]);

        Assert.Equal([1, 2, 3, 4, 5], batch.ToArray());
        Assert.Single(actions);
        Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, actions[0]);
    }

    [Fact]
    public async Task LoadFromPathAsync_SetSortModeDuringScan_AppliesLatestSortMode()
    {
        string target = "";
        for (int i = 0; i < 400; i++)
        {
            string p = CreateFile($"img_{i:D4}.jpg");
            if (i == 0) target = p;
        }

        using var nav = new FolderNavigator();
        var loadTask = nav.LoadFromPathAsync(target, SortMode.FileSizeDesc);
        nav.SetSortMode(SortMode.NaturalName);

        bool loaded = await loadTask;

        Assert.True(loaded);
        Assert.Equal(SortMode.NaturalName, nav.SortMode);
        Assert.Equal("img_0000.jpg", nav.Items[0].FileName);
        Assert.Equal("img_0399.jpg", nav.Items[^1].FileName);
    }

    [Fact]
    public async Task RefreshFromWatcherAsync_DiscardsStaleResultAfterSetSortMode()
    {
        string first = "";
        for (int i = 0; i < 200; i++)
        {
            string p = CreateFile($"w_{i:D4}.jpg");
            if (i == 0) first = p;
        }

        using var nav = new FolderNavigator();
        Assert.True(nav.LoadFromPath(first, SortMode.NaturalName));

        var refreshMethod = typeof(FolderNavigator).GetMethod(
            "RefreshFromWatcherAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(refreshMethod);

        var refreshTask = (Task)refreshMethod!.Invoke(nav, null)!;
        nav.SetSortMode(SortMode.Random);
        var expectedOrder = nav.Items.Select(x => x.FileName).ToArray();

        await refreshTask;

        Assert.Equal(SortMode.Random, nav.SortMode);
        Assert.Equal(expectedOrder, nav.Items.Select(x => x.FileName).ToArray());
    }
}
