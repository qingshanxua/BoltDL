// 生成固定扩展 ID 所需：RSA 公钥(SPKI DER, base64) 与派生出的 extension id。
// Chrome 规则：id = SHA256(SPKI DER)[0..16]，每个 nibble 映射 0..f -> 'a'..'p'。
const crypto = require('crypto');

const { publicKey } = crypto.generateKeyPairSync('rsa', { modulusLength: 2048 });
const spki = publicKey.export({ type: 'spki', format: 'der' });

const sha = crypto.createHash('sha256').update(spki).digest();
let id = '';
for (let i = 0; i < 16; i++) {
  id += String.fromCharCode(0x61 + (sha[i] >> 4));
  id += String.fromCharCode(0x61 + (sha[i] & 0x0f));
}

console.log('EXT_ID=' + id);
console.log('KEY_B64=' + spki.toString('base64'));
