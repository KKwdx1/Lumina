using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace Lumina.Services;

public enum CropSaveMode
{
    SaveAsNewCopy,
    OverwriteOriginal,
    CopyToClipboard
}

public sealed class ImageCropResult
{
    public bool Success { get; init; }
    public string? OutputPath { get; init; }
    public string Message { get; init; } = "";
}

public static class ImageCropService
{
    private static readonly HashSet<string> DirectlyWritableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tif", ".tiff"
    };

    public static bool CanOverwrite(string sourcePath)
    {
        var ext = Path.GetExtension(sourcePath);
        return DirectlyWritableExtensions.Contains(ext);
    }

    public static Task<ImageCropResult> CropAsync(
        string sourcePath,
        Int32Rect cropRect,
        int rotationDegrees,
        bool flipHorizontal,
        bool flipVertical,
        CropSaveMode mode)
    {
        return Task.Run(() =>
        {
            try
            {
                using var image = new MagickImage(sourcePath);
                image.AutoOrient();

                if (rotationDegrees % 360 != 0)
                    image.Rotate(rotationDegrees);
                if (flipHorizontal)
                    image.Flop();
                if (flipVertical)
                    image.Flip();

                int x = Math.Clamp(cropRect.X, 0, (int)image.Width - 1);
                int y = Math.Clamp(cropRect.Y, 0, (int)image.Height - 1);
                int w = Math.Clamp(cropRect.Width, 1, (int)image.Width - x);
                int h = Math.Clamp(cropRect.Height, 1, (int)image.Height - y);

                image.Crop(new MagickGeometry(x, y, (uint)w, (uint)h));
                image.ResetPage();

                if (mode == CropSaveMode.CopyToClipboard)
                {
                    var bmp = ImageLoaderService.MagickImageToBitmapSource(image);
                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        System.Windows.Clipboard.SetImage(bmp);
                    });
                    return new ImageCropResult
                    {
                        Success = true,
                        Message = $"已複製裁切圖片至剪貼簿 ({w}×{h})"
                    };
                }

                string outputPath;
                if (mode == CropSaveMode.OverwriteOriginal && CanOverwrite(sourcePath))
                {
                    outputPath = sourcePath;
                }
                else
                {
                    outputPath = BuildCropOutputPath(sourcePath);
                }

                if (Path.GetExtension(outputPath).Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetExtension(outputPath).Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                {
                    image.Quality = 95;
                }

                image.Write(outputPath);

                return new ImageCropResult
                {
                    Success = true,
                    OutputPath = outputPath,
                    Message = mode == CropSaveMode.OverwriteOriginal
                        ? $"已覆蓋原檔 ({w}×{h})"
                        : $"已儲存裁切圖片：{Path.GetFileName(outputPath)} ({w}×{h})"
                };
            }
            catch (Exception ex)
            {
                return new ImageCropResult
                {
                    Success = false,
                    Message = $"裁切失敗：{ex.Message}"
                };
            }
        });
    }

    internal static string BuildCropOutputPath(string sourcePath)
    {
        var dir = Path.GetDirectoryName(sourcePath) ?? "";
        var name = Path.GetFileNameWithoutExtension(sourcePath);
        var ext = Path.GetExtension(sourcePath);

        // Non-writable formats like RAW / HEIC / SVG save as JPG or PNG
        if (!DirectlyWritableExtensions.Contains(ext))
        {
            ext = ext.Equals(".svg", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
        }

        var candidate = Path.Combine(dir, $"{name}_crop{ext}");
        int counter = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(dir, $"{name}_crop ({counter}){ext}");
            counter++;
        }
        return candidate;
    }
}
