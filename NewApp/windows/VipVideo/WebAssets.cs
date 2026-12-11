using System.Reflection;

namespace VipVideo;

/// <summary>
/// Web 资源目录解析。
///
/// 多文件发布时，web/ 就在 exe 旁边，直接用它；
/// 单文件发布（PublishSingleFile）时磁盘上没有 web/ 目录，此时把编译进程序集里的
/// 内嵌资源释放到 %LOCALAPPDATA%\VipVideo\web\&lt;版本&gt;\ 再交给 WebView2 用。
/// </summary>
internal static class WebAssets
{
    /// 必须与 csproj 里 EmbeddedResource 的集合一致
    private static readonly string[] Files =
    {
        "index.html", "history.html", "styles.css", "bridge.js",
        "renderer.js", "github-sync.js", "ui-interaction.js", "vip-inject.js",
        "vlist.json"
    };

    private static string? _dir;

    /// <summary>可用的 web 资源目录（保证其中的文件已存在）</summary>
    public static string Dir => _dir ??= Resolve();

    private static string Version =>
        typeof(WebAssets).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";

    private static string Resolve()
    {
        // 0) 显式指定（便携模式 / 排障用）：VIPVIDEO_WEB_DIR=<目录>
        var forced = Environment.GetEnvironmentVariable("VIPVIDEO_WEB_DIR");
        if (!string.IsNullOrEmpty(forced))
        {
            try
            {
                ExtractTo(forced);
                return forced;
            }
            catch { /* 落到默认流程 */ }
        }

        // 1) 多文件发布：exe 同目录的 web/ 完整就直接用（保持原有行为）
        var beside = Path.Combine(AppContext.BaseDirectory, "web");
        if (File.Exists(Path.Combine(beside, "vlist.json")) &&
            File.Exists(Path.Combine(beside, "index.html")))
        {
            return beside;
        }

        // 2) 单文件发布：释放内嵌资源（依次尝试 用户目录 -> exe 同级 -> 临时目录）
        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "VipVideo", "web", Version),
            Path.Combine(AppContext.BaseDirectory, "web"),
            Path.Combine(Path.GetTempPath(), "VipVideo", "web", Version)
        };

        Exception? last = null;
        foreach (var dir in candidates)
        {
            try
            {
                ExtractTo(dir);
                return dir;
            }
            catch (Exception ex) { last = ex; }
        }

        throw new InvalidOperationException("无法释放内置 web 资源: " + last?.Message);
    }

    private static void ExtractTo(string dir)
    {
        Directory.CreateDirectory(dir);
        var asm = typeof(WebAssets).Assembly;
        var names = asm.GetManifestResourceNames();
        foreach (var file in Files)
        {
            var resName = names.FirstOrDefault(n =>
                n.Equals("web." + file, StringComparison.OrdinalIgnoreCase) ||
                n.EndsWith("." + file, StringComparison.OrdinalIgnoreCase));
            if (resName == null) continue;

            var target = Path.Combine(dir, file);
            // 已释放过就跳过（同版本目录内内容不变）
            if (File.Exists(target) && new FileInfo(target).Length > 0) continue;

            using var stream = asm.GetManifestResourceStream(resName);
            if (stream == null) continue;
            using var fs = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.CopyTo(fs);
        }
    }

    /// <summary>读取一个 web 资源文本（优先磁盘，其次内嵌）</summary>
    public static string ReadText(string name)
    {
        try
        {
            var p = Path.Combine(Dir, name);
            if (File.Exists(p)) return File.ReadAllText(p);
        }
        catch { /* 落到内嵌分支 */ }

        var asm = typeof(WebAssets).Assembly;
        var names = asm.GetManifestResourceNames();
        var resName = names.FirstOrDefault(n =>
            n.Equals("web." + name, StringComparison.OrdinalIgnoreCase) ||
            n.EndsWith("." + name, StringComparison.OrdinalIgnoreCase));
        if (resName == null) return "";
        using var s = asm.GetManifestResourceStream(resName);
        if (s == null) return "";
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}
