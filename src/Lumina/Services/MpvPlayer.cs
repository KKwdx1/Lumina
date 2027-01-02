using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Lumina.Services;

public sealed class MpvTrackInfo
{
    public int Id { get; init; }
    public string Type { get; init; } = ""; // "audio" or "sub"
    public string Title { get; init; } = "";
    public string Lang { get; init; } = "";
    public bool Selected { get; init; }

    public string DisplayName
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Title)) parts.Add(Title);
            if (!string.IsNullOrWhiteSpace(Lang)) parts.Add($"[{Lang}]");
            return parts.Count > 0 ? $"#{Id} {string.Join(" ", parts)}" : $"軌道 #{Id}";
        }
    }
}

public sealed class MpvPlayer : IDisposable
{
    private const string DllName = "libmpv-2.dll";

    private const int MPV_FORMAT_STRING = 1;
    private const int MPV_FORMAT_FLAG = 3;
    private const int MPV_FORMAT_INT64 = 4;
    private const int MPV_FORMAT_DOUBLE = 5;

    private const int MPV_EVENT_SHUTDOWN = 1;
    private const int MPV_EVENT_END_FILE = 7;
    private const int MPV_EVENT_FILE_LOADED = 8;
    private const int MPV_EVENT_PLAYBACK_RESTART = 21;
    private const int MPV_EVENT_PROPERTY_CHANGE = 22;

