using System.Net.Mime;
using System.Runtime.InteropServices;
using Jellyfin.Plugin.LocalSubs.Providers;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LocalSubs.Api;

[ApiController]
[Route("LocalSubs")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize(Policy = Policies.RequiresElevation)]
public class LocalSubsController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;

    public LocalSubsController(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    [HttpGet("Preview")]
    public ActionResult<PreviewResponse> Preview([FromQuery] string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return BadRequest("Missing path");
        }

        var dir = ResolveDirectory(path, out var error);
        if (dir is null)
        {
            return NotFound(new PreviewResponse { Path = path, Exists = false, Message = error });
        }

        var cfg = Plugin.Instance?.Configuration;
        var folderNames = LocalSubsProvider.ParseFolderNames(cfg?.SubsFolderNames).ToList();
        var response = new PreviewResponse
        {
            Path = path,
            Directory = dir,
            Exists = true,
            ConfiguredSubsFolderNames = folderNames
        };

        var mediaFiles = SafeEnumerateFiles(dir)
            .Where(LocalSubsProvider.IsVideoFile)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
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
                    folderInfo.SubtitleFiles = SafeEnumerateFiles(subsRoot, SearchOption.AllDirectories)
                        .Where(LocalSubsProvider.IsSubtitleFile)
                        .Select(f => Path.GetRelativePath(subsRoot, f).Replace(Path.DirectorySeparatorChar, '/'))
                        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                        .Take(500)
                        .ToList();

                    foreach (var media in mediaFiles)
                    {
                        var mediaName = Path.GetFileNameWithoutExtension(media);
                        var matches = LocalSubsProvider.FindMatchesForMedia(subsRoot, mediaName, cfg?.FuzzyMatch ?? true);
                        if (matches.Count > 0)
                        {
                            folderInfo.Matches.Add(new MediaMatchInfo
                            {
                                MediaFile = Path.GetFileName(media) ?? media,
                                MatchedSubtitleFiles = matches.Select(m => Path.GetRelativePath(subsRoot, m).Replace(Path.DirectorySeparatorChar, '/')).ToList()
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
            ? "Found subtitle folder(s). Review matches below, then use Sync or the subtitle search provider."
            : "No configured subtitle folders found in this directory.";

        return Ok(response);
    }

    /// <summary>
    /// Places Jellyfin-compatible subtitle files next to each video in the given directory,
    /// using hardlinks (or copies) so Jellyfin detects them as normal external subtitle tracks.
    /// Also refreshes metadata for affected library items so no library scan is needed.
    /// </summary>
    [HttpPost("Sync")]
    public ActionResult<SyncResponse> Sync([FromBody] SyncRequest body)
    {
        if (body is null || string.IsNullOrWhiteSpace(body.Path))
        {
            return BadRequest("Missing path");
        }

        var dir = ResolveDirectory(body.Path, out var error);
        if (dir is null)
        {
            return NotFound(new SyncResponse { Message = error });
        }

        var cfg = Plugin.Instance?.Configuration;
        var folderNames = LocalSubsProvider.ParseFolderNames(cfg?.SubsFolderNames);
        var fuzzy = cfg?.FuzzyMatch ?? true;
        var response = new SyncResponse();

        var mediaFiles = SafeEnumerateFiles(dir)
            .Where(LocalSubsProvider.IsVideoFile)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var media in mediaFiles)
        {
            var mediaName = Path.GetFileNameWithoutExtension(media);
            var seenLang = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var folderName in folderNames)
            {
                var subsRoot = Path.Combine(dir, folderName);
                if (!Directory.Exists(subsRoot)) continue;

                foreach (var match in LocalSubsProvider.FindMatchesForMedia(subsRoot, mediaName, fuzzy))
                {
                    var lang = LocalSubsProvider.DetectLanguageFromFile(match);
                    var lang3 = LocalSubsProvider.NormalizeToThreeLetter(lang) ?? "eng";
                    if (!seenLang.Add(lang3))
                    {
                        response.Skipped.Add(Path.GetRelativePath(dir, match).Replace(Path.DirectorySeparatorChar, '/') + " (another file for " + lang3 + " already chosen)");
                        continue;
                    }

                    var ext = Path.GetExtension(match);
                    var target = Path.Combine(dir, mediaName + "." + lang3 + ext);
                    if (System.IO.File.Exists(target))
                    {
                        response.Skipped.Add(Path.GetFileName(target) + " (already exists)");
                        continue;
                    }

                    try
                    {
                        if (!TryCreateHardLink(match, target))
                        {
                            System.IO.File.Copy(match, target);
                        }

                        response.Created.Add(Path.GetFileName(target) + " <- " + Path.GetRelativePath(dir, match).Replace(Path.DirectorySeparatorChar, '/'));

                        // Refresh the item in Jellyfin so the new external subtitle track appears immediately.
                        try
                        {
                            var item = _libraryManager.FindByPath(media, false);
                            if (item is not null)
                            {
                                item.RefreshMetadata(CancellationToken.None).GetAwaiter().GetResult();
                                response.Refreshed.Add(Path.GetFileName(media));
                            }
                            else
                            {
                                response.NotInLibrary.Add(Path.GetFileName(media));
                            }
                        }
                        catch (Exception ex)
                        {
                            response.Errors.Add("Refresh failed for " + Path.GetFileName(media) + ": " + ex.Message);
                        }
                    }
                    catch (Exception ex)
                    {
                        response.Errors.Add(Path.GetFileName(target) + ": " + ex.Message);
                    }
                }
            }
        }

        response.Message = response.Created.Count == 0
            ? "No new subtitle links were created (already synced or no matches)."
            : $"Created {response.Created.Count} subtitle link(s), refreshed {response.Refreshed.Count} item(s).";
        return Ok(response);
    }

    private static string? ResolveDirectory(string path, out string? error)
    {
        error = null;
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (Directory.Exists(fullPath)) return fullPath;
            if (System.IO.File.Exists(fullPath)) return Path.GetDirectoryName(fullPath);
            error = "Path does not exist: " + fullPath;
            return null;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string dir, SearchOption searchOption = SearchOption.TopDirectoryOnly)
    {
        try { return System.IO.Directory.EnumerateFiles(dir, "*.*", searchOption).ToList(); }
        catch { return Enumerable.Empty<string>(); }
    }

    private static bool TryCreateHardLink(string source, string target)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return false;
        }

        try
        {
            return link(source, target) == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("libc", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int link(string existingPath, string newPath);
}

public class SyncRequest
{
    public string Path { get; set; } = string.Empty;
}

public class SyncResponse
{
    public string? Message { get; set; }
    public List<string> Created { get; set; } = new();
    public List<string> Skipped { get; set; } = new();
    public List<string> Refreshed { get; set; } = new();
    public List<string> NotInLibrary { get; set; } = new();
    public List<string> Errors { get; set; } = new();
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
