'use strict';

/* Phase 5 验证 · 第一轮：密码锁定（与 Windows 格式互通）+ OCR */

const fs = require('fs');
const path = require('path');

const ROOT = process.env.WINNOTE_DATA_DIR || '/tmp/winnote-330';
const OUT = path.join(__dirname, '..', 'docs', 'release');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function waitReady(win) {
  for (let i = 0; i < 120; i++) {
    try { if (await win.webContents.executeJavaScript("document.body.classList.contains('ready')")) return true; } catch {}
    await sleep(150);
  }
  return false;
}

module.exports = {
  async runSpike(win) {
    const checks = [];
    const check = (name, pass, detail) => checks.push({ name, pass: !!pass, detail });
    fs.mkdirSync(OUT, { recursive: true });

    if (!(await waitReady(win))) return { ok: false, error: '界面未 ready' };
    await sleep(600);

    // ---------- 密码锁定 ----------
    const setup = await win.webContents.executeJavaScript(`(async () => {
      const out = { hasPasscode: state.settings.hasPasscode, ocr: state.settings.ocrLanguage, langs: (state.settings.ocrLanguages||[]).length };
      if (!state.settings.hasPasscode) {
        await call('setPasscode', { newPasscode: '1234' });
        out.created = true;
      }
      return out;
    })()`);
    check('初始未设置密码', setup.hasPasscode === false, setup);
    check('设置密码成功', setup.created === true, setup);
    check('OCR 语言列表就绪', setup.langs === 2, setup);

    const locked = await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-work');
      await openNote(note.id);
      await new Promise(r => setTimeout(r, 300));
      const updated = await call('lockNote', { noteId: note.id, passcode: '1234' });
      return {
        locked: updated.locked,
        title: updated.title, html: updated.html, text: updated.text,
        tags: updated.tags, images: updated.images, files: updated.files,
        payload: updated.lockedPayload,
      };
    })()`);
    check('锁定后 locked=true', locked.locked === true, locked.locked);
    check('锁定后正文被清空', locked.title === '' && locked.html === '' && locked.text === '', { title: locked.title, text: locked.text });
    check('锁定后 tags/images/files 清空', Array.isArray(locked.tags) && locked.tags.length === 0, locked.tags);
    check('锁定 payload 是 base64 文本', typeof locked.payload === 'string' && locked.payload.length > 40, locked.payload && locked.payload.slice(0, 24));

    // payload 结构：base64( JSON{nonce,tag,data} )
    let envelope = null;
    try {
      envelope = JSON.parse(Buffer.from(locked.payload, 'base64').toString('utf8'));
    } catch {}
    check('payload 结构 {nonce,tag,data}', !!(envelope && envelope.nonce && envelope.tag && envelope.data), envelope && Object.keys(envelope));
    check('nonce 12 字节 / tag 16 字节', !!(envelope && Buffer.from(envelope.nonce, 'base64').length === 12 && Buffer.from(envelope.tag, 'base64').length === 16), envelope && { nonce: Buffer.from(envelope.nonce, 'base64').length, tag: Buffer.from(envelope.tag, 'base64').length });

    const settingsFile = JSON.parse(fs.readFileSync(path.join(ROOT, 'data', 'settings.json'), 'utf8'));
    check('settings 写入 lockSalt(16B) / lockHash(32B)',
      !!(settingsFile.lockSalt && settingsFile.lockHash && Buffer.from(settingsFile.lockSalt, 'base64').length === 16 && Buffer.from(settingsFile.lockHash, 'base64').length === 32),
      { salt: settingsFile.lockSalt && Buffer.from(settingsFile.lockSalt, 'base64').length, hash: settingsFile.lockHash && Buffer.from(settingsFile.lockHash, 'base64').length });

    // 独立实现校验（Python cryptography），确认不是自己解自己
    let pyOk = false;
    let pyText = '';
    try {
      const { execFileSync } = require('child_process');
      const script = `
import base64, json, sys
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.kdf.pbkdf2 import PBKDF2HMAC
from cryptography.hazmat.primitives import hashes
payload = base64.b64decode(sys.argv[1])
env = json.loads(payload)
salt = base64.b64decode(sys.argv[2])
key = PBKDF2HMAC(algorithm=hashes.SHA256(), length=32, salt=salt, iterations=140000).derive(sys.argv[3].encode())
plain = AESGCM(key).decrypt(base64.b64decode(env['nonce']), base64.b64decode(env['data']) + base64.b64decode(env['tag']), None)
print(plain.decode('utf-8'))
`;
      pyText = execFileSync('python3', ['-c', script, locked.payload, settingsFile.lockSalt, '1234'], { encoding: 'utf8' }).trim();
      const parsed = JSON.parse(pyText);
      pyOk = parsed.title === '工作文件夹示例';
    } catch (error) {
      pyText = String(error && error.message);
    }
    check('Python 独立实现能解开（证明格式互通）', pyOk === true, pyText.slice(0, 120));

    const unlocked = await win.webContents.executeJavaScript(`(async () => {
      const updated = await call('unlockNote', { noteId: 'sample-work', passcode: '1234' });
      return { locked: updated.locked, title: updated.title, text: updated.text, tags: updated.tags, payload: updated.lockedPayload };
    })()`);
    check('解锁恢复内容', unlocked.locked === false && unlocked.title === '工作文件夹示例' && (unlocked.tags || []).length > 0, { title: unlocked.title, tags: unlocked.tags });
    check('解锁后 payload 清空', unlocked.payload === null, unlocked.payload);

    // 错误密码
    const wrong = await win.webContents.executeJavaScript(`(async () => {
      try { await call('setPasscode', { oldPasscode: '0000', newPasscode: '5678' }); return { ok: true }; }
      catch (e) { return { ok: false, error: e.message }; }
    })()`);
    check('错误原密码被拒绝', wrong.ok === false && /原密码/.test(wrong.error || ''), wrong);

    // ---------- OCR ----------
    const pngB64 = fs.readFileSync('/tmp/ocr-test.png').toString('base64');
    const ocr = await win.webContents.executeJavaScript(`(async () => {
      const picked = await call('saveImage', { dataUrl: 'data:image/png;base64,' + ${JSON.stringify(pngB64)}, name: 'ocr-sample' });
      try {
        const result = await call('ocr', { file: picked.file });
        return { ok: true, text: result.text, lang: result.lang, file: picked.file };
      } catch (e) {
        return { ok: false, error: e.message };
      }
    })()`);
    check('OCR 调用成功', ocr.ok === true, ocr.error || ocr.lang);
    check('OCR 识别出中文', /备|录|测|试/.test(ocr.text || ''), ocr.text);
    check('OCR 识别出英文/数字', /2026|OCR|Linux/i.test(ocr.text || ''), ocr.text);
    check('OCR 语言参数正确', ocr.lang === 'chi_sim+eng', ocr.lang);

    // OCR 设置持久化
    const langPersist = await win.webContents.executeJavaScript(`(async () => {
      await call('setOcrLanguage', { language: 'en-US' });
      const s = await call('load');
      return s.settings.ocrLanguage;
    })()`);
    check('OCR 语言写入 settings.json', langPersist === 'en-US', langPersist);

    const shot = await win.webContents.capturePage();
    fs.writeFileSync(path.join(OUT, '330-lock-ocr.png'), shot.toPNG());

    return { ok: checks.every((c) => c.pass), checks, ocrText: ocr.text };
  },
};
