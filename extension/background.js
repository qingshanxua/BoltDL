// BoltDL · 后台（嗅探 + 接管 + 派发）
//
// 三条嗅探通道：
//   1) content.js 的 DOM 扫描        -> type: 'boltdl-found'
//   2) webRequest 观察响应头         -> 捕获 JS/blob/无扩展名 的下载
//   3) downloads.onCreated + cancel  -> 浏览器要下的，抢过来给自己的下载器
//
// 说明：扩展运行于浏览器用户态，不同于 内核级网络过滤驱动 内核过滤驱动，能在网络栈直接截断浏览器
// 连接并由自己接手。扩展做不到这一层，第 3 条是在用户态能做到的最接近的接管。

const HOST = 'com.boltdl.host';
const MIN_NETWORK_BYTES = 512 * 1024;   // 过滤掉页面上海量小请求
const MAX_PER_TAB = 60;

// ───────────────── 候选存储 ─────────────────
// service worker 会休眠，用 storage.session 保命；内存 Map 只做写穿缓存。

const memCache = new Map(); // tabId -> items[]

const keyOf = (tabId) => 'cand:' + tabId;

async function loadCandidates(tabId) {
  if (memCache.has(tabId)) return memCache.get(tabId);
  const k = keyOf(tabId);
  const got = await chrome.storage.session.get(k);
  const list = got[k] || [];
  memCache.set(tabId, list);
  return list;
}

async function saveCandidates(tabId, list) {
  memCache.set(tabId, list);
  await chrome.storage.session.set({ [keyOf(tabId)]: list });
  await refreshBadge(tabId, list.length);
}

async function addCandidates(tabId, items) {
  if (tabId == null || tabId < 0 || !items || !items.length) return;
  const list = await loadCandidates(tabId);
  const have = new Set(list.map((x) => x.url));
  let changed = false;

  for (const it of items) {
    if (!it || !it.url || have.has(it.url)) continue;
    have.add(it.url);
    list.push({
      url: it.url,
      kind: it.kind || 'file',
      label: it.label || '',
      contentType: it.contentType || '',
      size: it.size || 0,
      via: it.via || 'dom',
      at: Date.now(),
    });
    changed = true;
  }

  if (list.length > MAX_PER_TAB) list.splice(0, list.length - MAX_PER_TAB);
  if (changed) {
    await saveCandidates(tabId, list);
    // 自动下载只在"清单类"候选上触发：清单代表完整媒体，
    // 而单个文件候选自动下会变成不打招呼就占用带宽。
    scheduleAutoDownload(tabId).catch(() => {});
  }
}

// 已自动投递过的 URL（service worker 重启会清空，可接受：最多重下一次）
const autoSubmitted = new Set();

// 候选是陆续上报的：主清单、子清单、分片可能相差零点几秒到达。
// 立刻决策容易先抓到子清单就开下，所以等一小段再重新读一次候选再选。
let autoTimer = null;
let autoTab = null;

function scheduleAutoDownload(tabId) {
  autoTab = tabId;
  if (autoTimer) clearTimeout(autoTimer);
  autoTimer = setTimeout(async () => {
    autoTimer = null;
    const tab = autoTab;
    autoTab = null;
    if (tab == null) return;
    const fresh = await loadCandidates(tab);
    await maybeAutoDownload(fresh);
  }, 2500);
}

async function maybeAutoDownload(list) {
  const cfg = await chrome.storage.local.get(['autoStream', 'showWindow']);
  if (!cfg.autoStream) return;

  // 一次只自动下一个流，且优先选层级最浅的那个。
  // 原因：一次播放会同时暴露 master 与多个子清单（…/url_2/xxx.m3u8），
  // 全下会把同一部片子下好几遍。
  const streams = list.filter((it) => it.kind === 'stream');
  if (!streams.length) return;

  const depth = (u) => {
    try { return new URL(u).pathname.split('/').filter(Boolean).length; } catch { return 99; }
  };
  const pick = streams.reduce((a, b) => (depth(b.url) < depth(a.url) ? b : a));

  if (autoSubmitted.has(pick.url)) return;
  autoSubmitted.add(pick.url);

  const r = await submit(pick.url, undefined, { showWindow: cfg.showWindow !== false });
  if (r.ok) {
    flashGlobal('↓', '#2e7d32');
    console.log('[boltdl] 自动下载视频流:', pick.url);
  } else {
    autoSubmitted.delete(pick.url);   // 失败允许下次重试
  }
}

