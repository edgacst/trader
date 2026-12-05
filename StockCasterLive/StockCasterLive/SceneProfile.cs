namespace StockCasterLive;

/// <summary>
/// One OBS-style scene. HWNDs are deliberately not persisted: they change after a restart.
/// Sources are rebound by process and title when the collection is loaded.
/// </summary>
public sealed class SceneProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "장면";
    public string SourceProcessName { get; set; } = string.Empty;
    public string SourceTitle { get; set; } = string.Empty;
    public CaptureRegion? Region { get; set; }
    public WindowCaptureCrop? Crop { get; set; }
    public List<PrivacyMask> PrivacyMasks { get; set; } = new();
    public List<SceneOverlayProfile> Overlays { get; set; } = new();
}

/// <summary>Serializable source reference and placement for a window overlay in a scene.</summary>
public sealed class SceneOverlayProfile
{
    public string ProcessName { get; set; } = string.Empty;
    public string WindowTitle { get; set; } = string.Empty;
    public double SourceCropX { get; set; }
    public double SourceCropY { get; set; }
    public double SourceCropWidth { get; set; } = 1;
    public double SourceCropHeight { get; set; } = 1;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 0.24;
    public double Height { get; set; } = 0.24;
    public bool IsVisible { get; set; } = true;
}
