using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using EreadWindows.Core.Models;

namespace EreadWindows.Core.Documents;

/// <summary>
/// Zero-dependency EPUB 2 / EPUB 3 loader built on System.IO.Compression + XDocument.
/// Streams internal images/stylesheets directly from the archive without writing temp files to disk.
/// </summary>
public static class EpubDocumentLoader
{
    private static readonly Regex ScriptTagRegex = new(
        @"<script\b[^>]*>[\s\S]*?</script>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BodyInnerRegex = new(
        @"<body\b[^>]*>([\s\S]*?)</body>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TitleTagRegex = new(
        @"<title\b[^>]*>([\s\S]*?)</title>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FirstHeadingRegex = new(
        @"<h[1-3]\b[^>]*>([\s\S]*?)</h[1-3]>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HtmlTagsRegex = new(
        @"<[^>]+>",
        RegexOptions.Compiled);

    private static readonly Regex StylesheetLinkRegex = new(
        @"<link\b[^>]*rel\s*=\s*[""'][^""']*stylesheet[^""']*[""'][^>]*href\s*=\s*[""']([^""']+)[""'][^>]*>|<link\b[^>]*href\s*=\s*[""']([^""']+)[""'][^>]*rel\s*=\s*[""']*stylesheet[^""']*[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed record ManifestItem(string Id, string FullZipPath, string MediaType, string Properties);

    public static LoadedReflowableDocument LoadFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("EPUB 文件不存在。", filePath);
        }

        var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        ZipArchive? archive = null;
        try
        {
            archive = new ZipArchive(fileStream, ZipArchiveMode.Read, leaveOpen: false);
            var entryMap = BuildEntryLookup(archive);

            string opfPath = ResolveOpfPath(archive, entryMap)
                ?? throw new InvalidDataException("无法在 EPUB 中找到有效的 OPF 目录文件。");

            string opfDir = GetZipDirectory(opfPath);
            var opfDoc = ReadXmlEntry(archive, entryMap, opfPath)
                ?? throw new InvalidDataException("无法解析 EPUB 的 OPF 文件。");

            string fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
            string title = ExtractMetadataText(opfDoc, "title") ?? fallbackTitle;
            string? author = ExtractMetadataText(opfDoc, "creator");

            var manifest = ParseManifest(opfDoc, opfDir);
            var (spineIds, ncxId) = ParseSpine(opfDoc);

            var chapters = new List<ReadingChapter>();
            var chapterPathToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (string idRef in spineIds)
            {
                if (!manifest.TryGetValue(idRef, out var item))
                {
                    continue;
                }

                if (!IsHtmlMediaType(item.MediaType) &&
                    !item.FullZipPath.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) &&
                    !item.FullZipPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase) &&
                    !item.FullZipPath.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? rawHtml = ReadTextEntry(archive, entryMap, item.FullZipPath);
                if (rawHtml is null)
                {
                    continue;
                }

                string chapterDir = GetZipDirectory(item.FullZipPath);
                string bodyHtml = ExtractCleanBodyHtml(rawHtml);
                string chapterTitle = ExtractChapterTitle(rawHtml, chapters.Count + 1);
                var stylesheets = ExtractStylesheetHrefs(rawHtml, chapterDir);

                int idx = chapters.Count;
                chapters.Add(new ReadingChapter(
                    Index: idx,
                    Title: chapterTitle,
                    SourceHref: item.FullZipPath,
                    BodyHtml: bodyHtml,
                    BaseAssetDir: chapterDir,
                    StylesheetHrefs: stylesheets));

                chapterPathToIndex.TryAdd(item.FullZipPath, idx);
            }

            if (chapters.Count == 0)
            {
                throw new InvalidDataException("EPUB 中未找到可阅读的章节内容。");
            }

            var tocItems = ParseToc(archive, entryMap, manifest, ncxId, chapterPathToIndex);

