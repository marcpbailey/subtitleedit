using System.Text.Json.Serialization;

namespace Nikse.SubtitleEdit.Logic.Config;

public partial class RecentFile
{
    // Optional first-class container session identity. Empty/-1 preserves existing
    // standalone recent-file settings and lets old settings files deserialize unchanged.
    public string ContainerFileName { get; set; } = string.Empty;
    public int ContainerTrackNumber { get; set; } = -1;

    [JsonIgnore]
    public string DocumentFileName => string.IsNullOrWhiteSpace(ContainerFileName)
        ? SubtitleFileName
        : ContainerFileName;
}
