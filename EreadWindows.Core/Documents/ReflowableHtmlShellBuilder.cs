using System.Net;
using System.Text;

namespace EreadWindows.Core.Documents;

/// <summary>
/// Wraps an EPUB chapter, TXT, Markdown, or clipboard body into a responsive, theme-aware HTML document
/// with a unified word-tap, drag-selection, context-extraction, right-click, and shortcut JS bridge.
/// </summary>
public static class ReflowableHtmlShellBuilder
{
    public static string BuildChapterHtml(
        LoadedReflowableDocument doc,
        int chapterIndex,
        bool darkMode,
        int zoomPercent,
        string? anchorId = null)
    {
        if (doc.Chapters.Count == 0)
        {
            return "<!DOCTYPE html><html><body></body></html>";
        }

        int safeIndex = Math.Clamp(chapterIndex, 0, doc.Chapters.Count - 1);
        var chapter = doc.Chapters[safeIndex];
        int safeZoom = Math.Clamp(zoomPercent, 60, 220);

        var sb = new StringBuilder(chapter.BodyHtml.Length + 8192);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\" />");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />");
        sb.AppendLine($"<title>{WebUtility.HtmlEncode(chapter.Title)}</title>");

        if (doc.Kind == ReadingDocumentKind.Epub)
        {
            string basePath = string.IsNullOrEmpty(chapter.BaseAssetDir)
                ? $"/reader/doc/{Uri.EscapeDataString(doc.DocumentId)}/asset/"
                : $"/reader/doc/{Uri.EscapeDataString(doc.DocumentId)}/asset/{EscapePathSegments(chapter.BaseAssetDir)}/";
            sb.AppendLine($"<base href=\"{basePath}\" />");

            if (chapter.StylesheetHrefs is not null)
            {
                foreach (string cssPath in chapter.StylesheetHrefs)
                {
                    string href = $"/reader/doc/{Uri.EscapeDataString(doc.DocumentId)}/asset/{EscapePathSegments(cssPath)}";
                    sb.AppendLine($"<link rel=\"stylesheet\" href=\"{href}\" />");
                }
            }
        }

        sb.AppendLine("<style id=\"eread-reader-style\">");
        sb.AppendLine(ReaderCss);
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");

