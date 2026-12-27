// BoltDL · 页面侧嗅探
//
// 只做 DOM 层能确定的事：媒体元素、指向媒体文件的链接、HLS/DASH 清单。
// 拿不到的东西（JS 动态生成的 blob、加密流、Canvas 渲染）交给 background 的
// webRequest 观察路径去补——这是扩展能做到的极限，内核驱动那层做不到。

(() => {
  const MAX_ITEMS = 120;
  const seen = new Set();

  const MEDIA_EXT = /\.(mp4|m4v|mkv|webm|avi|mov|flv|f4v|ts|m4s|mp3|m4a|aac|flac|wav|ogg|opus|zip|rar|7z|tar|gz|xz|iso|msi|exe|dmg|pkg|apk|pdf|epub|torrent)(\?|#|$)/i;
  const STREAM_EXT = /\.(m3u8|mpd)(\?|#|$)/i;

  // HLS/DASH 分片：单独下载只是几百 KB 的碎片，不是候选。
  // 与 background.js 的 isMediaSegment 保持同一口径：优先按扩展名/路径判定，
  // 不依赖 Content-Type（很多站点的分片不带 video/*）。
  const SEGMENT_EXT = /\.(m4s|cmfv|cmfa)(\?|#|$)/i;
  const SEGMENT_TS = /\.ts(\?|#|$)/i;
  const SEGMENT_PATH = /[\/_-](seg|chunk|frag|part)[-_]?\d+/i;

  const isSegment = (u) => SEGMENT_EXT.test(u) || SEGMENT_TS.test(u) || SEGMENT_PATH.test(u);

  const abs = (u) => {
    if (!u) return null;
    try { return new URL(u, location.href).href; } catch { return null; }
  };

  const usable = (u) =>
    u && /^https?:/i.test(u) && u.length < 4096;

  function report(items) {
    if (!items.length) return;
    try {
      chrome.runtime.sendMessage({ type: 'boltdl-found', items, page: location.href });
    } catch {
      /* service worker 休眠或上下文失效，忽略 */
    }
  }

  function classify(url) {
    if (STREAM_EXT.test(url)) return 'stream';
    if (MEDIA_EXT.test(url)) return 'file';
    return null;
  }

  function scan() {
    const out = [];
    const push = (raw, kind, label) => {
      const u = abs(raw);
      if (!usable(u) || seen.has(u)) return;
      // 分片不进候选（清单 m3u8/mpd 除外）
      if (!STREAM_EXT.test(u) && isSegment(u)) return;
      // <video src> 常无扩展名；只有显式判类或媒体元素才算候选
      const k = kind || classify(u);
      if (!k) return;
      seen.add(u);
      out.push({ url: u, kind: k, label: (label || '').slice(0, 120) });
    };

    // 1) 媒体元素
    for (const el of document.querySelectorAll('video, audio')) {
      push(el.currentSrc || el.src, null, el.title || document.title);
      for (const s of el.querySelectorAll('source')) push(s.src, null, el.title || document.title);
      // 未加载的懒加载属性
      for (const attr of ['data-src', 'data-url', 'data-video-src']) {
        if (el.getAttribute && el.getAttribute(attr)) push(el.getAttribute(attr), null, 'lazy');
      }
    }

    // 2) 指向媒体/压缩包的链接
    for (const a of document.querySelectorAll('a[href]')) {
      const href = a.getAttribute('href');
      const k = classify(abs(href) || '');
      if (k) push(href, k, a.textContent && a.textContent.trim());
    }

    // 3) 页面内联脚本里裸露的清单地址（很多播放器就是这么写的）
    //    同时匹配绝对 URL 与以 / 开头的相对路径
    const html = document.documentElement ? document.documentElement.innerHTML : '';
    const re = /(?:https?:\/\/|\/)[^\s"'<>\\]+?\.(?:m3u8|mpd)(?:\?[^\s"'<>\\]*)?/gi;
    let m;
    let guard = 0;
    while ((m = re.exec(html)) && guard++ < 30) push(m[0], 'stream', '');

    // 4) 常见的媒体文件裸地址（同上，相对路径也认）
    const fileRe = /(?:https?:\/\/|\/)[^\s"'<>\\]+?\.(?:mp4|mkv|webm|flv|m4v|zip|rar|7z|pdf|apk|exe|iso)(?:\?[^\s"'<>\\]*)?/gi;
    let fm;
    let fguard = 0;
    while ((fm = fileRe.exec(html)) && fguard++ < 30) push(fm[0], 'file', '');

    if (out.length > MAX_ITEMS) out.length = MAX_ITEMS;
    report(out);
  }

  // 首扫
  scan();

  // 动态内容：节流扫描
  let timer = null;
  const kick = () => {
    if (timer) return;
    timer = setTimeout(() => { timer = null; scan(); }, 800);
  };

  try {
    const mo = new MutationObserver(kick);
    mo.observe(document.documentElement, { childList: true, subtree: true });
  } catch { /* 极早期文档 */ }

  // 媒体元素开始播放时再扫一次（此时 currentSrc 才有值）
  document.addEventListener('play', kick, true);
  document.addEventListener('loadedmetadata', kick, true);

  // 供 popup / background 主动要求重扫
  chrome.runtime.onMessage.addListener((msg, _s, reply) => {
    if (msg && msg.type === 'boltdl-rescan') {
      scan();
      reply({ ok: true, known: seen.size });
      return true;
    }
    return false;
  });

  // 接收主世界注入（inject-main.js）通过 postMessage 交过来的发现。
  // 主世界没有 chrome.*，所以只能这样中转。
  window.addEventListener('message', (ev) => {
    if (ev.source !== window) return;
    const d = ev.data;
    if (!d || d.__boltdl_main !== true || !Array.isArray(d.items)) return;
    const items = [];
    for (const it of d.items) {
      if (!it || !it.url) continue;
      const u = abs(it.url);
      if (!usable(u) || seen.has(u)) continue;
      if (!STREAM_EXT.test(u) && isSegment(u)) continue;
      seen.add(u);
      items.push({ url: u, kind: it.kind || 'file', label: 'page-script', via: 'page' });
    }
    if (items.length) report(items);
  }, false);
})();
