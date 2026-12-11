# VipVideo 原生迁移版（A 方案）

用 **macOS Swift + WKWebView** / **Windows C# + WebView2** 替代 Electron，界面代码共用一份。
体积从 Electron 的 **100MB+ 安装 / 250MB 解压** 降到 **约 1MB（macOS） / 2–5MB（Windows）**，
因为不再打包 Chromium，而是使用系统自带 WebView。

> **状态**：macOS 版已实测可正常运行（界面、平台切换、VIP 浮层、返回按钮、内容加载均正常）。
> Windows 版已完成编译与架构验证，需在真实 Windows 机器上做运行实测。

---

## 与 Electron 版对齐的实现说明

迁移时逐项比对过 Electron 原版（main.js / renderer.js / index.html 等），关键对齐点：

| 项 | 实现方式 |
|---|---|
| 13 个 IPC channel | 全部在 `HostBridge`（Swift/C#）中实现，参数格式与 Electron 一致 |
| WebView 桥接 | `web/bridge.js` 模拟 `ipcRenderer`/`shell`/`<webview>`，`renderer.js` 仅改 3 处 |
| 界面分层 | 底层内容 WebView + 上层透明 UI WebView；`PassThroughWebView` + `ui-interaction.js` 实现浮层可点、内容区点击穿透 |
| 脚本注入时机 | macOS `WKWebView.configuration` 是创建时 copy，所有 userScript/handler 必须在创建**前**注入（已按此修正） |
| 应用入口 | 纯代码 Swift app 用显式 `main.swift` 设置 delegate（`@main` 在 swiftc 直接编译时不会正确设置 delegate，曾导致无窗口） |
| 内置配置 | 唯一来源为 `shared/vlist.json`，构建时复制到 `Resources/web/`（macOS）或 `web/`（Windows），`ConfigStore` 从 `web/` 读取 |
| VIP 注入 | `vip-inject.js` 在 WebView 创建前作为 userScript 注入（子窗口同理） |
| 全屏/历史/多窗 | 事件推送与 Electron 对齐；子窗口关闭回调避免 5 窗上限卡死 |

一个仍在验证的能力：macOS 的网易云 CORS / 爱奇艺 `sec-ch-ua` 请求头改写（系统 WebView 不提供 Electron `webRequest` 等价 API，当前通过注入脚本 + 有限的 scheme 拦截实现，需实测）。

---

## 一、目录结构

```
NewApp/
├── web/                        # 共用前端（两个平台 100% 复用）
│   ├── index.html              # 主界面（工具栏 + 内容视图占位）
│   ├── history.html            # 历史记录窗口
│   ├── styles.css              # 主题与布局（原样复用）
│   ├── bridge.js               # 平台无关桥接层（模拟 Electron API）
│   ├── renderer.js             # 主界面逻辑（仅替换了 require('electron') 与 webview 来源）
│   └── vip-inject.js           # 内容页注入脚本（VIP 浮层 + UA 伪装 + 多线路增强）
├── shared/
│   ├── vlist.json              # 默认配置唯一来源（站点分类 / 平台 / 解析线路）
│   ├── import-old-data.sh      # 旧数据导入说明
│   └── icons/                  # 从 Electron 版迁移的图标（单一来源）
│       ├── icon.icns           # macOS App 图标（Finder / Dock）
│       ├── icon.ico            # Windows 应用图标（Exe / 任务栏）
│       ├── icon.png            # 通用 PNG（512×512，备用 / 通知）
│       └── iconStatus@2x.png   # 系统托盘图标（32×32 = 16pt@2x）
├── macos/
│   ├── Package.swift
│   ├── build-mac.sh            # 构建 .app
│   └── VipVideo/               # Swift 源码
│       ├── AppDelegate.swift        # 生命周期 / 托盘 / 菜单 / 窗口管理
│       ├── MainWindowController.swift # 双 WebView 叠加 / 导航代理 / 弹窗接管
│       ├── HostBridge.swift         # JS↔原生 桥接分发
│       ├── RequestInterceptor.swift # 请求头 / CORS 改写
│       ├── BrowserIdentity.swift    # UA / Client Hints 伪装
│       ├── ConfigStore.swift        # vlist / history 持久化
│       ├── TrayManager.swift        # 托盘
│       ├── HistoryWindowController.swift
│       └── VipWindowController.swift
└── windows/
    ├── build-win.bat           # 构建 .exe
    └── VipVideo/               # C# 源码
        ├── VipVideo.csproj
        ├── Program.cs
        ├── MainForm.cs             # 主窗体 / 双 WebView / 请求改写 / 托盘
        ├── HostBridge.cs
        ├── BrowserIdentity.cs
        ├── ConfigStore.cs
        ├── HistoryForm.cs
        └── VipForm.cs
```

