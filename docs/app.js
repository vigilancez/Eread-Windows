(function () {
  "use strict";

  var cfg = window.EREAD_SITE_CONFIG || {};

  // 1. Bind text fields from site-config.js
  document.querySelectorAll("[data-bind]").forEach(function (el) {
    var key = el.getAttribute("data-bind");
    if (cfg[key]) {
      el.textContent = cfg[key];
    }
  });

  // 2. Toast helper
  var toastEl = document.getElementById("siteToast");
  var toastTimer = null;
  function showToast(msg) {
    if (!toastEl) return;
    toastEl.textContent = msg;
    toastEl.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(function () {
      toastEl.hidden = true;
    }, 3400);
  }

  // 3. Bind configurable download & social links (graceful placeholder if empty)
  document.querySelectorAll("[data-config-link]").forEach(function (link) {
    var key = link.getAttribute("data-config-link");
    var label = link.getAttribute("data-link-label") || "该链接";
    var url = (cfg[key] || "").trim();

    if (url) {
      link.setAttribute("href", url);
      if (/^https?:\/\//i.test(url)) {
        link.setAttribute("target", "_blank");
        link.setAttribute("rel", "noopener noreferrer");
      }
    } else {
      link.setAttribute("href", "#download-placeholder");
      link.addEventListener("click", function (e) {
        e.preventDefault();
        showToast("「" + label + "」链接暂未配置：可在 docs/site-config.js 的 " + key + " 字段填入地址。");
      });
    }
  });

  // 4. Light / Dark theme toggle
  var themeBtn = document.getElementById("themeToggleBtn");
  if (themeBtn) {
    themeBtn.addEventListener("click", function () {
      var cur = document.documentElement.getAttribute("data-theme") === "dark" ? "dark" : "light";
      var next = cur === "dark" ? "light" : "dark";
      document.documentElement.setAttribute("data-theme", next);
      try {
        localStorage.setItem("eread-site-theme", next);
      } catch (e) {}
    });
  }

  // 5. Hero GIF / PNG switch & Lightbox
  var heroImg = document.getElementById("heroMediaImg");
  var heroZoomBtn = document.getElementById("heroZoomBtn");
  var lightbox = document.getElementById("mediaLightbox");
  var lightboxImg = document.getElementById("lightboxImg");
  var lightboxCaption = document.getElementById("lightboxCaption");

  function openLightbox(src, caption) {
    if (!lightbox || !lightboxImg) return;
    lightboxImg.src = src;
    lightboxCaption.textContent = caption || "";
    lightbox.hidden = false;
    document.body.style.overflow = "hidden";
  }

  function closeLightbox() {
    if (!lightbox) return;
    lightbox.hidden = true;
    document.body.style.overflow = "";
  }

  document.querySelectorAll("[data-hero-mode]").forEach(function (btn) {
    btn.addEventListener("click", function () {
      var mode = btn.getAttribute("data-hero-mode");
      document.querySelectorAll("[data-hero-mode]").forEach(function (b) {
        var active = b === btn;
        b.classList.toggle("is-active", active);
        b.setAttribute("aria-selected", active ? "true" : "false");
      });
      if (heroImg) {
        heroImg.src = mode === "png" ? heroImg.getAttribute("data-png") : heroImg.getAttribute("data-gif");
      }
    });
  });

  if (heroImg) {
    heroImg.addEventListener("click", function () {
      openLightbox(heroImg.src, "Eread Windows 独立三栏工作区实拍（离线 MDX 词典 + PDF 精读 + AI 助手）");
    });
  }
  if (heroZoomBtn && heroImg) {
    heroZoomBtn.addEventListener("click", function () {
      openLightbox(heroImg.src, "Eread Windows 独立三栏工作区实拍（离线 MDX 词典 + PDF 精读 + AI 助手）");
    });
  }

  document.querySelectorAll("[data-lightbox]").forEach(function (el) {
    el.addEventListener("click", function () {
      openLightbox(el.getAttribute("data-lightbox"), el.getAttribute("data-caption") || "");
    });
  });

  document.querySelectorAll("[data-close-lightbox]").forEach(function (el) {
    el.addEventListener("click", closeLightbox);
  });

  document.addEventListener("keydown", function (e) {
    if (e.key === "Escape" && lightbox && !lightbox.hidden) {
      closeLightbox();
    }
  });

  // 6. Scenario 1: Interactive Web Reader Mode + Dark Mode Isolation Demo
  var webDemo = document.getElementById("webReaderDemo");
  var readerToggleBtn = document.getElementById("demoReaderToggle");
  var webDarkToggleBtn = document.getElementById("demoWebDarkToggle");
  var webDarkState = document.getElementById("demoWebDarkState");

  if (webDemo && readerToggleBtn) {
    readerToggleBtn.addEventListener("click", function () {
      var isPurified = webDemo.getAttribute("data-reader-mode") === "purified";
      webDemo.setAttribute("data-reader-mode", isPurified ? "original" : "purified");
      readerToggleBtn.textContent = isPurified ? "阅读模式" : "原网页";
    });
  }

  if (webDemo && webDarkToggleBtn && webDarkState) {
    webDarkToggleBtn.addEventListener("click", function () {
      var isDark = webDemo.getAttribute("data-app-dark") === "true";
      webDemo.setAttribute("data-app-dark", isDark ? "false" : "true");
      webDarkState.textContent = isDark ? "关" : "开";
    });
  }

  // 7. Scenario 2: Interactive 7-Key Highlight Menu Playground
  var hlOutput = document.getElementById("hlOutputBox");
  var hlSamples = {
    dict: "<strong>离线词典秒查（词形还原）：</strong> <code>oars</code> → 原形 <code>oar</code> /ɔːr/ <em>n.</em> 桨、橹（同步渲染本地多本 .mdx 词典与 .spx 真人发音）。",
    literal: "<strong>AI 字面直译：</strong> 桨板 和 船桨 是 长的 木头块，带着 宽的、扁平的 末端。（按句保留英文语序，适合拆解长难句结构）",
    why: "<strong>为什么这样理解：</strong> <code>with broad, flat ends</code> 作后置定语修饰 <code>pieces of wood</code>，<code>ends</code> 在这里指船桨入水那一侧的「末端/桨叶」。",
    context: "<strong>语境翻译：</strong> 船桨和划桨都是末端宽而扁的长木杆。（结合前后文关于早期独木舟的段落自然润色）",
    aiword: "<strong>AI 词解（窄栏紧凑版）：</strong> <code>oar</code> /ɔːr/ <em>n.</em> · <strong>语境义：</strong>船桨（通常架在船舷桨架上划动） · <strong>搭配：</strong><em>pull an oar / rest on one's oars</em>（歇口气）。",
    read: "<strong>纯净朗读稿：</strong> 已自动清洗断行与页码并发送给 AI → 直接点击 Gemini / ChatGPT 回复下方的网页语音按钮即可听自然跟读。",
    copy: "<strong>已复制到剪贴板：</strong> <code>Paddles and oars are long pieces of wood with broad, flat ends.</code>"
  };

  function setHighlightDemo(key) {
    if (!hlOutput || !hlSamples[key]) return;
    hlOutput.innerHTML = hlSamples[key];
    document.querySelectorAll("[data-hl-action]").forEach(function (btn) {
      btn.classList.toggle("is-active", btn.getAttribute("data-hl-action") === key);
    });
  }

  document.querySelectorAll("[data-hl-action]").forEach(function (btn) {
    btn.addEventListener("click", function () {
      var act = btn.getAttribute("data-hl-action");
      setHighlightDemo(act);
      if (act === "copy") {
        showToast("已演示「复制」动作 — 软件内三栏均支持一键复制选区");
      }
    });
  });
  setHighlightDemo("dict");

  // 8. Scenario 4: Anki Export Format Preview Tabs
  var exportCodeEl = document.getElementById("exportCodePreview");
  var exportSamples = {
    csv:
      "word,count,pages,source,context\n" +
      "\"oars\",1,\"831\",\"Ships and Boats.pdf · P.831\",\"Other boats used paddles or oars. Paddles and oars are long pieces of wood with broad, flat ends.\"\n" +
      "\"boats\",3,\"830\",\"Ships and Boats.pdf · P.830\",\"The first boats were carved from single logs. People used poles to push the boats.\"",
    md:
      "### oars (×1)\n" +
      "- **来源**：Ships and Boats.pdf · P.831\n" +
      "- **原句**：> Other boats used paddles or oars. Paddles and oars are long pieces of wood with broad, flat ends.\n\n" +
      "### boats (×3)\n" +
      "- **来源**：Ships and Boats.pdf · P.830\n" +
      "- **原句**：> The first boats were carved from single logs.",
    json:
      "[\n" +
      "  {\n" +
      "    \"word\": \"oars\",\n" +
      "    \"count\": 1,\n" +
      "    \"pages\": [831],\n" +
      "    \"source\": \"Ships and Boats.pdf · P.831\",\n" +
      "    \"context\": \"Other boats used paddles or oars. Paddles and oars are long pieces of wood with broad, flat ends.\"\n" +
      "  }\n" +
      "]"
  };

  function setExportFmt(fmt) {
    if (!exportCodeEl || !exportSamples[fmt]) return;
    exportCodeEl.textContent = exportSamples[fmt];
    document.querySelectorAll("[data-export-fmt]").forEach(function (tab) {
      tab.classList.toggle("is-active", tab.getAttribute("data-export-fmt") === fmt);
    });
  }

  document.querySelectorAll("[data-export-fmt]").forEach(function (tab) {
    tab.addEventListener("click", function () {
      setExportFmt(tab.getAttribute("data-export-fmt"));
    });
  });
  setExportFmt("csv");

  // 9. Scroll reveal observer
  var revealEls = document.querySelectorAll(".reveal");
  if ("IntersectionObserver" in window) {
    var io = new IntersectionObserver(
      function (entries) {
        entries.forEach(function (entry) {
          if (entry.isIntersecting) {
            entry.target.classList.add("is-visible");
            io.unobserve(entry.target);
          }
        });
      },
      { threshold: 0.08 }
    );
    revealEls.forEach(function (el) {
      io.observe(el);
    });
  } else {
    revealEls.forEach(function (el) {
      el.classList.add("is-visible");
    });
  }
})();
