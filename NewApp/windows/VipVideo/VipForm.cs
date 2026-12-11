using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace VipVideo;

/// <summary>VIP 解析子窗口：加载目标站点并注入 VIP 浮层</summary>
public sealed class VipForm : Form
{
    public Action<string>? OnPopup;

    private readonly ConfigStore _config;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private string _currentUrl = "";

    public VipForm(ConfigStore config)
    {
        _config = config;
        Text = "TVStream";
        // 与主窗口一致：最大化启动。高 DPI（如 250%）下固定 DIP 尺寸会被系统
        // 显示成很小一块，最大化让系统按实际屏幕决定尺寸，等同 Electron 填满工作区。
        WindowState = FormWindowState.Maximized;
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
    }

    public async Task InitializeAsync(string url, bool canShowVip)
    {
        _currentUrl = url;
        var env = await CoreWebView2Environment.CreateAsync();
        await _web.EnsureCoreWebView2Async(env);

        _web.CoreWebView2.Settings.UserAgent = BrowserIdentity.SafariUa;

        var listJson = _config.VlistData["list"]?.ToJsonString() ?? "[]";
        var configScript = BrowserIdentity.BuildVipConfigScript(listJson, canShowVip);
        var childBridge = BrowserIdentity.BuildChildBridgeScript();
        var injectSource = WebAssets.ReadText("vip-inject.js");
        await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(configScript + "\n" + childBridge + "\n" + injectSource);

        _web.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            try
            {
                var msg = JsonNode.Parse(e.WebMessageAsJson) as JsonObject;
                var type = msg?["type"]?.GetValue<string>();
                if (type == "vipExternal")
                {
                    var u = msg!["url"]?.GetValue<string>() ?? "";
                    if (u.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u) { UseShellExecute = true });
                }
                else if (type == "vipGoBack")
                {
                    try { if (_web.CoreWebView2.CanGoBack) _web.CoreWebView2.GoBack(); } catch { }
                }
            }
            catch { /* ignore */ }
        };

        _web.CoreWebView2.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OnPopup?.Invoke(e.Uri);
        };

        _web.CoreWebView2.SourceChanged += (_, _) => _currentUrl = _web.CoreWebView2.Source;

        // 子窗口里的播放器全屏：同样要宿主自己把窗口铺满
        _web.CoreWebView2.ContainsFullScreenElementChanged += (_, _) =>
        {
            bool on;
            try { on = _web.CoreWebView2.ContainsFullScreenElement; } catch { return; }
            try { BeginInvoke(new Action(() => SetFullScreen(on))); } catch { }
        };

        // 爱奇艺 Client Hints 改写
        _web.CoreWebView2.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri.Contains("iqiyi.com"))
            {
                e.Request.Headers.SetHeader("sec-ch-ua", "\"Google Chrome\";v=\"153\", \"Chromium\";v=\"153\", \"Not_A Brand\";v=\"24\"");
                e.Request.Headers.SetHeader("sec-ch-ua-mobile", "?0");
                e.Request.Headers.SetHeader("sec-ch-ua-platform", "\"macOS\"");
            }
        };
        _web.CoreWebView2.AddWebResourceRequestedFilter("*://*.iqiyi.com/*", CoreWebView2WebResourceContext.All);

        _web.CoreWebView2.Navigate(url);
    }

    private bool _fsOn;
    private FormBorderStyle _fsPrevBorder;
    private FormWindowState _fsPrevState;
    private bool _fsPrevTopMost;
    private Rectangle _fsPrevBounds;

    /// <summary>播放器全屏：无边框 + 覆盖任务栏；退出时还原</summary>
    private void SetFullScreen(bool on)
    {
        if (IsDisposed || _fsOn == on) return;
        _fsOn = on;
        try
        {
            if (on)
            {
                _fsPrevBorder = FormBorderStyle;
                _fsPrevState = WindowState;
                _fsPrevTopMost = TopMost;
                _fsPrevBounds = Bounds;

                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.FromControl(this).Bounds;
                TopMost = true;
            }
            else
            {
                TopMost = _fsPrevTopMost;
                FormBorderStyle = _fsPrevBorder;
                Bounds = _fsPrevBounds;
                WindowState = _fsPrevState;
            }
            _ = _web.CoreWebView2?.ExecuteScriptAsync(
                "document.documentElement.classList." + (on ? "add" : "remove") + "('vv-fs')");
        }
        catch { }
    }
}
