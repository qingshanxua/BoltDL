// 扩展与宿主清单的一致性自检。
// 检查：manifest 合法性、由 key 派生的扩展 ID、宿主清单 allowed_origins 是否匹配、
//       host manifest 的 path 是否指向真实文件。
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');

const root = path.resolve(__dirname, '..');
const extDir = path.join(root, 'extension');
const manifestPath = path.join(extDir, 'manifest.json');

let fail = 0;
const ok = (m) => console.log('  [OK]   ' + m);
const bad = (m) => { console.log('  [FAIL] ' + m); fail++; };
const warn = (m) => console.log('  [warn] ' + m);

console.log('== extension manifest ==');
let mf;
try {
  mf = JSON.parse(fs.readFileSync(manifestPath, 'utf8'));
  ok('manifest.json 是合法 JSON');
} catch (e) {
  bad('manifest.json 解析失败: ' + e.message);
  process.exit(1);
}

if (mf.manifest_version === 3) ok('manifest_version = 3');
else bad('manifest_version 应为 3，实际 ' + mf.manifest_version);

if (!mf.key) {
  bad('缺少 key 字段 —— 扩展 ID 会随安装路径变化，宿主白名单必然失配');
} else {
  const der = Buffer.from(mf.key, 'base64');
  const sha = crypto.createHash('sha256').update(der).digest();
  let id = '';
  for (let i = 0; i < 16; i++) {
    id += String.fromCharCode(0x61 + (sha[i] >> 4));
    id += String.fromCharCode(0x61 + (sha[i] & 0x0f));
  }
  ok('由 key 派生扩展 ID = ' + id);

  // background.js 用的宿主名
  const bg = fs.readFileSync(path.join(extDir, 'background.js'), 'utf8');
  const hostMatch = /sendNativeMessage\(\s*HOST|const HOST\s*=\s*'([^']+)'/.exec(bg);
  const hostName = (bg.match(/const HOST\s*=\s*'([^']+)'/) || [])[1];
  if (!hostName) bad('background.js 里找不到 HOST 常量');
  else ok('background.js 宿主名 = ' + hostName);

  // 已安装的宿主清单
  const installedHost = path.join(
    process.env.LOCALAPPDATA || '', 'BoltDL', (hostName || 'com.boltdl.host') + '.json');

  if (!fs.existsSync(installedHost)) {
    warn('未找到已安装的宿主清单（还没跑 install.ps1？）: ' + installedHost);
  } else {
    try {
      const hm = JSON.parse(fs.readFileSync(installedHost, 'utf8'));
      ok('宿主清单存在: ' + installedHost);

      const origin = 'chrome-extension://' + id + '/';
      if (Array.isArray(hm.allowed_origins) && hm.allowed_origins.includes(origin)) {
        ok('allowed_origins 含 ' + origin);
      } else {
        bad('allowed_origins 不含 ' + origin + '  -> 浏览器会报 host not found');
      }

      if (fs.existsSync(hm.path)) {
        const sz = fs.statSync(hm.path).size;
        ok('宿主可执行文件存在 (' + (sz / 1048576).toFixed(1) + ' MB): ' + hm.path);
      } else {
        bad('宿主 path 指向不存在的文件: ' + hm.path);
      }
    } catch (e) {
      bad('宿主清单解析失败: ' + e.message);
    }
  }
}

console.log('== extension files ==');
for (const f of ['background.js', 'icons/icon16.png', 'icons/icon48.png', 'icons/icon128.png']) {
  const p = path.join(extDir, f);
  if (fs.existsSync(p)) ok(f);
  else bad('缺少 ' + f);
}

console.log('');
console.log(fail === 0 ? '全部通过。' : `有 ${fail} 项失败。`);
process.exit(fail === 0 ? 0 : 1);