---

## 二、原项目功能清单（已全部迁移）

### 界面与布局
| 界面 | 说明 |
|---|---|
| 主窗口 1200×800 | 上部内容视图（第三方站点）+ 底部工具栏 |
| 工具栏 | 浏览组（‹ / 平台按钮横向滚动 / ›）、管理组（筛选 / 编辑 / 历史）、系统组（升级 + 版本号） |
| 动态 UI | 返回按钮、筛选浮层、编辑弹框 + 遮罩 + 确认框、保存 toast、VIP 拖拽按钮 + 线路面板 |
| 历史窗口 800×600 | 标题 + 返回 + 清空 + 三态列表（加载/空/列表），点击条目回跳 |
| VIP 子窗口 | 加载目标站点，注入 VIP 浮层（返回 / 线路 / 🌐 浏览器打开） |
| 托盘 | 单击/双击显示主窗，右键菜单（DevTools / 浏览器打开 / 退出） |

### 功能
| 模块 | 功能 |
|---|---|
| 浏览 | 平台按钮加载、左右滚动、分类筛选（8 类）、返回上一页、右滑返回、全屏切换 |
| VIP 解析 | 识别解析页 URL、抽取原始地址、21 条线路模板拼接、线路面板、VIP 按钮可拖拽 |
| 配置 | JSON 编辑弹框、校验 + 4 空格格式化、重置、备份（≤10 份）、编辑日志（≤50 条）、默认配置增量合并 |
| 历史 | 导航记录、60 秒同址去重、≤100 条、时间倒序、解析前/加载/最终三段 URL |
| 网络伪装 | UA / Client Hints（爱奇艺）、网易云 Referer/Origin/CORS 改写、媒体权限自动放行 |
| 系统 | 升级按钮（打开网盘链接）、DevTools、系统浏览器打开、弹窗去重（5 窗上限 / 1.5 秒） |

### 数据兼容
- 用户数据目录沿用 `VipVideo`（`~/Library/Application Support/VipVideo` / `%APPDATA%\VipVideo`），
  Electron 版的 `vlist.json`、`history.json` 可被原生版**直接复用**，无需转换。
- 配置增量合并、坏 URL 修复、签名机制全部等价迁移。

---

## 三、桥接协议（新增的中间层）

```
renderer.js / history.html
        │  window.ipcRenderer.send() / window.nativeBridge.webview
        ▼
   web/bridge.js  （平台无关适配器）
        │  window.nativeHost.call(channel, payload) -> Promise
        ▼
   原生 HostBridge（Swift / C#）
        │
        ├─ WKWebView / WebView2 导航、注入、DevTools
        ├─ ConfigStore 读写 vlist / history
        └─ 托盘、菜单、系统浏览器、子窗口
```

`bridge.js` 用状态缓存模拟了 Electron `<webview>` 的同步 API（`getURL` / `canGoBack` / `getTitle`），
因此 `renderer.js` 只改了 3 处：`require('electron')` → `window.nativeBridge`、两处 `getElementById('webview')` → `nativeBridge.webview`。

全部 channel 与原 Electron 版一一对应：
`get-vlist-data`、`get-vlist-content`、`get-default-vlist-content`、`save-vlist-content`、
`save-history`、`get-history`、`clear-history`、`load-url`、`open-history-window`、
`webview:loadURL/goBack/insertCSS/setAudioMuted/openDevTools/closeDevTools`、
`window:toggle-fullscreen`、`active-url-changed`、`create-new-window`、`open-external`、`vip:inject`。

---

## 四、构建（多架构）

### 一键构建并打包（推荐）

```bash
cd NewApp
chmod +x build-all.sh
./build-all.sh          # 逐个编译所有架构，并打包成 zip
./build-all.sh mac      # 仅 macOS 三个版本
./build-all.sh win      # 仅 Windows 两个版本
```

