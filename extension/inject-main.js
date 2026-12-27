// BoltDL · 主世界注入（world: MAIN）
//
// 隔离世界的 content script 看不见页面的 window 变量，也拦不住 fetch/XHR。
// 这个脚本跑在页面主世界，只做两件事：拦截请求、读播放器变量，
// 然后通过 postMessage 交给隔离世界转发（主世界没有 chrome.* 可用）。

(() => {
  if (window.__boltdlInjected) return;
  window.__boltdlInjected = true;

  const MEDIA = /\.(mp4|m4v|mkv|webm|avi|mov|flv|f4v|ts|m4s|mp3|m4a|aac|flac|wav|ogg|opus|zip|rar|7z|tar|gz|iso|msi|exe|dmg|pkg|apk|pdf|epub|m3u8|mpd)(\?|#|$)/i;

  const found = new Set();

  function toAbs(u) {
    if (!u || typeof u !== 'string') return null;
    if (u.startsWith('blob:') || u.startsWith('data:')) return null;   // blob 无法直接下载
    try { return new URL(u, location.href).href; } catch { return null; }
  }

  function report(u, kind) {
    const abs = toAbs(u);
    if (!abs || !/^https?:/i.test(abs)) return;
    if (!MEDIA.test(abs)) return;
    if (found.has(abs)) return;
    found.add(abs);
    try {
      window.postMessage({
        __boltdl_main: true,
        items: [{ url: abs, kind: kind || (/\.(m3u8|mpd)(\?|#|$)/i.test(abs) ? 'stream' : 'file'), via: 'page' }],
      }, '*');
    } catch { /* 页面可能改过 postMessage */ }
  }

  // ── XHR ──
  try {
    const XO = XMLHttpRequest.prototype.open;
    XMLHttpRequest.prototype.open = function (method, url) {
      try { report(url); } catch { }
      return XO.apply(this, arguments);
    };
  } catch { }

  // ── fetch ──
  try {
    if (typeof window.fetch === 'function') {
      const origFetch = window.fetch;
      window.fetch = function (input) {
        try {
          const u = typeof input === 'string' ? input : (input && input.url);
          report(u);
        } catch { }
        return origFetch.apply(this, arguments);
      };
    }
  } catch { }

  // ── 播放器常用全局变量 ──
  const KEYS = [
    'videoUrl', 'video_url', 'videoSrc', 'hlsUrl', 'hls_url', 'playUrl', 'play_url',
    'mediaUrl', 'file', 'source', 'sources', 'currentSrc', 'streamUrl',
  ];

  function scanGlobals() {
    for (const k of KEYS) {
      let v;
      try { v = window[k]; } catch { continue; }
      if (!v) continue;
      if (typeof v === 'string') { report(v); continue; }
      if (Array.isArray(v)) {
        for (const x of v) {
          if (typeof x === 'string') report(x);
          else if (x && typeof x === 'object' && (x.src || x.url || x.file)) report(x.src || x.url || x.file);
        }
        continue;
      }
      if (typeof v === 'object' && (v.src || v.url || v.file)) report(v.src || v.url || v.file);
    }
  }

  scanGlobals();
  setTimeout(scanGlobals, 800);
  setTimeout(scanGlobals, 2500);
  window.addEventListener('load', scanGlobals, true);
})();
