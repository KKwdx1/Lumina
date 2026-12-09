using System.IO;
using Microsoft.VisualBasic.FileIO;

namespace Lumina.Services;

public static class RecycleBinService
{
    public static bool MoveToRecycleBin(string filePath)
    {
        if (!File.Exists(filePath)) return false;
        try
        {
            FileSystem.DeleteFile(
                filePath,
                UIOption.OnlyErrorDialogs,
                RecycleOption.SendToRecycleBin,
                UICancelOption.ThrowException);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
