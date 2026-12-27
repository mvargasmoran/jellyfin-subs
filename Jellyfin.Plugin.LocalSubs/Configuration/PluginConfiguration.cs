using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.LocalSubs.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Comma/newline separated list of folder name patterns to look under (relative to the media file folder).
    /// Example: Subs,Sub,Subtitles
    /// </summary>
    public string SubsFolderNames { get; set; } = "Subs,Sub,Subtitles";

    /// <summary>
    /// If true, also try matching by stripping common release tokens from media filename.
    /// </summary>
    public bool FuzzyMatch { get; set; } = true;
}
