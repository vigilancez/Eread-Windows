using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

[assembly: AssemblyTitle("Eread")]
[assembly: AssemblyProduct("Eread")]
[assembly: AssemblyDescription("英文 PDF 精读阅读器（PDF 阅读 + 离线 MDict 词典 + 多 AI 助手 + 查词统计）")]
[assembly: AssemblyCopyright("Copyright (c) 2026 Eread Contributors (GPL-3.0)")]

internal static class EreadLauncher
{
    private const uint MbOk = 0x00000000;
    private const uint MbIconError = 0x00000010;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string appDir = Path.Combine(baseDir, "app");
            string targetExe = Path.Combine(appDir, "Eread.exe");

            if (!File.Exists(targetExe))
            {
                MessageBoxW(
                    IntPtr.Zero,
                    "未找到程序核心文件：app\\Eread.exe\n\n请保持 Eread.exe 与 app 文件夹在同一目录下（如需放到桌面，请对 Eread.exe 右键「创建快捷方式」）。",
                    "Eread 启动失败",
                    MbOk | MbIconError);
                return 1;
            }

            var psi = new ProcessStartInfo
            {
                FileName = targetExe,
                Arguments = BuildArgumentString(args),
                WorkingDirectory = appDir,
                UseShellExecute = false
            };

            Process.Start(psi);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBoxW(
                IntPtr.Zero,
                "启动 Eread 失败：\n" + ex.Message,
                "Eread 启动失败",
                MbOk | MbIconError);
            return 1;
        }
    }

    private static string BuildArgumentString(string[] args)
    {
        if (args == null || args.Length == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        for (int i = 0; i < args.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(QuoteArgument(args[i]));
        }
        return sb.ToString();
    }

    private static string QuoteArgument(string arg)
    {
        if (string.IsNullOrEmpty(arg))
        {
            return "\"\"";
        }

        bool needsQuotes = false;
        for (int i = 0; i < arg.Length; i++)
        {
            char c = arg[i];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\v' || c == '"')
            {
                needsQuotes = true;
                break;
            }
        }

        if (!needsQuotes)
        {
            return arg;
        }

        var sb = new StringBuilder();
        sb.Append('"');
        int backslashes = 0;
        for (int i = 0; i < arg.Length; i++)
        {
            char c = arg[i];
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
        }

        if (backslashes > 0)
        {
            sb.Append('\\', backslashes * 2);
        }
        sb.Append('"');
        return sb.ToString();
    }
}