        string themeClass = darkMode ? "eread-dark" : "eread-light";
        string fontPx = (17.0 * safeZoom / 100.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        sb.AppendLine($"<body class=\"{themeClass}\" style=\"--eread-font-size:{fontPx}px;\">");

        sb.AppendLine("<main id=\"eread-article\" class=\"eread-article\">");
        if (doc.Kind is ReadingDocumentKind.Text or ReadingDocumentKind.Clipboard)
        {
            sb.AppendLine($"<header class=\"eread-doc-header\"><h1>{WebUtility.HtmlEncode(doc.Title)}</h1></header>");
        }
        else if (doc.Kind == ReadingDocumentKind.Epub)
        {
            sb.AppendLine("<header class=\"eread-epub-bar\">");
            sb.AppendLine($"<span class=\"eread-epub-book\">{WebUtility.HtmlEncode(doc.Title)}</span>");
            if (!string.IsNullOrWhiteSpace(chapter.Title) &&
                !chapter.Title.Equals(doc.Title, StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"<span class=\"eread-epub-sep\">·</span><span class=\"eread-epub-chap\">{WebUtility.HtmlEncode(chapter.Title)}</span>");
            }
            sb.AppendLine("</header>");
        }

        sb.AppendLine("<div id=\"eread-content\" class=\"eread-content\">");
        sb.AppendLine(chapter.BodyHtml);
        sb.AppendLine("</div>");

        if (doc.Chapters.Count > 1)
        {
            bool hasPrev = safeIndex > 0;
            bool hasNext = safeIndex < doc.Chapters.Count - 1;
            sb.AppendLine("<nav class=\"eread-chapter-nav\" aria-label=\"章节导航\">");
            sb.AppendLine(hasPrev
                ? $"<button type=\"button\" class=\"eread-nav-btn\" data-nav-chapter=\"{safeIndex - 1}\">‹ 上一章</button>"
                : "<span class=\"eread-nav-spacer\"></span>");
            sb.AppendLine($"<span class=\"eread-nav-progress\">{safeIndex + 1} / {doc.Chapters.Count}</span>");
            sb.AppendLine(hasNext
                ? $"<button type=\"button\" class=\"eread-nav-btn eread-nav-primary\" data-nav-chapter=\"{safeIndex + 1}\">下一章 ›</button>"
                : "<span class=\"eread-nav-spacer\"></span>");
            sb.AppendLine("</nav>");
        }

        sb.AppendLine("</main>");

        string encodedAnchor = string.IsNullOrWhiteSpace(anchorId)
            ? "null"
            : System.Text.Json.JsonSerializer.Serialize(anchorId);
        sb.AppendLine("<script>");
        sb.AppendLine($"window.__ereadInitialAnchor = {encodedAnchor};");
        sb.AppendLine(ReaderBridgeScript);
        sb.AppendLine("</script>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }

    private static string EscapePathSegments(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join("/", parts.Select(Uri.EscapeDataString));
    }

    private const string ReaderCss = """
        :root {
          --eread-font-size: 17px;
        }
        html, body {
          margin: 0 !important;
          padding: 0 !important;
          min-height: 100%;
          -webkit-font-smoothing: antialiased;
        }
        body.eread-light {
          background: #FAF9F6 !important;
          color: #1E293B !important;
        }
        body.eread-dark {
          background: #141923 !important;
          color: #E2E8F0 !important;
        }
        body.eread-dark * {
          color: inherit;
          border-color: #2B3548 !important;
        }
        body.eread-dark a {
          color: #60A5FA !important;
        }
        body.eread-dark pre, body.eread-dark code, body.eread-dark blockquote {
          background: #1D2535 !important;
        }
        body.eread-dark img {
          filter: brightness(0.92);
        }
        .eread-article {
          max-width: 720px;
          margin: 0 auto !important;
          padding: 26px 32px 96px 32px !important;
          font-family: "Georgia", "Charter", "Segoe UI", "Microsoft YaHei UI", serif !important;
          font-size: var(--eread-font-size) !important;
          line-height: 1.78 !important;
          word-wrap: break-word;
          overflow-wrap: break-word;
        }
        .eread-content, .eread-content p, .eread-content li, .eread-content div {
          font-size: inherit !important;
          line-height: inherit !important;
        }
        .eread-content p {
          margin: 0 0 0.95em 0 !important;
          text-align: left;
        }
        .eread-doc-header h1 {
          font-size: 1.45em !important;
          line-height: 1.35 !important;
          margin: 0 0 18px 0 !important;
          padding-bottom: 12px;
          border-bottom: 1px solid rgba(148, 163, 184, 0.28);
          font-family: "Segoe UI", "Microsoft YaHei UI", sans-serif !important;
        }
        .eread-epub-bar {
          display: flex;
          flex-wrap: wrap;
          gap: 6px;
          align-items: center;
          font-family: "Segoe UI", "Microsoft YaHei UI", sans-serif !important;
          font-size: 12.5px !important;
          line-height: 1.4 !important;
          opacity: 0.65;
          margin-bottom: 20px;
          padding-bottom: 10px;
          border-bottom: 1px solid rgba(148, 163, 184, 0.25);
        }
        .eread-content h1, .eread-content h2, .eread-content h3, .eread-content h4 {
          line-height: 1.35 !important;
          margin: 1.35em 0 0.55em 0 !important;
        }
        .eread-content img, .eread-content svg {
          max-width: 100% !important;
          height: auto !important;
          display: block;
          margin: 14px auto;
          border-radius: 6px;
        }
        .eread-content blockquote {
          margin: 1em 0 !important;
          padding: 10px 16px !important;
          border-left: 3px solid #3B82F6 !important;
          background: rgba(59, 130, 246, 0.06);
          border-radius: 0 6px 6px 0;
        }
        .eread-content pre {
          padding: 12px 14px !important;
          border-radius: 8px;
          background: rgba(15, 23, 42, 0.06);
          overflow-x: auto;
          font-family: "Cascadia Code", "Consolas", monospace !important;
          font-size: 0.86em !important;
          line-height: 1.55 !important;
        }
        .eread-content code {
          font-family: "Cascadia Code", "Consolas", monospace !important;
          font-size: 0.88em !important;
          padding: 1px 5px;
          border-radius: 4px;
          background: rgba(15, 23, 42, 0.07);
        }
        .eread-content pre code {
          background: transparent !important;
          padding: 0;
        }
        .eread-content hr {
          border: none;
          border-top: 1px solid rgba(148, 163, 184, 0.35);
          margin: 22px 0;
        }
        .eread-content a {
          color: #2563EB;
          text-decoration: underline;
          text-underline-offset: 2px;
        }
        ::selection {
          background: rgba(59, 130, 246, 0.30);
        }
        .eread-chapter-nav {
          display: flex;
          align-items: center;
          justify-content: space-between;
          margin-top: 36px;
          padding-top: 18px;
          border-top: 1px solid rgba(148, 163, 184, 0.28);
          font-family: "Segoe UI", "Microsoft YaHei UI", sans-serif !important;
          user-select: none;
        }
        .eread-nav-btn {
          padding: 7px 16px;
          border-radius: 8px;
          border: 1px solid rgba(148, 163, 184, 0.45);
          background: transparent;
          color: inherit;
          font-size: 13px;
          font-weight: 600;
          cursor: pointer;
        }
        .eread-nav-btn:hover {
          background: rgba(59, 130, 246, 0.12);
          border-color: #3B82F6;
        }
        .eread-nav-primary {
          background: #2563EB !important;
          border-color: #2563EB !important;
          color: #FFFFFF !important;
        }
        .eread-nav-progress {
          font-size: 12.5px;
          opacity: 0.65;
        }
        .eread-nav-spacer {
          width: 84px;
        }
        .eread-empty {
          opacity: 0.6;
          text-align: center;
          margin-top: 40px !important;
        }
        """;

    private const string ReaderBridgeScript = """
        (function() {
          if (window.__ereadReaderBridgeInstalled) return;
          window.__ereadReaderBridgeInstalled = true;

          window.__ereadPdfShortcuts = [];
          var lastTappedKey = null;
          var pointerDownPos = null;
          var suppressNextClick = false;
          var scrollTimer = null;

          function post(msg) {
            try {
              if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage(msg);
              }
            } catch (e) {}
          }

          window.__ereadSetTheme = function(isDark) {
            document.body.classList.toggle('eread-dark', !!isDark);
            document.body.classList.toggle('eread-light', !isDark);
          };

          window.__ereadSetZoom = function(percent) {
            var p = Math.max(60, Math.min(220, Number(percent) || 100));
            document.body.style.setProperty('--eread-font-size', (17.0 * p / 100.0).toFixed(2) + 'px');
            setTimeout(emitCurrentSelectionRect, 30);
          };

          window.__ereadUpdateShortcuts = function(items) {
            window.__ereadPdfShortcuts = Array.isArray(items) ? items : [];
          };

          window.__ereadClearSelection = function() {
            lastTappedKey = null;
            var sel = window.getSelection ? window.getSelection() : null;
            if (sel && sel.removeAllRanges) {
              try { sel.removeAllRanges(); } catch (e) {}
            }
          };

          window.__ereadScrollToRatio = function(ratio) {
            var r = Math.max(0, Math.min(1, Number(ratio) || 0));
            var maxScroll = Math.max(0, document.documentElement.scrollHeight - window.innerHeight);
            window.scrollTo(0, Math.round(maxScroll * r));
          };

          window.__ereadScrollToAnchor = function(anchorId) {
            if (!anchorId) return;
            var el = document.getElementById(anchorId);
            if (!el) {
              try { el = document.querySelector('[name="' + CSS.escape(anchorId) + '"]'); } catch (e) {}
            }
            if (el && el.scrollIntoView) {
              el.scrollIntoView({ behavior: 'auto', block: 'start' });
            }
          };

          function isWordChar(ch) {
            return /[A-Za-z0-9'\u2019-]/.test(ch);
          }

          function trimEdgeWordPunct(s) {
            return (s || '').replace(/^[-'\u2019]+|[-'\u2019]+$/g, '');
          }

          function getBlockAncestor(node) {
            var el = node && node.nodeType === 3 ? node.parentElement : node;
            while (el && el !== document.body) {
              var tag = (el.tagName || '').toUpperCase();
              if (tag === 'P' || tag === 'LI' || tag === 'BLOCKQUOTE' || tag === 'DIV' || tag === 'TD' || tag === 'SECTION' || /^H[1-6]$/.test(tag)) {
                var txt = (el.innerText || el.textContent || '').trim();
                if (txt.length >= 20) return el;
              }
              el = el.parentElement;
            }
            return document.getElementById('eread-content') || document.body;
          }

          function extractContext(range, selectedText) {
            try {
              var block = getBlockAncestor(range.startContainer);
              var full = (block.innerText || block.textContent || '').replace(/\s+/g, ' ').trim();
              if (!full) return '';
              if (full.length <= 560) return full;
              var cleanSel = (selectedText || '').replace(/\s+/g, ' ').trim();
              var idx = cleanSel ? full.toLowerCase().indexOf(cleanSel.toLowerCase()) : -1;
              if (idx < 0) return full.slice(0, 520);
              var lo = Math.max(0, idx - 240);
              var hi = Math.min(full.length, idx + cleanSel.length + 240);
              while (lo > 0 && !/\s/.test(full[lo])) lo++;
              while (hi < full.length && !/\s/.test(full[hi - 1])) hi--;
              return full.slice(lo, hi).trim();
            } catch (e) {
              return '';
            }
          }

          function getRangeRect(range) {
            try {
              var r = range.getBoundingClientRect();
              if (r && (r.width > 0 || r.height > 0)) {
                return { left: r.left, top: r.top, right: r.right, bottom: r.bottom };
              }
              var rects = range.getClientRects();
              if (rects && rects.length > 0) {
                var f = rects[0];
                return { left: f.left, top: f.top, right: f.right, bottom: f.bottom };
              }
            } catch (e) {}
            return { left: 120, top: 120, right: 200, bottom: 145 };
          }

          function selectWordAtPoint(x, y) {
            var caret = null;
            if (document.caretRangeFromPoint) {
              caret = document.caretRangeFromPoint(x, y);
            } else if (document.caretPositionFromPoint) {
              var pos = document.caretPositionFromPoint(x, y);
              if (pos && pos.offsetNode) {
                caret = document.createRange();
                caret.setStart(pos.offsetNode, pos.offset);
                caret.setEnd(pos.offsetNode, pos.offset);
              }
            }
            if (!caret || !caret.startContainer || caret.startContainer.nodeType !== 3) {
              return null;
            }
            var node = caret.startContainer;
            var text = node.nodeValue || '';
            if (!text) return null;
            var offset = Math.min(Math.max(0, caret.startOffset), text.length - 1);
            if (!isWordChar(text[offset])) {
              if (offset > 0 && isWordChar(text[offset - 1])) {
                offset = offset - 1;
              } else {
                return null;
              }
            }
            var start = offset;
            var end = offset;
            while (start > 0 && isWordChar(text[start - 1])) start--;
            while (end + 1 < text.length && isWordChar(text[end + 1])) end++;

            while (start <= end && (text[start] === '-' || text[start] === "'" || text[start] === '\u2019')) start++;
            while (end >= start && (text[end] === '-' || text[end] === "'" || text[end] === '\u2019')) end--;
            if (start > end) return null;

            var word = text.slice(start, end + 1);
            if (!/[A-Za-z]/.test(word)) return null;

            var range = document.createRange();
            range.setStart(node, start);
            range.setEnd(node, end + 1);

            // Verify pointer is actually near the word bounding box (avoid selecting distant word when clicking margins)
            var box = range.getBoundingClientRect();
            if (x < box.left - 18 || x > box.right + 18 || y < box.top - 12 || y > box.bottom + 12) {
              return null;
            }

            var sel = window.getSelection();
            if (sel) {
              sel.removeAllRanges();
              sel.addRange(range);
            }

            var key = start + ':' + end + ':' + word.toLowerCase();
            var same = (lastTappedKey !== null && lastTappedKey.node === node && lastTappedKey.key === key);
            lastTappedKey = { node: node, key: key };

            return {
              text: word,
              context: extractContext(range, word),
              rect: getRangeRect(range),
              clickedSameWord: same
            };
          }

          function emitCurrentSelectionRect() {
            var sel = window.getSelection ? window.getSelection() : null;
            if (!sel || sel.rangeCount === 0 || sel.isCollapsed) return;
            var r = getRangeRect(sel.getRangeAt(0));
            post({ type: 'selectionRect', rect: r });
          }

          // Chapter navigation buttons & internal EPUB links
          document.addEventListener('click', function(e) {
            var navBtn = e.target && e.target.closest ? e.target.closest('[data-nav-chapter]') : null;
            if (navBtn) {
              e.preventDefault();
              var idx = parseInt(navBtn.getAttribute('data-nav-chapter'), 10);
              if (!isNaN(idx)) {
                post({ type: 'navigateChapter', chapterIndex: idx });
              }
              return;
            }

            var anchor = e.target && e.target.closest ? e.target.closest('a[href]') : null;
            if (anchor) {
              var href = anchor.getAttribute('href') || '';
              if (href && !/^https?:\/\//i.test(href) && !/^mailto:/i.test(href)) {
                e.preventDefault();
                post({ type: 'navigateHref', href: href });
                return;
              }
            }
          }, true);

          document.addEventListener('mousedown', function(e) {
            // Mouse side buttons (XButton1 = button 3, XButton2 = button 4)
            if (e.button === 3 || e.button === 4) {
              var sideVk = e.button === 3 ? 0x05 : 0x06;
              if (tryDispatchShortcut(sideVk, e.ctrlKey, e.altKey, e.shiftKey)) {
                e.preventDefault();
                e.stopPropagation();
              }
              return;
            }
            if (e.button === 0) {
              pointerDownPos = { x: e.clientX, y: e.clientY };
            }
          }, true);

          document.addEventListener('mouseup', function(e) {
            if (e.button !== 0) return;
            if (e.target && e.target.closest && e.target.closest('button, a')) return;

            var dx = pointerDownPos ? Math.abs(e.clientX - pointerDownPos.x) : 0;
            var dy = pointerDownPos ? Math.abs(e.clientY - pointerDownPos.y) : 0;
            pointerDownPos = null;

            // Ignore second mouseup of a double-click (handled by dblclick)
            if (e.detail >= 2) return;

            var sel = window.getSelection ? window.getSelection() : null;
            var selectedText = sel ? (sel.toString() || '').trim() : '';

            if (selectedText.length > 0 && (dx > 5 || dy > 5)) {
              lastTappedKey = null;
              var range = sel.getRangeAt(0);
              var isSingleWord = !/\s/.test(selectedText) && trimEdgeWordPunct(selectedText).length > 0 && selectedText.length <= 48;
              post({
                type: 'selection',
                text: selectedText,
                context: extractContext(range, selectedText),
                isWord: isSingleWord,
                rect: getRangeRect(range),
                clickedSameWord: false
              });
              return;
            }

            if (dx <= 5 && dy <= 5) {
              var hit = selectWordAtPoint(e.clientX, e.clientY);
              if (hit) {
                post({
                  type: 'selection',
                  text: hit.text,
                  context: hit.context,
                  isWord: true,
                  rect: hit.rect,
                  clickedSameWord: hit.clickedSameWord
                });
              } else {
                lastTappedKey = null;
                if (sel && !sel.isCollapsed) {
                  try { sel.removeAllRanges(); } catch (err) {}
                }
                post({ type: 'clearSelection' });
              }
            }
          }, true);

          document.addEventListener('dblclick', function(e) {
            if (e.target && e.target.closest && e.target.closest('button, a')) return;
            var hit = selectWordAtPoint(e.clientX, e.clientY);
            if (hit) {
              post({
                type: 'wordDoubleClick',
                text: hit.text,
                context: hit.context,
                rect: hit.rect
              });
            }
          }, true);

          document.addEventListener('contextmenu', function(e) {
            e.preventDefault();
            var sel = window.getSelection ? window.getSelection() : null;
            var selectedText = sel ? (sel.toString() || '').trim() : '';
            if (selectedText.length > 0 && sel.rangeCount > 0) {
              post({
                type: 'rightClick',
                rect: getRangeRect(sel.getRangeAt(0))
              });
              return;
            }

            // If nothing selected yet, try selecting the word directly under the right-click pointer
            var hit = selectWordAtPoint(e.clientX, e.clientY);
            if (hit) {
              post({
                type: 'selection',
                text: hit.text,
                context: hit.context,
                isWord: true,
                rect: hit.rect,
                clickedSameWord: false,
                forceShowMenu: true
              });
            }
          }, true);

          document.addEventListener('wheel', function(e) {
            if (!e.ctrlKey) return;
            e.preventDefault();
            post({ type: 'zoom', delta: e.deltaY < 0 ? 1 : -1 });
          }, { passive: false });

          window.addEventListener('scroll', function() {
            emitCurrentSelectionRect();
            if (scrollTimer) return;
            scrollTimer = setTimeout(function() {
              scrollTimer = null;
              var maxScroll = Math.max(1, document.documentElement.scrollHeight - window.innerHeight);
              var ratio = Math.max(0, Math.min(1, window.scrollY / maxScroll));
              post({ type: 'scroll', scrollRatio: ratio });
            }, 140);
          }, { passive: true });

          function tryDispatchShortcut(vk, ctrl, alt, shift) {
            var list = window.__ereadPdfShortcuts;
            if (!list || !list.length) return false;
            for (var i = 0; i < list.length; i++) {
              var item = list[i];
              if (item.vk === vk &&
                  !!item.ctrl === !!ctrl &&
                  !!item.alt === !!alt &&
                  !!item.shift === !!shift) {
                post({ type: 'pdfActionShortcut', action: item.action });
                return true;
              }
            }
            return false;
          }

          document.addEventListener('keydown', function(e) {
            if (e.repeat) return;
            var vk = e.keyCode || e.which || 0;
            if (vk === 27) { // Esc
              window.__ereadClearSelection();
              post({ type: 'clearSelection' });
              return;
            }
            if (tryDispatchShortcut(vk, e.ctrlKey, e.altKey, e.shiftKey)) {
              e.preventDefault();
              e.stopPropagation();
              return;
            }
            // Forward common host Ctrl shortcuts so they work seamlessly while reading
            if (e.ctrlKey && !e.altKey) {
              if (vk === 9 ||
                  (!e.shiftKey && (vk === 76 || vk === 79 || vk === 75 || vk === 72 || vk === 87 || vk === 49 || vk === 50 || vk === 51 || vk === 188)) ||
                  (e.shiftKey && (vk === 68 || vk === 86))) {
                e.preventDefault();
                e.stopPropagation();
                post({ type: 'hostShortcut', vk: vk, ctrl: true, shift: !!e.shiftKey });
              }
            }
          }, true);

          document.addEventListener('mousedown', function(e) {
            if (e.button !== 3 && e.button !== 4) return;
            var sel = window.getSelection ? window.getSelection() : null;
            if (!sel || sel.isCollapsed || !(sel.toString() || '').trim()) return;
            var vk = e.button === 3 ? 5 : 6;
            if (tryDispatchShortcut(vk, e.ctrlKey, e.altKey, e.shiftKey)) {
              e.preventDefault();
              e.stopPropagation();
            }
          }, true);

          if (window.__ereadInitialAnchor) {
            setTimeout(function() {
              window.__ereadScrollToAnchor(window.__ereadInitialAnchor);
            }, 40);
          }

          post({ type: 'ready' });
        })();
        """;
}

