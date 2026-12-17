namespace EreadWindows.Core.Documents;

/// <summary>
/// Generates the conservative selection/lookup bridge script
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

          // Universal Alt + Left-Drag rectangular marquee selection state & overlays
          var boxSelection = null;
          var boxDragging = false;
          var boxMoved = false;
          var boxStartX = 0;
          var boxStartY = 0;
          var suppressNextClick = false;
          var marqueeEl = null;
          var boxHlLayer = null;

          function ensureMarqueeEl() {
            if (!marqueeEl) {
              marqueeEl = document.createElement('div');
              marqueeEl.id = '__eread_marquee_box';
              marqueeEl.style.cssText = 'position:fixed;z-index:2147483646;pointer-events:none;border:1.5px dashed #2563EB;background:rgba(37,99,235,0.16);border-radius:3px;box-sizing:border-box;display:none;';
              (document.documentElement || document.body).appendChild(marqueeEl);
            }
            return marqueeEl;
          }

          function ensureBoxHlLayer() {
            if (!boxHlLayer) {
              boxHlLayer = document.createElement('div');
              boxHlLayer.id = '__eread_box_hl_layer';
              boxHlLayer.style.cssText = 'position:fixed;inset:0;z-index:2147483645;pointer-events:none;overflow:hidden;';
              (document.documentElement || document.body).appendChild(boxHlLayer);
            }
            return boxHlLayer;
          }

          function clearBoxSelection() {
            boxSelection = null;
            if (boxHlLayer) {
              boxHlLayer.textContent = '';
            }
          }

          window.__ereadClearSelection = function() {
            clearBoxSelection();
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
            if (boxSelection && boxSelection.items && boxSelection.items.length > 0) {
              var boxRect = renderBoxHighlights();
              if (boxRect) {
                boxSelection.rect = boxRect;
                post({ type: 'selectionRect', rect: boxRect });
              }
              return;
            }
            var sel = window.getSelection ? window.getSelection() : null;
            if (!sel || sel.rangeCount === 0 || sel.isCollapsed) return;
            var r = getRangeRect(sel.getRangeAt(0));
            post({ type: 'selectionRect', rect: r });
          }

          function renderBoxHighlights() {
            if (!boxSelection || !boxSelection.items || !boxSelection.items.length) return null;
            var layer = ensureBoxHlLayer();
            layer.textContent = '';
            var frag = document.createDocumentFragment();
            var measureRange = document.createRange();
            var uL = Infinity, uT = Infinity, uR = -Infinity, uB = -Infinity;
            var vw = window.innerWidth || document.documentElement.clientWidth || 1200;
            var vh = window.innerHeight || document.documentElement.clientHeight || 800;

            for (var i = 0; i < boxSelection.items.length; i++) {
              var it = boxSelection.items[i];
              try {
                measureRange.setStart(it.node, it.start);
                measureRange.setEnd(it.node, it.end);
                var r = measureRange.getBoundingClientRect();
                if (!r || r.width <= 0 || r.height <= 0) continue;
                if (r.left < uL) uL = r.left;
                if (r.top < uT) uT = r.top;
                if (r.right > uR) uR = r.right;
                if (r.bottom > uB) uB = r.bottom;
                if (r.bottom < -4 || r.top > vh + 4 || r.right < -4 || r.left > vw + 4) continue;
                var hl = document.createElement('div');
                hl.style.cssText = 'position:fixed;background:rgba(37,99,235,0.28);border-radius:2px;pointer-events:none;' +
                  'left:' + r.left.toFixed(1) + 'px;top:' + r.top.toFixed(1) + 'px;' +
                  'width:' + r.width.toFixed(1) + 'px;height:' + r.height.toFixed(1) + 'px;';
                frag.appendChild(hl);
              } catch (err) {}
            }
            layer.appendChild(frag);
            if (!isFinite(uL) || !isFinite(uT)) return null;
            return { left: uL, top: uT, right: uR, bottom: uB };
          }

          function extractWordsInBox(box) {
            if (!document.body) return null;
            var skippedTags = { SCRIPT: 1, STYLE: 1, NOSCRIPT: 1, TEMPLATE: 1, TEXTAREA: 1, INPUT: 1, SELECT: 1, OPTION: 1 };
            var hits = [];
            var measureRange = document.createRange();
            var walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, {
              acceptNode: function(node) {
                if (!node.nodeValue || !/\S/.test(node.nodeValue)) return NodeFilter.FILTER_REJECT;
                var p = node.parentElement;
                if (!p) return NodeFilter.FILTER_REJECT;
                if (p === marqueeEl || p === boxHlLayer || (boxHlLayer && boxHlLayer.contains(p))) {
                  return NodeFilter.FILTER_REJECT;
                }
                if (skippedTags[(p.tagName || '').toUpperCase()]) return NodeFilter.FILTER_REJECT;
                var cs = window.getComputedStyle ? window.getComputedStyle(p) : null;
                if (cs) {
                  if (cs.display === 'none' || cs.visibility === 'hidden' || cs.visibility === 'collapse') {
                    return NodeFilter.FILTER_REJECT;
                  }
                  var us = cs.userSelect || cs.webkitUserSelect || '';
                  if (us === 'none') return NodeFilter.FILTER_REJECT;
                  if (cs.display !== 'contents') {
                    var pr = p.getBoundingClientRect();
                    if (pr.width <= 0 || pr.height <= 0) return NodeFilter.FILTER_REJECT;
                    if (pr.right < box.left || pr.left > box.right || pr.bottom < box.top || pr.top > box.bottom) {
                      return NodeFilter.FILTER_REJECT;
                    }
                  }
                }
                return NodeFilter.FILTER_ACCEPT;
              }
            });

            var textNode;
            while ((textNode = walker.nextNode())) {
              var val = textNode.nodeValue;
              var re = /\S+/g;
              var m;
              while ((m = re.exec(val)) !== null) {
                var start = m.index;
                var end = start + m[0].length;
                try {
                  measureRange.setStart(textNode, start);
                  measureRange.setEnd(textNode, end);
                  var r = measureRange.getBoundingClientRect();
                  if (!r || r.width <= 0.5 || r.height <= 0.5) continue;
                  var iw = Math.min(r.right, box.right) - Math.max(r.left, box.left);
                  var ih = Math.min(r.bottom, box.bottom) - Math.max(r.top, box.top);
                  if (iw <= 0 || ih <= 0) continue;
                  var cx = (r.left + r.right) * 0.5;
                  var cy = (r.top + r.bottom) * 0.5;
                  var centerInside = cx >= box.left && cx <= box.right && cy >= box.top && cy <= box.bottom;
                  var overlapHit = (iw / r.width >= 0.30) && (ih / r.height >= 0.30);
                  if (centerInside || overlapHit) {
                    hits.push({
                      node: textNode,
                      start: start,
                      end: end,
                      word: m[0],
                      left: r.left,
                      top: r.top,
                      right: r.right,
                      bottom: r.bottom,
                      cy: cy,
                      h: r.height
                    });
                  }
                } catch (err) {}
              }
            }

            if (!hits.length) return null;

            hits.sort(function(a, b) {
              return a.top !== b.top ? a.top - b.top : a.left - b.left;
            });

            var lines = [];
            for (var i = 0; i < hits.length; i++) {
              var w = hits[i];
              var placed = false;
              for (var li = lines.length - 1; li >= 0; li--) {
                var line = lines[li];
                var tol = Math.max(w.h, line.avgH) * 0.55;
                if (Math.abs(w.cy - line.avgCy) <= tol) {
                  line.words.push(w);
                  var n = line.words.length;
                  line.avgCy = (line.avgCy * (n - 1) + w.cy) / n;
                  line.avgH = (line.avgH * (n - 1) + w.h) / n;
                  if (w.top < line.minTop) line.minTop = w.top;
                  placed = true;
                  break;
                }
              }
              if (!placed) {
                lines.push({ words: [w], avgCy: w.cy, avgH: w.h, minTop: w.top });
              }
            }

            lines.sort(function(a, b) { return a.minTop - b.minTop; });
            var orderedItems = [];
            var lineTexts = [];
            var uL = Infinity, uT = Infinity, uR = -Infinity, uB = -Infinity;

            for (var l = 0; l < lines.length; l++) {
              lines[l].words.sort(function(a, b) { return a.left - b.left; });
              var parts = [];
              for (var k = 0; k < lines[l].words.length; k++) {
                var it = lines[l].words[k];
                orderedItems.push({ node: it.node, start: it.start, end: it.end });
                parts.push(it.word);
                if (it.left < uL) uL = it.left;
                if (it.top < uT) uT = it.top;
                if (it.right > uR) uR = it.right;
                if (it.bottom > uB) uB = it.bottom;
              }
              lineTexts.push(parts.join(' '));
            }

            var selectedText = lineTexts.join(' ').replace(/\s+/g, ' ').trim();
            if (!selectedText) return null;

            var ctx = '';
            try {
              ctx = extractContext({ startContainer: orderedItems[0].node }, selectedText) || selectedText;
            } catch (e) {
              ctx = selectedText;
            }
            var isWord = /^[A-Za-z][A-Za-z'\u2019-]*$/.test(selectedText) && selectedText.length <= 42;
            return {
              text: selectedText,
              context: ctx,
              isWord: isWord,
              items: orderedItems,
              rect: { left: uL, top: uT, right: uR, bottom: uB }
            };
          }

          // Suppress unwanted navigation/download after Alt+Drag marquee
          document.addEventListener('click', function(e) {
            if (suppressNextClick) {
              e.preventDefault();
              e.stopPropagation();
              suppressNextClick = false;
              return;
            }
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

          // Conservative mode + Alt+Left-Drag rectangular marquee selection
          var downX = 0, downY = 0;
          document.addEventListener('mousedown', function(e) {
            if (e.button === 0 && e.altKey && !e.ctrlKey && !isEditableElement(e.target)) {
              e.preventDefault();
              e.stopPropagation();
              clearBoxSelection();
              try {
                var curSel = window.getSelection();
                if (curSel) curSel.removeAllRanges();
              } catch (err) {}
              boxDragging = true;
              boxMoved = false;
              boxStartX = e.clientX;
              boxStartY = e.clientY;
              document.documentElement.style.cursor = 'crosshair';
              return;
            }
            if (e.button === 0) {
              clearBoxSelection();
              downX = e.clientX;
              downY = e.clientY;
            }
          }, true);

          document.addEventListener('mousemove', function(e) {
            if (!boxDragging) return;
            e.preventDefault();
            var x0 = Math.min(boxStartX, e.clientX);
            var y0 = Math.min(boxStartY, e.clientY);
            var w = Math.abs(e.clientX - boxStartX);
            var h = Math.abs(e.clientY - boxStartY);
            if (!boxMoved && (w >= 5 || h >= 5)) {
              boxMoved = true;
            }
            if (boxMoved) {
              var box = ensureMarqueeEl();
              box.style.left = x0 + 'px';
              box.style.top = y0 + 'px';
              box.style.width = Math.max(1, w) + 'px';
              box.style.height = Math.max(1, h) + 'px';
              box.style.display = 'block';
            }
          }, true);

          document.addEventListener('mouseup', function(e) {
            if (boxDragging) {
              e.preventDefault();
              e.stopPropagation();
              boxDragging = false;
              document.documentElement.style.cursor = '';
              if (marqueeEl) marqueeEl.style.display = 'none';
              if (boxMoved) {
                suppressNextClick = true;
                setTimeout(function() { suppressNextClick = false; }, 80);
                var rect = {
                  left: Math.min(boxStartX, e.clientX),
                  top: Math.min(boxStartY, e.clientY),
                  right: Math.max(boxStartX, e.clientX),
                  bottom: Math.max(boxStartY, e.clientY)
                };
                var res = extractWordsInBox(rect);
                if (res && res.text) {
                  boxSelection = res;
                  var hlRect = renderBoxHighlights() || res.rect;
                  res.rect = hlRect;
                  post({
                    type: 'selection',
                    text: res.text,
                    context: res.context,
                    isWord: res.isWord,
                    rect: hlRect
                  });
                } else {
                  post({ type: 'clearSelection' });
                }
              }
              return;
            }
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

          window.addEventListener('blur', function() {
            if (boxDragging) {
              boxDragging = false;
              document.documentElement.style.cursor = '';
              if (marqueeEl) marqueeEl.style.display = 'none';
            }
          });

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
              return;
            }
            if (boxSelection && boxSelection.text) {
              e.preventDefault();
              var liveRect = renderBoxHighlights() || boxSelection.rect;
              post({
                type: 'rightClick',
                text: boxSelection.text,
                context: boxSelection.context,
                isWord: boxSelection.isWord,
                rect: liveRect
              });
            }
          }, true);

          document.addEventListener('copy', function(e) {
            if (isEditableElement(e.target)) return;
            var sel = window.getSelection ? window.getSelection() : null;
            var nativeText = sel ? (sel.toString() || '').trim() : '';
            if (!nativeText && boxSelection && boxSelection.text && e.clipboardData) {
              e.clipboardData.setData('text/plain', boxSelection.text);
              e.preventDefault();
            }
          }, true);

          var scrollRaf = 0;
          document.addEventListener('scroll', function() {
            if (scrollRaf) return;
            scrollRaf = requestAnimationFrame(function() {
              scrollRaf = 0;
              emitCurrentSelectionRect();
            });
          }, { passive: true, capture: true });

          function tryDispatchShortcut(vk, ctrl, alt, shift) {
            var list = window.__ereadPdfShortcuts;
            if (!list || !list.length) return false;
            var sel = window.getSelection ? window.getSelection() : null;
            var hasNativeSel = !!(sel && !sel.isCollapsed && (sel.toString() || '').trim().length > 0);
            var hasBoxSel = !!(boxSelection && boxSelection.text);
            if (!hasNativeSel && !hasBoxSel) return false;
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

        })();
        """;
}