产物布局：
```
NewApp/dist/
├── build/
│   ├── mac-universal/VipVideo.app
│   ├── mac-arm64/VipVideo.app
│   ├── mac-x86_64/VipVideo.app
│   ├── win-x86/VipVideo.exe
│   └── win-x64/VipVideo.exe
└── packages/
    ├── VipVideo-<版本>-mac-universal.zip
    ├── VipVideo-<版本>-mac-arm64.zip
    ├── VipVideo-<版本>-mac-x86_64.zip
    ├── VipVideo-<版本>-win-x86.zip
    └── VipVideo-<版本>-win-x64.zip
```
zip 用 `ditto --norsrc --noextattr --noacl` 生成，不含 `__MACOSX` / `._` 垃圾文件。
未安装 dotnet 时脚本会自动跳过 Windows 并提示。

### macOS — Intel + Apple 芯片通用二进制

```bash
cd NewApp/macos
chmod +x build-mac.sh
./build-mac.sh              # 默认：Universal（x86_64 + arm64）
./build-mac.sh universal    # 同上
./build-mac.sh arm64        # 仅 Apple 芯片
./build-mac.sh x86_64       # 仅 Intel 芯片
# 产物: NewApp/dist/VipVideo.app
```
- 默认产出 **Universal 通用二进制**，一个 `.app` 同时跑在 Intel 和 Apple Silicon 上。
- 用 `lipo -create` 合并两个架构，验证：`lipo -archs dist/VipVideo.app/Contents/MacOS/VipVideo` → `x86_64 arm64`。
- 在任一种架构的 Mac 上都能交叉编译另一种架构（在 Apple 芯片上编 x86_64、在 Intel 上编 arm64 均可）。
- 产物体积：单架构约 700KB，Universal 约 1.1MB（含图标与 ad-hoc 签名）。
- 要求：Xcode Command Line Tools（`xcode-select --install`），部署目标 macOS 11+。

**关于"已损坏或不完整"提示**：构建脚本已自动做 ad-hoc 签名（`codesign --sign -`）并清除隔离属性（`xattr -cr`），本地构建的应用可直接双击打开。由于没有 Apple Developer ID 签名与公证，从网络下载或从其他机器拷贝后，Gatekeeper 可能仍提示"身份不明"——此时右键点击 app →「打开」，或在「系统设置 → 隐私与安全性」中点击「仍要打开」即可。zip 内的 app 已重新签名，解压后同样有效。

### Windows — 32位 + 64位（可在 Mac 上交叉编译）

先装 .NET 8 SDK（若未装）。brew cask 需要 sudo，可用官方脚本装到用户目录（无需 sudo）：
```bash
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0 --install-dir ~/.dotnet
```
构建脚本会自动探测 `PATH` 与 `~/.dotnet/dotnet`。

在 **macOS / Linux** 上交叉编译（无需 Windows 机器）：
```bash
cd NewApp/windows
chmod +x build-win.sh
./build-win.sh              # 同时构建 x86(32位) + x64(64位)
./build-win.sh x86          # 仅 32 位
./build-win.sh x64          # 仅 64 位
# 产物: NewApp/dist/win-x86/VipVideo.exe 与 NewApp/dist/win-x64/VipVideo.exe
```
- `.csproj` 已设置 `EnableWindowsTargeting=true`，允许在非 Windows 上编译 Windows 目标。
- exe 架构实测：`win-x86` = PE32 Intel 80386，`win-x64` = PE32+ x86-64。

在 **Windows 本机** 上构建：
```cmd
cd NewApp\windows
build-win.bat               # 同时构建 x86 + x64
build-win.bat x86           # 仅 32 位
build-win.bat x64           # 仅 64 位
```
- 采用框架依赖发布（`--self-contained false`），交叉编译不依赖 Windows 工具链。
- **目标机器必须安装两个运行时**（缺一不可，否则无法启动）：
  - **.NET 8 Desktop Runtime**：https://dotnet.microsoft.com/download/dotnet/8.0/runtime
  - **Microsoft Edge WebView2 Runtime**（常青版）：https://developer.microsoft.com/microsoft-edge/webview2/consumer/
    - 注意：WebView2 Runtime **并非所有 Windows 10/11 都预装**。若缺失，应用启动时会弹出提示并引导下载。
- 注意：32 位版本要求目标机装 **x86 版 .NET 8 运行时**，64 位版本装 x64 版（两者架构需匹配）。
- 运行方式：解压 zip 后必须**整个目录一起运行**（`VipVideo.exe` 依赖同目录的 `VipVideo.dll`、`Microsoft.Web.WebView2.*.dll` 和 `web/` 文件夹），不能只拷贝单独的 exe。

