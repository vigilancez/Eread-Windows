# Eread

[简体中文](README.md) | **English** · [Website](https://vigilancez.github.io/Eread-Windows/) · [Download v1.3.0 Portable](https://github.com/vigilancez/Eread-Windows/releases/download/v1.3.0/Eread-v1.3.0-win-x64.zip)

**Intensive English reading, offline dictionary lookups, AI breakdowns, and Anki-ready vocabulary tracking — all on one screen.**

Eread is a free, open-source native WinUI 3 desktop workspace built for deep English reading on Windows. It seamlessly unites **PDF / EPUB / local interactive HTML picture books & embedded Web reading**, a **zero-copy offline MDict engine**, **DeepSeek / ChatGPT / Gemini multi-AI assistants**, and an **Anki-ready floating lookup history window**.

> **Windows 10 / 11 (x64)** · **Portable (No .NET install required)** · **GPL-3.0 Open Source** · **~76.5 MB**

![Eread 3-Pane Workspace: Offline MDict Dictionary with Lemmatization, Local Interactive HTML Picture Book with Collapsible Address Bar, and Gemini AI Breakdown](docs/assets/media/hero-workspace.png)

| Offline Dictionary | Document, Picture Book & Web Reading | Multi-AI Assistant |
| :--- | :--- | :--- |
| Zero-copy `.mdx` mounting, persistent search bar (`Ctrl+K`), lemmatization & `.spx` audio | PDF / EPUB / TXT / Markdown / local `.html` interactive books / web / clipboard with multi-tab session restore | One-click DeepSeek (default) / ChatGPT / Gemini switching with persistent local login |

---

## Core Scenarios

Crafted around a real intensive English reading workflow without UI bloat — from opening offline interactive picture books, web articles, and academic PDFs, to breaking down phrases, to exporting Anki review cards cleanly without losing focus.

### 01 · Interactive Picture Books & Local HTML — CORS-Free Loading, Collapsible Address Bar & Web Box Selection

Purpose-built for offline interactive picture books (such as local HTML graded readers) and live web pages — uniting interactive books, offline dictionaries, and AI assistants on a single screen.

- **CORS-Free Local HTML & Folder Support**: Drag & drop `.html` / `.htm` files or folders containing `index.html`, or paste local paths / `file:///` URLs into the address bar. Eread maps each folder to a deterministic local virtual host with full `localStorage` persistence and restart session restore.
- **One-Click Collapsible Address Bar**: Toggle **`Address Bar: Off`** in the reader header to maximize space for illustrated books and web pages; press `Ctrl+L` anytime to expand and focus it instantly.
- **Unified `Alt + Left-Drag` Rectangular Selection**: Single clicks stay native to interactive book controls, double-click looks up words, and holding **`Alt + Left-Drag`** draws a clean marquee box to pick exact words without snagging illustrations or sidebars.

---

### 02 · Instant Lookup & AI Breakdown — Unified 7-Button Highlight Menu Across All 3 Panes

The Reader, Offline Dictionary, and AI Assistant share the exact same 7-button Highlight Menu (`Lookup / Literal / Why / Context / AI Word / Read Aloud / Copy`). You can even highlight unfamiliar words inside dictionary definitions to look them up again or ask AI, with automatic two-row wrapping in narrow panes.

- **High-Performance Offline MDict Engine**: Point directly to local folders to recursively mount `.mdx` / `.mdd` and external CSS/JS files with zero copying; supports lemmatization, `.spx` audio playback, and a persistent top search bar (`Ctrl+K`).
- **Seamless Multi-AI Switching**: Built-in **DeepSeek (default)**, **ChatGPT**, and **Gemini** with persistent local login sessions; all 5 AI prompt templates are fully customizable in Settings.
- **Narrow-Pane "AI Word" & "Read Aloud"**: *AI Word* outputs compact phonetics, contextual meaning (with automatic phrase detection), core nuance, and examples; *Read Aloud* cleans broken line wraps before sending to AI so you can tap the native voice button under Gemini / ChatGPT replies.

![Demo: Real-time dual offline MDX dictionary lookup and lemmatization](docs/assets/media/demo-dict-lookup.gif)

---

### 03 · Distraction-Free Efficiency — Silent Mode, Rectangular Box Selection & Mouse Side Buttons

Popups can distract during long reading sessions, and two-column papers or illustrated pages break normal text selection. Eread hides heavy-duty ergonomics beneath a minimalist surface — instant when needed, invisible when not.

- **Universal PDF & Web Rectangular Selection**: Hold `Alt + Left-Drag` to draw a clean box selection across multi-column academic papers, web articles, and illustrated picture books without crossing columns.
- **Silent Mode + Custom Mouse Side Buttons**: Toggle **`Highlight Menu: Off`** in the reader header so selections never pop up over text automatically; bind your favorite actions to **custom keyboard shortcuts or mouse side buttons (`XButton1` / `XButton2`)** in Settings for effortless one-handed reading, and **right-click any selection** anytime to summon the full menu on demand.
- **On-Demand Smart Tabs & Drag-to-Reorder Panes**: Automatically hides the tab strip for single documents and expands for multiple documents/webpages/clipboards with full restart restore; drag any pane header left or right to reorder the three panes freely.

![Demo: Switching to Silent Reading Mode via the Highlight Menu header toggle](docs/assets/media/demo-silent-mode.gif)

---

### 04 · Vocabulary Retention & Anki Export — Floating Lookup History with Original Context & Source

Press `Ctrl+H` or click the history button in the dictionary header to open an independent always-on-top window (remembering its position and size) that turns every lookup into a context-rich review card.

- **Automatic Full-Paragraph Context & Source Attribution**: Deduplicates by canonical dictionary headword, tracks lookup counts and PDF pages, and saves the full paragraph context and source (book / chapter / page / webpage / clipboard) from the first lookup, with collapsible 2-line previews that expand inline on click.
- **Instant High-Frequency Filtering**: Search by headword, source, context, or page number, sort by lookup frequency, or filter stubborn words (`≥2× / ≥3×`) in one click.
- **One-Click CSV / Markdown / JSON Export**: Exports `word`, `count`, `pages`, `source`, and `context` ready for direct Anki import or AI batch flashcard generation.

![Demo: Floating Lookup History window expanding full context and filtering high-frequency words](docs/assets/media/demo-anki-history.gif)

---

## Download & Quick Start

1. Download the latest portable archive **[`Eread-v1.3.0-win-x64.zip`](https://github.com/vigilancez/Eread-Windows/releases/download/v1.3.0/Eread-v1.3.0-win-x64.zip)** from [Releases](https://github.com/vigilancez/Eread-Windows/releases).
2. **Extract the entire archive** to any folder and double-click **`Eread.exe`** in the root directory (self-contained — no `.NET` runtime install required; keep the sibling `app/` directory intact, and right-click `Eread.exe` → *Create shortcut* if you want a desktop icon).
3. **Getting Started**:
   - **Open Reading Material**: Drag & drop `.pdf` / `.epub` / `.txt` / `.md` / `.html` files (or an interactive book folder with `index.html`) or press `Ctrl+O`; press `Ctrl+L` for the embedded Web Reader (Bing / Google / local HTML paths, with a collapsible address bar); copy any English text and press `Ctrl+Shift+V` to open a clipboard tab.
   - **Mount Offline Dictionaries**: Click the floating gear button (or press `Ctrl+,`) → **Dictionary Management** → select your local `.mdx` folder (zero-copy).
   - **Switch AI Assistants**: Switch between **DeepSeek / ChatGPT / Gemini** anytime from the AI pane header dropdown.
   - Open the built-in guide anytime via **Settings → User Guide**.

> **System Requirements**: Windows 10 (1809+) or Windows 11 (64-bit `x64`). If prompted on older Windows 10 builds, install the [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/).

---

## Build from Source

Requires **.NET 8 SDK** (Windows x64):

```powershell
# Build main app (Release x64)
dotnet build EreadWindows\EreadWindows.csproj -c Release -p:Platform=x64

# Run all unit tests
dotnet test EreadWindows.Tests\EreadWindows.Tests.csproj -c Release

# Package self-contained portable Release ZIP (output in dist\)
powershell -ExecutionPolicy Bypass -File .\scripts\publish-release.ps1
```

---

## License & Acknowledgments

Open-sourced under the [GNU General Public License v3.0 (GPL-3.0)](LICENSE). Feature development and documentation were assisted by **Google Antigravity**, built with:

- [Windows App SDK / WinUI 3](https://github.com/microsoft/WindowsAppSDK) · [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)
- [PDFium](https://pdfium.googlesource.com/pdfium/) / [PDFiumCore](https://github.com/Dtronix/PDFiumCore) · [SpeexSharp](https://github.com/SpeexSharp/SpeexSharp) · [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)
