// 模拟浏览器端 Native Messaging 协议，验证 boltdl --native-host。
// 协议：stdin/stdout 上「4 字节小端长度 + UTF-8 JSON」。
const { spawn } = require('child_process');
const fs = require('fs');

const [cmd, ...cmdArgs] = process.argv.slice(2);
if (!cmd) {
  console.error('usage: node native-msg-test.js <exe-or-dotnet> [args...] [--file <payload.json> | -- <raw-json>]');
  process.exit(2);
}

const sepIdx = cmdArgs.indexOf('--');
const fileIdx = cmdArgs.indexOf('--file');

let runArgs = cmdArgs;
let payloadArg = null;

if (fileIdx >= 0) {
  runArgs = cmdArgs.slice(0, fileIdx);
  const p = cmdArgs[fileIdx + 1];
  payloadArg = fs.readFileSync(p, 'utf8');      // 从文件读，避免 shell 剥引号
} else if (sepIdx >= 0) {
  runArgs = cmdArgs.slice(0, sepIdx);
  payloadArg = cmdArgs.slice(sepIdx + 1).join(' ');
}

function frame(obj) {
  const json = Buffer.from(JSON.stringify(obj), 'utf8');
  const len = Buffer.alloc(4);
  len.writeUInt32LE(json.length, 0);
  return Buffer.concat([len, json]);
}

const child = spawn(cmd, runArgs, { stdio: ['pipe', 'pipe', 'pipe'], windowsHide: true });

let buf = Buffer.alloc(0);
const replies = [];

child.stdout.on('data', (d) => {
  buf = Buffer.concat([buf, d]);
  while (buf.length >= 4) {
    const len = buf.readUInt32LE(0);
    if (buf.length < 4 + len) break;
    const body = buf.subarray(4, 4 + len).toString('utf8');
    buf = buf.subarray(4 + len);
    replies.push(body);
    console.log('[reply]', body);
  }
});

let errText = '';
child.stderr.on('data', (d) => { errText += d.toString('utf8'); });

const messages = payloadArg
  ? [JSON.parse(payloadArg)]
  : [
      { action: 'ping' },
      { action: 'bogus' },
      { action: 'download', url: 'ftp://x/y' },
    ];

child.on('close', (code) => {
  console.log(`[exit] code=${code}`);
  if (errText.trim()) console.log('[stderr]', errText.trim().slice(0, 400));
  const ok = replies.length >= messages.length;
  console.log(ok ? '[RESULT] 协议应答数量正常' : '[RESULT] 应答缺失');
  process.exit(ok ? 0 : 1);
});

// 逐条发送，间隔以保证顺序可读
(async () => {
  for (const m of messages) {
    child.stdin.write(frame(m));
    await new Promise((r) => setTimeout(r, 150));
  }
  child.stdin.end();     // 关闭 stdin 让 host 退出循环
})();
