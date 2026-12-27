// BoltDL · popup

const $ = (id) => document.getElementById(id);

let state = { items: [], autoTake: false, autoStream: false, showWindow: true, ignored: 0 };
let tabId = null;

function human(n) {
  if (!n || n <= 0) return '—';
  const u = ['B', 'KB', 'MB', 'GB'];
  let v = n, i = 0;
  while (v >= 1024 && i < u.length - 1) { v /= 1024; i++; }
  return i === 0 ? `${v} B` : `${v.toFixed(1)} ${u[i]}`;
}

function shortName(url) {
  try {
    const u = new URL(url);
    const last = decodeURIComponent(u.pathname.split('/').filter(Boolean).pop() || '');
    if (last) return last.length > 48 ? last.slice(0, 45) + '…' : last;
    return u.host + u.pathname;
  } catch {
    return url.slice(0, 60);
  }
}

function send(msg) {
  return new Promise((res) => chrome.runtime.sendMessage(msg, res));
}

function render() {
  const list = $('list');
  const items = state.items || [];
  $('count').textContent = items.length ? `${items.length} 个候选` : '';
  $('dlAll').disabled = items.length === 0;
  $('clear').disabled = items.length === 0;

  if (!items.length) {
    if (state.ignored > 0) {
      list.innerHTML =
        `<div class="empty">检测到 <b>${state.ignored}</b> 个视频分片（HLS），已忽略。<br>` +
        `分片是几百 KB 的碎片，单独下没有意义。<br><br>` +
        `完整视频的入口是清单文件 <b>.m3u8</b>。<br>` +
        `在页面上播放一下视频，然后点「重扫」。</div>`;
      return;
    }
    list.innerHTML = '<div class="empty">本页暂未发现可下载资源。<br>试试点「重扫」，或在媒体上右键。</div>';
    return;
  }

  list.innerHTML = '';
  for (const it of items) {
    const row = document.createElement('div');
    row.className = 'item';

    const meta = document.createElement('div');
    meta.className = 'meta';

    const name = document.createElement('div');
    name.className = 'name';
    name.textContent = it.label || shortName(it.url);
    name.title = it.url;

    const sub = document.createElement('div');
    sub.className = 'sub';
    sub.textContent = `${human(it.size)} · ${it.via === 'network' ? '网络' : '页面'} · ${it.contentType || '未知类型'}`;

    meta.appendChild(name);
    meta.appendChild(sub);

    const tag = document.createElement('span');
    tag.className = 'tag' + (it.kind === 'stream' ? ' stream' : '');
    tag.textContent = it.kind === 'stream' ? '流' : '文件';

    const btn = document.createElement('button');
    btn.className = 'btn';
    btn.textContent = '下载';
    btn.addEventListener('click', async () => {
      btn.disabled = true;
      btn.textContent = '…';
      const r = await send({ type: 'boltdl-download', urls: [it.url] });
      const ok = !!(r && r.ok);
      btn.textContent = ok ? '已交下载器' : '投递失败';
      if (!ok) $('err').textContent = '投递失败，检查 boltdl-host 是否已注册';
      // 「已投递」是一次性反馈，不是持久状态，2.5s 后恢复可再次点击
      setTimeout(() => {
        btn.disabled = false;
        btn.textContent = '下载';
      }, 2500);
    });

    row.appendChild(tag);
    row.appendChild(meta);
    row.appendChild(btn);
    list.appendChild(row);
  }
}

async function refresh() {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  if (!tab) return;
  tabId = tab.id;
  const r = await send({ type: 'boltdl-state', tabId });
  if (r && r.ok) {
    state.items = r.items || [];
    state.autoTake = !!r.autoTake;
    state.autoStream = !!r.autoStream;
    state.showWindow = r.showWindow !== false;
    state.ignored = r.ignored || 0;
  }
  $('autoTake').checked = state.autoTake;
  $('autoStream').checked = state.autoStream;
  $('showWindow').checked = state.showWindow;
  render();
}

$('rescan').addEventListener('click', async () => {
  $('err').textContent = '';
  const r = await send({ type: 'boltdl-rescan-current' });
  if (!(r && r.ok)) $('err').textContent = '重扫失败（页面可能是 chrome:// 或扩展商店）';
  setTimeout(refresh, 700);
});

$('dlCurrent').addEventListener('click', async () => {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  if (!tab || !tab.url) return;
  const r = await send({ type: 'boltdl-download', urls: [tab.url] });
  $('err').textContent = r && r.ok ? '' : '投递失败';
});

$('dlAll').addEventListener('click', async () => {
  const urls = (state.items || []).map((x) => x.url);
  if (!urls.length) return;
  const r = await send({ type: 'boltdl-download', urls });
  $('err').textContent = r && r.ok ? '' : '部分或全部投递失败';
});

$('clear').addEventListener('click', async () => {
  if (tabId == null) return;
  await send({ type: 'boltdl-clear', tabId });
  state.items = [];
  render();
});

// 三个开关走同一个通用入口
for (const key of ['autoTake', 'autoStream', 'showWindow']) {
  $(key).addEventListener('change', async (e) => {
    const r = await send({ type: 'boltdl-set-flag', key, value: e.target.checked });
    if (r && r.ok) state[key] = r.value;
  });
}

refresh();

// 调试/自动化测试入口：允许外部驱动一次渲染（真实使用时不会用到）
window.__boltdl = {
  get state() { return state; },
  set items(v) { state.items = v || []; },
  render,
  refresh,
};
