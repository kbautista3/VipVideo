/*
 * github-sync.js —— 从 GitHub 同步「每日实测可用」的解析线路
 *
 * 设计要点：
 *  - 只依赖 window.nativeBridge（跨 macOS / Windows 通用），不修改任何原生代码；
 *  - 复用现有 IPC：get-vlist-data 读配置、save-vlist-content 写配置（ConfigStore 自动备份）；
 *  - 同步结果 = 原地址 + 远端实测线路 + 用户手工添加的线路（内置老线路自动淘汰）；
 *  - 远端拉取顺序：raw.githubusercontent.com -> cdn.jsdelivr.net（带时间戳破缓存）；
 *  - 每 6 小时自动同步一次；启动 3 秒后若已过期也同步一次；
 *  - 按住 Alt 点击「同步」可自定义清单地址（存 localStorage）。
 */
(function () {
  'use strict';

  var bridge = window.nativeBridge;
  if (!bridge || !bridge.ipcRenderer) return;
  var ipc = bridge.ipcRenderer;

  var LS_URL = 'vv_sync_url';
  var LS_LAST = 'vv_sync_last';
  var LS_BUILTIN = 'vv_builtin_urls';
  var LS_RESULT = 'vv_sync_result';

  // 中国大陆 raw.githubusercontent.com 基本连不上（GFW 重置连接），所以默认先走镜像：
  //   1) gh-proxy / ghfast：实时代理 raw，内容最新
  //   2) jsdelivr 的 4 个节点：CDN 缓存，通常比 raw 稳
  //   3) raw 直连放最后（海外/开了代理时才用得上）
  var RAW = 'https://raw.githubusercontent.com/kbautista3/TVstream/main/data/vipvideo_list.json';
  var DEFAULT_URLS = [
    'https://gh-proxy.com/' + RAW,
    'https://ghfast.top/' + RAW,
    'https://cdn.jsdelivr.net/gh/kbautista3/TVstream@main/data/vipvideo_list.json',
    'https://fastly.jsdelivr.net/gh/kbautista3/TVstream@main/data/vipvideo_list.json',
    'https://gcore.jsdelivr.net/gh/kbautista3/TVstream@main/data/vipvideo_list.json',
    'https://testingcf.jsdelivr.net/gh/kbautista3/TVstream@main/data/vipvideo_list.json',
    RAW
  ];

  var AUTO_HOURS = 6;
  var ORIGIN_NAME = '原地址-（提示：本软件免费无广告,不要花钱购买）';

  function get(k, d) { try { var v = localStorage.getItem(k); return v === null ? d : v; } catch (e) { return d; } }
  function set(k, v) { try { localStorage.setItem(k, v); } catch (e) { } }

  // ---------------- 网络 ----------------

  function fetchJson(url, ms) {
    ms = ms || 8000;
    var u = String(url);
    // 所有 jsdelivr 节点都加时间戳破缓存
    if (/jsdelivr\.net/i.test(u) && u.indexOf('?') < 0) u += '?t=' + Date.now();
    var ctrl = (typeof AbortController !== 'undefined') ? new AbortController() : null;
    var timer = ctrl ? setTimeout(function () { try { ctrl.abort(); } catch (e) { } }, ms) : null;
    return fetch(u, { cache: 'no-store', signal: ctrl ? ctrl.signal : undefined })
      .then(function (r) {
        if (!r.ok) throw new Error('HTTP ' + r.status);
        return r.text();
      })
      .then(function (txt) { return JSON.parse(String(txt).replace(/^\uFEFF/, '')); })
      .then(function (j) { if (timer) clearTimeout(timer); return j; },
        function (e) { if (timer) clearTimeout(timer); throw e; });
  }

  function candidateUrls() {
    var custom = String(get(LS_URL, '') || '').trim();
    return custom ? [custom] : DEFAULT_URLS.slice();
  }

  // ---------------- IPC 封装 ----------------

  function getVlistData() {
    return new Promise(function (resolve) {
      var finished = false;
      var off = ipc.on('vlist-data', function (ev, data) {
        if (finished) return;
        finished = true;
        try { if (off) off(); } catch (e) { }
        resolve(data || null);
      });
      setTimeout(function () {
        if (finished) return;
        finished = true;
        try { if (off) off(); } catch (e) { }
        resolve(null);
      }, 8000);
      try { ipc.send('get-vlist-data'); } catch (e) { resolve(null); }
    });
  }

  function saveVlist(obj) {
    return new Promise(function (resolve, reject) {
      var finished = false;
      function fin(fn, arg) { if (finished) return; finished = true; try { offOk && offOk(); } catch (e) { } try { offErr && offErr(); } catch (e) { } fn(arg); }
      var offOk = ipc.on('vlist-save-success', function () { fin(resolve, true); });
      var offErr = ipc.on('vlist-save-error', function (ev, msg) { fin(reject, new Error(String(msg || '保存失败'))); });
      setTimeout(function () { fin(reject, new Error('保存超时')); }, 12000);
      try { ipc.send('save-vlist-content', JSON.stringify(obj, null, 4)); }
      catch (e) { fin(reject, e); }
    });
  }

  // ---------------- 组装线路 ----------------

  function pickRemote(remote) {
    if (!remote || typeof remote !== 'object') throw new Error('远端返回不是 JSON 对象');
    if (remote.schema !== 1) throw new Error('清单版本不匹配（需要 schema=1）');
    var arr = remote.list;
    if (!Array.isArray(arr) || !arr.length) throw new Error('远端线路列表为空');
    return arr;
  }

  function isHttp(u) { return /^https?:\/\//i.test(String(u || '').trim()); }

  function buildList(remoteList, currentList) {
    var out = [];
    var seenUrl = {};
    var seenName = {};

    function push(name, url, allowEmptyUrl) {
      name = String(name == null ? '' : name).trim();
      url = String(url == null ? '' : url).trim();
      if (!isHttp(url) && !(allowEmptyUrl && url === '')) return;
      if (!name) name = '线路';
      if (seenName[name]) return;
      if (url && seenUrl[url]) return;
      seenName[name] = 1;
      if (url) seenUrl[url] = 1;
      out.push({ name: name, url: url });
    }

    var cur = Array.isArray(currentList) ? currentList : [];

    // 1) 原地址条目：永远保留（线路全失效时的兜底）
    var origin = null;
    for (var i = 0; i < cur.length; i++) {
      var it = cur[i];
      if (it && /^原地址/.test(String(it.name || ''))) { origin = it; break; }
    }
    push(origin ? origin.name : ORIGIN_NAME, origin ? origin.url : '', true);

    // 2) 远端实测线路（全平台打 ✅）
    for (var k = 0; k < remoteList.length; k++) {
      var r = remoteList[k] || {};
      var nm = String(r.name || '').trim();
      if (!nm) continue;
      if (r.fullPlatform) nm += ' ✅';
      push(nm, r.url);
    }

    // 3) 用户手工条目（不在内置快照里、也不是原地址、且不与远端重复）
    var builtin = {};
    try {
      var arr = JSON.parse(get(LS_BUILTIN, '[]')) || [];
      for (var b = 0; b < arr.length; b++) if (arr[b]) builtin[arr[b]] = 1;
    } catch (e) { }
    for (var m = 0; m < cur.length; m++) {
      var c = cur[m];
      if (!c || !c.url) continue;
      if (/^原地址/.test(String(c.name || ''))) continue;
      if (builtin[c.url]) continue;
      push(c.name, c.url);
    }

    return out;
  }

  // ---------------- 同步主流程 ----------------

  var running = false;

  function runSync(opts) {
    opts = opts || {};
    if (running) return Promise.resolve({ ok: false, reason: 'busy' });
    running = true;

    var btn = document.getElementById('sync-button');
    var oldText = btn ? btn.textContent : '';
    if (btn && opts.manual) { btn.disabled = true; btn.textContent = '同步中…'; }

    function restore() {
      running = false;
      if (btn) { btn.disabled = false; btn.textContent = oldText || '同步'; }
    }

    var urls = candidateUrls();
    var remote = null;
    var lastErr = null;

    function tryNext(idx) {
      if (idx >= urls.length) return Promise.reject(lastErr || new Error('没有可用的清单地址'));
      return fetchJson(urls[idx]).then(function (j) {
        remote = j;
        return { url: urls[idx] };
      }, function (e) {
        lastErr = new Error(urls[idx] + ' -> ' + (e && e.message ? e.message : e));
        return tryNext(idx + 1);
      });
    }

    return tryNext(0)
      .then(function (hit) {
        var remoteList = pickRemote(remote);
        return getVlistData().then(function (cur) {
          if (!cur || typeof cur !== 'object') throw new Error('读取本地配置失败');

          // 首次同步：把当前内置线路 url 快照下来，用于以后区分「内置」与「用户手工添加」
          if (!get(LS_BUILTIN, '')) {
            var builtin = (Array.isArray(cur.list) ? cur.list : [])
              .map(function (x) { return x && x.url; })
              .filter(Boolean);
            set(LS_BUILTIN, JSON.stringify(builtin));
          }

          var next = {};
          for (var key in cur) if (Object.prototype.hasOwnProperty.call(cur, key)) next[key] = cur[key];
          next.list = buildList(remoteList, cur.list);

          return saveVlist(next).then(function () {
            set(LS_LAST, String(Date.now()));
            var info = {
              ok: true,
              at: new Date().toISOString(),
              source: hit.url,
              total: next.list.length,
              remote: remoteList.length,
              full: remoteList.filter(function (x) { return x && x.fullPlatform; }).length,
              updatedAt: remote.updatedAt || null
            };
            set(LS_RESULT, JSON.stringify(info));
            updateButtonTitle();
            if (opts.manual) {
              toast('已同步 ' + info.total + ' 条线路（实测可用 ' + info.remote + ' 条）');
            }
            return { ok: true, info: info };
          });
        });
      })
      .catch(function (e) {
        var msg = (e && e.message) ? e.message : (typeof e === 'string' && e ? e : '未知错误（可能是网络超时或被拦截）');
        set(LS_RESULT, JSON.stringify({ at: new Date().toISOString(), ok: false, error: msg }));
        updateButtonTitle();
        if (opts.manual) toast('同步失败：' + msg + '（本地线路未改动）', true);
        throw e;
      })
      .then(function (r) { restore(); return r; }, function (e) { restore(); throw e; });
  }

  // ---------------- UI ----------------

  var toastTimer = null;
  function toast(msg, isError) {
    var el = document.getElementById('vv-sync-toast');
    if (!el) {
      el = document.createElement('div');
      el.id = 'vv-sync-toast';
      el.style.cssText = 'position:fixed;left:50%;transform:translateX(-50%);bottom:64px;z-index:9999;' +
        'max-width:80vw;padding:9px 16px;border-radius:6px;font-size:13px;line-height:1.5;' +
        'color:#fff;background:rgba(0,0,0,.78);box-shadow:0 6px 18px rgba(0,0,0,.25);' +
        'transition:opacity .25s;pointer-events:none;';
      document.body.appendChild(el);
    }
    el.style.background = isError ? 'rgba(190,40,40,.92)' : 'rgba(0,0,0,.78)';
    el.textContent = msg;
    el.style.opacity = '1';
    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(function () { el.style.opacity = '0'; }, 4000);
  }

  function updateButtonTitle() {
    var btn = document.getElementById('sync-button');
    if (!btn) return;
    var tip = '从 GitHub 同步每日实测可用的解析线路（按住 Alt 点击可修改清单地址）';
    var raw = get(LS_RESULT, '');
    if (raw) {
      try {
        var r = JSON.parse(raw);
        if (r && r.at) {
          var d = new Date(r.at);
          var pad = function (n) { return (n < 10 ? '0' : '') + n; };
          tip += '\n上次：' + (d.getMonth() + 1) + '-' + pad(d.getDate()) + ' ' + pad(d.getHours()) + ':' + pad(d.getMinutes());
          if (r.ok) {
            var host = '';
            try { host = new URL(r.source).host; } catch (e) { }
            tip += '，共 ' + r.total + ' 条（实测 ' + r.remote + ' 条）' + (host ? '｜源: ' + host : '');
          }
          else tip += '，失败：' + (r.error || '');
        }
      } catch (e) { }
    }
    btn.title = tip;
  }

  function bind() {
    var btn = document.getElementById('sync-button');
    if (!btn || btn.__vvSyncBound) return;
    btn.__vvSyncBound = true;

    btn.addEventListener('click', function (e) {
      if (e.altKey) {
        e.preventDefault();
        var cur = String(get(LS_URL, '') || '');
        var input = window.prompt('清单地址（留空则用默认 GitHub 仓库）：', cur || DEFAULT_URLS[0]);
        if (input === null) return;
        var v = String(input).trim();
        if (v) set(LS_URL, v); else { try { localStorage.removeItem(LS_URL); } catch (err) { } }
        updateButtonTitle();
        toast('地址已保存：' + (v || '默认'));
        return;
      }
      runSync({ manual: true }).catch(function () { });
    });

    updateButtonTitle();
  }

  function scheduleAuto() {
    var AUTO_MS = AUTO_HOURS * 3600 * 1000;
    function isDue() {
      var l = Number(get(LS_LAST, '0')) || 0;
      return (Date.now() - l) > AUTO_MS;
    }
    // 启动后 3 秒：仅当确实过期才同步（刚同步过就跳过，避免与手动同步打架）
    setTimeout(function () {
      if (isDue()) runSync({ manual: false }).catch(function () { });
    }, 3000);
    setInterval(function () {
      if (isDue()) runSync({ manual: false }).catch(function () { });
    }, 30 * 60 * 1000);
  }

  window.__VV_SYNC__ = { sync: runSync, buildList: buildList, candidates: candidateUrls };

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', function () { bind(); scheduleAuto(); });
  } else {
    bind(); scheduleAuto();
  }
})();
