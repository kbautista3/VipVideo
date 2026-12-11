using System.Text;

namespace VipVideo;

/// <summary>
/// 崩溃/启动异常记录。WinExe 闪退时用户看不到任何信息，这里把现场写到磁盘并弹窗告知路径，
/// 避免「双击没反应，也说不清为什么」。
/// </summary>
internal static class CrashReporter
{
    private static readonly List<string> Notes = new();

    /// <summary>启动阶段的可降级异常（例如视觉样式初始化失败）</summary>
    public static void Note(string stage, Exception ex)
    {
        try { Notes.Add($"[{DateTime.Now:HH:mm:ss}] {stage}: {ex.GetType().Name}: {ex.Message}"); } catch { }
    }

    public static void Report(Exception? ex, string kind)
    {
        var sb = new StringBuilder();
        try
        {
            sb.AppendLine("==== VipVideo 崩溃报告 ====");
            sb.AppendLine("时间   : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("类型   : " + kind);
            sb.AppendLine("版本   : " + typeof(CrashReporter).Assembly.GetName().Version);
            sb.AppendLine("系统   : " + Environment.OSVersion + " / .NET " + Environment.Version);
            sb.AppendLine("目录   : " + AppContext.BaseDirectory);
            sb.AppendLine("TEMP   : " + Path.GetTempPath());
            sb.AppendLine("命令行 : " + Environment.CommandLine);
            if (Notes.Count > 0)
            {
                sb.AppendLine("启动阶段异常:");
                foreach (var n in Notes) sb.AppendLine("  " + n);
            }
            sb.AppendLine();
            sb.AppendLine(ex?.ToString() ?? "(没有异常对象)");
            sb.AppendLine();
        }
        catch { /* 拼装失败也要继续尝试落盘 */ }

        string? written = null;
        var candidates = new List<string>();
        try { candidates.Add(Path.Combine(AppContext.BaseDirectory, "VipVideo-crash.log")); } catch { }
        try { candidates.Add(Path.Combine(Path.GetTempPath(), "VipVideo-crash.log")); } catch { }
        try
        {
            candidates.Add(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VipVideo", "crash.log"));
        }
        catch { }

        foreach (var p in candidates)
        {
            try
            {
                var dir = Path.GetDirectoryName(p);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(p, sb + Environment.NewLine, new UTF8Encoding(false));
                written = p;
                break;
            }
            catch { /* 试下一个位置 */ }
        }

        try
        {
            MessageBox.Show(
                "VipVideo 启动/运行出错，已记录日志：\n\n" + (written ?? "(所有位置都写不进去)") +
                "\n\n错误摘要：\n" + (ex?.Message ?? kind) +
                "\n\n请把该日志发给开发者。",
                "VipVideo 出错", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { /* 无桌面时忽略 */ }
    }
}
