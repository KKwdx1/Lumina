using System.Windows;
using System.Windows.Controls;
using Lumina.Models;
using Lumina.Services;
using Lumina.Views.Contracts;

namespace Lumina.Controllers;

public sealed class ContextMenuBuilder
{
    private readonly AppSettings _settings;
    private readonly FolderNavigator _navigator;
    private readonly PlaybackCoordinator _playback;
    private readonly IHudHostActions _host;
    private readonly Func<IHudStateView?> _getHud;
    private readonly Action<string> _openInNewWindow;
    private readonly Action<string> _revealInExplorer;
    private readonly Action _copyCurrentImage;

    public ContextMenuBuilder(
        AppSettings settings,
        FolderNavigator navigator,
        PlaybackCoordinator playback,
        IHudHostActions host,
        Func<IHudStateView?> getHud,
        Action<string> openInNewWindow,
        Action<string> revealInExplorer,
        Action copyCurrentImage)
    {
        _settings = settings;
        _navigator = navigator;
        _playback = playback;
        _host = host;
        _getHud = getHud;
        _openInNewWindow = openInNewWindow;
        _revealInExplorer = revealInExplorer;
        _copyCurrentImage = copyCurrentImage;
    }

    public void ShowMediaMenu(UIElement placementTarget)
    {
        var item = _host.CurrentMediaItem;
        if (item is null) return;

        var menu = new ContextMenu();

        var newWin = new MenuItem { Header = "在新視窗開啟此檔案" };
        newWin.Click += (_, _) => _openInNewWindow(item.FullPath);
        menu.Items.Add(newWin);

        var reveal = new MenuItem { Header = "在檔案總管中顯示", InputGestureText = "Ctrl+Shift+O" };
        reveal.Click += (_, _) => _revealInExplorer(item.FullPath);
        menu.Items.Add(reveal);

        menu.Items.Add(new Separator());

        if (item.IsVideo)
        {
            var mp3 = new MenuItem { Header = $"轉成 MP3（{_settings.Mp3BitrateKbps} kbps）" };
            mp3.Click += (_, _) => _host.ConvertCurrentVideoToMp3();
            menu.Items.Add(mp3);
        }
        else
        {
            var copy = new MenuItem { Header = "複製圖片到剪貼簿", InputGestureText = "Ctrl+C" };
            copy.Click += (_, _) => _copyCurrentImage();
            menu.Items.Add(copy);

            var crop = new MenuItem { Header = "裁切照片", InputGestureText = "C" };
            crop.Click += (_, _) => _host.BeginPhotoCrop();
            menu.Items.Add(crop);

            var rotR = new MenuItem { Header = "順時針旋轉 90°", InputGestureText = "R" };
            rotR.Click += (_, _) => _host.RotatePhoto(90);
            menu.Items.Add(rotR);
        }

        var info = new MenuItem { Header = "媒體資訊", InputGestureText = "I" };
        info.Click += (_, _) => _host.ToggleInfoHud();
        menu.Items.Add(info);

        menu.Items.Add(new Separator());

        var del = new MenuItem { Header = "移至資源回收筒", InputGestureText = "Delete" };
        del.Click += (_, _) => _host.DeleteCurrentFile();
        menu.Items.Add(del);

        menu.PlacementTarget = placementTarget;
        menu.IsOpen = true;
    }

    public void ShowThumbnailMenu(MediaItem item, UIElement target)
    {
        var menu = new ContextMenu();

        var newWin = new MenuItem { Header = "在新視窗開啟" };
        newWin.Click += (_, _) => _openInNewWindow(item.FullPath);
        menu.Items.Add(newWin);

        var reveal = new MenuItem { Header = "在檔案總管中顯示" };
        reveal.Click += (_, _) => _revealInExplorer(item.FullPath);
        menu.Items.Add(reveal);

        menu.PlacementTarget = target;
        menu.IsOpen = true;
    }

    public void ShowSortMenu(UIElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        AddSortItem(menu, "Windows 自然檔名排序", SortMode.NaturalName);
        AddSortItem(menu, "修改時間（由新到舊）", SortMode.DateModifiedDesc);
        AddSortItem(menu, "修改時間（由舊到新）", SortMode.DateModifiedAsc);
        AddSortItem(menu, "檔案大小（由大到小）", SortMode.FileSizeDesc);
        AddSortItem(menu, "隨機排序", SortMode.Random);
        menu.IsOpen = true;
    }

    private void AddSortItem(ContextMenu menu, string title, SortMode mode)
    {
        var mi = new MenuItem { Header = title, IsChecked = _settings.SortMode == mode };
        mi.Click += (_, _) =>
        {
            _settings.SortMode = mode;
            _navigator.SetSortMode(mode);
            _getHud()?.ShowToast($"排序方式：{title}");
        };
        menu.Items.Add(mi);
    }

    public void ShowSpeedMenu(UIElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        double[] speeds = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0, 4.0];
        foreach (var s in speeds)
        {
            var mi = new MenuItem { Header = $"{s:0.##}x", IsChecked = Math.Abs(_playback.Speed - s) < 0.01 };
            double speed = s;
            mi.Click += (_, _) => _playback.SetSpeed(speed);
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    public void ShowTracksMenu(UIElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target };

        menu.Items.Add(new MenuItem { Header = "— 字幕軌道 —", IsEnabled = false });

        var subs = _playback.GetTracks("sub");
        var noSub = new MenuItem { Header = "關閉字幕", IsChecked = !subs.Any(x => x.Selected) };
        noSub.Click += (_, _) => { _playback.SetSubtitleTrack(0); _getHud()?.ShowToast("已關閉字幕"); };
        menu.Items.Add(noSub);

        foreach (var t in subs)
        {
            var mi = new MenuItem { Header = t.DisplayName, IsChecked = t.Selected };
            int id = t.Id;
            mi.Click += (_, _) => { _playback.SetSubtitleTrack(id); _getHud()?.ShowToast($"字幕：{t.DisplayName}"); };
            menu.Items.Add(mi);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "— 音訊軌道 —", IsEnabled = false });

        var audios = _playback.GetTracks("audio");
        foreach (var t in audios)
        {
            var mi = new MenuItem { Header = t.DisplayName, IsChecked = t.Selected };
            int id = t.Id;
            mi.Click += (_, _) => { _playback.SetAudioTrack(id); _getHud()?.ShowToast($"音軌：{t.DisplayName}"); };
            menu.Items.Add(mi);
        }

        menu.IsOpen = true;
    }
}
