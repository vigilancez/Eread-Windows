# Eread

**简体中文** | [English](README.en.md) · [在线官网](https://vigilancez.github.io/Eread-Windows/) · [下载 v1.3.0 绿色版](https://github.com/vigilancez/Eread-Windows/releases/download/v1.3.0/Eread-v1.3.0-win-x64.zip)

**在一块屏幕上，完成英文精读、离线查词、AI 拆解与生词本积累。**

Eread 是一款面向 Windows 的免费开源原生 WinUI 3 英文学习阅读器，在一块屏幕上无缝整合 **PDF / EPUB / 本地互动绘本（HTML）与外刊网页精读**、**零拷贝离线 MDict 词典**、**DeepSeek / ChatGPT / Gemini 多 AI 助手** 与 **面向 Anki 的查词历史浮窗**。

> **Win10 / 11 64位** · **解压即用（无需 .NET）** · **GPL-3.0 开源免费** · **约 76.5 MB**

![Eread 独立三栏工作区实拍：左栏离线 MDX 词典实时词形还原查词、中栏本地互动绘本精读与可收起地址栏、右栏 Gemini AI 逐句拆解](docs/assets/media/hero-workspace.jpg)

| 离线词典 | 文档 / 互动绘本 / 网页精读 | 多 AI 助手 |
| :--- | :--- | :--- |
| 零拷贝加载多本 `.mdx`，顶部常驻查词栏（`Ctrl+K`），词形还原 + `.spx` 语音播放 | PDF / EPUB / TXT / Markdown / 本地 `.html` 互动绘本 / 外刊网页 / 剪贴板多标签自动续读 | DeepSeek（默认）/ ChatGPT / Gemini 一键切换与本地持久化登录 |

---

## 核心场景

围绕真实英文精读流程打磨，拒绝堆砌多余按钮——从打开离线互动绘本、外刊网页与学术 PDF，到划词拆解，再到导出 Anki 复习卡片，每一步都顺手、安静、不打断思路。

### 01 · 互动绘本与本地 HTML 精读 — 零跨域离线加载、收起地址栏与网页矩形框选

专为离线互动绘本（如 RAZ 分级互动绘本等本地 HTML 单页应用）与外刊网页深度优化：把离线绘本、离线词典与 AI 助手放进同一块屏幕，边看图听读边秒查生词。

- **零跨域本地 HTML / 文件夹直开**：直接拖入 `.html` / `.htm` 文件、包含 `index.html` 的目录，或在地址栏粘贴本地路径 / `file:///`，自动映射为确定性本地虚拟域名，无 CORS 跨域报错、完整保留 `localStorage` 阅读进度并支持重启自动续读。
- **标题栏一键收起地址栏**：在网页/绘本标签下点击顶部 **`地址栏:关`** 立即隐藏地址栏，释放更大沉浸阅读视野；随时按 `Ctrl+L` 自动展开并聚焦。
- **网页与 PDF 统一的 `Alt + 左键` 矩形框选**：真实网页与互动绘本中单击留给页面自身交互，双击查词、拖选唤起高亮菜单；按住 **`Alt + 左键拖选`** 可直接拉出矩形框精准选中整词，避开插图、旁栏与复杂排版干扰。

---

### 02 · 划词查词与 AI 精解 — 三栏统一 7 键高亮菜单，离线词典 + 多 AI 协同

阅读区、离线词典、AI 助手三栏共享完全一致的 7 键高亮菜单（`查词 / 直译 / 为什么 / 语境翻译 / AI 词解 / 朗读 / 复制`）。词典释义里遇到生词也能二次划词查词或追问 AI，窄栏自动整洁折排为两行。

- **高性能离线 MDict 引擎**：直接指向本地目录递归挂载 `.mdx` / `.mdd` 及外部 CSS/JS，零拷贝不占双份空间；支持词形还原、`.spx` 语音播放与顶部常驻手动查词栏（`Ctrl+K`）。
- **多 AI 无缝切换**：内置 **DeepSeek（默认）**、**ChatGPT**、**Gemini**，本地持久化保存登录态；全部 5 项 AI 提示词模板皆可在偏好设置中自定义。
- **专为窄栏优化的「AI 词解」与「朗读」**：「AI 词解」紧凑输出音标、语境义（含自动短语识别）、核心意象与例句；「朗读」自动清洗断行后发给 AI，配合 Gemini / ChatGPT 网页自带语音按钮即可听读。

![实拍动图：离线双 MDX 词典实时联动与词形还原](docs/assets/media/demo-dict-lookup.gif)

---

### 03 · 极客效率与零打扰 — 静默精读、双栏框选与鼠标侧键盲操

精读长文时最怕弹窗挡视线，读双栏论文或图文绘本时最怕选字串栏。Eread 把重度效率藏进极简交互里，需要时零延迟触发，不需要时彻底隐身。

- **PDF 与网页通用矩形框选**：按住 `Alt + 左键拖选` 拉出精准矩形选区，攻克学术论文双栏排版与互动绘本图文混排。
- **静默模式 + 自定义鼠标侧键**：点击阅读区标题栏切为 **`高亮菜单:关`**，选词不再自动弹窗；在偏好设置中可将任意高亮动作绑定到**自定义快捷键或鼠标侧键（`XButton1` / `XButton2`）**，实现单手盲操，**右键选区**可随时临时呼出完整菜单。
- **智能按需多标签与自由重排**：单文档自动隐藏标签栏保持极致视野，多文档 / 网页 / 剪贴板自动展开并支持重启全量续读；按住面板标题栏左右拖动即可自由互换三栏顺序。

![实拍动图：标题栏一键切换高亮菜单关进入静默阅读模式](docs/assets/media/demo-silent-mode.gif)

---

### 04 · 生词沉淀与 Anki 联动 — 面向 Anki 的查词历史浮窗，自动带原句与出处

按 `Ctrl+H` 或点击词典标题栏历史按钮呼出独立置顶浮窗，自动记忆窗口位置与大小，把每一次查词变成可直接复习的语境卡片。

- **自动记录首次整段原句与出处**：按词典标准词头去重统计查词频次与 PDF 页码，同时完整保留首次查词的整段上下文与来源（书名 / 章节 / 页码 / 网页 / 剪贴板），默认 2 行折叠、点击原地展开全文。
- **高频生词一眼筛选**：支持按词头、来源、上下文与页码即时检索，一键按「查词次数」排序或筛选 `≥2次 / ≥3次` 顽固生词。
- **一键导出 CSV / Markdown / JSON**：完整包含 `word`、`count`、`pages`、`source`、`context`，可直接导入 Anki 或喂给 AI 批量制卡。

![实拍动图：查词历史独立浮窗展开原句、按频次排序与筛选高频生词](docs/assets/media/demo-anki-history.gif)

---

## 下载与快速开始

1. 前往 [Releases](https://github.com/vigilancez/Eread-Windows/releases) 下载最新绿色压缩包 **[`Eread-v1.3.0-win-x64.zip`](https://github.com/vigilancez/Eread-Windows/releases/download/v1.3.0/Eread-v1.3.0-win-x64.zip)**。
2. **完整解压**到任意目录后，双击根目录的 **`Eread.exe`** 即可运行（无需安装 `.NET` 运行时；请保持同级 `app/` 目录完整，如需桌面图标请对 `Eread.exe` 右键创建快捷方式）。
3. **快速上手**：
   - **打开阅读材料**：直接拖入 `.pdf` / `.epub` / `.txt` / `.md` / `.html`（或含 `index.html` 的互动绘本文件夹）或按 `Ctrl+O`；按 `Ctrl+L` 打开内嵌网页精读（支持 Bing / Google 与本地 HTML 路径，标题栏可一键收起地址栏）；复制英文段落按 `Ctrl+Shift+V` 秒开剪贴板标签。
   - **挂载离线词典**：点击悬浮齿轮按钮（或按 `Ctrl+,`）→ **词典管理** → 选择本地 `.mdx` 词典文件夹（零拷贝挂载）。
   - **切换 AI 助手**：在 AI 面板标题栏下拉菜单中随时切换 **DeepSeek / ChatGPT / Gemini**。
   - 更多技巧可在软件内 **偏好设置 → 查看手册** 中随时查阅。

> **系统要求**：Windows 10（1809+）或 Windows 11（64 位 `x64`）。若极老版本 Win10 提示缺少 WebView2，请安装 [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)。

---

## 从源码编译

需要安装 **.NET 8 SDK**（Windows x64）：

```powershell
# 编译主程序（Release x64）
dotnet build EreadWindows\EreadWindows.csproj -c Release -p:Platform=x64

# 运行全部单元测试
dotnet test EreadWindows.Tests\EreadWindows.Tests.csproj -c Release

# 打包自包含绿色发布 Zip（输出到 dist\）
powershell -ExecutionPolicy Bypass -File .\scripts\publish-release.ps1
```

---

## 开源协议与致谢

本项目基于 [GNU General Public License v3.0 (GPL-3.0)](LICENSE) 协议开源。功能开发与文档优化由 **Google Antigravity** 协助完成，基于以下开源与基础组件构建：

- [Windows App SDK / WinUI 3](https://github.com/microsoft/WindowsAppSDK) · [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)
- [PDFium](https://pdfium.googlesource.com/pdfium/) / [PDFiumCore](https://github.com/Dtronix/PDFiumCore) · [SpeexSharp](https://github.com/SpeexSharp/SpeexSharp) · [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)
