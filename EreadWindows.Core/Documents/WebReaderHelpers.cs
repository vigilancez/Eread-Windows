using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EreadWindows.Core.Models;

namespace EreadWindows.Core.Documents;

public sealed record LocalWebTarget(
    string FilePath,
    string FolderPath,
    string VirtualHostName,
    string VirtualUrl,
    string DisplayPath,
    string QueryAndFragment);

/// <summary>
/// Parses local HTML file/folder/file:// inputs and maps them deterministically to per-folder
/// WebView2 virtual hostnames so local web readers run CORS-free with persistent storage.
/// </summary>
public static class LocalWebMappingHelper
{
    public const string VirtualHostPrefix = "local-";
    public const string VirtualHostSuffix = ".eread.local";

    private static readonly Regex WindowsOrUncPathRegex = new(
        @"^(?:[A-Za-z]:[\\/]|\\\\[^\\\/]+[\\/][^\\\/]+)",
        RegexOptions.Compiled);

    public static bool IsSupportedLocalHtmlExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path);
        return string.Equals(ext, ".html", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".htm", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsLocalVirtualHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        return host.StartsWith(VirtualHostPrefix, StringComparison.OrdinalIgnoreCase) &&
               host.EndsWith(VirtualHostSuffix, StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildVirtualHostName(string folderPath)
    {
        string normalized = NormalizePathForHash(folderPath);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        string hex12 = Convert.ToHexString(hash).ToLowerInvariant()[..12];
        return $"{VirtualHostPrefix}{hex12}{VirtualHostSuffix}";
    }

    public static bool TryParseLocalInput(
        string? rawInput,
        out LocalWebTarget target,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        target = null!;
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return false;
        }

        string cleaned = StripMatchingQuotes(rawInput.Trim());
        if (cleaned.Length == 0)
        {
            return false;
        }

        string candidatePath;
        string queryAndFragment = string.Empty;

        if (cleaned.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(cleaned, UriKind.Absolute, out var fileUri) || !fileUri.IsFile)
            {
                return false;
            }

            candidatePath = fileUri.LocalPath;
            queryAndFragment = fileUri.Query + fileUri.Fragment;
        }
        else if (WindowsOrUncPathRegex.IsMatch(cleaned) || Path.IsPathRooted(cleaned))
        {
            int suffixIdx = cleaned.IndexOfAny(new[] { '?', '#' });
            if (suffixIdx >= 0)
            {
                string prefix = cleaned[..suffixIdx];
                if (IsSupportedLocalHtmlExtension(prefix))
                {
                    candidatePath = prefix;
                    queryAndFragment = cleaned[suffixIdx..];
                }
                else
                {
                    candidatePath = cleaned;
                }
            }
            else
            {
                candidatePath = cleaned;
            }
        }
        else
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(candidatePath);
        }
        catch
        {
            return false;
        }

        if (!IsSupportedLocalHtmlExtension(fullPath))
        {
            var checkDir = directoryExists ?? Directory.Exists;
            var checkFile = fileExists ?? File.Exists;
            if (!checkDir(fullPath))
            {
                return false;
            }

            string indexHtml = Path.Combine(fullPath, "index.html");
            string indexHtm = Path.Combine(fullPath, "index.htm");
            if (checkFile(indexHtml))
            {
                fullPath = indexHtml;
            }
            else if (checkFile(indexHtm))
            {
                fullPath = indexHtm;
            }
            else
            {
                return false;
            }
        }

        string? folderPath = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return false;
        }

        string fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        string virtualHost = BuildVirtualHostName(folderPath);
        string escapedFileName = Uri.EscapeDataString(fileName);
        string virtualUrl = $"https://{virtualHost}/{escapedFileName}{queryAndFragment}";
        string displayPath = fullPath + queryAndFragment;

        target = new LocalWebTarget(
            FilePath: fullPath,
            FolderPath: folderPath,
            VirtualHostName: virtualHost,
            VirtualUrl: virtualUrl,
            DisplayPath: displayPath,
            QueryAndFragment: queryAndFragment);
        return true;
    }

    public static bool TryExtractLocalFilePath(string? value, out string localFilePath)
    {
        if (TryParseLocalInput(value, out var target, fileExists: _ => false, directoryExists: _ => false))
        {
            localFilePath = target.FilePath;
            return true;
        }

        localFilePath = string.Empty;
        return false;
    }

    public static bool TryResolveVirtualUrlToDisplayPath(
        string? virtualUrl,
        IReadOnlyDictionary<string, string> hostToFolder,
        out string displayPath,
        out string localFilePath)
    {
        displayPath = string.Empty;
        localFilePath = string.Empty;

        if (string.IsNullOrWhiteSpace(virtualUrl) || hostToFolder is null || hostToFolder.Count == 0)
        {
            return false;
        }

        if (!Uri.TryCreate(virtualUrl, UriKind.Absolute, out var uri) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !hostToFolder.TryGetValue(uri.Host, out string? folderPath) ||
            string.IsNullOrWhiteSpace(folderPath))
        {
            return false;
        }

        try
        {
            string normalizedFolder = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string relPath = uri.AbsolutePath.TrimStart('/');
            if (string.IsNullOrEmpty(relPath))
            {
                relPath = "index.html";
            }

            string[] parts = relPath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.UnescapeDataString)
                .ToArray();
            string combined = parts.Length == 0
                ? normalizedFolder
                : Path.Combine(new[] { normalizedFolder }.Concat(parts).ToArray());
            string resolvedFull = Path.GetFullPath(combined);

            if (!resolvedFull.StartsWith(normalizedFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(resolvedFull, normalizedFolder, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            localFilePath = resolvedFull;
            displayPath = resolvedFull + uri.Query + uri.Fragment;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsLocalWebReference(string? urlOrPath)
    {
        if (string.IsNullOrWhiteSpace(urlOrPath)) return false;
        if (TryExtractLocalFilePath(urlOrPath, out _)) return true;

        if (Uri.TryCreate(urlOrPath.Trim(), UriKind.Absolute, out var uri))
        {
            return uri.IsFile || IsLocalVirtualHost(uri.Host);
        }

        return false;
    }

    private static string StripMatchingQuotes(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1].Trim();
        }
        return value;
    }

    private static string NormalizePathForHash(string folderPath)
    {
        try
        {
            return Path.GetFullPath(folderPath.Trim())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .ToLowerInvariant();
        }
        catch
        {
            return folderPath.Trim().TrimEnd('\\', '/').ToLowerInvariant();
        }
    }
}

/// <summary>
/// Resolves address bar inputs (URLs, local HTML paths, vs. search queries for Bing/Google) and formats web source labels.
/// </summary>
public static class WebNavigationHelper
{
    private static readonly Regex DomainLikeRegex = new(
        @"^(?:localhost(?::\d+)?|(?:\d{1,3}\.){3}\d{1,3}(?::\d+)?|(?:[a-zA-Z0-9-]+\.)+[a-zA-Z]{2,}(?::\d+)?)(?:[/?#].*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string? ResolveAddressInput(string? rawInput, WebSearchEngineKind engine)
    {
        string trimmed = (rawInput ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (LocalWebMappingHelper.TryParseLocalInput(trimmed, out var localTarget))
        {
            return localTarget.DisplayPath;
        }

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(trimmed, UriKind.Absolute, out var abs) ? abs.AbsoluteUri : trimmed;
        }

        if (!trimmed.Any(char.IsWhiteSpace) && DomainLikeRegex.IsMatch(trimmed))
        {
            bool useHttp = trimmed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ||
                           trimmed.StartsWith("127.0.0.1", StringComparison.OrdinalIgnoreCase);
            string candidate = (useHttp ? "http://" : "https://") + trimmed;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            {
                return uri.AbsoluteUri;
            }
        }

        string encoded = Uri.EscapeDataString(trimmed);
        return engine == WebSearchEngineKind.Google
            ? $"https://www.google.com/search?q={encoded}"
            : $"https://www.bing.com/search?q={encoded}";
    }

    public static string GetEngineDisplayName(WebSearchEngineKind engine) =>
        engine == WebSearchEngineKind.Google ? "Google" : "Bing";

    public static string DeriveShortTitleFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return "英文精读起始页";
        }

        if (LocalWebMappingHelper.TryExtractLocalFilePath(url, out string localPath))
        {
            string fileName = Path.GetFileNameWithoutExtension(localPath);
            if (string.Equals(fileName, "index", StringComparison.OrdinalIgnoreCase))
            {
                string? dirPath = Path.GetDirectoryName(localPath);
                string parentName = !string.IsNullOrWhiteSpace(dirPath)
                    ? Path.GetFileName(dirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    : string.Empty;
                if (!string.IsNullOrWhiteSpace(parentName))
                {
                    return parentName;
                }
            }

            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return fileName;
            }
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            string host = uri.Host;
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            {
                host = host[4..];
            }
            return host;
        }

        return url.Length > 28 ? url[..28] + "…" : url;
    }

    public static string FormatWebSourceLabel(string? pageTitle, string? url)
    {
        string cleanTitle = (pageTitle ?? string.Empty)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

        if (cleanTitle.Length > 56)
        {
            cleanTitle = cleanTitle[..56].TrimEnd() + "…";
        }

        if (LocalWebMappingHelper.IsLocalWebReference(url))
        {
            return !string.IsNullOrWhiteSpace(cleanTitle)
                ? cleanTitle
                : DeriveShortTitleFromUrl(url);
        }

        string host = string.Empty;

        if (!string.IsNullOrWhiteSpace(url) &&
            Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            !string.IsNullOrWhiteSpace(uri.Host))
        {
            host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                ? uri.Host[4..]
                : uri.Host;
        }

        if (!string.IsNullOrWhiteSpace(cleanTitle) && !string.IsNullOrWhiteSpace(host))
        {
            return $"{cleanTitle} ({host})";
        }

        if (!string.IsNullOrWhiteSpace(cleanTitle))
        {
            return cleanTitle;
        }

        return !string.IsNullOrWhiteSpace(host) ? host : "网页精读";
    }
}

