/**
 * Eread 官网链接与版本配置文件
 * ---------------------------------------------------------
 * 所有外部下载与社区入口都集中在这里管理。
 * 将下方空字符串 "" 替换为你的真实链接即可生效，无需修改 HTML。
 * 若保持为空字符串，用户点击按钮时会弹出温和的配置/敬请期待提示，不会跳转死链。
 */
window.EREAD_SITE_CONFIG = {
  // 当前展示版本号与压缩包说明
  version: "v1.2.0",
  packageName: "Eread-v1.2.0-win-x64.zip",
  packageSize: "约 76.5 MB",

  // 主下载按钮链接（例如 GitHub Releases 压缩包直链）
  // 示例: "https://github.com/vigilancez/Eread-Windows/releases/download/v1.2.0/Eread-v1.2.0-win-x64.zip"
  downloadPrimaryUrl: "",

  // 次要下载按钮链接（例如国内高速网盘 / 夸克 / 蓝奏云 / 对象存储分流）
  // 示例: "https://pan.quark.cn/s/xxxxxx"
  downloadMirrorUrl: "",

  // GitHub 开源仓库主页（用于顶栏/页脚开源入口与源码查看）
  // 示例: "https://github.com/vigilancez/Eread-Windows"
  githubUrl: "",

  // 社区与反馈入口（B站 / 小红书 / 腾讯问卷或飞书表单）
  bilibiliUrl: "",
  xiaohongshuUrl: "",
  feedbackFormUrl: "",

  // 微软官方 WebView2 Runtime 下载页（FAQ 排障备用）
  webview2Url: "https://developer.microsoft.com/en-us/microsoft-edge/webview2/"
};
