# Eread

[简体中文](README.md) | **English**

A lightweight Windows intensive English reading workspace that combines **multi-format reading (PDF / EPUB / TXT / Markdown / embedded Web Reader / clipboard tabs)**, **offline MDict dictionaries**, **multi-AI assistants (DeepSeek / ChatGPT / Gemini)**, and **context-aware vocabulary lookup tracking** on a single minimalist screen.

![Eread 3-Pane Workspace: Offline MDict Dictionary with Search Bar, PDF Reader with 7-Button Highlight Menu, and AI Assistant](docs/assets/media/hero-workspace.jpg)

---

## Key Features

- **Multi-Format Reading & Smart Multi-Tab Workspace**
  - **Native local document rendering**: Native PDFium rendering for **PDF** (with full Unicode/CJK path support and zero-copy handling of large files), zero-temp-file **EPUB** 2/3 parser with slide-out Table of Contents, plus **TXT** and **Markdown** (auto-extracted heading TOC).
  - **Clipboard Intensive Reading (`Ctrl+Shift+V`)**: Copy any English passage from a browser or app and open it instantly in a dedicated clipboard reading tab with full dictionary lookup, AI analysis, Read Aloud, and shortcuts.
  - **On-Demand Smart Tab Strip**: Automatically stays hidden when 0–1 document is open to maximize reading space, expands cleanly when 2+ documents/webpages/clipboards are open, supports instant `Ctrl+Tab` / `Ctrl+Shift+Tab` switching and `Ctrl+W` closing, and **restores all open tabs and exact reading positions across restarts**.

