using System.Runtime.InteropServices;

namespace VipVideo;

/// <summary>
/// WebView2 原生加载器（WebView2Loader.dll）的预加载。
///
/// WebView2 的托管封装用 P/Invoke 按名字找 WebView2Loader.dll：先找 exe 同级目录，
/// 再找 runtimes\win-x64\native。单文件发布时两者都可能不存在，于是抛
/// DllNotFoundException（表现为窗口能开但内容区空白）。
///
/// 这里把加载器作为资源内嵌进程序集，启动时释放到用户目录并手动 LoadLibrary。
/// Windows 对同一个模块只加载一次，后续 P/Invoke 会直接复用这次加载，于是 exe 旁边
/// 不再需要这个 dll。
/// </summary>
internal static class NativeLoader
{
    private const string ResourceName = "native.WebView2Loader.dll";
    private const string DllName = "WebView2Loader.dll";

    private static IntPtr _handle;
    private static bool _tried;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetModuleHandleW([MarshalAs(UnmanagedType.LPWStr)] string name);

    /// <summary>确保加载器已就绪；失败不抛异常（由上层给用户提示）</summary>
    public static bool Ensure()
    {
        if (_tried) return _handle != IntPtr.Zero;
        _tried = true;

        try
        {
            // 1) 已经在进程里（或系统目录/程序目录能按名找到）
            _handle = GetModuleHandleW(DllName);
            if (_handle != IntPtr.Zero) return true;

            // 2) exe 同级目录（多文件发布）
            var beside = Path.Combine(AppContext.BaseDirectory, DllName);
            if (File.Exists(beside))
            {
                _handle = LoadLibraryW(beside);
                if (_handle != IntPtr.Zero) return true;
            }

            // 3) 从内嵌资源释放到用户目录（单文件发布）
            var extracted = ExtractToDisk();
            if (extracted != null)
            {
                _handle = LoadLibraryW(extracted);
                if (_handle != IntPtr.Zero) return true;
            }

            CrashReporter.Note("WebView2Loader",
                new DllNotFoundException("无法加载 WebView2Loader.dll（GetLastError=" + Marshal.GetLastWin32Error() + "）"));
        }
        catch (Exception ex)
        {
            CrashReporter.Note("WebView2Loader", ex);
        }
        return _handle != IntPtr.Zero;
    }

    private static string? ExtractToDisk()
    {
        var asm = typeof(NativeLoader).Assembly;
        var resName = Array.Find(asm.GetManifestResourceNames(),
            n => n.Equals(ResourceName, StringComparison.OrdinalIgnoreCase));
        if (resName == null) return null;

        var stamp = asm.GetName().Version?.ToString() ?? "0.0.0.0";
        var dirs = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TVStream", "native", stamp),
            Path.Combine(AppContext.BaseDirectory, "native", stamp),
            Path.Combine(Path.GetTempPath(), "TVStream", "native", stamp)
        };

        // 先用内嵌资源算出大小和哈希，命中已释放的文件就直接复用
        byte[] bytes;
        using (var s = asm.GetManifestResourceStream(resName))
        {
            if (s == null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            bytes = ms.ToArray();
        }

        foreach (var dir in dirs)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var target = Path.Combine(dir, DllName);
                if (File.Exists(target) && new FileInfo(target).Length == bytes.Length) return target;

                File.WriteAllBytes(target, bytes);
                if (new FileInfo(target).Length == bytes.Length) return target;
            }
            catch { /* 换下一个目录 */ }
        }
        return null;
    }
}