async function clearCandidates(tabId) {
  memCache.delete(tabId);
  ignoredMap.delete(tabId);
  await chrome.storage.session.remove([keyOf(tabId), 'ignored:' + tabId]);
  await refreshBadge(tabId, 0);
}

// 被丢弃的分片计数（节流写入，避免每个分片都打一次 storage）
const ignoredMap = new Map();
let ignoredTimer = null;

function bumpIgnored(tabId) {
  if (tabId == null || tabId < 0) return;
  ignoredMap.set(tabId, (ignoredMap.get(tabId) || 0) + 1);
  if (ignoredTimer) return;
  ignoredTimer = setTimeout(async () => {
    ignoredTimer = null;
    const patch = {};
    for (const [tid, n] of ignoredMap) patch['ignored:' + tid] = n;
    ignoredMap.clear();
    try { await chrome.storage.session.set(patch); } catch { /* worker 正在关 */ }
  }, 800);
}

async function refreshBadge(tabId, count) {
  try {
    await chrome.action.setBadgeBackgroundColor({ tabId, color: count > 0 ? '#2e7d32' : '#9e9e9e' });
    await chrome.action.setBadgeText({ tabId, text: count > 0 ? String(count) : '' });
  } catch { /* tab 已关闭 */ }
}

// ───────────────── 请求头与登录态 Cookie 采集 ─────────────────
// 解决需要登录鉴权的站点（如 QQ 邮箱附件、网盘、内网）下载返回「登录态失效」的问题：
//   1) webRequest.onBeforeSendHeaders 捕获浏览器真实发出的 Cookie / User-Agent / Referer；
//   2) chrome.cookies.getAll 兜底读取当前 URL 对应的完整 Cookie（包含 HttpOnly 与分区 Cookie）。

const MAX_REQ_CACHE = 300;
const REQ_CACHE_TTL_MS = 5 * 60 * 1000;
const reqHeaderCache = new Map(); // url -> { cookie, userAgent, referer, at }

