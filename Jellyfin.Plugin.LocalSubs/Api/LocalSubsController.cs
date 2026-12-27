using System.Net.Mime;
using Jellyfin.Plugin.LocalSubs.Providers;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LocalSubs.Api;

[ApiController]
[Route("LocalSubs")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize(Policy = Policies.RequiresElevation)]
public class LocalSubsController : ControllerBase
{
    [HttpGet("Preview")]
    public ActionResult<PreviewResponse> Preview([FromQuery] string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return BadRequest("Missing path");
        }

        var fullPath = Path.GetFullPath(path);
        if (!Directory.Exists(fullPath) && !System.IO.File.Exists(fullPath))
        {
            return NotFound(new PreviewResponse
            {
                Path = fullPath,
                Exists = false,
                Message = "Path does not exist"
            });
        }

        // if file path given, use its directory
        var dir = Directory.Exists(fullPath) ? fullPath : (Path.GetDirectoryName(fullPath) ?? fullPath);
        if (!Directory.Exists(dir))
        {
            return NotFound(new PreviewResponse { Path = fullPath, Exists = false, Message = "Directory not found" });
        }

        var cfg = Plugin.Instance?.Configuration;
        var folderNames = LocalSubsProvider.ParseFolderNames(cfg?.SubsFolderNames);
        var response = new PreviewResponse
        {
            Path = fullPath,
            Directory = dir,
            Exists = true,
            ConfiguredSubsFolderNames = folderNames.ToList()
        };

        var mediaFiles = Directory.EnumerateFiles(dir)
            .Where(f => IsVideoFile(f))
            .OrderBy(f => f)
            .ToList();

        response.MediaFiles = mediaFiles.Select(Path.GetFileName).Where(x => x != null).Cast<string>().ToList();

        foreach (var folderName in folderNames)
        {
            var subsRoot = Path.Combine(dir, folderName);
            var folderInfo = new SubsFolderInfo
            {
                Name = folderName,
                FullPath = subsRoot,
                Exists = Directory.Exists(subsRoot)
            };

            if (folderInfo.Exists)
            {
                try
                {
                    folderInfo.SubtitleFiles = Directory.EnumerateFiles(subsRoot, "*.*", SearchOption.AllDirectories)
                        .Where(f => IsSubtitleFile(f))
                        .Select(f => Path.GetRelativePath(subsRoot, f).Replace(Path.DirectorySeparatorChar, '/'))
                        .OrderBy(x => x)
                        .Take(500)
                        .ToList();

                    foreach (var media in mediaFiles)
                    {
                        var mediaName = Path.GetFileNameWithoutExtension(media);
                        var matches = FindMatchesForMedia(subsRoot, mediaName, cfg?.FuzzyMatch ?? true);
                        if (matches.Count > 0)
                        {
                            folderInfo.Matches.Add(new MediaMatchInfo
                            {
                                MediaFile = Path.GetFileName(media) ?? media,
                                MatchedSubtitleFiles = matches
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    folderInfo.Error = ex.Message;
                }
            }

            response.SubsFolders.Add(folderInfo);
        }

        response.Message = response.SubsFolders.Any(s => s.Exists)
            ? "Found subtitle folder(s). Review matches below."
            : "No configured subtitle folders found in this directory.";

        return Ok(response);
    }

    private static List<string> FindMatchesForMedia(string subsRoot, string mediaName, bool fuzzy)
    {
        var matches = new List<string>();
        var exactDir = Path.Combine(subsRoot, mediaName);
        var dirsToCheck = new List<string>();
        if (Directory.Exists(exactDir)) dirsToCheck.Add(exactDir);
        dirsToCheck.Add(subsRoot);
        if (fuzzy)
        {
            try
            {
                foreach (var d in Directory.EnumerateDirectories(subsRoot))
                {
                    var dn = Path.GetFileName(d);
                    if (!string.IsNullOrWhiteSpace(dn) && LocalSubsProvider.NamesMatch(mediaName, dn) && !dirsToCheck.Contains(d, StringComparer.OrdinalIgnoreCase))
                    {
                        dirsToCheck.Add(d);
                    }
                }
            }
            catch { }
        }

        foreach (var dir in dirsToCheck.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly); }
            catch { continue; }
            foreach (var file in files)
            {
                if (!IsSubtitleFile(file)) continue;
                if (string.Equals(dir, subsRoot, StringComparison.OrdinalIgnoreCase))
                {
                    var fn = Path.GetFileNameWithoutExtension(file);
                    if (!fn.StartsWith(mediaName, StringComparison.OrdinalIgnoreCase) && !(fuzzy && LocalSubsProvider.NamesMatch(mediaName, fn)))
                    {
                        continue;
                    }
                }
                matches.Add(Path.GetRelativePath(subsRoot, file).Replace(Path.DirectorySeparatorChar, '/'));
            }
        }

        return matches.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
    }

    private static bool IsVideoFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".avi", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mov", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSubtitleFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".srt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ass", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ssa", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".vtt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".sub", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".smi", StringComparison.OrdinalIgnoreCase);
    }
}

public class PreviewResponse
{
    public string Path { get; set; } = string.Empty;
    public string? Directory { get; set; }
    public bool Exists { get; set; }
    public string? Message { get; set; }
    public List<string> ConfiguredSubsFolderNames { get; set; } = new();
    public List<string> MediaFiles { get; set; } = new();
    public List<SubsFolderInfo> SubsFolders { get; set; } = new();
}

public class SubsFolderInfo
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public bool Exists { get; set; }
    public string? Error { get; set; }
    public List<string> SubtitleFiles { get; set; } = new();
    public List<MediaMatchInfo> Matches { get; set; } = new();
}

public class MediaMatchInfo
{
    public string MediaFile { get; set; } = string.Empty;
    public List<string> MatchedSubtitleFiles { get; set; } = new();
}
