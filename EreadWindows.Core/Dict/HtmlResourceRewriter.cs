using System.Text.RegularExpressions;

namespace EreadWindows.Core.Dict;

/// <summary>
/// URL rewriting, MIME type resolution, and lookup text cleanup ported faithfully
/// from Android DictionaryRepository.kt and DictionaryPane.kt.
/// </summary>
public static class HtmlResourceRewriter
{
    public const string DefaultVirtualHost = "https://eread-dict.local";

    public static readonly IReadOnlySet<string> AllowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "mdx", "mdd", "css", "js", "ini", "json", "txt", "xml", "html", "htm",
        "png", "jpg", "jpeg", "gif", "webp", "svg", "ico", "bmp", "avif",
        "ttf", "otf", "woff", "woff2", "eot",
        "mp3", "wav", "ogg", "m4a", "aac", "flac", "opus", "spx", "webm", "mp4"
    };

    private static readonly Regex RelativeAttrRegex = new(
        @"\b(src|href)\s*=\s*(?:([""'])([^""']+)\2|([^\s""'=<>`]+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MultiWhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private const string LookupEdgeTrimChars =
        " \t\r\n\u00A0.,;:!?\"'`()[]{}<>—–-…·«»“”‘’【】（）《》「」『』、。，；：！？/";

    public static string GuessMimeType(string path)
    {
        string clean = path.Split('?', '#')[0];
        int dotIdx = clean.LastIndexOf('.');
        string ext = dotIdx >= 0 && dotIdx + 1 < clean.Length
            ? clean.Substring(dotIdx + 1).ToLowerInvariant()
            : string.Empty;

        return ext switch
        {
            "css" => "text/css",
            "js" => "application/javascript",
            // MDict packs like The Little Dict load config.ini via <script src="config.ini">
            "ini" => "application/javascript",
            "json" => "application/json",
            "txt" => "text/plain",
            "xml" => "application/xml",
            "html" or "htm" => "text/html",
            "png" => "image/png",
            "jpg" or "jpeg" => "image/jpeg",
            "gif" => "image/gif",
            "webp" => "image/webp",
            "svg" => "image/svg+xml",
            "ico" => "image/x-icon",
            "bmp" => "image/bmp",
            "avif" => "image/avif",
            "mp3" => "audio/mpeg",
            "wav" => "audio/wav",
            "ogg" => "audio/ogg",
            "spx" => "audio/speex",
            "m4a" => "audio/mp4",
            "aac" => "audio/aac",
            "flac" => "audio/flac",
            "opus" => "audio/opus",
            "webm" => "audio/webm",
            "mp4" => "video/mp4",
            "woff" => "font/woff",
            "woff2" => "font/woff2",
            "ttf" => "font/ttf",
            "otf" => "font/otf",
            "eot" => "application/vnd.ms-fontobject",
            _ => "application/octet-stream"
        };
    }

    public static string RewriteEntryResourceUrls(string html, string dictPrefix, string dictId)
    {
        return RelativeAttrRegex.Replace(html, match =>
        {
            string attr = match.Groups[1].Value;
            string rawQuote = match.Groups[2].Value;
            string rawValue = (rawQuote.Length > 0 ? match.Groups[3].Value : match.Groups[4].Value).Trim();
            int afterEnd = match.Index + match.Length;
            bool isSelfClosingSlash = rawQuote.Length == 0 &&
                rawValue.EndsWith('/') &&
                afterEnd < html.Length &&
                html[afterEnd] == '>';
            string value = isSelfClosingSlash ? rawValue[..^1] : rawValue;
            string trailing = isSelfClosingSlash ? "/" : string.Empty;
            string outQuote = rawQuote.Length > 0 ? rawQuote : "\"";

            if (value.Length == 0 ||
                value.StartsWith('#') ||
                value.StartsWith("//", StringComparison.Ordinal) ||
                value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("entry://", StringComparison.OrdinalIgnoreCase))
            {
                return match.Value;
            }

            if (value.StartsWith("sound://", StringComparison.OrdinalIgnoreCase))
            {
                string soundTarget = value.Substring("sound://".Length).TrimStart('/', '\\');
                return $"{attr}={outQuote}sound://{dictId}/{soundTarget}{outQuote}{trailing}";
            }

            string clean = value.Replace('\\', '/');
            while (clean.StartsWith("./", StringComparison.Ordinal))
            {
                clean = clean.Substring(2);
            }
            clean = clean.TrimStart('/');
            return $"{attr}={outQuote}{dictPrefix}{clean}{outQuote}{trailing}";
        });
    }

    public static string CleanSelectedLookupText(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        string collapsed = MultiWhitespaceRegex.Replace(raw.Replace('\u00A0', ' '), " ");
        int start = 0;
        int end = collapsed.Length - 1;
        while (start <= end && IsTrimChar(collapsed[start])) start++;
        while (end >= start && IsTrimChar(collapsed[end])) end--;
        return start > end ? string.Empty : collapsed.Substring(start, end - start + 1);
    }

    private static bool IsTrimChar(char ch) =>
        char.IsWhiteSpace(ch) || LookupEdgeTrimChars.Contains(ch);
}

