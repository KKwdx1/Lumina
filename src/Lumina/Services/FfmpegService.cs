using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Lumina.Services;

public sealed class Mp3ConversionResult
{
    public bool Success { get; init; }
    public string? OutputPath { get; init; }
    public string Message { get; init; } = "";
}

public static partial class FfmpegService
{
    [GeneratedRegex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex TimeRegex();

    internal static bool TryParseDurationSeconds(string line, out double seconds)
    {
        var dm = DurationRegex().Match(line);
        if (dm.Success)
        {
            seconds = ParseHms(dm);
            return true;
        }
        seconds = 0;
        return false;
    }

    internal static bool TryParseTimeSeconds(string line, out double seconds)
    {
        var tm = TimeRegex().Match(line);
        if (tm.Success)
        {
            seconds = ParseHms(tm);
            return true;
        }
        seconds = 0;
        return false;
    }

    public static string? FindFfmpegPath()
    {
        // 1. Portable: same folder as Lumina.exe
        var localPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(localPath)) return localPath;

        // 2. Fallback: system PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    public static Task<Mp3ConversionResult> ConvertVideoToMp3Async(
        string videoPath,
        int bitrateKbps,
        Action<double>? onProgress = null,
        CancellationToken ct = default)
    {
        return Task.Run(async () =>
        {
            var ffmpeg = FindFfmpegPath();
            if (string.IsNullOrEmpty(ffmpeg))
            {
                return new Mp3ConversionResult
                {
                    Success = false,
                    Message = "找不到 ffmpeg.exe（請將 ffmpeg.exe 放在 Lumina 資料夾或系統 PATH 中）"
                };
            }

            if (!File.Exists(videoPath))
            {
                return new Mp3ConversionResult
                {
                    Success = false,
                    Message = "找不到來源影片檔案"
                };
            }

            string outputPath = BuildUniqueMp3Path(videoPath);
            int safeBitrate = bitrateKbps is 192 or 256 or 320 ? bitrateKbps : 320;

            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = false
            };
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(videoPath);
            psi.ArgumentList.Add("-vn");
            psi.ArgumentList.Add("-c:a");
            psi.ArgumentList.Add("libmp3lame");
            psi.ArgumentList.Add("-b:a");
            psi.ArgumentList.Add($"{safeBitrate}k");
            psi.ArgumentList.Add("-map_metadata");
            psi.ArgumentList.Add("0");
            psi.ArgumentList.Add(outputPath);

            try
            {
                using var proc = Process.Start(psi);
                if (proc is null)
                {
                    return new Mp3ConversionResult { Success = false, Message = "無法啟動 ffmpeg" };
                }

                double totalSeconds = 0;
                string? lastErrorLine = null;

                while (!proc.StandardError.EndOfStream)
                {
                    if (ct.IsCancellationRequested)
                    {
                        try { proc.Kill(true); } catch { }
                        return new Mp3ConversionResult { Success = false, Message = "已取消轉檔" };
                    }

                    var line = await proc.StandardError.ReadLineAsync(ct);
                    if (string.IsNullOrEmpty(line)) continue;
                    lastErrorLine = line;

                    if (totalSeconds <= 0)
                    {
                        var dm = DurationRegex().Match(line);
                        if (dm.Success)
                            totalSeconds = ParseHms(dm);
                    }

                    if (totalSeconds > 0)
                    {
                        var tm = TimeRegex().Match(line);
                        if (tm.Success)
                        {
                            double current = ParseHms(tm);
                            double pct = Math.Clamp(current / totalSeconds * 100.0, 0, 99.9);
                            onProgress?.Invoke(pct);
                        }
                    }
                }

                await proc.WaitForExitAsync(ct);

                if (proc.ExitCode == 0 && File.Exists(outputPath))
                {
                    onProgress?.Invoke(100);
                    return new Mp3ConversionResult
                    {
                        Success = true,
                        OutputPath = outputPath,
                        Message = $"轉檔完成：{Path.GetFileName(outputPath)}"
                    };
                }

                return new Mp3ConversionResult
                {
                    Success = false,
                    Message = $"轉檔失敗 (代碼 {proc.ExitCode})：{lastErrorLine ?? "此影片可能不含音軌"}"
                };
            }
            catch (Exception ex)
            {
                return new Mp3ConversionResult
                {
                    Success = false,
                    Message = $"轉檔錯誤：{ex.Message}"
                };
            }
        }, ct);
    }

    internal static double ParseHms(Match m)
    {
        double h = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        double min = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        double sec = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        return h * 3600 + min * 60 + sec;
    }

    internal static string BuildUniqueMp3Path(string videoPath)
    {
        var dir = Path.GetDirectoryName(videoPath) ?? "";
        var name = Path.GetFileNameWithoutExtension(videoPath);
        var candidate = Path.Combine(dir, $"{name}.mp3");
        int counter = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(dir, $"{name} ({counter}).mp3");
            counter++;
        }
        return candidate;
    }
}