- **Embedded Web Reader & One-Click Reader Mode (`Ctrl+L`)**
  - Built-in light/dark adaptive English reading start page and compact 34px address bar with one-click **Bing / Google** search switching for reading live articles, news sites, and technical blogs (including logged-in sites).
  - **Misclick-Safe Web Selection Bridge**: Single-clicking preserves normal webpage interaction; **double-click** any English word to look it up, **drag-select** to pop up the Highlight Menu, and **`Ctrl + Click`** links to open in a new web tab.
  - **One-Click Content Purification**: Click **Reader Mode** in the address bar to extract clean article content directly from the live DOM (preserving authenticated sessions), restoring click-to-lookup and slide-out TOC; click again to jump straight back to the original page.
  - **External Webpage Theme Isolation**: Uses an isolated light WebView2 profile so enabling app-wide Dark Mode **never breaks or force-inverts external websites** (while the built-in start page and Reader Mode seamlessly follow the app's light/dark theme).

- **Unified 7-Button Highlight Menu & Silent Mode**
  - All three panes — Reader, Offline Dictionary, and AI Assistant — share the exact same 7-button **Highlight Menu** (`Lookup / Literal / Why / Context / AI Word / Read Aloud / Copy`), automatically wrapping neatly into two rows in narrow panes.
  - The **`Highlight Menu: On/Off`** toggle in the reader header synchronizes globally across all three panes: turn it off for distraction-free **Silent Mode**, **right-click any selection** in any pane to summon the menu on demand, and trigger pane-scoped keyboard shortcuts or mouse side buttons without cross-pane interference.
  - PDF supports **`Alt + Left-Drag`** rectangular box selection to cleanly capture text in two-column academic papers and magazines.

- **High-Performance Offline MDict Engine**
  - Point directly to your local dictionary folders to recursively mount `.mdx` / `.mdd` files and external `.css` / `.js` / `.ini` assets — **zero copying**, zero wasted disk space.
  - Persistent compact search bar right below the Offline Dictionary header (`Ctrl+K` focuses and selects all immediately; Enter to look up without selection lookups overwriting manual input). Supports real-time `.spx` audio transcoding to WAV, lemmatization fallback, per-dictionary enable/priority ordering, and secondary lookups/AI queries inside dictionary definitions via the full 7-button Highlight Menu.

- **Multi-AI Assistant Switching & Custom Prompts (WebView2)**
  - Built-in support for **DeepSeek** (default for new users, directly accessible without proxy in mainland China), **ChatGPT**, and **Gemini**, with persistent local login sessions and one-click switching from the pane header dropdown or floating control hub.
  - One-click **Literal / Why / Context / AI Word / Read Aloud** actions for selected words or passages:
    - Upgraded **AI Word** delivers a compact, narrow-pane-friendly breakdown (phonetics/POS/lemma → contextual meaning with automatic phrase detection → core nuance → collocations → examples).
    - **Read Aloud (default `Alt+6`)** strips line breaks and non-English artifacts before sending to AI so you can tap the native voice playback button under **Gemini** or **ChatGPT** replies for natural-sounding pronunciation.
  - Customize all 5 AI prompt templates in **Settings → AI Prompt Templates** (supporting `{word}`, `{text}`, and `{context}` placeholders with one-click reset).
  - Engineered for reliable multiline input and auto-submission across AI web editors, with automatic stale-draft cleanup on startup, provider switching, new chats, and reloads; includes **Gemini Compact Mode** to maximize reading area.

- **Floating Lookup History Window (Anki-Ready Workflow)**
  - Press `Ctrl+H` or click the history button in the dictionary header to open an independent always-on-top window that remembers its size and position.
  - Deduplicates by canonical dictionary headword, tracks lookup counts, PDF page numbers (PDF-only), first-lookup timestamps, and automatically captures the **full paragraph context and source attribution** (book/chapter/page/web/clipboard) from the first lookup, with collapsible 2-line previews that expand inline on click.
  - Filter instantly by headword, source, context, or page number, and copy or export directly to **JSON / CSV / Markdown**.

- **Minimalist Customizable Workspace & Independent Eye-Care Themes**
  - Switch between **Merged Tabs** and **3-Pane Independent Layout (`Ctrl+3`)**; drag any pane header left or right to reorder panes freely.
  - App Dark Mode (`Ctrl+Shift+D`) and **PDF Eye-Care Dark Inversion** (preserving full-color image hues) are controlled independently.
  - All 7 Highlight Menu actions can be rebound to custom keyboard shortcuts or **mouse side buttons (`XButton1` / `XButton2`)**.

---

## Changelog — v1.2.0

- **Embedded Web Reader & One-Click Reader Mode**: Open web tabs with `Ctrl+L`, complete with an English reading start page, Bing/Google toggle, misclick-safe selection, `Ctrl+Click` new tab links, live DOM Reader Mode purification, and dark-theme isolation for external websites.
- **On-Demand Multi-Tab Bar & Full Session Restore**: Instant switching across multiple documents, web tabs, and clipboards with full tab & progress restoration after restart.
- **Unified 3-Pane 7-Button Highlight Menu**: Consistent styling and behavior across Reader, Dictionary, and AI panes, synced with the global `Highlight Menu: On/Off` toggle and strict pane-scoped keyboard/mouse side-button shortcuts.
- **Persistent Offline Dictionary Top Search Bar**: Moved the manual lookup input and button directly beneath the Offline Dictionary header; `Ctrl+K` switches to the dictionary and focuses the bar directly without overwriting typed input on selection lookups.
- **Context-Aware Lookup History Upgrade**: Captures full first-lookup paragraph context and source attribution, prevents non-PDF tabs from polluting PDF page tags, adds inline expandable previews, and exports `source` & `context` across JSON/CSV/Markdown.
- **AI Submission & Draft Reliability Fixes**: Eliminated stale ChatGPT draft residue across switches/reloads/new chats, fixed multiline prompt truncation in ChatGPT & Gemini, and improved Gemini auto-submission reliability.

---

## System Requirements

- **OS**: Windows 10 (1809 or later) or Windows 11 (64-bit `x64`)
- **WebView2 Runtime**: Pre-installed on Windows 11 and most Windows 10 systems. If prompted on older Windows 10 builds, install the Evergreen Runtime from the [Microsoft Edge WebView2 Download Page](https://developer.microsoft.com/en-us/microsoft-edge/webview2/).

---

## Download & Quick Start

1. Download the latest portable archive `Eread-v1.2.0-win-x64.zip` from the repository's **Releases** page.
2. Extract the entire archive to any folder and double-click **`Eread.exe`** in the root folder (self-contained portable build — **no separate .NET runtime required**; keep the sibling `app/` directory intact, and right-click `Eread.exe` → *Create shortcut* if you want a desktop icon).
3. **Getting Started**:
   - **Open Reading Material**: Drag & drop `.pdf` / `.epub` / `.txt` / `.md` files or press `Ctrl+O`; press `Ctrl+L` for the embedded Web Reader; copy English text and press `Ctrl+Shift+V` to open a clipboard reading tab.
   - **Mount Offline Dictionaries**: Click the floating gear button (or press `Ctrl+,`) → **Dictionary Management** → add local folders containing `.mdx` dictionaries.
   - **Switch AI Providers**: Use the AI pane header dropdown or floating control hub to switch between DeepSeek, ChatGPT, and Gemini anytime.
   - Open the built-in guide anytime via **Settings → User Guide**.

---

## Keyboard Shortcuts

### Global & Workspace Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + ,` | Open / close the floating control hub |
| `Ctrl + O` | Open local document (PDF / EPUB / TXT / Markdown) |
| `Ctrl + L` | Open embedded Web Reader tab / focus address bar |
| `Ctrl + Shift + V` | Create a new Clipboard Intensive Reading tab |
| `Ctrl + Tab` / `Ctrl + Shift + Tab` | Switch forward / backward across open tabs |
| `Ctrl + W` | Close current reading tab |
| `Ctrl + G` | Jump to page / chapter |
| `Ctrl + K` | Focus the Offline Dictionary manual search bar |
| `Ctrl + H` | Show / hide the floating Lookup History window |
| `Ctrl + 1` / `Ctrl + 2` | Switch to Offline Dictionary / AI Assistant |
| `Ctrl + 3` | Toggle 3-Pane Independent / Merged Tabs layout |
| `Ctrl + Shift + D` | Toggle app-wide Dark Mode (preserves external webpages) |
| `F11` | Toggle full-screen reading |
| `Ctrl + Mouse Wheel` | Zoom active pane |
| `Alt + Left-Drag` | Rectangular box selection for two-column PDFs |
| `Ctrl + Click Link` | Open link in a new Web Reader tab |
| `Right-Click Selection` | Summon the Highlight Menu on demand (ideal in Silent Mode) |
| `Esc` | Clear selection / dismiss popovers & TOC |

### Default Highlight Menu Shortcuts (All 3 Panes; Customizable & Mouse Side-Button Bindable)

| Action | Default Shortcut | Description |
| :--- | :--- | :--- |
| Lookup | `Alt + 1` | Look up the selected word in offline MDict dictionaries |
| Literal | `Alt + 2` | Send selection to AI for literal translation |
| Why | `Alt + 3` | Ask AI why the expression is phrased or translated that way |
| Context | `Alt + 4` | Translate selection in context with its surrounding paragraph |
| AI Word | `Alt + 5` | Compact structured AI word/phrase breakdown |
| Read Aloud | `Alt + 6` | Clean passage for AI output so you can play native web TTS |
| Copy | `Ctrl + C` | Copy selected text from the active pane |

---

## FAQ

**1. Why don't external webpages turn dark when I enable Dark Mode? How do I make PDFs dark?**
- Force-inverting arbitrary external websites often breaks layouts and readability, so Eread intentionally isolates external webpages in light mode while applying Dark Mode to the app chrome, built-in start page, and **Reader Mode**. Click **Reader Mode** in the address bar for clean dark-theme web reading.
- PDF dark inversion is toggled independently via **PDF Eye-Care Dark Inversion** in the floating control hub (`Ctrl+,`) or Settings, preserving natural image colors.

**2. Why does "Read Aloud" work best with Gemini or ChatGPT?**
- Read Aloud cleans broken line wraps and non-English artifacts before sending the passage to AI. Under **Gemini** and **ChatGPT** replies, you can directly click the built-in web voice button for natural TTS playback. DeepSeek Web does not currently offer a built-in TTS button, though it still outputs clean reading text.

**3. What if ChatGPT / Gemini won't load, or Windows 10 reports a missing WebView2 Runtime?**
- New users default to **DeepSeek**; for ChatGPT or Gemini, ensure your network can reach their official websites and sign in once inside the pane (sessions persist locally).
- On older Windows 10 builds missing WebView2, install Microsoft's Evergreen WebView2 Runtime and restart Eread.

**4. How do I set up effortless one-handed "Silent Intensive Reading" with mouse side buttons?**
- Toggle **`Highlight Menu`** in the reader header to **`Off`** so selections never pop up over text automatically. Then go to **Settings → Highlight Menu Shortcuts** and bind your favorite actions (e.g., Lookup, AI Word, Context Translation) to mouse side buttons `XButton1` / `XButton2`. Select text and tap a side button to trigger instantly, or right-click any selection to open the full menu whenever needed.

**5. Where can I legally obtain free English reading material and offline dictionaries?**
- Eread neither bundles nor distributes copyrighted textbooks, commercial publications, or commercial dictionary databases.
- You can read open/public-domain sources directly from the built-in Web Reader start page (**Project Gutenberg**, **Wikipedia**, **NPR**, **VOA Learning English**, **Aeon**, **Hacker News**, etc.) or open your own legally obtained PDF/EPUB/Markdown files. For `.mdx` dictionaries, use open-source dictionaries (e.g., built from Wiktionary, GCIDE, or WordNet) or personal dictionaries you legally own.

---

## Local Data & Privacy

All configuration and cache files stay strictly on your machine under `%LocalAppData%\Eread\` (accessible via **Settings → Open Data & Logs Folder**):

- `settings.json`: Preferences, custom AI prompts, shortcut bindings, multi-tab session state, and window layout memory
- `clipboard-tabs\`: Plain-text cache for open clipboard reading tabs (deleted automatically when closed)
- `lookup_history.json`: Lookup records (`word`, `count`, `pages`, `source`, `context`, `firstLookedUpAt`)
- `WebView2Data\`: Persistent login sessions and caches for AI assistants and the Web Reader
- `logs\crash.log`: Local unhandled exception stack traces for troubleshooting (no document content or personal data)

Eread never uploads your files, reading history, or telemetry to any third-party server.

---

## Build & Package from Source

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

## Acknowledgments & Third-Party Components

Feature development, architectural refinements, and release documentation were assisted by **Google Antigravity**, built on top of these open-source and platform foundations:

- [PDFium](https://pdfium.googlesource.com/pdfium/) / [PDFiumCore](https://github.com/Dtronix/PDFiumCore) (Apache-2.0 / BSD-3-Clause / MIT)
- [SpeexSharp](https://github.com/SpeexSharp/SpeexSharp) (BSD-3-Clause)
- [Windows App SDK / WinUI 3](https://github.com/microsoft/WindowsAppSDK)
- [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT)

---

## License

This project is open-sourced under the [GNU General Public License v3.0 (GPL-3.0)](LICENSE).