            // Refine generic chapter titles using TOC labels when available
            var chapterTitlesFromToc = new Dictionary<int, string>();
            foreach (var toc in tocItems)
            {
                if (toc.ChapterIndex >= 0 && toc.ChapterIndex < chapters.Count &&
                    !chapterTitlesFromToc.ContainsKey(toc.ChapterIndex) &&
                    !string.IsNullOrWhiteSpace(toc.Title))
                {
                    chapterTitlesFromToc[toc.ChapterIndex] = toc.Title;
                }
            }

            for (int i = 0; i < chapters.Count; i++)
            {
                if (chapterTitlesFromToc.TryGetValue(i, out string? tocTitle))
                {
                    chapters[i] = chapters[i] with { Title = tocTitle };
                }
            }

            if (tocItems.Count == 0)
            {
                for (int i = 0; i < chapters.Count; i++)
                {
                    tocItems.Add(new ReadingTocItem(chapters[i].Title, i, Anchor: null, Depth: 0));
                }
            }

            var archiveLock = new object();
            bool disposed = false;
            var ownedArchive = archive;
            archive = null; // Ownership transferred to LoadedReflowableDocument

            ResourcePayload? ResolveAsset(string rawAssetPath)
            {
                string normalized = LoadedReflowableDocument.NormalizeZipPath(rawAssetPath);
                lock (archiveLock)
                {
                    if (disposed)
                    {
                        return null;
                    }

                    if (!entryMap.TryGetValue(normalized, out var entry))
                    {
                        return null;
                    }

                    using var es = entry.Open();
                    using var ms = new MemoryStream();
                    es.CopyTo(ms);
                    return new ResourcePayload(GuessMimeType(normalized), ms.ToArray());
                }
            }

            void DisposeArchive()
            {
                lock (archiveLock)
                {
                    if (!disposed)
                    {
                        disposed = true;
                        ownedArchive.Dispose();
                    }
                }
            }

