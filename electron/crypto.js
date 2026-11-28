'use strict';

/* 与 Windows 版 NoteCrypto 逐字节兼容的密码锁定实现。
 *
 * 规格（来自 src/WinNote/Services/NoteCrypto.cs）：
 *   PBKDF2-HMAC-SHA256，140000 次，salt 16 字节，key 32 字节
 *   AES-256-GCM，nonce 12 字节，tag 16 字节
 *   payload = base64( JSON{ nonce: b64, tag: b64, data: b64(cipher) } )
 *   settings.lockSalt / lockHash 都是 base64
 *   JSON 字段名 camelCase，内容为 { title, html, text, tags, images, files }
 */

const crypto = require('crypto');

const ITERATIONS = 140000;
const KEY_LEN = 32;
const NONCE_LEN = 12;
const TAG_LEN = 16;

function derive(passcode, salt) {
  return crypto.pbkdf2Sync(Buffer.from(String(passcode), 'utf8'), salt, ITERATIONS, KEY_LEN, 'sha256');
}

function createPasscode(passcode) {
  const salt = crypto.randomBytes(16);
  const hash = derive(passcode, salt);
  return { salt: salt.toString('base64'), hash: hash.toString('base64') };
}

function verify(passcode, saltBase64, hashBase64) {
  if (!saltBase64 || !hashBase64) return false;
  try {
    const salt = Buffer.from(saltBase64, 'base64');
    const expected = Buffer.from(hashBase64, 'base64');
    const actual = crypto.pbkdf2Sync(Buffer.from(String(passcode), 'utf8'), salt, ITERATIONS, expected.length, 'sha256');
    return expected.length === actual.length && crypto.timingSafeEqual(expected, actual);
  } catch {
    return false;
  }
}

function encrypt(content, passcode, saltBase64) {
  const salt = Buffer.from(saltBase64, 'base64');
  const key = derive(passcode, salt);
  const nonce = crypto.randomBytes(NONCE_LEN);
  const cipher = crypto.createCipheriv('aes-256-gcm', key, nonce);
  const plain = Buffer.from(JSON.stringify(content), 'utf8');
  const data = Buffer.concat([cipher.update(plain), cipher.final()]);
  const tag = cipher.getAuthTag();

  const payload = {
    nonce: nonce.toString('base64'),
    tag: tag.toString('base64'),
    data: data.toString('base64'),
  };
  return Buffer.from(JSON.stringify(payload), 'utf8').toString('base64');
}

function decrypt(payloadBase64, passcode, saltBase64) {
  let payload;
  try {
    payload = JSON.parse(Buffer.from(String(payloadBase64), 'base64').toString('utf8'));
  } catch {
    throw new Error('锁定数据损坏。');
  }
  if (!payload || !payload.nonce || !payload.tag || !payload.data) throw new Error('锁定数据损坏。');

  const salt = Buffer.from(String(saltBase64), 'base64');
  const key = derive(passcode, salt);
  const nonce = Buffer.from(payload.nonce, 'base64');
  const tag = Buffer.from(payload.tag, 'base64');
  const data = Buffer.from(payload.data, 'base64');

  try {
    const decipher = crypto.createDecipheriv('aes-256-gcm', key, nonce);
    decipher.setAuthTag(tag);
    const plain = Buffer.concat([decipher.update(data), decipher.final()]);
    return JSON.parse(plain.toString('utf8'));
  } catch {
    throw new Error('密码不正确。');
  }
}

module.exports = { createPasscode, verify, encrypt, decrypt, ITERATIONS };
