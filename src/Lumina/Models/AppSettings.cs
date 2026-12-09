namespace Lumina.Models;

public enum SortMode
{
    NaturalName,
    DateModifiedDesc,
    DateModifiedAsc,
    FileSizeDesc,
    Random
}

public enum VideoEndAction
{
    Loop,
    NextFile,
    PauseAtEnd
}

public sealed class AppSettings
{
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 780;
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public bool IsMaximized { get; set; } = false;

    public double Volume { get; set; } = 80;
    public bool IsMuted { get; set; } = false;
    public bool ShowFilmstrip { get; set; } = false;
    public SortMode SortMode { get; set; } = SortMode.NaturalName;
    public VideoEndAction VideoEndAction { get; set; } = VideoEndAction.Loop;

    public int Mp3BitrateKbps { get; set; } = 320;
    public bool ConfirmBeforeDelete { get; set; } = false;
    public bool AllowMultipleInstances { get; set; } = false;
    public bool HardwareDecoding { get; set; } = true;
}

public sealed class MediaInfoModel
{
    public string FileName { get; set; } = "";
    public string FolderPath { get; set; } = "";
    public string FileSizeText { get; set; } = "";
    public string ModifiedText { get; set; } = "";
    public string MediaTypeText { get; set; } = "";
    public string ResolutionText { get; set; } = "";
    public List<KeyValuePair<string, string>> Details { get; set; } = new();
}