            return new LoadedReflowableDocument(
                documentId: Guid.NewGuid().ToString("N")[..12],
                kind: ReadingDocumentKind.Epub,
                filePath: filePath,
                title: title,
                author: author,
                chapters: chapters,
                tocItems: tocItems,
                assetResolver: ResolveAsset,
                disposeAction: DisposeArchive);
        }
        catch
        {
            archive?.Dispose();
            fileStream.Dispose();
            throw;
        }
    }

    private static Dictionary<string, ZipArchiveEntry> BuildEntryLookup(ZipArchive archive)
    {
        var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue; // Directory entry
            }

            string normalized = LoadedReflowableDocument.NormalizeZipPath(entry.FullName);
            map.TryAdd(normalized, entry);
        }
        return map;
    }

    private static string? ResolveOpfPath(ZipArchive archive, Dictionary<string, ZipArchiveEntry> entryMap)
    {
        var containerDoc = ReadXmlEntry(archive, entryMap, "META-INF/container.xml");
        if (containerDoc is not null)
        {
            var rootfile = containerDoc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("rootfile", StringComparison.OrdinalIgnoreCase));
            string? fullPath = rootfile?.Attribute("full-path")?.Value;
            if (!string.IsNullOrWhiteSpace(fullPath))
            {
                string norm = LoadedReflowableDocument.NormalizeZipPath(fullPath);
                if (entryMap.ContainsKey(norm))
                {
                    return norm;
                }
            }
        }

        // Fallback: first .opf file in archive
        return entryMap.Keys.FirstOrDefault(k => k.EndsWith(".opf", StringComparison.OrdinalIgnoreCase));
    }

    private static string? ExtractMetadataText(XDocument opfDoc, string localName)
    {
        var el = opfDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase) &&
                                 !string.IsNullOrWhiteSpace(e.Value));
        return el?.Value.Trim();
    }

    private static Dictionary<string, ManifestItem> ParseManifest(XDocument opfDoc, string opfDir)
    {
        var map = new Dictionary<string, ManifestItem>(StringComparer.OrdinalIgnoreCase);
        var manifestEl = opfDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName.Equals("manifest", StringComparison.OrdinalIgnoreCase));
        if (manifestEl is null)
        {
            return map;
        }

        foreach (var itemEl in manifestEl.Elements().Where(e => e.Name.LocalName.Equals("item", StringComparison.OrdinalIgnoreCase)))
        {
            string? id = itemEl.Attribute("id")?.Value;
            string? href = itemEl.Attribute("href")?.Value;
            string mediaType = itemEl.Attribute("media-type")?.Value ?? string.Empty;
            string properties = itemEl.Attribute("properties")?.Value ?? string.Empty;

            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(href))
            {
                continue;
            }

            string fullPath = LoadedReflowableDocument.NormalizeZipPath(
                string.IsNullOrEmpty(opfDir) ? href : $"{opfDir}/{href}");
            map[id] = new ManifestItem(id, fullPath, mediaType, properties);
        }

        return map;
    }

    private static (List<string> SpineIds, string? NcxId) ParseSpine(XDocument opfDoc)
    {
        var ids = new List<string>();
        var spineEl = opfDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName.Equals("spine", StringComparison.OrdinalIgnoreCase));
        if (spineEl is null)
        {
            return (ids, null);
        }

        string? ncxId = spineEl.Attribute("toc")?.Value;
        foreach (var itemRef in spineEl.Elements().Where(e => e.Name.LocalName.Equals("itemref", StringComparison.OrdinalIgnoreCase)))
        {
            string? idref = itemRef.Attribute("idref")?.Value;
            if (!string.IsNullOrWhiteSpace(idref))
            {
                ids.Add(idref);
            }
        }

        return (ids, ncxId);
    }

    private static List<ReadingTocItem> ParseToc(
        ZipArchive archive,
        Dictionary<string, ZipArchiveEntry> entryMap,
        Dictionary<string, ManifestItem> manifest,
        string? ncxId,
        Dictionary<string, int> chapterPathToIndex)
    {
        // 1. Prefer EPUB 3 Navigation Document (properties="nav")
        var navItem = manifest.Values.FirstOrDefault(m =>
            m.Properties.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(p => p.Equals("nav", StringComparison.OrdinalIgnoreCase)));
        if (navItem is not null)
        {
            var navToc = ParseEpub3Nav(archive, entryMap, navItem.FullZipPath, chapterPathToIndex);
            if (navToc.Count > 0)
            {
                return navToc;
            }
        }

        // 2. Fall back to EPUB 2 NCX
        ManifestItem? ncxItem = null;
        if (!string.IsNullOrWhiteSpace(ncxId) && manifest.TryGetValue(ncxId, out var byId))
        {
            ncxItem = byId;
        }
        ncxItem ??= manifest.Values.FirstOrDefault(m =>
            m.MediaType.Equals("application/x-dtbncx+xml", StringComparison.OrdinalIgnoreCase) ||
            m.FullZipPath.EndsWith(".ncx", StringComparison.OrdinalIgnoreCase));

        if (ncxItem is not null)
        {
            return ParseEpub2Ncx(archive, entryMap, ncxItem.FullZipPath, chapterPathToIndex);
        }

        return [];
    }

    private static List<ReadingTocItem> ParseEpub3Nav(
        ZipArchive archive,
        Dictionary<string, ZipArchiveEntry> entryMap,
        string navPath,
        Dictionary<string, int> chapterPathToIndex)
    {
        var items = new List<ReadingTocItem>();
        var doc = ReadXmlEntry(archive, entryMap, navPath);
        if (doc is null)
        {
            return items;
        }

        string navDir = GetZipDirectory(navPath);
        var tocNav = doc.Descendants()
            .FirstOrDefault(e =>
                e.Name.LocalName.Equals("nav", StringComparison.OrdinalIgnoreCase) &&
                e.Attributes().Any(a =>
                    a.Name.LocalName.Equals("type", StringComparison.OrdinalIgnoreCase) &&
                    a.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Any(t => t.Equals("toc", StringComparison.OrdinalIgnoreCase))))
            ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("nav", StringComparison.OrdinalIgnoreCase));

        if (tocNav is null)
        {
            return items;
        }

        var rootOl = tocNav.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("ol", StringComparison.OrdinalIgnoreCase));
        if (rootOl is not null)
        {
            CollectNavListItems(rootOl, navDir, depth: 0, chapterPathToIndex, items);
        }

        return items;
    }

    private static void CollectNavListItems(
        XElement ol,
        string navDir,
        int depth,
        Dictionary<string, int> chapterPathToIndex,
        List<ReadingTocItem> output)
    {
        foreach (var li in ol.Elements().Where(e => e.Name.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase)))
        {
            var anchor = li.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("a", StringComparison.OrdinalIgnoreCase));
            if (anchor is not null)
            {
                string label = NormalizeWhitespace(anchor.Value);
                string? href = anchor.Attribute("href")?.Value;
                if (!string.IsNullOrWhiteSpace(label) && !string.IsNullOrWhiteSpace(href))
                {
                    var resolved = ResolveChapterIndex(href, navDir, chapterPathToIndex);
                    if (resolved.HasValue)
                    {
                        output.Add(new ReadingTocItem(label, resolved.Value.ChapterIndex, resolved.Value.Anchor, Math.Min(depth, 3)));
                    }
                }
            }

            foreach (var childOl in li.Elements().Where(e => e.Name.LocalName.Equals("ol", StringComparison.OrdinalIgnoreCase)))
            {
                CollectNavListItems(childOl, navDir, depth + 1, chapterPathToIndex, output);
            }
        }
    }

    private static List<ReadingTocItem> ParseEpub2Ncx(
        ZipArchive archive,
        Dictionary<string, ZipArchiveEntry> entryMap,
        string ncxPath,
        Dictionary<string, int> chapterPathToIndex)
    {
        var items = new List<ReadingTocItem>();
        var doc = ReadXmlEntry(archive, entryMap, ncxPath);
        if (doc is null)
        {
            return items;
        }

        string ncxDir = GetZipDirectory(ncxPath);
        var navMap = doc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName.Equals("navMap", StringComparison.OrdinalIgnoreCase));
        if (navMap is null)
        {
            return items;
        }

        CollectNavPoints(navMap, ncxDir, depth: 0, chapterPathToIndex, items);
        return items;
    }

    private static void CollectNavPoints(
        XElement parent,
        string ncxDir,
        int depth,
        Dictionary<string, int> chapterPathToIndex,
        List<ReadingTocItem> output)
    {
        foreach (var navPoint in parent.Elements().Where(e => e.Name.LocalName.Equals("navPoint", StringComparison.OrdinalIgnoreCase)))
        {
            var labelText = navPoint.Elements()
                .FirstOrDefault(e => e.Name.LocalName.Equals("navLabel", StringComparison.OrdinalIgnoreCase))?
                .Elements()
                .FirstOrDefault(e => e.Name.LocalName.Equals("text", StringComparison.OrdinalIgnoreCase))?
                .Value;

            string? src = navPoint.Elements()
                .FirstOrDefault(e => e.Name.LocalName.Equals("content", StringComparison.OrdinalIgnoreCase))?
                .Attribute("src")?.Value;

            if (!string.IsNullOrWhiteSpace(labelText) && !string.IsNullOrWhiteSpace(src))
            {
                var resolved = ResolveChapterIndex(src, ncxDir, chapterPathToIndex);
                if (resolved.HasValue)
                {
                    output.Add(new ReadingTocItem(
                        NormalizeWhitespace(labelText),
                        resolved.Value.ChapterIndex,
                        resolved.Value.Anchor,
                        Math.Min(depth, 3)));
                }
            }

            CollectNavPoints(navPoint, ncxDir, depth + 1, chapterPathToIndex, output);
        }
    }

    private static (int ChapterIndex, string? Anchor)? ResolveChapterIndex(
        string rawHref,
        string baseDir,
        Dictionary<string, int> chapterPathToIndex)
    {
        string pathPart = rawHref.Trim();
        string? anchor = null;
        int hashIdx = pathPart.IndexOf('#');
        if (hashIdx >= 0)
        {
            anchor = hashIdx + 1 < pathPart.Length ? pathPart.Substring(hashIdx + 1) : null;
            pathPart = pathPart.Substring(0, hashIdx);
        }

        string fullPath = LoadedReflowableDocument.NormalizeZipPath(
            string.IsNullOrEmpty(baseDir) ? pathPart : $"{baseDir}/{pathPart}");

        if (chapterPathToIndex.TryGetValue(fullPath, out int index))
        {
            return (index, anchor);
        }

        string fileName = Path.GetFileName(fullPath);
        if (!string.IsNullOrEmpty(fileName))
        {
            foreach (var kv in chapterPathToIndex)
            {
                if (string.Equals(Path.GetFileName(kv.Key), fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return (kv.Value, anchor);
                }
            }
        }

        return null;
    }

    private static string ExtractCleanBodyHtml(string rawHtml)
    {
        string noScripts = ScriptTagRegex.Replace(rawHtml, string.Empty);
        var bodyMatch = BodyInnerRegex.Match(noScripts);
        return bodyMatch.Success ? bodyMatch.Groups[1].Value.Trim() : noScripts.Trim();
    }

    private static string ExtractChapterTitle(string rawHtml, int oneBasedChapterNumber)
    {
        var headingMatch = FirstHeadingRegex.Match(rawHtml);
        if (headingMatch.Success)
        {
            string text = NormalizeWhitespace(WebUtility.HtmlDecode(HtmlTagsRegex.Replace(headingMatch.Groups[1].Value, " ")));
            if (!string.IsNullOrWhiteSpace(text) && text.Length <= 80)
            {
                return text;
            }
        }

        var titleMatch = TitleTagRegex.Match(rawHtml);
        if (titleMatch.Success)
        {
            string text = NormalizeWhitespace(WebUtility.HtmlDecode(HtmlTagsRegex.Replace(titleMatch.Groups[1].Value, " ")));
            if (!string.IsNullOrWhiteSpace(text) &&
                !text.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
                text.Length <= 80)
            {
                return text;
            }
        }

        return $"第 {oneBasedChapterNumber} 章";
    }

    private static List<string> ExtractStylesheetHrefs(string rawHtml, string chapterDir)
    {
        var list = new List<string>();
        foreach (Match m in StylesheetLinkRegex.Matches(rawHtml))
        {
            string href = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (string.IsNullOrWhiteSpace(href) ||
                href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string resolved = LoadedReflowableDocument.NormalizeZipPath(
                string.IsNullOrEmpty(chapterDir) ? href : $"{chapterDir}/{href}");
            if (!list.Contains(resolved, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(resolved);
            }
        }
        return list;
    }

    private static XDocument? ReadXmlEntry(ZipArchive archive, Dictionary<string, ZipArchiveEntry> entryMap, string zipPath)
    {
        string? text = ReadTextEntry(archive, entryMap, zipPath);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return XDocument.Parse(text, LoadOptions.None);
        }
        catch
        {
            // Strip DOCTYPE if external DTD causes parser rejection
            string withoutDoctype = Regex.Replace(text, @"<!DOCTYPE\b[^>]*>", string.Empty, RegexOptions.IgnoreCase);
            try
            {
                return XDocument.Parse(withoutDoctype, LoadOptions.None);
            }
            catch
            {
                return null;
            }
        }
    }

    private static string? ReadTextEntry(ZipArchive archive, Dictionary<string, ZipArchiveEntry> entryMap, string zipPath)
    {
        if (!entryMap.TryGetValue(zipPath, out var entry))
        {
            return null;
        }

        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string GetZipDirectory(string zipPath)
    {
        int idx = zipPath.LastIndexOf('/');
        return idx > 0 ? zipPath.Substring(0, idx) : string.Empty;
    }

    private static bool IsHtmlMediaType(string mediaType) =>
        mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeWhitespace(string s) =>
        Regex.Replace(s ?? string.Empty, @"\s+", " ").Trim();

    private static string GuessMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".bmp" => "image/bmp",
        ".css" => "text/css; charset=utf-8",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".xhtml" => "application/xhtml+xml; charset=utf-8",
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".mp3" => "audio/mpeg",
        ".ogg" => "audio/ogg",
        ".mp4" => "video/mp4",
        _ => "application/octet-stream"
    };
}