### 图标检验

Electron 版的 4 个图标已全部迁移到 `shared/icons/`，两个平台共用同一来源：

```bash
# macOS：构建后确认图标落地 + plist 配置
ls -lh NewApp/dist/VipVideo.app/Contents/Resources/icon.icns \
      NewApp/dist/VipVideo.app/Contents/Resources/iconStatus@2x.png
/usr/libexec/PlistBuddy -c "Print :CFBundleIconFile" NewApp/dist/VipVideo.app/Contents/Info.plist
sips -g pixelWidth -g pixelHeight NewApp/dist/VipVideo.app/Contents/Resources/iconStatus@2x.png
iconutil -c iconset -o /tmp/check.iconset NewApp/shared/icons/icon.icns   # 能展开即有效

# Windows：确认 exe 图标来源存在
file NewApp/shared/icons/icon.ico
```
- `icon.icns` 含 16/32/128/256/512/1024 全部标准尺寸（已用 iconutil 双向转换验证）。
- `icon.ico` 为 256×256 32 位图标，Windows 项目通过 `ApplicationIcon` 直接引用共享目录。
- 托盘图标 `iconStatus@2x.png` 已由 `TrayManager` 从 Bundle 加载（找不到时回退系统符号）。

---

## 五、与原 Electron 版的能力差异（重点）

| 能力 | 迁移状态 | 说明 |
|---|---|---|
| UI / 布局 / 交互 | ✅ 完全等价 | 界面代码共用 |
| 配置 / 历史 | ✅ 完全等价 | 数据目录与字段兼容 |
| VIP 解析 / 注入 | ✅ 等价 | 注入脚本整合为 vip-inject.js |
| 托盘 / 菜单 / 多窗口 | ✅ 等价 | 原生实现 |
| 弹窗去重 | ✅ 等价 | 5 窗上限 + 1.5 秒去重 |
| UA / Client Hints | ✅ 等价 | UA 属性 + 注入脚本 UAData 覆写 |
| 网易云 CORS / Referer | ⚠️ 机制改变 | macOS 用自定义 scheme 转发；Windows 用 WebView2 WebResourceRequested。**需实测** |
| Widevine DRM | ❌ 不再支持 | 系统 WebView 无 Widevine（macOS 仅 FairPlay，Windows 仅 PlayReady）。**需实测目标站点** |
| 关闭同源策略 | ❌ 不支持 | 系统 WebView 安全模型更严格，跨域注入受限 |

**上线前必做 PoC**：用目标站点实测 ① 网易云加载播放 ② 爱奇艺 VIP 跳转 ③ 视频播放（DRM/编码）。

---

## 六、可进一步瘦身

- macOS：用 `strip` 去掉符号，产物可再降 1–2MB。
- Windows：若目标机器都装了 .NET 8，用框架依赖发布已最小；若需单文件，加 `-p:PublishSingleFile=true` 约增加几 MB。
- 两者都不再打包 Chromium，这是体积下降的根本原因。


---

## 七、从 GitHub 同步解析线路（每日云端实测）

> 内置线路会随解析站关停而失效。本版本把「验证」搬到 GitHub 云端，客户端只负责拉取当天已验证可用的线路，无需本地跑浏览器。

### 用法
| 操作 | 效果 |
|---|---|
| 点工具栏「**同步**」 | 立即拉取远端清单并写入配置（成功后列表刷新，toast 提示条数） |
| 什么都不做 | 启动 3 秒后若距上次同步 > 6 小时，静默同步一次；之后每 6 小时自动复查 |
| **Alt + 点击「同步」** | 修改清单地址（留空恢复默认 GitHub 仓库） |

### 数据源与回退
1. `https://raw.githubusercontent.com/kbautista3/TVstream/main/data/vipvideo_list.json`
2. 失败自动回退 `https://cdn.jsdelivr.net/gh/kbautista3/TVstream@main/data/vipvideo_list.json?t=<时间戳>`（破缓存）

两次都失败时**不修改本地配置**，只在按钮 tooltip 里记录失败原因。

### 合并策略（只保留实测可用的）
同步后的线路列表 = 

1. `原地址`（永远保留，线路全挂时的手动兜底入口）
2. 远端实测线路，全平台可播的排前面并带 `✅`
3. 你**自己手工添加**的线路（首次同步时会给内置线路做快照，之后以此区分，不会被同步吞掉）

