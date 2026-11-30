# Eread

一款面向 Windows 的轻量英文 PDF 精读阅读器，将 **PDF 精读**、**离线 MDict 词典**、**多 AI 助手（DeepSeek / ChatGPT / Gemini）** 与 **查词频次统计** 整合在同一个极简工作区中。

---

## 核心特性

- **流畅的 PDF 精读体验（基于 PDFium）**
  - 支持直接拖放或 `Ctrl+O` 打开本地 PDF，完整支持中文/Unicode 路径与零拷贝大文件加载，自动记住上次阅读页码与缩放比例。
  - **单词即点即查**：单击单词高亮，双击（或再次单击）直接触发离线词典查词并自动发音。
  - **双栏论文防串栏**：按住 `Alt` + 左键拖选矩形区域，精准选取双栏学术论文中的单侧文字。
  - **独立深色护眼反色**：界面黑夜模式与 PDF 深灰护眼反色支持分别开关，保留图片彩色色相。

- **高性能离线 MDict 词典引擎**
  - 直接指向本地词典文件夹即可递归加载 `.mdx` / `.mdd` 以及外部 `.css` / `.js` / `.ini`，零拷贝不占额外磁盘空间。
  - 支持 `.spx` 语音实时转码为 WAV 播放、词形还原匹配、词典开关与优先级拖拽排序。
  - 支持在词典释义内再次划词查词或发送给 AI 深度解析。

- **多 AI 助手无缝切换（WebView2）**
  - 内置 **DeepSeek**、**ChatGPT**、**Gemini** 三种主流网页版 AI 助手（新用户默认 DeepSeek，国内可直接访问），共享本地持久化登录状态，一键切换。
  - 划选 PDF 段落后可一键发送「直译 / 为什么 / 语境翻译 / AI 词解」结构化提示词。
  - 支持 **Gemini 精简模式**（自动隐藏顶部导航与大输入框，最大化阅读区）。

- **独立查词历史浮窗（面向 Anki 复习工作流）**
  - 按 `Ctrl+H` 或点击词典标题栏图标打开独立置顶浮窗，自动记住调整后的位置和大小。
  - 按词典标准词头去重统计查询频次、出现页码与首次查词时间，支持筛选、排序，一键复制或导出为 **JSON / CSV / Markdown**。

- **极简可定制的工作区**
  - 支持 **合并标签** 与 **独立三栏（`Ctrl+3`）** 两种布局，三栏模式下可拖动任意面板标题栏自由重排顺序。
  - 支持将 PDF 划词动作（查词、直译、为什么、语境翻译、复制等）绑定到任意键盘组合键或**鼠标侧键（XButton1 / XButton2）**。

---

## 系统要求

- **操作系统**：Windows 10（1809 及以上）或 Windows 11（64 位 `x64`）
- **WebView2 Runtime**：Windows 11 及绝大多数 Windows 10 已内置；如遇提示缺失，可前往 [Microsoft Edge WebView2 官网](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) 安装 Evergreen Runtime。

---

## 下载与快速开始

1. 前往本仓库的 **Releases** 页面下载最新压缩包 `Eread-v1.0.0-win-x64.zip`。
2. 解压到任意目录，双击根目录的 **`Eread.exe`** 即可直接运行（绿色自包含版，**无需额外安装 .NET 运行时**；全部运行依赖均收在同级 `app/` 目录中，如需放到桌面请对 `Eread.exe` 右键创建快捷方式）。
3. **快速配置**：
   - 打开 PDF：直接拖入 `.pdf` 文件或按 `Ctrl+O`。
   - 添加离线词典：点击右侧悬浮控制球（或按 `Ctrl+,`）→ **词典管理** → 添加存放 `.mdx` 词典的目录。
   - 切换 AI 助手：在 AI 面板标题栏下拉框或悬浮控制中心中切换 DeepSeek / ChatGPT / Gemini。
   - 详细操作教程可在软件内 **偏好设置 → 查看手册** 中随时查阅。

---

## 常用快捷键

| 快捷键 | 功能 |
| :--- | :--- |
| `Ctrl + ,` | 打开 / 收起悬浮控制中心 |
| `Ctrl + O` | 打开本地 PDF 文档 |
| `Ctrl + G` | 跳转到指定页码 |
| `Ctrl + K` | 手动搜索离线词典 |
| `Ctrl + H` | 打开 / 隐藏查词历史浮窗 |
| `Ctrl + 1` / `Ctrl + 2` | 切换到离线词典 / AI 助手 |
| `Ctrl + 3` | 切换独立三栏 / 合并标签模式 |
| `Ctrl + Shift + D` | 切换黑夜模式 |
| `F11` | 进入 / 退出全屏阅读 |
| `Ctrl + 鼠标滚轮` | 缩放当前面板内容 |
| `Alt + 左键拖选` | 双栏 PDF 矩形框选 |
| `Esc` | 清除 PDF 当前选区 |

---

## 本地数据与隐私说明

所有配置与缓存均保存在本机 `%LocalAppData%\Eread\` 目录中（可在软件内 **偏好设置 → 数据与日志目录** 一键打开）：

- `settings.json`：偏好设置与窗口布局记忆
- `lookup_history.json`：极简 4 字段查词记录（`word`、`count`、`pages`、`firstLookedUpAt`）
- `WebView2Data\`：AI 网页登录状态持久化缓存
- `logs\crash.log`：本地未捕获异常日志（仅记录异常堆栈用于排障，不含文档内容与隐私）

软件不会主动向作者或任何第三方遥测服务器上传你的 PDF 文件或查词记录。

---

## 从源码编译与打包

需要安装 **.NET 8 SDK**（Windows x64）：

```powershell
# 编译主程序（Release x64）
dotnet build EreadWindows\EreadWindows.csproj -c Release -p:Platform=x64

# 运行全部单元测试
dotnet test EreadWindows.Tests\EreadWindows.Tests.csproj -c Release

# 一键打包自包含绿色发布 Zip（输出到 dist\）
powershell -ExecutionPolicy Bypass -File .\scripts\publish-release.ps1
```

---

## 致谢与第三方组件

本项目的功能开发、架构优化与发布文档由 **Google Antigravity** 协助完成，并基于以下优秀的开源与基础组件构建：

- [PDFium](https://pdfium.googlesource.com/pdfium/) / [PDFiumCore](https://github.com/Dtronix/PDFiumCore)（Apache-2.0 / BSD-3-Clause / MIT）
- [SpeexSharp](https://github.com/SpeexSharp/SpeexSharp)（BSD-3-Clause）
- [Windows App SDK / WinUI 3](https://github.com/microsoft/WindowsAppSDK)
- [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/)
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)（MIT）

---

## 开源协议

本项目基于 [GNU General Public License v3.0 (GPL-3.0)](LICENSE) 协议开源。

