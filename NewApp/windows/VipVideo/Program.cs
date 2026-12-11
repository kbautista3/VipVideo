using System.Runtime.InteropServices;

namespace VipVideo;

internal static class Program
{
    // Per-Monitor v2 DPI 感知上下文句柄（值为 -4）。在任何窗口创建前用原生 API 设置，
    // 比 Application.SetHighDpiMode / manifest 更早、更可靠，避免窗口被系统 DPI 虚拟化
    // 成很小尺寸（用户反馈的"窗口只有一小块"）。
    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);

    // 单实例：命名 Mutex（Local\ 前缀限定当前用户会话）。第二个进程检测到已存在时，
    // 广播自定义消息请已有实例激活窗口，然后自己退出，避免重复启动多个应用。
    private const string SingleInstanceMutexName = @"Local\VipVideo_SingleInstance_v2";

    /// <summary>激活已运行实例的广播消息（带版本后缀，避免被旧版本残留进程误接）</summary>
    internal const string ActivateMessage = "VipVideo_ActivateExisting_v2";

    /// <summary>已运行实例收到激活请求后置位的命名事件，用于判断它是否还活着</summary>
    internal const string AckEventName = @"Local\VipVideo_ActivateAck_v2";

    /// <summary>
    /// 单实例锁。用「独占打开的锁文件」而不是命名 Mutex：
    /// Mutex 是内核对象，只要有任一子进程（如 WebView2 的 msedgewebview2.exe）继承了句柄，
    /// 主进程退出后它仍然被占用 → 之后每次双击都判定「已有实例」并静默退出（表现为打不开）。
    /// 文件句柄在进程结束时由系统关闭，不会有这种残留。
    /// </summary>
    private static FileStream? _instanceLock;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static readonly IntPtr HWND_BROADCAST = new(0xffff);

    [STAThread]
    private static void Main(string[] args)
    {
        // 自检模式（不打开窗口）：验证单文件发布时内嵌 web 资源能被正确释放。
        // 用法: VipVideo.exe --selftest
        if (args != null && Array.Exists(args, a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            SelfTest.Run();
            return;
        }
        try { SetProcessDpiAwarenessContext(DpiAwarenessPerMonitorV2); }
        catch { /* 老系统不支持 PerMonitorV2，忽略，回退到系统默认 */ }

        // 崩溃要留证据：WinExe 闪退时用户什么也看不到，写日志 + 弹窗告知路径
        Application.ThreadException += (_, e) => CrashReporter.Report(e.Exception, "ThreadException");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashReporter.Report(e.ExceptionObject as Exception, "UnhandledException");

        // ---- 单实例检测（独占锁文件）----
        _instanceLock = AcquireInstanceLock(out var lockBlocked);
        if (lockBlocked)
        {
            // 锁被占用：请已有实例把窗口带到前台，并等它 ack。
            // 1.2 秒没响应说明那个「实例」已经不在了（残留句柄/卡死），
            // 这时宁可多开一个窗口，也不能让用户双击后什么都没有。
            var msg = RegisterWindowMessage(ActivateMessage);
            var acked = false;
            try
            {
                using var ack = new EventWaitHandle(false, EventResetMode.AutoReset, AckEventName);
                // 清掉可能残留的信号，避免旧信号让本次误判为「已响应」
                while (ack.WaitOne(0)) { }
                if (msg != 0) PostMessage(HWND_BROADCAST, msg, IntPtr.Zero, IntPtr.Zero);
                acked = ack.WaitOne(1200);
            }
            catch { /* 事件创建失败就当没响应 */ }

            if (acked) return;

            CrashReporter.Note("单实例",
                new InvalidOperationException("已有实例未响应，按新实例继续启动（可能上次异常退出残留）"));
            _instanceLock = AcquireInstanceLock(out _);
        }

        // 逐个调用而不是 ApplicationConfiguration.Initialize()：
        // 后者内部 EnableVisualStyles() 会往 %TEMP% 写临时激活上下文清单，
        // 在受限环境（临时目录只读 / 安全软件拦截）会抛异常导致「双击没反应」。
        // 视觉样式失败不该影响启动，所以每一步都单独兜住。
        try { Application.EnableVisualStyles(); } catch (Exception ex) { CrashReporter.Note("EnableVisualStyles", ex); }
        try { Application.SetCompatibleTextRenderingDefault(false); } catch { /* 忽略 */ }
        try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { /* 忽略 */ }

        var config = new ConfigStore();
        config.Initialize();

        // WebView2 的原生加载器可能内嵌在程序集里（单文件发布），先把它加载进进程，
        // 否则 CoreWebView2Environment 会抛 DllNotFoundException（窗口开、内容空白）。
        NativeLoader.Ensure();

        var main = new MainForm(config);
        // 不能在 Application.Run 之前阻塞等待 WebView2 初始化：
        // EnsureCoreWebView2Async 依赖消息循环完成回调，提前 .GetResult() 会死锁（表现为无响应）。
        // 直接进入消息循环，由 MainForm 在 Shown 事件里异步初始化。
        Application.Run(main);

        // 正常退出时释放锁文件（进程退出也会自动关闭句柄）
        try { _instanceLock?.Dispose(); } catch { }
        _instanceLock = null;
    }

    /// <summary>
    /// 独占打开锁文件。blocked=true 表示「锁已存在且被别的进程占用」（即已有实例）。
    /// 权限问题等其它失败不会阻塞启动（返回 null、blocked=false），避免因目录只读而打不开。
    /// </summary>
    private static FileStream? AcquireInstanceLock(out bool blocked)
    {
        blocked = false;
        var dirs = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VipVideo"),
            Path.Combine(AppContext.BaseDirectory, "data"),
            Path.Combine(Path.GetTempPath(), "VipVideo")
        };

        foreach (var dir in dirs)
        {
            var path = Path.Combine(dir, "instance.lock");
            try
            {
                Directory.CreateDirectory(dir);
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                // 共享冲突 = 已有实例；文件不存在则是权限/路径问题
                if (File.Exists(path)) { blocked = true; return null; }
            }
            catch { /* 换下一个目录 */ }
        }
        return null;
    }
}