    private const int MPV_END_FILE_REASON_EOF = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEvent
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserdata;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventProperty
    {
        public IntPtr Name;
        public int Format;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventEndFile
    {
        public int Reason;
        public int Error;
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_create();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_initialize(IntPtr ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_option_string(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_command(IntPtr ctx, IntPtr args);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property_string(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_get_property_string(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_observe_property(
        IntPtr ctx,
        ulong replyUserdata,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int format);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_free(IntPtr data);

    private IntPtr _handle;
    private Thread? _eventThread;
    private volatile bool _disposed;
    private volatile bool _awaitingFirstFrame;
    private volatile bool _playbackRestarted;
    private volatile bool _coreIdle = true;
    private readonly object _lock = new();

    public bool IsInitialized => _handle != IntPtr.Zero && !_disposed;
    public double Duration { get; private set; }
    public double Position { get; private set; }
    public bool IsPaused { get; private set; }
    public double Speed { get; private set; } = 1.0;

    public event Action? FileLoaded;
    public event Action? VideoFirstFrameReady;
    public event Action? EndOfFileReached;
    public event Action<double>? PositionChanged;
    public event Action<double>? DurationChanged;
    public event Action<bool>? PauseChanged;

    public void Initialize(IntPtr windowHandle, bool hardwareDecoding, double initialVolume, bool initialMuted, bool loopFile)
    {
        lock (_lock)
        {
            if (_handle != IntPtr.Zero || _disposed) return;

            int res = TryCreateAndInitialize(windowHandle, "d3d11", hardwareDecoding, initialVolume, initialMuted, loopFile);
            if (res < 0)
            {
                res = TryCreateAndInitialize(windowHandle, "auto", hardwareDecoding, initialVolume, initialMuted, loopFile);
            }
            if (res < 0)
                throw new InvalidOperationException($"libmpv 初始化失敗 (錯誤碼 {res})");

            mpv_observe_property(_handle, 1, "time-pos", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_handle, 2, "duration", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_handle, 3, "pause", MPV_FORMAT_FLAG);
            mpv_observe_property(_handle, 4, "eof-reached", MPV_FORMAT_FLAG);
            mpv_observe_property(_handle, 5, "core-idle", MPV_FORMAT_FLAG);

            _eventThread = new Thread(EventLoop)
            {
                IsBackground = true,
                Name = "Lumina-MpvEvents"
            };
            _eventThread.Start();
        }
    }

    private int TryCreateAndInitialize(
        IntPtr windowHandle,
        string gpuApi,
        bool hardwareDecoding,
        double initialVolume,
        bool initialMuted,
        bool loopFile)
    {
        IntPtr ctx = mpv_create();
        if (ctx == IntPtr.Zero)
            throw new InvalidOperationException("無法建立 libmpv 執行個體（請確認 libmpv-2.dll 存在）");

        mpv_set_option_string(ctx, "wid", windowHandle.ToInt64().ToString(CultureInfo.InvariantCulture));
        mpv_set_option_string(ctx, "vo", "gpu");
        mpv_set_option_string(ctx, "gpu-api", gpuApi);
        mpv_set_option_string(ctx, "hwdec", hardwareDecoding ? "auto-safe" : "no");
        mpv_set_option_string(ctx, "idle", "yes");
        mpv_set_option_string(ctx, "demuxer-readahead-secs", "2");
        mpv_set_option_string(ctx, "hr-seek", "no");
        mpv_set_option_string(ctx, "sub-auto", "fuzzy");
        mpv_set_option_string(ctx, "keep-open", "yes");
        mpv_set_option_string(ctx, "osc", "no");
        mpv_set_option_string(ctx, "osd-level", "0");
        mpv_set_option_string(ctx, "input-default-bindings", "no");
        mpv_set_option_string(ctx, "input-vo-keyboard", "no");
        mpv_set_option_string(ctx, "input-cursor", "no");
        mpv_set_option_string(ctx, "cursor-autohide", "no");
        mpv_set_option_string(ctx, "volume", Math.Clamp(initialVolume, 0, 150).ToString("0", CultureInfo.InvariantCulture));
        mpv_set_option_string(ctx, "mute", initialMuted ? "yes" : "no");
        mpv_set_option_string(ctx, "loop-file", loopFile ? "inf" : "no");

        int res = mpv_initialize(ctx);
        if (res < 0)
        {
            mpv_terminate_destroy(ctx);
            return res;
        }

        _handle = ctx;
        return 0;
    }

    public void LoadFile(string path)
    {
        if (!IsInitialized) return;
        Duration = 0;
        Position = 0;
        _coreIdle = true;
        _awaitingFirstFrame = true;
        _playbackRestarted = false;
        SetProperty("pause", "no");
        Command("loadfile", path, "replace");
    }

    public void Stop()
    {
        if (!IsInitialized) return;
        _coreIdle = true;
        _awaitingFirstFrame = false;
        _playbackRestarted = false;
        Command("stop");
        Duration = 0;
        Position = 0;
    }

    public void TogglePause()
    {
        if (!IsInitialized) return;
        Command("cycle", "pause");
    }

    public void SetPaused(bool paused)
    {
        if (!IsInitialized) return;
        SetProperty("pause", paused ? "yes" : "no");
    }

    public void SeekRelative(double seconds)
    {
        if (!IsInitialized) return;
        Command("seek", seconds.ToString("0.###", CultureInfo.InvariantCulture), "relative");
    }

    public void SeekAbsolute(double seconds)
    {
        if (!IsInitialized) return;
        Command("seek", Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
    }

    public void SetVolume(double volume)
    {
        if (!IsInitialized) return;
        SetProperty("volume", Math.Clamp(volume, 0, 150).ToString("0", CultureInfo.InvariantCulture));
    }

    public void SetMuted(bool muted)
    {
        if (!IsInitialized) return;
        SetProperty("mute", muted ? "yes" : "no");
    }

    public void SetLoopFile(bool loop)
    {
        if (!IsInitialized) return;
        SetProperty("loop-file", loop ? "inf" : "no");
    }

    public void SetSpeed(double speed)
    {
        if (!IsInitialized) return;
        Speed = Math.Clamp(speed, 0.25, 4.0);
        SetProperty("speed", Speed.ToString("0.##", CultureInfo.InvariantCulture));
    }

    public void SetAudioTrack(int id)
    {
        if (!IsInitialized) return;
        SetProperty("aid", id <= 0 ? "no" : id.ToString(CultureInfo.InvariantCulture));
    }

    public void SetSubtitleTrack(int id)
    {
        if (!IsInitialized) return;
        SetProperty("sid", id <= 0 ? "no" : id.ToString(CultureInfo.InvariantCulture));
    }

    public List<MpvTrackInfo> GetTracks(string typeFilter)
    {
        var list = new List<MpvTrackInfo>();
        if (!IsInitialized) return list;

        var countStr = GetProperty("track-list/count");
        if (!int.TryParse(countStr, out int count) || count <= 0) return list;

        for (int i = 0; i < count; i++)
        {
            var type = GetProperty($"track-list/{i}/type") ?? "";
            if (!string.Equals(type, typeFilter, StringComparison.OrdinalIgnoreCase)) continue;

            int.TryParse(GetProperty($"track-list/{i}/id"), out int id);
            var title = GetProperty($"track-list/{i}/title") ?? "";
            var lang = GetProperty($"track-list/{i}/lang") ?? "";
            var sel = string.Equals(GetProperty($"track-list/{i}/selected"), "yes", StringComparison.OrdinalIgnoreCase);

            list.Add(new MpvTrackInfo
            {
                Id = id,
                Type = type,
                Title = title,
                Lang = lang,
                Selected = sel
            });
        }
        return list;
    }

    public List<KeyValuePair<string, string>> GetVideoInfoDetails()
    {
        var details = new List<KeyValuePair<string, string>>();
        if (!IsInitialized) return details;

        var w = GetProperty("width");
        var h = GetProperty("height");
        if (!string.IsNullOrEmpty(w) && !string.IsNullOrEmpty(h))
            details.Add(new("解析度", $"{w} × {h}"));

        var vcodec = GetProperty("video-codec");
        if (!string.IsNullOrEmpty(vcodec))
            details.Add(new("影片編碼", vcodec));

        var acodec = GetProperty("audio-codec-name");
        if (!string.IsNullOrEmpty(acodec))
            details.Add(new("音訊編碼", acodec));

        var fpsStr = GetProperty("estimated-vf-fps");
        if (double.TryParse(fpsStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double fps) && fps > 0)
            details.Add(new("影格率", $"{fps:0.##} fps"));

        var hwdec = GetProperty("hwdec-current");
        if (!string.IsNullOrEmpty(hwdec))
            details.Add(new("硬體解碼", hwdec));

        if (Duration > 0)
            details.Add(new("長度", FormatTime(Duration)));

        return details;
    }

    public string? GetResolutionText()
    {
        if (!IsInitialized) return null;
        var w = GetProperty("width");
        var h = GetProperty("height");
        return !string.IsNullOrEmpty(w) && !string.IsNullOrEmpty(h) ? $"{w} × {h}" : null;
    }

    private void SetProperty(string name, string value)
    {
        lock (_lock)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            mpv_set_property_string(_handle, name, value);
        }
    }

    private string? GetProperty(string name)
    {
        lock (_lock)
        {
            if (_handle == IntPtr.Zero || _disposed) return null;
            IntPtr ptr = mpv_get_property_string(_handle, name);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(ptr);
            }
            finally
            {
                mpv_free(ptr);
            }
        }
    }

    private void Command(params string[] args)
    {
        lock (_lock)
        {
            if (_handle == IntPtr.Zero || _disposed) return;

            IntPtr[] ptrs = new IntPtr[args.Length + 1];
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    byte[] utf8 = Encoding.UTF8.GetBytes(args[i] + "\0");
                    ptrs[i] = Marshal.AllocHGlobal(utf8.Length);
                    Marshal.Copy(utf8, 0, ptrs[i], utf8.Length);
                }
                ptrs[args.Length] = IntPtr.Zero;

                IntPtr arrayPtr = Marshal.AllocHGlobal(IntPtr.Size * ptrs.Length);
                try
                {
                    Marshal.Copy(ptrs, 0, arrayPtr, ptrs.Length);
                    mpv_command(_handle, arrayPtr);
                }
                finally
                {
                    Marshal.FreeHGlobal(arrayPtr);
                }
            }
            finally
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (ptrs[i] != IntPtr.Zero)
                        Marshal.FreeHGlobal(ptrs[i]);
                }
            }
        }
    }

    private void EventLoop()
    {
        while (!_disposed && _handle != IntPtr.Zero)
        {
            IntPtr eventPtr = mpv_wait_event(_handle, 0.25);
            if (eventPtr == IntPtr.Zero) continue;

            var ev = Marshal.PtrToStructure<MpvEvent>(eventPtr);
            switch (ev.EventId)
            {
                case MPV_EVENT_SHUTDOWN:
                    return;

                case MPV_EVENT_FILE_LOADED:
                    FileLoaded?.Invoke();
                    break;

                case MPV_EVENT_PLAYBACK_RESTART:
                    _playbackRestarted = true;
                    TryNotifyFirstFrameReady();
                    break;

                case MPV_EVENT_END_FILE:
                    if (ev.Data != IntPtr.Zero)
                    {
                        var end = Marshal.PtrToStructure<MpvEventEndFile>(ev.Data);
                        if (end.Reason == MPV_END_FILE_REASON_EOF)
                            EndOfFileReached?.Invoke();
                    }
                    break;

                case MPV_EVENT_PROPERTY_CHANGE:
                    if (ev.Data != IntPtr.Zero)
                    {
                        var prop = Marshal.PtrToStructure<MpvEventProperty>(ev.Data);
                        if (prop.Data == IntPtr.Zero) break;

                        switch (ev.ReplyUserdata)
                        {
                            case 1 when prop.Format == MPV_FORMAT_DOUBLE:
                                Position = Marshal.PtrToStructure<double>(prop.Data);
                                PositionChanged?.Invoke(Position);
                                break;
                            case 2 when prop.Format == MPV_FORMAT_DOUBLE:
                                Duration = Marshal.PtrToStructure<double>(prop.Data);
                                DurationChanged?.Invoke(Duration);
                                break;
                            case 3 when prop.Format == MPV_FORMAT_FLAG:
                                IsPaused = Marshal.ReadInt32(prop.Data) != 0;
                                PauseChanged?.Invoke(IsPaused);
                                break;
                            case 4 when prop.Format == MPV_FORMAT_FLAG:
                                bool eof = Marshal.ReadInt32(prop.Data) != 0;
                                if (eof) EndOfFileReached?.Invoke();
                                break;
                            case 5 when prop.Format == MPV_FORMAT_FLAG:
                                _coreIdle = Marshal.ReadInt32(prop.Data) != 0;
                                if (!_coreIdle) TryNotifyFirstFrameReady();
                                break;
                        }
                    }
                    break;
            }
        }
    }

    private void TryNotifyFirstFrameReady()
    {
        if (_awaitingFirstFrame && _playbackRestarted && !_coreIdle)
        {
            _awaitingFirstFrame = false;
            VideoFirstFrameReady?.Invoke();
        }
    }

    public static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) return "00:00";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        IntPtr h;
        lock (_lock)
        {
            h = _handle;
            _handle = IntPtr.Zero;
        }

        if (h != IntPtr.Zero)
        {
            try
            {
                mpv_terminate_destroy(h);
            }
            catch { }
        }
    }
}
