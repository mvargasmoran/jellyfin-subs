using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.LocalSubs.Configuration;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LocalSubs.Providers;

public class LocalSubsProvider : ISubtitleProvider
{
    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx", ".smi", ".sami"
    };

    private readonly ILogger<LocalSubsProvider> _logger;

    public LocalSubsProvider(ILogger<LocalSubsProvider> logger)
    {
        _logger = logger;
    }

    public string Name => "Local Subs (Folder Scanner)";

    public IEnumerable<VideoContentType> SupportedMediaTypes => new[] { VideoContentType.Episode, VideoContentType.Movie };

    public Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        // id format: lang|path (path is base64url)
        var parts = id.Split('|', 2);
        if (parts.Length != 2)
        {
            throw new ArgumentException("Invalid subtitle id", nameof(id));
        }

        var lang = parts[0];
        var path = Decode(parts[1]);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Subtitle file not found", path);
        }

        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        _logger.LogInformation("Serving local subtitle: {Path}", path);
        return Task.FromResult(new SubtitleResponse
        {
            Language = lang,
            Format = ext,
            IsForced = IsForced(path),
            Stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
        });
    }

    public Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
    {
        var results = new List<RemoteSubtitleInfo>();
        try
        {
            if (string.IsNullOrWhiteSpace(request.MediaPath))
            {
                return Task.FromResult<IEnumerable<RemoteSubtitleInfo>>(results);
            }

            var mediaPath = request.MediaPath;
            var mediaDir = Path.GetDirectoryName(mediaPath);
            if (string.IsNullOrWhiteSpace(mediaDir) || !Directory.Exists(mediaDir))
            {
                return Task.FromResult<IEnumerable<RemoteSubtitleInfo>>(results);
            }

            var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
            var mediaName = Path.GetFileNameWithoutExtension(mediaPath);
            var folderNames = ParseFolderNames(cfg.SubsFolderNames);

            foreach (var folderName in folderNames)
            {
                var subsRoot = Path.Combine(mediaDir, folderName);
                if (!Directory.Exists(subsRoot))
                {
                    continue;
                }

                // Common layout: Subs/<media filename without ext>/*.srt
                var candidateDirs = new List<string>();
                var exactDir = Path.Combine(subsRoot, mediaName);
                if (Directory.Exists(exactDir))
                {
                    candidateDirs.Add(exactDir);
                }

                // Also check direct files under Subs/ named after media
                candidateDirs.Add(subsRoot);

                // Fuzzy: any directory under Subs whose name contains the media name (or vice versa)
                if (cfg.FuzzyMatch)
                {
                    try
                    {
                        foreach (var dir in Directory.EnumerateDirectories(subsRoot))
                        {
                            var dn = Path.GetFileName(dir);
                            if (string.IsNullOrEmpty(dn)) continue;
                            if (NamesMatch(mediaName, dn))
                            {
                                if (!candidateDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                                {
                                    candidateDirs.Add(dir);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed enumerating subtitle dirs under {SubsRoot}", subsRoot);
                    }
                }

                foreach (var dir in candidateDirs.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    IEnumerable<string> files;
                    try
                    {
                        files = Directory.Exists(dir)
                            ? Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                            : Enumerable.Empty<string>();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed enumerating subtitle files in {Dir}", dir);
                        continue;
                    }

                    foreach (var file in files)
                    {
                        var ext = Path.GetExtension(file);
                        if (!SubtitleExtensions.Contains(ext))
                        {
                            continue;
                        }

                        // For files directly under Subs root, only include ones that match the media name.
                        if (string.Equals(dir, subsRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            var fn = Path.GetFileNameWithoutExtension(file);
                            if (!fn.StartsWith(mediaName, StringComparison.OrdinalIgnoreCase) && !(cfg.FuzzyMatch && NamesMatch(mediaName, fn)))
                            {
                                // allow RARBG style inside per-episode dir only; skip loose unrelated files
                                continue;
                            }
                        }

                        var lang = DetectLanguage(file, request);
                        if (!LanguageMatchesRequest(lang, request))
                        {
                            continue;
                        }

                        var name = MakeDisplayName(subsRoot, file);
                        var lang3 = NormalizeToThreeLetter(lang) ?? request.Language ?? "und";
                        results.Add(new RemoteSubtitleInfo
                        {
                            Id = Encode(lang3) + "|" + Encode(file),
                            Name = name,
                            ProviderName = Name,
                            Format = ext.TrimStart('.').ToLowerInvariant(),
                            ThreeLetterISOLanguageName = lang3,
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching local subtitles for {Path}", request.MediaPath);
        }

        // Deduplicate by path
        results = results
            .GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(r => r.Name)
            .ToList();

        _logger.LogInformation("LocalSubs found {Count} subtitle(s) for {MediaPath}", results.Count, request.MediaPath);
        return Task.FromResult<IEnumerable<RemoteSubtitleInfo>>(results);
    }

    public static IEnumerable<string> ParseFolderNames(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new[] { "Subs" };
        }

        return raw
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool NamesMatch(string mediaName, string candidateName)
    {
        if (string.IsNullOrWhiteSpace(mediaName) || string.IsNullOrWhiteSpace(candidateName)) return false;
        if (candidateName.Contains(mediaName, StringComparison.OrdinalIgnoreCase)) return true;
        if (mediaName.Contains(candidateName, StringComparison.OrdinalIgnoreCase)) return true;

        // normalize by stripping non-alphanum
        static string Norm(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var a = Norm(mediaName);
        var b = Norm(candidateName);
        return a.Length > 8 && b.Length > 8 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal));
    }

    public static bool IsSubtitleFile(string path) => SubtitleExtensions.Contains(Path.GetExtension(path));

    public static bool IsVideoFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".avi", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mov", StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> FindMatchesForMedia(string subsRoot, string mediaName, bool fuzzy)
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
                    if (!string.IsNullOrWhiteSpace(dn) && NamesMatch(mediaName, dn) && !dirsToCheck.Contains(d, StringComparer.OrdinalIgnoreCase))
                    {
                        dirsToCheck.Add(d);
                    }
                }
            }
            catch
            {
                // ignore inaccessible directories
            }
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
                    if (!fn.StartsWith(mediaName, StringComparison.OrdinalIgnoreCase) && !(fuzzy && NamesMatch(mediaName, fn)))
                    {
                        continue;
                    }
                }
                matches.Add(file);
            }
        }

        return matches.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string MakeDisplayName(string subsRoot, string file)
    {
        var relative = Path.GetRelativePath(subsRoot, file);
        return relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static bool IsForced(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Contains("forced", StringComparison.OrdinalIgnoreCase) || name.Contains(".forced.", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LanguageMatchesRequest(string? detected, SubtitleSearchRequest request)
    {
        // If we couldn't detect, show it (user can still pick) unless request has a strict language and name contains a different language token.
        if (string.IsNullOrWhiteSpace(detected))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(request.Language))
        {
            return true;
        }

        var req = NormalizeLangToken(request.Language);
        var det = NormalizeLangToken(detected);
        return string.Equals(req, det, StringComparison.OrdinalIgnoreCase)
            || string.Equals(NormalizeToThreeLetter(req), NormalizeToThreeLetter(det), StringComparison.OrdinalIgnoreCase);
    }

    private static string? DetectLanguage(string file, SubtitleSearchRequest request)
    {
        return DetectLanguageFromFile(file) ?? request.Language;
    }

    public static string? DetectLanguageFromFile(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);

        // patterns like 2_English, 3_English, English, eng, en
        var m = Regex.Match(name, @"(?<![A-Za-z])(?<lang>English|eng|en|Spanish|spa|es|French|fre|fra|fr|German|ger|deu|de|Portuguese|por|pt|Italian|ita|it|Dutch|dut|nld|nl|Polish|pol|pl|Russian|rus|ru|Japanese|jpn|ja|Korean|kor|ko|Chinese|chi|zho|zh|Arabic|ara|ar|Hebrew|heb|he|Swedish|swe|sv|Norwegian|nor|no|Danish|dan|da|Finnish|fin|fi)(?![A-Za-z])", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            return m.Groups["lang"].Value;
        }

        // Try to detect from parent folder name
        var parent = Path.GetFileName(Path.GetDirectoryName(file));
        if (!string.IsNullOrWhiteSpace(parent))
        {
            var m2 = Regex.Match(parent, @"(?<![A-Za-z])(?<lang>English|eng|en|Spanish|spa|es|French|fre|fra|fr|German|ger|deu|de|Portuguese|por|pt)(?![A-Za-z])", RegexOptions.IgnoreCase);
            if (m2.Success) return m2.Groups["lang"].Value;
        }

        return null;
    }

    private static string NormalizeLangToken(string value)
    {
        value = value.Trim();
        // map common names to 3-letter where possible
        return value.ToLowerInvariant() switch
        {
            "english" => "eng",
            "en" => "eng",
            "spanish" => "spa",
            "es" => "spa",
            "french" => "fra",
            "fr" => "fra",
            "fre" => "fra",
            "german" => "deu",
            "de" => "deu",
            "ger" => "deu",
            "portuguese" => "por",
            "pt" => "por",
            "italian" => "ita",
            "it" => "ita",
            "dutch" => "nld",
            "nl" => "nld",
            "dut" => "nld",
            "russian" => "rus",
            "ru" => "rus",
            "japanese" => "jpn",
            "ja" => "jpn",
            "korean" => "kor",
            "ko" => "kor",
            "chinese" => "zho",
            "zh" => "zho",
            "chi" => "zho",
            _ => value.ToLowerInvariant()
        };
    }

    public static string? NormalizeToThreeLetter(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = NormalizeLangToken(value);
        if (v.Length == 3) return v;
        try
        {
            // try culture name/code
            var c = CultureInfo.GetCultures(CultureTypes.AllCultures)
                .FirstOrDefault(ci => string.Equals(ci.EnglishName, value, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ci.TwoLetterISOLanguageName, value, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ci.ThreeLetterISOLanguageName, value, StringComparison.OrdinalIgnoreCase));
            return c?.ThreeLetterISOLanguageName?.ToLowerInvariant();
        }
        catch
        {
            return v.Length == 2 ? null : v;
        }
    }

    private static string Encode(string value)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(value);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string Decode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        var bytes = Convert.FromBase64String(padded);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }
}
