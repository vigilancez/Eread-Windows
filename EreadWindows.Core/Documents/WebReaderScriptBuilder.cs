namespace EreadWindows.Core.Documents;

/// <summary>
/// Generates the conservative selection/lookup bridge and live-DOM Readability extractor script
/// injected into web pages opened inside Eread's embedded WebReaderPane.
/// </summary>
public static class WebReaderScriptBuilder
{
    public static string BuildInjectedScript() => """
        (function() {
          if (window !== window.top) return;
          if (window.__ereadWebBridgeInstalled) return;
          window.__ereadWebBridgeInstalled = true;

          window.__ereadPdfShortcuts = window.__ereadPdfShortcuts || [];

          function post(obj) {
            try {
              if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage(JSON.stringify(obj));
              }
            } catch (e) {}
          }

          window.__ereadUpdateShortcuts = function(list) {
            window.__ereadPdfShortcuts = Array.isArray(list) ? list : [];
          };

          window.__ereadClearSelection = function() {
            try {
              var sel = window.getSelection();
              if (sel) sel.removeAllRanges();
            } catch (e) {}
          };

          function isEditableElement(el) {
            if (!el) return false;
            var cur = el.nodeType === 3 ? el.parentElement : el;
            while (cur && cur !== document.body) {
              var tag = (cur.tagName || '').toUpperCase();
              if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || cur.isContentEditable) {
                return true;
              }
              cur = cur.parentElement;
            }
            return false;
          }

          function isWordChar(ch) {
            return /[A-Za-z0-9'\u2019-]/.test(ch);
          }

          function getBlockAncestor(node) {
            var el = node && node.nodeType === 3 ? node.parentElement : node;
            while (el && el !== document.body) {
              var tag = (el.tagName || '').toUpperCase();
              if (tag === 'P' || tag === 'LI' || tag === 'BLOCKQUOTE' || tag === 'TD' || tag === 'ARTICLE' || tag === 'SECTION' || tag === 'DIV' || /^H[1-6]$/.test(tag)) {
                var txt = (el.innerText || el.textContent || '').trim();
                if (txt.length >= 24) return el;
              }
              el = el.parentElement;
            }
            return document.body;
          }

          function extractContext(range, selectedText) {
            try {
              var block = getBlockAncestor(range.startContainer);
              var full = (block.innerText || block.textContent || '').replace(/\s+/g, ' ').trim();
              if (!full) return '';
              if (full.length <= 600) return full;
              var cleanSel = (selectedText || '').replace(/\s+/g, ' ').trim();
              var idx = cleanSel ? full.toLowerCase().indexOf(cleanSel.toLowerCase()) : -1;
              if (idx < 0) return full.slice(0, 560);
              var lo = Math.max(0, idx - 260);
              var hi = Math.min(full.length, idx + cleanSel.length + 260);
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

          function emitCurrentSelectionRect() {
            var sel = window.getSelection ? window.getSelection() : null;
            if (!sel || sel.rangeCount === 0 || sel.isCollapsed) return;
            var r = getRangeRect(sel.getRangeAt(0));
            post({ type: 'selectionRect', rect: r });
          }

          // Ctrl+Click on any link -> open in a new Eread web tab
          document.addEventListener('click', function(e) {
            if (!e.ctrlKey || e.altKey || e.shiftKey || e.button !== 0) return;
            var link = e.target && e.target.closest ? e.target.closest('a[href]') : null;
            if (!link) return;
            var href = link.href || '';
            if (/^https?:\/\//i.test(href)) {
              e.preventDefault();
              e.stopPropagation();
              post({ type: 'openNewTab', url: href });
            }
          }, true);

          // Conservative mode: single clicks belong completely to the webpage.
          // Only drag-selection (mouseup with non-collapsed selection) and dblclick trigger Eread.
          var downX = 0, downY = 0;
          document.addEventListener('mousedown', function(e) {
            if (e.button === 0) {
              downX = e.clientX;
              downY = e.clientY;
            }
          }, true);

          document.addEventListener('mouseup', function(e) {
            if (e.button !== 0) return;
            if (isEditableElement(e.target)) return;

            var dx = e.clientX - downX;
            var dy = e.clientY - downY;
            var moved = (dx * dx + dy * dy) >= 25;

            setTimeout(function() {
              var sel = window.getSelection ? window.getSelection() : null;
              var selectedText = sel ? (sel.toString() || '').trim() : '';

              if (selectedText.length > 0 && sel.rangeCount > 0 && moved) {
                var range = sel.getRangeAt(0);
                var isWord = /^[A-Za-z][A-Za-z'\u2019-]*$/.test(selectedText) && selectedText.length <= 42;
                post({
                  type: 'selection',
                  text: selectedText,
                  context: extractContext(range, selectedText),
                  isWord: isWord,
                  rect: getRangeRect(range)
                });
                return;
              }

              if (!selectedText) {
                post({ type: 'clearSelection' });
              }
            }, 15);
          }, true);

          // Double-click any English word -> immediate offline lookup + selection
          document.addEventListener('dblclick', function(e) {
            if (isEditableElement(e.target)) return;
            setTimeout(function() {
              var sel = window.getSelection ? window.getSelection() : null;
              if (!sel || sel.rangeCount === 0) return;
              var raw = (sel.toString() || '').trim();
              var cleaned = raw.replace(/^[^A-Za-z]+|[^A-Za-z]+$/g, '');
              if (!cleaned || !/[A-Za-z]/.test(cleaned) || cleaned.length > 48 || /\s/.test(cleaned)) {
                return;
              }
              var range = sel.getRangeAt(0);
              post({
                type: 'wordDoubleClick',
                text: cleaned,
                context: extractContext(range, cleaned),
                rect: getRangeRect(range)
              });
            }, 10);
          }, true);

          // Right-click when text is selected -> summon Eread secondary menu on demand
          document.addEventListener('contextmenu', function(e) {
            if (isEditableElement(e.target)) return;
            var sel = window.getSelection ? window.getSelection() : null;
            var selectedText = sel ? (sel.toString() || '').trim() : '';
            if (selectedText.length > 0 && sel.rangeCount > 0) {
              e.preventDefault();
              var range = sel.getRangeAt(0);
              var isWord = /^[A-Za-z][A-Za-z'\u2019-]*$/.test(selectedText) && selectedText.length <= 42;
              post({
                type: 'rightClick',
                text: selectedText,
                context: extractContext(range, selectedText),
                isWord: isWord,
                rect: getRangeRect(range)
              });
            }
          }, true);

          window.addEventListener('scroll', function() {
            emitCurrentSelectionRect();
          }, { passive: true });

          function tryDispatchShortcut(vk, ctrl, alt, shift) {
            var list = window.__ereadPdfShortcuts;
            if (!list || !list.length) return false;
            var sel = window.getSelection ? window.getSelection() : null;
            var hasSel = !!(sel && !sel.isCollapsed && (sel.toString() || '').trim().length > 0);
            if (!hasSel) return false;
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
            var editable = isEditableElement(e.target);

            if (vk === 27) {
              window.__ereadClearSelection();
              post({ type: 'clearSelection' });
              return;
            }

            if (!editable && tryDispatchShortcut(vk, e.ctrlKey, e.altKey, e.shiftKey)) {
              e.preventDefault();
              e.stopPropagation();
              return;
            }

            // Forward host Ctrl shortcuts (Ctrl+L, Ctrl+Tab, Ctrl+W, Ctrl+O, Ctrl+Shift+V, Ctrl+1/2/3, etc.)
            if (e.ctrlKey && !e.altKey) {
              var isAlwaysHost = (vk === 9 || vk === 76 || vk === 87 || vk === 188 ||
                                  (!e.shiftKey && (vk === 79 || vk === 75 || vk === 72 || vk === 49 || vk === 50 || vk === 51)) ||
                                  (e.shiftKey && (vk === 68 || vk === 86)));
              if (isAlwaysHost && (!editable || vk === 76 || vk === 9 || vk === 87)) {
                e.preventDefault();
                e.stopPropagation();
                post({ type: 'hostShortcut', vk: vk, ctrl: true, shift: !!e.shiftKey });
              }
            }
          }, true);

          document.addEventListener('mousedown', function(e) {
            if (e.button !== 3 && e.button !== 4) return;
            var vk = e.button === 3 ? 5 : 6;
            if (tryDispatchShortcut(vk, e.ctrlKey, e.altKey, e.shiftKey)) {
              e.preventDefault();
              e.stopPropagation();
            }
          }, true);

          // Live-DOM Readability-style Article Extractor for One-Click Reader Mode
          window.__ereadExtractArticle = function() {
            try {
              var badRe = /(?:^|[\s_-])(nav|navbar|header|footer|sidebar|aside|menu|comment|comments|related|recommend|promo|advert|ad-|ads|banner|share|social|newsletter|subscribe|cookie|consent|popup|modal|breadcrumb|pagination|pager|toolbar|widget|author-box|meta-links)(?:$|[\s_-])/i;
              var goodRe = /(?:^|[\s_-])(article|content|post|entry|story|main|body|text|prose|markdown|readable)(?:$|[\s_-])/i;

              function getMeta(selector) {
                var el = document.querySelector(selector);
                return el ? (el.getAttribute('content') || el.textContent || '').trim() : '';
              }

              function linkDensity(el) {
                var totalText = (el.innerText || el.textContent || '').trim().length;
                if (totalText === 0) return 1;
                var linkLen = 0;
                var links = el.querySelectorAll('a');
                for (var i = 0; i < links.length; i++) {
                  linkLen += (links[i].innerText || links[i].textContent || '').trim().length;
                }
                return linkLen / totalText;
              }

              function scoreCandidate(el) {
                if (!el || el.nodeType !== 1) return -1;
                var style = window.getComputedStyle ? window.getComputedStyle(el) : null;
                if (style && (style.display === 'none' || style.visibility === 'hidden')) return -1;

                var clsId = (el.className && typeof el.className === 'string' ? el.className : '') + ' ' + (el.id || '');
                if (badRe.test(clsId) && !goodRe.test(clsId)) return -1;

                var paras = el.querySelectorAll('p, li, blockquote, pre');
                var textScore = 0;
                var longParaCount = 0;
                for (var i = 0; i < paras.length; i++) {
                  var p = paras[i];
                  var pCls = (p.className && typeof p.className === 'string' ? p.className : '') + ' ' + (p.id || '');
                  if (badRe.test(pCls)) continue;
                  var t = (p.innerText || p.textContent || '').trim();
                  if (t.length >= 25) {
                    textScore += Math.min(t.length, 450);
                    if (t.length >= 60) longParaCount++;
                  }
                }
                if (textScore < 180) return -1;

                var ld = linkDensity(el);
                var score = textScore * (1 - Math.min(ld, 0.85)) + longParaCount * 35;
                var tag = (el.tagName || '').toUpperCase();
                if (tag === 'ARTICLE') score *= 1.35;
                else if (tag === 'MAIN' || el.getAttribute('role') === 'main') score *= 1.2;
                if (goodRe.test(clsId)) score *= 1.18;
                return score;
              }

              var candidates = document.querySelectorAll('article, main, [role="main"], section, div');
              var bestEl = null;
              var bestScore = -1;
              for (var i = 0; i < candidates.length; i++) {
                var c = candidates[i];
                var s = scoreCandidate(c);
                if (s > bestScore) {
                  bestScore = s;
                  bestEl = c;
                }
              }

              if (!bestEl) {
                bestEl = document.body;
              }

              var clone = bestEl.cloneNode(true);

              // Remove non-content & boilerplate elements
              var removeSel = 'script, style, noscript, iframe, object, embed, form, input, button, select, textarea, svg, canvas, nav, aside, footer, header, [aria-hidden="true"], [role="navigation"], [role="banner"], [role="complementary"], [role="contentinfo"]';
              var toRemove = clone.querySelectorAll(removeSel);
              for (var j = 0; j < toRemove.length; j++) {
                toRemove[j].remove();
              }

              var allNodes = clone.querySelectorAll('*');
              for (var k = allNodes.length - 1; k >= 0; k--) {
                var node = allNodes[k];
                var cId = (node.className && typeof node.className === 'string' ? node.className : '') + ' ' + (node.id || '');
                if (cId.trim() && badRe.test(cId) && !goodRe.test(cId)) {
                  var txtLen = (node.textContent || '').trim().length;
                  if (txtLen < 800) {
                    node.remove();
                    continue;
                  }
                }

                // Resolve lazy-loaded image sources & absolutize URLs
                if (node.tagName === 'IMG') {
                  var rawSrc = node.getAttribute('src') || node.getAttribute('data-src') || node.getAttribute('data-original') || node.getAttribute('data-lazy-src') || '';
                  if (!rawSrc || rawSrc.indexOf('data:image/svg') === 0) {
                    node.remove();
                    continue;
                  }
                  try {
                    node.setAttribute('src', new URL(rawSrc, location.href).href);
                  } catch (err) {}
                  node.removeAttribute('srcset');
                  node.removeAttribute('sizes');
                  node.removeAttribute('loading');
                  node.removeAttribute('width');
                  node.removeAttribute('height');
                } else if (node.tagName === 'A') {
                  var rawHref = node.getAttribute('href') || '';
                  if (rawHref && rawHref.indexOf('javascript:') !== 0) {
                    try {
                      node.setAttribute('href', new URL(rawHref, location.href).href);
                    } catch (err) {}
                  }
                }

                // Strip noisy styling & event attributes
                var attrs = Array.prototype.slice.call(node.attributes || []);
                for (var a = 0; a < attrs.length; a++) {
                  var name = attrs[a].name.toLowerCase();
                  if (name !== 'href' && name !== 'src' && name !== 'alt' && name !== 'title' && name !== 'colspan' && name !== 'rowspan') {
                    node.removeAttribute(attrs[a].name);
                  }
                }
              }

              // Remove duplicate H1 inside article body if it matches extracted title
              var title = getMeta('meta[property="og:title"]') ||
                          (document.querySelector('article h1, main h1, h1') ? (document.querySelector('article h1, main h1, h1').innerText || '').trim() : '') ||
                          (document.title || '').trim();
              var firstH1 = clone.querySelector('h1');
              if (firstH1 && title && (firstH1.textContent || '').trim().toLowerCase() === title.toLowerCase()) {
                firstH1.remove();
              }

              var byline = getMeta('meta[name="author"]') ||
                           getMeta('meta[property="article:author"]') ||
                           (document.querySelector('[rel="author"]') ? (document.querySelector('[rel="author"]').innerText || '').trim() : '');
              var siteName = getMeta('meta[property="og:site_name"]') || '';

              return {
                ok: true,
                title: title,
                byline: byline,
                siteName: siteName,
                url: location.href,
                bodyHtml: clone.innerHTML
              };
            } catch (ex) {
              return { ok: false, error: String(ex) };
            }
          };
        })();
        """;
}

