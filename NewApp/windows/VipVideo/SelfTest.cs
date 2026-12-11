using System.Text;

namespace VipVideo;

/// <summary>
/// --selftest 自检：不打开窗口，只验证运行环境与内嵌 web 资源。
/// 结果写到 %TEMP%\vipvideo-selftest.txt（可用环境变量 VIPVIDEO_SELFTEST_OUT 覆盖）。
/// 退出码：0 = 全部通过；2 = 有缺失。
/// </summary>
internal static class SelfTest
{
    private static readonly string[] Required =
    {
        "index.html", "history.html", "styles.css", "bridge.js",
        "renderer.js", "github-sync.js", "ui-interaction.js", "vip-inject.js",
        "vlist.json"
    };

    public static void Run()
    {
        var sb = new StringBuilder();
        var ok = true;
        try
        {
            sb.AppendLine("VipVideo selftest @ " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            var asm = typeof(SelfTest).Assembly;
            sb.AppendLine("assembly        : " + asm.GetName().Name + " " + asm.GetName().Version);
            sb.AppendLine("base directory  : " + AppContext.BaseDirectory);
            sb.AppendLine("assembly location: " + asm.Location + (string.IsNullOrEmpty(asm.Location) ? "  (单文件：已内嵌)" : ""));
            sb.AppendLine("framework       : " + Environment.Version);

            string dir;
            try { dir = WebAssets.Dir; }
            catch (Exception ex) { sb.AppendLine("WebAssets.Dir    : FAILED " + ex.Message); throw; }
            sb.AppendLine("web dir         : " + dir);
            sb.AppendLine();

            foreach (var f in Required)
            {
                var p = Path.Combine(dir, f);
                var exists = File.Exists(p);
                var len = exists ? new FileInfo(p).Length : 0;
                var good = exists && len > 0;
                ok &= good;
                sb.AppendLine((good ? "  [OK]   " : "  [MISS] ") + f.PadRight(20) + len + " bytes");
            }

            sb.AppendLine();
            var vlistTxt = WebAssets.ReadText("vlist.json");
            sb.AppendLine("vlist.json readable : " + (vlistTxt.Length > 0) + " (" + vlistTxt.Length + " chars)");
            sb.AppendLine("vip-inject readable : " + (WebAssets.ReadText("vip-inject.js").Length > 0));
            sb.AppendLine("github-sync readable: " + (WebAssets.ReadText("github-sync.js").Length > 0));
            ok &= vlistTxt.Length > 0;

            // 配置存储能否初始化（会在 %APPDATA%\VipVideo 生成/合并 vlist.json）
            try
            {
                var cfg = new ConfigStore();
                cfg.Initialize();
                sb.AppendLine("config store    : OK, lines=" +
                    ((cfg.VlistData["list"] as System.Text.Json.Nodes.JsonArray)?.Count ?? -1));
            }
            catch (Exception ex) { sb.AppendLine("config store    : FAILED " + ex.Message); ok = false; }

            sb.AppendLine();
            sb.AppendLine(ok ? "RESULT: PASS" : "RESULT: FAIL");
        }
        catch (Exception ex)
        {
            sb.AppendLine("RESULT: FAIL (exception) " + ex);
            ok = false;
        }

        var outPath = Environment.GetEnvironmentVariable("VIPVIDEO_SELFTEST_OUT");
        if (string.IsNullOrEmpty(outPath))
            outPath = Path.Combine(Path.GetTempPath(), "vipvideo-selftest.txt");

        try { File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false)); } catch { }

        Environment.Exit(ok ? 0 : 2);
    }
}