内置的 21 条老线路在升级后**不再回填**（`shared/vlist.json` 的 `list` 已改为只保留「原地址」，三方合并会按「开发者已删除」处理）。

### 备份与回滚
每次写入前 `ConfigStore` 自动备份：

- Windows：`%APPDATA%\VipVideo\vlist-backups\vlist-*.json`（保留 10 份）
- macOS：`~/Library/Application Support/VipVideo/vlist-backups/`

首次启动新版还会生成 `vlist-premerge-*.json`，可直接用它回滚。

### 实现说明
- 逻辑全部在 `web/github-sync.js`（纯前端，复用既有 `save-vlist-content` IPC 通道），**C# / Swift 原生代码零改动**，两平台共用。
- 云端流水线 `.github/workflows/verify-parses.yml`：每天北京时间 04:00 与 16:00 用真实无头 Chromium 在腾讯/爱奇艺/优酷/芒果/B站 五个真实样本上验证，结果写入 `data/verified.json`，再由 `tools/publish-vipvideo.js` 转成 `data/vipvideo_list.json` 提交。

### 免编译补丁（已安装官方 1.1.9 的用户）
解压 `vipvideo-sync-patch.zip`，把 3 个文件覆盖到安装目录的 `web\` 下（`vlist.json`、`index.html`、`github-sync.js`），重启应用即可，无需 .NET SDK。


---

## 八、单文件 exe（自包含发布）

`VipVideo-1.1.9-dsh-sync-single-win-x64.exe`（约 64MB）**双击即用，不需要安装 .NET 8 运行时**（仍需系统自带的 Microsoft Edge WebView2 Runtime）。

### 原理
- `web/` 下的 9 个资源在编译时以 `EmbeddedResource` 内嵌进程序集（见 `VipVideo.csproj`）；
- 启动时 `WebAssets` 把它们释放到 `%LOCALAPPDATA%\VipVideo\web\<版本>\`，再交给 WebView2 的虚拟主机映射；
- 单文件自身的解包缓存默认在 `%TEMP%\.net\VipVideo\`（.NET 单文件机制）。
- 多文件版（zip）行为不变：检测到 exe 同级存在完整 `web/` 时直接使用，不做释放。

### 自检（不开窗口）
```cmd
VipVideo.exe --selftest
```
检查 9 个 web 资源是否可释放/可读、配置目录能否初始化，结果写到 `%TEMP%\vipvideo-selftest.txt`，退出码 `0` 通过 / `2` 失败。排障时先跑这个。

### 便携 / 排障环境变量
| 变量 | 作用 | 默认 |
|---|---|---|
| `VIPVIDEO_DATA_DIR` | 配置与历史目录（便携模式可指到 exe 同级） | `%APPDATA%\VipVideo` |
| `VIPVIDEO_WEB_DIR` | web 资源目录（强制释放到这里） | exe 同级 `web\`，否则自动释放 |
| `DOTNET_BUNDLE_EXTRACT_BASE_DIR` | 单文件解包缓存目录 | `%TEMP%\.net` |

> 若安全软件/组策略禁止写 `%TEMP%\.net`，程序会报 "Failure processing application bundle"，此时设 `DOTNET_BUNDLE_EXTRACT_BASE_DIR` 到可写目录即可。

### 顺手修掉的两个上游 bug（Windows 版）
1. **配置写入带 BOM** → 下次启动 `JsonNode.Parse` 抛异常、线路列表被清空。已改为无 BOM 写入 + 读取时剥离 BOM。
2. **编辑日志第二次保存必崩**（`The node already has a parent.`）→ 旧节点未 `DeepClone` 就塞进新数组。已修，并把日志写入降级为「失败也不影响保存线路」。

### 补充修复：内容页线路菜单为空（「暂无线路数据」）

Windows 版内容页的 VIP 浮层由 ip-inject.js 注入，线路来自 window.__VIP_CONFIG__.list；而宿主只在 renderer 主动发 ip:inject 时才填它（Electron 版只对子窗口发），主窗口因此永远是空列表。

已改为：导航完成时用 ConfigStore.VlistData 的实时线路注入；get-vlist-data（同步完成后 renderer 必调）再刷新一次，并让 ip-inject.js 比对线路签名就地重建菜单，不必重开页面。
