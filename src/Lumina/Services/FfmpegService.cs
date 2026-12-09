using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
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

    private const string FfmpegEssentialsZipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    private static readonly SemaphoreSlim DownloadLock = new(1, 1);

    private static string GetAppDataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumina");

    public static string? FindFfmpegPath()
    {
        // 1. Portable: same folder as Lumina.exe
        var localPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(localPath)) return localPath;

        // 2. User AppData fallback (when app folder is read-only)
        var appDataPath = Path.Combine(GetAppDataDirectory(), "ffmpeg.exe");
        if (File.Exists(appDataPath)) return appDataPath;

        // 3. Fallback: system PATH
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

    internal static string ResolveWritableFfmpegPath(string? preferredDir = null, string? fallbackDir = null)
    {
        string primaryDir = preferredDir ?? AppContext.BaseDirectory;
        try
        {
            Directory.CreateDirectory(primaryDir);
            var probe = Path.Combine(primaryDir, $".ffmpeg_write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return Path.Combine(primaryDir, "ffmpeg.exe");
        }
        catch
        {
            string secondaryDir = fallbackDir ?? GetAppDataDirectory();
            Directory.CreateDirectory(secondaryDir);
            return Path.Combine(secondaryDir, "ffmpeg.exe");
        }
    }

    internal static bool ExtractFfmpegFromZip(string zipPath, string destinationExePath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e =>
            e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) && e.Length > 0);
        if (entry is null) return false;

        var destDir = Path.GetDirectoryName(destinationExePath)!;
        Directory.CreateDirectory(destDir);
        var tempExe = Path.Combine(destDir, $"ffmpeg_{Guid.NewGuid():N}.tmp");
        try
        {
            entry.ExtractToFile(tempExe, overwrite: true);
            File.Move(tempExe, destinationExePath, overwrite: true);
            return true;
        }
        finally
        {
            try { if (File.Exists(tempExe)) File.Delete(tempExe); } catch { }
        }
    }

    public static async Task<(bool Success, string? FfmpegPath, string Message)> EnsureFfmpegAsync(
        Action<double>? onProgress = null,
        CancellationToken ct = default)
    {
        var existing = FindFfmpegPath();
        if (!string.IsNullOrEmpty(existing))
            return (true, existing, $"已偵測到：{existing}");

        await DownloadLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            existing = FindFfmpegPath();
            if (!string.IsNullOrEmpty(existing))
                return (true, existing, $"已偵測到：{existing}");

            var targetPath = ResolveWritableFfmpegPath();
            var tempZip = Path.Combine(Path.GetTempPath(), $"lumina_ffmpeg_{Guid.NewGuid():N}.zip");

            try
            {
                using var handler = new HttpClientHandler { AllowAutoRedirect = true };
                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("LuminaMediaPlayer/1.0");

                using var response = await http.GetAsync(
                    FfmpegEssentialsZipUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                long? totalBytes = response.Content.Headers.ContentLength;
                await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    long totalRead = 0;
                    int lastReportedPct = -1;
                    int bytesRead;

                    while ((bytesRead = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                        totalRead += bytesRead;

                        if (totalBytes is > 0)
                        {
                            double pct = Math.Clamp(totalRead * 100.0 / totalBytes.Value, 0, 100);
                            int rounded = (int)pct;
                            if (rounded != lastReportedPct)
                            {
                                lastReportedPct = rounded;
                                onProgress?.Invoke(pct);
                            }
                        }
                    }
                }

                onProgress?.Invoke(100);
                if (!ExtractFfmpegFromZip(tempZip, targetPath))
                    return (false, null, "下載完成，但壓縮檔內找不到 ffmpeg.exe");

                return (true, targetPath, $"已下載並安裝 FFmpeg：{targetPath}");
            }
            catch (OperationCanceledException)
            {
                return (false, null, "已取消下載 FFmpeg");
            }
            catch (Exception ex)
            {
                return (false, null, $"下載 FFmpeg 失敗：{ex.Message}");
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }
        finally
        {
            DownloadLock.Release();
        }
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