/// <summary>
/// Builds a clean, zero-dependency, theme-aware English intensive reading start page.
/// </summary>
public static class WebStartPageBuilder
{
    public static string BuildHtml(bool darkMode, WebSearchEngineKind engine)
    {
        string engineName = WebNavigationHelper.GetEngineDisplayName(engine);
        string bg = darkMode ? "#141923" : "#FAF9F6";
        string cardBg = darkMode ? "#1E293B" : "#FFFFFF";
        string border = darkMode ? "#334155" : "#E2E8F0";
        string fg = darkMode ? "#E5EAF2" : "#0F172A";
        string muted = darkMode ? "#94A3B8" : "#64748B";
        string accent = darkMode ? "#60A5FA" : "#2563EB";
        string accentBg = darkMode ? "rgba(59,130,246,0.14)" : "#EFF6FF";
        string inputBg = darkMode ? "#0F172A" : "#F8FAFC";

        return $$"""
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>英文精读起始页</title>
<style>
  :root {
    --bg: {{bg}};
    --card: {{cardBg}};
    --border: {{border}};
    --fg: {{fg}};
    --muted: {{muted}};
    --accent: {{accent}};
    --accent-bg: {{accentBg}};
    --input-bg: {{inputBg}};
  }
  * { box-sizing: border-box; }
  html, body {
    margin: 0;
    padding: 0;
    background: var(--bg);
    color: var(--fg);
    font-family: 'Segoe UI', 'Microsoft YaHei UI', system-ui, -apple-system, sans-serif;
    min-height: 100vh;
  }
  .wrap {
    max-width: 720px;
    margin: 0 auto;
    padding: 46px 24px 64px;
  }
  .hero {
    text-align: center;
    margin-bottom: 28px;
  }
  .badge {
    display: inline-block;
    font-size: 12px;
    font-weight: 600;
    color: var(--accent);
    background: var(--accent-bg);
    padding: 4px 12px;
    border-radius: 999px;
    margin-bottom: 12px;
  }
  h1 {
    margin: 0 0 8px;
    font-size: 24px;
    font-weight: 700;
    letter-spacing: -0.01em;
  }
  .sub {
    margin: 0;
    font-size: 13.5px;
    color: var(--muted);
    line-height: 1.6;
  }
  .search-form {
    display: flex;
    gap: 8px;
    margin: 24px 0 30px;
  }
  .search-input {
    flex: 1;
    height: 42px;
    padding: 0 14px;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--input-bg);
    color: var(--fg);
    font-size: 14px;
    outline: none;
  }
  .search-input:focus {
    border-color: var(--accent);
  }
  .search-btn {
    height: 42px;
    padding: 0 18px;
    border: none;
    border-radius: 10px;
    background: var(--accent);
    color: #fff;
    font-size: 13.5px;
    font-weight: 600;
    cursor: pointer;
    white-space: nowrap;
  }
  .search-btn:hover { opacity: 0.92; }
  .sec-title {
    font-size: 12px;
    font-weight: 600;
    color: var(--muted);
    margin: 0 0 10px 2px;
    letter-spacing: 0.03em;
  }
  .grid {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(156px, 1fr));
    gap: 10px;
  }
  .site-card {
    display: flex;
    flex-direction: column;
    gap: 4px;
    padding: 12px 13px;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--card);
    color: var(--fg);
    text-decoration: none;
    transition: border-color 0.14s ease, transform 0.12s ease;
  }
  .site-card:hover {
    border-color: var(--accent);
    transform: translateY(-1px);
  }
  .site-name {
    font-size: 13.5px;
    font-weight: 600;
  }
  .site-desc {
    font-size: 11.5px;
    color: var(--muted);
    line-height: 1.4;
  }
  .tips {
    margin-top: 26px;
    padding: 13px 15px;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--card);
    font-size: 12.5px;
    color: var(--muted);
    line-height: 1.7;
  }
  .tips strong { color: var(--fg); }
</style>
</head>
<body>
  <div class="wrap">
    <div class="hero">
      <div class="badge">Eread 网页精读</div>
      <h1>在真实网页里沉浸式精读英文</h1>
      <p class="sub">支持登录外刊、技术博客与本地离线 HTML 互动网页 · 双击单词查离线词典 · 拖选触发 AI 翻译与朗读</p>
    </div>

    <form class="search-form" id="start-search-form">
      <input class="search-input" id="start-search-input" type="text" placeholder="输入英文网址（如 bbc.com）、本地 HTML 路径或使用 {{WebUtility.HtmlEncode(engineName)}} 搜索…" autocomplete="off" />
      <button class="search-btn" type="submit">前往 / 搜索</button>
    </form>

    <div class="sec-title">常用开放英文精读站点</div>
    <div class="grid">
      <a class="site-card" href="https://en.wikipedia.org/wiki/Main_Page">
        <span class="site-name">Wikipedia</span>
        <span class="site-desc">英文维基百科 · 每日精选长文</span>
      </a>
      <a class="site-card" href="https://www.bbc.com/news">
        <span class="site-name">BBC News</span>
        <span class="site-desc">英式新闻精读与时事报道</span>
      </a>
      <a class="site-card" href="https://www.theguardian.com/international">
        <span class="site-name">The Guardian</span>
        <span class="site-desc">免费高质量深度评论与特写</span>
      </a>
      <a class="site-card" href="https://www.npr.org/">
        <span class="site-name">NPR</span>
        <span class="site-desc">美式公共广播 · 清晰地道表达</span>
      </a>
      <a class="site-card" href="https://aeon.co/">
        <span class="site-name">Aeon Essays</span>
        <span class="site-desc">人文科学深度英文随笔</span>
      </a>
      <a class="site-card" href="https://learningenglish.voanews.com/">
        <span class="site-name">VOA Learning</span>
        <span class="site-desc">分级慢速英语新闻与词汇</span>
      </a>
      <a class="site-card" href="https://news.ycombinator.com/">
        <span class="site-name">Hacker News</span>
        <span class="site-desc">硅谷科技与工程前沿英文文章</span>
      </a>
      <a class="site-card" href="https://www.gutenberg.org/">
        <span class="site-name">Project Gutenberg</span>
        <span class="site-desc">7 万+ 公版经典英文原著</span>
      </a>
    </div>

    <div class="tips">
      <strong>快捷提示：</strong>
      按 <strong>Ctrl+L</strong> 随时聚焦地址栏 · 网页内<strong>双击单词</strong>查词典、<strong>拖选段落</strong>弹二级菜单 ·
      支持直接拖入本地 <strong>.html</strong> 文件或在地址栏粘贴本地路径 / <strong>file:///</strong> 打开离线互动网页 ·
      按住 <strong>Ctrl + 点击链接</strong> 可在多标签栏新开网页标签。
    </div>
  </div>
  <script>
    (function() {
      var form = document.getElementById('start-search-form');
      var input = document.getElementById('start-search-input');
      if (form && input) {
        form.addEventListener('submit', function(e) {
          e.preventDefault();
          var q = (input.value || '').trim();
          if (!q) return;
          if (window.chrome && window.chrome.webview) {
            window.chrome.webview.postMessage(JSON.stringify({ type: 'startPageNavigate', query: q }));
          }
        });
      }
    })();
  </script>
</body>
</html>
""";
    }
}