function rememberReqHeaders(url, headers) {
  if (!url || !/^https?:\/\//i.test(url) || !headers) return;
  const cookie = headerValue(headers, 'cookie');
  const userAgent = headerValue(headers, 'user-agent');
  const referer = headerValue(headers, 'referer');
  if (!cookie && !userAgent && !referer) return;

  reqHeaderCache.delete(url);
  reqHeaderCache.set(url, { cookie, userAgent, referer, at: Date.now() });
  if (reqHeaderCache.size > MAX_REQ_CACHE) {
    const oldest = reqHeaderCache.keys().next().value;
    if (oldest !== undefined) reqHeaderCache.delete(oldest);
  }
}

function getCachedReqHeaders(url) {
  if (!url) return null;
  const hit = reqHeaderCache.get(url);
  if (!hit) return null;
  if (Date.now() - hit.at > REQ_CACHE_TTL_MS) {
    reqHeaderCache.delete(url);
    return null;
  }
  return hit;
}

{
  const onSend = (d) => rememberReqHeaders(d.url, d.requestHeaders);
  const filter = { urls: ['<all_urls>'] };
  try {
    chrome.webRequest.onBeforeSendHeaders.addListener(onSend, filter, ['requestHeaders', 'extraHeaders']);
  } catch {
    chrome.webRequest.onBeforeSendHeaders.addListener(onSend, filter, ['requestHeaders']);
  }
}

async function resolveCookieStoreId(incognito, tabId) {
  if (!chrome.cookies || !chrome.cookies.getAllCookieStores) return undefined;
  try {
    const stores = await chrome.cookies.getAllCookieStores();
    if (tabId != null && tabId >= 0) {
      const byTab = stores.find((s) => Array.isArray(s.tabIds) && s.tabIds.includes(tabId));
      if (byTab) return byTab.id;
    }
    if (incognito) {
      const inc = stores.find((s) => s.id !== '0');
      if (inc) return inc.id;
    }
  } catch { /* ignore */ }
  return undefined;
}

async function getCookiesForUrl(url, storeId) {
  if (!chrome.cookies || !url || !/^https?:\/\//i.test(url)) return '';
  try {
    const seen = new Map();
    const merge = (list) => {
      for (const c of list || []) {
        if (!c || !c.name) continue;
        const prev = seen.get(c.name);
        if (!prev || (c.path || '').length >= (prev.path || '').length) {
          seen.set(c.name, c);
        }
      }
    };
    const q = { url };
    if (storeId) q.storeId = storeId;
    merge(await chrome.cookies.getAll(q));
    try {
      merge(await chrome.cookies.getAll({ ...q, partitionKey: {} }));
    } catch { /* 部分浏览器版本不支持 partitionKey */ }
    return [...seen.values()].map((c) => `${c.name}=${c.value}`).join('; ');
  } catch {
    return '';
  }
}

// ───────────────── 与宿主通信 ─────────────────

function callHost(payload) {
  return new Promise((resolve, reject) => {
    chrome.runtime.sendNativeMessage(HOST, payload, (resp) => {
      const err = chrome.runtime.lastError;
      if (err) return reject(new Error(err.message || 'Native host 无响应'));
      if (!resp) return reject(new Error('Native host 未返回内容'));
      if (!resp.ok) return reject(new Error(resp.error || 'Native host 拒绝了请求'));
      resolve(resp);
    });
  });
}

function sameBaseDomain(u1, u2) {
  try {
    const h1 = new URL(u1).hostname.toLowerCase();
    const h2 = new URL(u2).hostname.toLowerCase();
    if (h1 === h2) return true;
    const p1 = h1.split('.'), p2 = h2.split('.');
    if (p1.length < 2 || p2.length < 2) return false;
    return p1.slice(-2).join('.') === p2.slice(-2).join('.');
  } catch {
    return false;
  }
}

async function submit(url, referer, extra) {
  if (!url || !/^https?:\/\//i.test(url)) return { ok: false, error: '非 http/https' };
  try {
    const cfg = await chrome.storage.local.get('showWindow');
    const opts = { ...(extra || {}) };
    const origOk = opts.origUrl && sameBaseDomain(url, opts.origUrl);
    const cached = getCachedReqHeaders(url) || (origOk ? getCachedReqHeaders(opts.origUrl) : null);

    let cookie = opts.cookie || (cached && cached.cookie) || '';
    if (!cookie) {
      const storeId = await resolveCookieStoreId(!!opts.incognito, opts.tabId);
      cookie = await getCookiesForUrl(url, storeId);
    }
    const userAgent = opts.userAgent || (cached && cached.userAgent) || navigator.userAgent || undefined;
    const finalReferer = referer || (cached && cached.referer) || undefined;

    delete opts.origUrl;
    delete opts.incognito;
    delete opts.tabId;

    const payload = {
      action: 'download',
      url,
      referer: finalReferer,
      cookie: cookie || undefined,
      userAgent,
      showWindow: cfg.showWindow !== false,
      ...opts,
    };
    const resp = await callHost(payload);
    return { ok: true, pid: resp.pid };
  } catch (e) {
    console.error('[boltdl] 投递失败:', e.message, url);
    return { ok: false, error: e.message };
  }
}

function flashGlobal(text, color) {
  chrome.action.setBadgeBackgroundColor({ color: color || '#2e7d32' });
  chrome.action.setBadgeText({ text });
  setTimeout(() => chrome.action.setBadgeText({ text: '' }), 2500);
}

// ───────────────── 通道 2：网络响应头观察 ─────────────────

const DOWNLOADABLE_CT = [
  'video/', 'audio/',
  'application/octet-stream',
  'application/zip', 'application/x-7z-compressed', 'application/x-rar',
  'application/pdf', 'application/x-msdownload', 'application/vnd.microsoft.portable-executable',
  'application/vnd.android.package-archive', 'application/x-apple-diskimage',
  'application/mpegurl', 'application/vnd.apple.mpegurl', 'application/dash+xml',
  'application/x-mpegurl',
];

function headerValue(headers, name) {
  if (!headers) return '';
  for (const h of headers) {
    if (h.name && h.name.toLowerCase() === name) return h.value || '';
  }
  return '';
}

function looksDownloadable(url, contentType, disposition) {
  if (disposition && /attachment/i.test(disposition)) return true;
  const ct = (contentType || '').toLowerCase();
  if (!ct) return false;
  if (DOWNLOADABLE_CT.some((p) => ct.startsWith(p))) return true;
  // 有些站点把清单当 text/plain 返回，靠扩展名兜底
  if (/\.(m3u8|mpd)(\?|#|$)/i.test(url)) return true;
  return false;
}

// HLS/DASH 的分片：单独下一个分片没有任何意义（只是几百 KB 的碎片）。
// 真正的目标是清单（m3u8/mpd），有了清单才能拼出完整媒体。
//
// 这里刻意不依赖 Content-Type：实测 X 之类站点的分片有时不带 video/*，
// 靠类型判断会漏。扩展名与路径特征已经足够可靠，误杀完整 .ts 文件的概率极低
// （完整 TS 通常也是流的一部分，本来就该走清单）。
function isMediaSegment(url, contentType) {
  if (/\.(m4s|cmfv|cmfa)(\?|#|$)/i.test(url)) return true;
  if (/[\/_-](seg|chunk|frag|part)[-_]?\d+/i.test(url)) return true;
  if (/[?&](bytestart|byteend|frag|segment)=/i.test(url)) return true;

  // .ts 需要一点保护：站点也可能是普通文件下载，只有媒体类型才当分片
  if (/\.ts(\?|#|$)/i.test(url)) {
    const ct = (contentType || '').toLowerCase();
    return !ct || /^(video|audio)\//.test(ct) || ct.includes('octet-stream') || ct.includes('mp2t');
  }
  return false;
}

chrome.webRequest.onHeadersReceived.addListener(
  (d) => {
    if (d.tabId < 0) return;
    const ct = headerValue(d.responseHeaders, 'content-type');
    const cd = headerValue(d.responseHeaders, 'content-disposition');
    if (!looksDownloadable(d.url, ct, cd)) return;

    const lenRaw = headerValue(d.responseHeaders, 'content-length');
    const len = lenRaw ? parseInt(lenRaw, 10) || 0 : 0;

    // 有明确长度且很小时跳过；清单类不限（m3u8 本来就小）
    const isManifest = /\.(m3u8|mpd)(\?|#|$)/i.test(d.url) || /mpegurl|dash\+xml/i.test(ct);

    // 分片单独下载无意义，丢弃但记账，给 popup 提示用
    if (isMediaSegment(d.url, ct)) { bumpIgnored(d.tabId); return; }

    if (!isManifest && len > 0 && len < MIN_NETWORK_BYTES) return;

    // 主框架导航到文件的情况交给 downloads 通道，避免重复
    if (d.type === 'main_frame') return;

    addCandidates(d.tabId, [{
      url: d.url,
      kind: isManifest ? 'stream' : 'file',
      label: '',                 // 留空 -> popup 回退到 URL 里的文件名
      contentType: ct,
      size: len,
      via: 'network',
    }]);
  },
  {
    urls: ['<all_urls>'],
    types: ['sub_frame', 'object', 'xmlhttprequest', 'media', 'other'],
  },
  ['responseHeaders']
);

// ───────────────── 通道 3：接管浏览器自身的下载 ─────────────────

chrome.downloads.onCreated.addListener(async (item) => {
  const { autoTake } = await chrome.storage.local.get('autoTake');
  if (!autoTake) return;
  const targetUrl = (item && /^https?:\/\//i.test(item.finalUrl || '') ? item.finalUrl : item && item.url) || '';
  if (!/^https?:\/\//i.test(targetUrl)) return;

  // 在取消前先同步读取已缓存的浏览器请求头（包含真实 Cookie / User-Agent / Referer）
  const cached = getCachedReqHeaders(targetUrl)
    || (sameBaseDomain(targetUrl, item.url) ? getCachedReqHeaders(item.url) : null);

  // 先取消浏览器下载，再交给 boltdl；顺序不能反，否则两个连接同时写同名文件
  chrome.downloads.cancel(item.id, () => {
    chrome.downloads.erase({ id: item.id }, () => {
      console.log('[boltdl] 已接管浏览器下载:', targetUrl);
      chrome.storage.session.get('lastTake').then((v) => {
        const n = (v.lastTake || 0) + 1;
        chrome.storage.session.set({ lastTake: n });
      });
    });
  });

  const r = await submit(targetUrl, item.referrer || (cached && cached.referer) || undefined, {
    filename: item.filename ? item.filename.split(/[\\/]/).pop() : undefined,
    cookie: (cached && cached.cookie) || undefined,
    userAgent: (cached && cached.userAgent) || undefined,
    origUrl: item.url,
    incognito: !!item.incognito,
  });
  flashGlobal(r.ok ? '↓' : '×', r.ok ? '#2e7d32' : '#c62828');
});

// ───────────────── 通道 1：content script 上报 ─────────────────

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (!msg) return false;

  if (msg.type === 'boltdl-found') {
    const tabId = sender.tab && sender.tab.id;
    // 保留上报方自己的来源标记（DOM 扫描 / 主世界 page-script），别一律覆盖成 dom
    addCandidates(tabId, (msg.items || []).map((x) => ({ ...x, via: x.via || 'dom' })));
    return false;
  }

  if (msg.type === 'boltdl-state') {
    (async () => {
      const list = await loadCandidates(msg.tabId);
      const cfg = await chrome.storage.local.get(['autoTake', 'autoStream', 'showWindow']);
      const ig = await chrome.storage.session.get('ignored:' + msg.tabId);
      sendResponse({
        ok: true,
        items: list.slice().sort((a, b) => (b.size || 0) - (a.size || 0)),
        autoTake: !!cfg.autoTake,
        autoStream: !!cfg.autoStream,
        showWindow: cfg.showWindow !== false,
        ignored: ig['ignored:' + msg.tabId] || 0,
      });
    })();
    return true;
  }

  if (msg.type === 'boltdl-download') {
    (async () => {
      const urls = msg.urls && msg.urls.length ? msg.urls : (msg.url ? [msg.url] : []);
      let ok = 0;
      const tabId = msg.tabId ?? (sender.tab && sender.tab.id);
      const incognito = !!(sender.tab && sender.tab.incognito);
      for (const u of urls) {
        const r = await submit(u, msg.referer, { tabId, incognito });
        if (r.ok) ok++;
      }
      sendResponse({ ok: ok > 0, done: ok, total: urls.length });
    })();
    return true;
  }

  if (msg.type === 'boltdl-clear') {
    clearCandidates(msg.tabId).then(() => sendResponse({ ok: true }));
    return true;
  }

  if (msg.type === 'boltdl-set-flag') {
    const key = msg.key;
    if (!['autoTake', 'autoStream', 'showWindow'].includes(key)) {
      sendResponse({ ok: false, error: 'unknown flag' });
      return true;
    }
    chrome.storage.local.set({ [key]: !!msg.value })
      .then(() => sendResponse({ ok: true, key, value: !!msg.value }));
    return true;
  }

  if (msg.type === 'boltdl-set-autotake') {
    chrome.storage.local.set({ autoTake: !!msg.value })
      .then(() => sendResponse({ ok: true, autoTake: !!msg.value }));
    return true;
  }

  if (msg.type === 'boltdl-rescan-current') {
    (async () => {
      const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
      if (!tab) { sendResponse({ ok: false }); return; }
      try {
        await chrome.tabs.sendMessage(tab.id, { type: 'boltdl-rescan' });
        sendResponse({ ok: true });
      } catch (e) {
        sendResponse({ ok: false, error: e.message });
      }
    })();
    return true;
  }

  return false;
});

// ───────────────── 工具栏 / 右键菜单 ─────────────────

chrome.action.onClicked.addListener(() => { /* popup 已接管点击，此回调不会触发 */ });

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({ id: 'boltdl-page', title: '用 BoltDL 下载本页', contexts: ['page', 'frame'] });
    chrome.contextMenus.create({ id: 'boltdl-link', title: '用 BoltDL 下载此链接', contexts: ['link'] });
    chrome.contextMenus.create({ id: 'boltdl-media', title: '用 BoltDL 下载此媒体', contexts: ['image', 'video', 'audio'] });
  });
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  const referer = tab && tab.url ? tab.url : undefined;
  let url = null;
  if (info.menuItemId === 'boltdl-link') url = info.linkUrl;
  else if (info.menuItemId === 'boltdl-media') url = info.srcUrl;
  else if (info.menuItemId === 'boltdl-page') url = info.pageUrl;

  if (!url) return;
  const r = await submit(url, referer, { tabId: tab && tab.id, incognito: !!(tab && tab.incognito) });
  flashGlobal(r.ok ? '↓' : '×', r.ok ? '#2e7d32' : '#c62828');
});

// 标签页导航时清空旧候选
chrome.tabs.onUpdated.addListener((tabId, changeInfo) => {
  if (changeInfo.status === 'loading' && changeInfo.url) clearCandidates(tabId);
});
chrome.tabs.onRemoved.addListener((tabId) => { clearCandidates(tabId); });
