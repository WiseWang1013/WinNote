'use strict';

/* Phase 1 桥接：命令名与 Windows 版 C# 保持一致，前端 call('xxx') 不需要改。
 * 已实现：load / saveNotes / saveAppearance / setTheme / saveFolders / listCustomThemes
 *         switchProfile / createProfile / renameProfile / chooseDataFolder / openDataFolder
 * 其余命令（语音 / OCR / 导入导出 / 锁定）在后续阶段实现，现在返回空对象，不打断前端。
 */

const { app, ipcMain, dialog, shell, BrowserWindow } = require('electron');
const path = require('path');
const fs = require('fs');
const { spawn } = require('child_process');

const IMAGE_EXT = ['png', 'jpg', 'jpeg', 'gif', 'webp', 'bmp', 'svg'];
const AUDIO_EXT = ['mp3', 'wav', 'ogg', 'm4a', 'flac', 'webm'];
const VIDEO_EXT = ['mp4', 'webm', 'mkv', 'mov', 'avi'];
const MAX_ATTACH_BYTES = 512 * 1024 * 1024;

const { DataStore } = require('./store');
const { resolveTier, describe } = require('./perf');
const NoteCrypto = require('./crypto');

let store = null;
let recorder = { process: null };

function activeDir() {
  return store.activeProfile().path;
}

function register(sender, id, fn) {
  Promise.resolve()
    .then(fn)
    .then((data) => sender.send('winNote:reply', { id, ok: true, data: data === undefined ? {} : data }))
    .catch((error) => sender.send('winNote:reply', { id, ok: false, error: String((error && error.message) || error) }));
}


/* ---------- 附件工具 ---------- */

function imagesDir() {
  return path.join(activeDir(), 'images');
}

function filesDir() {
  return path.join(activeDir(), 'files');
}

function kindOf(name) {
  const ext = path.extname(String(name || '')).slice(1).toLowerCase();
  if (IMAGE_EXT.includes(ext)) return 'image';
  if (AUDIO_EXT.includes(ext)) return 'audio';
  if (VIDEO_EXT.includes(ext)) return 'video';
  return 'file';
}

function safeBase(name) {
  return String(name || 'file')
    .replace(/[\\/:*?"<>|\x00-\x1f]/g, '_')
    .replace(/^\.+/, '')
    .slice(0, 120) || 'file';
}

function uniqueName(dir, desired) {
  const ext = path.extname(desired);
  const stem = path.basename(desired, ext);
  let candidate = desired;
  let index = 1;
  while (fs.existsSync(path.join(dir, candidate))) {
    candidate = `${stem}-${index}${ext}`;
    index += 1;
  }
  return candidate;
}

async function importTo(dir, sourcePath) {
  await fs.promises.mkdir(dir, { recursive: true });
  const stat = await fs.promises.stat(sourcePath);
  if (stat.size > MAX_ATTACH_BYTES) throw new Error('文件超过 512 MB 上限');
  const name = uniqueName(dir, safeBase(path.basename(sourcePath)));
  await fs.promises.copyFile(sourcePath, path.join(dir, name));
  return { name, size: stat.size };
}

function mediaUrl(file) {
  return `https://media.local/${encodeURIComponent(file)}`;
}

function filesUrl(file) {
  return `https://files.local/${encodeURIComponent(file)}`;
}

function pickedImage(file, size) {
  return { kind: 'image', file, name: file, size, url: mediaUrl(file) };
}

function pickedFile(kind, file, size) {
  return { kind, file, name: file, size, url: filesUrl(file) };
}

function exportDir() {
  try {
    return app.getPath('documents');
  } catch {
    return require('os').homedir();
  }
}

async function askSavePath(event, title, ext, filterName) {
  const win = BrowserWindow.fromWebContents(event.sender);
  const result = await dialog.showSaveDialog(win, {
    title: '导出为 ' + ext.toUpperCase(),
    defaultPath: path.join(exportDir(), `${safeBase(title)}.${ext}`),
    filters: [{ name: filterName || ext.toUpperCase(), extensions: [ext] }],
  });
  if (result.canceled || !result.filePath) return '';
  return result.filePath;
}

function dataUrlToBuffer(dataUrl) {
  const match = /^data:([^;,]+)?(;base64)?,(.*)$/s.exec(String(dataUrl || ''));
  if (!match) throw new Error('无效的图片数据');
  const isBase64 = !!match[2];
  const payload = match[3] || '';
  return {
    mime: match[1] || 'image/png',
    buffer: isBase64 ? Buffer.from(payload, 'base64') : Buffer.from(decodeURIComponent(payload), 'binary'),
  };
}

function mimeToExt(mime) {
  const map = { 'image/png': 'png', 'image/jpeg': 'jpg', 'image/gif': 'gif', 'image/webp': 'webp', 'image/bmp': 'bmp', 'image/svg+xml': 'svg' };
  return map[mime] || 'png';
}

/* 把 HTML 里的 media.local 图片内联成 data URL，导出后不丢图 */
async function inlineMediaImages(html) {
  const pattern = /https:\/\/media\.local\/([^"'\s)]+)/g;
  const names = new Set();
  let match;
  while ((match = pattern.exec(String(html || ''))) !== null) names.add(decodeURIComponent(match[1]));

  const map = new Map();
  for (const name of names) {
    try {
      const buf = await fs.promises.readFile(path.join(imagesDir(), name));
      const ext = path.extname(name).slice(1).toLowerCase();
      const mime = ext === 'jpg' ? 'image/jpeg' : `image/${ext || 'png'}`;
      map.set(name, `data:${mime};base64,${buf.toString('base64')}`);
    } catch {
      /* 缺失的图片保持原样 */
    }
  }

  return String(html || '').replace(pattern, (full, encoded) => {
    const name = decodeURIComponent(encoded);
    return map.get(name) || full;
  });
}

/* 把 Markdown 里的 media.local 图片改成相对路径，并把图片复制到 <name>.assets/ */
async function rewriteMarkdownImages(markdown, title, targetDir) {
  const pattern = /https:\/\/media\.local\/([^)"'\s]+)/g;
  const names = new Set();
  let match;
  while ((match = pattern.exec(String(markdown || ''))) !== null) names.add(decodeURIComponent(match[1]));
  if (!names.size) return String(markdown || '');

  const assetDir = path.join(targetDir, `${safeBase(title)}.assets`);
  await fs.promises.mkdir(assetDir, { recursive: true });
  for (const name of names) {
    try {
      await fs.promises.copyFile(path.join(imagesDir(), name), path.join(assetDir, name));
    } catch {
      /* 缺失的跳过 */
    }
  }
  return String(markdown || '').replace(pattern, (full, encoded) => `./${safeBase(title)}.assets/${decodeURIComponent(encoded)}`);
}

/* 保存笔记后清理没有任何笔记引用的孤立附件（只删 10 分钟前的文件，避免误删刚插入的） */
async function collectOrphans(notes) {
  const referenced = new Set();
  const scan = (text) => {
    const pattern = /https:\/\/(?:media|files)\.local\/([^"'\s)]+)/g;
    let m;
    while ((m = pattern.exec(String(text || ''))) !== null) referenced.add(decodeURIComponent(m[1]));
  };
  for (const note of Array.isArray(notes) ? notes : []) {
    scan(note.html);
    for (const name of Array.isArray(note.images) ? note.images : []) referenced.add(name);
    for (const name of Array.isArray(note.files) ? note.files : []) referenced.add(name);
  }

  const cutoff = Date.now() - 10 * 60 * 1000;
  const removed = [];
  for (const dir of [imagesDir(), filesDir()]) {
    let entries = [];
    try {
      entries = await fs.promises.readdir(dir);
    } catch {
      continue;
    }
    for (const name of entries) {
      if (referenced.has(name)) continue;
      const full = path.join(dir, name);
      try {
        const stat = await fs.promises.stat(full);
        if (stat.mtimeMs > cutoff) continue;
        await fs.promises.unlink(full);
        removed.push(name);
      } catch {
        /* ignore */
      }
    }
  }
  return removed;
}

async function runExport(win, title, ext, filterName, writer) {
  const target = await askSavePath({ sender: win.webContents }, title, ext, filterName);
  if (!target) return null;
  await writer(target);
  return { path: target };
}


/* ---------- OCR（tesseract.js，离线） ---------- */

let ocrWorker = null;
let ocrWorkerLang = '';

function ocrLangFor(tag) {
  const value = String(tag || '').toLowerCase();
  if (value.startsWith('en') && !value.includes('zh')) return 'eng';
  return 'chi_sim+eng';
}

function appResourcePath(...parts) {
  const base = app.isPackaged ? path.join(process.resourcesPath, 'app.asar.unpacked') : path.join(__dirname, '..');
  return path.join(base, ...parts);
}

async function ensureTessData() {
  const target = path.join(app.getPath('userData'), 'tessdata');
  await fs.promises.mkdir(target, { recursive: true });
  const sources = [
    ['chi_sim', appResourcePath('node_modules', '@tesseract.js-data', 'chi_sim', '4.0.0', 'chi_sim.traineddata.gz')],
    ['eng', appResourcePath('node_modules', '@tesseract.js-data', 'eng', '4.0.0', 'eng.traineddata.gz')],
  ];
  for (const [lang, source] of sources) {
    const dest = path.join(target, `${lang}.traineddata.gz`);
    if (fs.existsSync(dest)) continue;
    try {
      if (!fs.existsSync(source)) throw new Error('缺少语言数据 ' + lang);
      await fs.promises.copyFile(source, dest);
    } catch (error) {
      throw new Error('OCR 语言数据缺失：' + (error && error.message));
    }
  }
  return target;
}

async function getOcrWorker(lang) {
  if (ocrWorker && ocrWorkerLang === lang) return ocrWorker;
  if (ocrWorker) {
    try { await ocrWorker.terminate(); } catch {}
    ocrWorker = null;
  }
  const langPath = await ensureTessData();
  const { createWorker } = require('tesseract.js');
  ocrWorker = await createWorker(lang, 1, {
    langPath,
    cachePath: path.join(app.getPath('userData'), 'tess-cache'),
    gzip: true,
    logger: () => {},
  });
  ocrWorkerLang = lang;
  return ocrWorker;
}

const handlers = {
  load: (payload, event) => store.load(),

  saveNotes: async (payload) => {
    const list = await store.writeNotes(activeDir(), payload);
    let removed = [];
    try {
      removed = await collectOrphans(list);
    } catch {
      removed = [];
    }
    return { saved: list.length, removed };
  },

  saveAppearance: (payload = {}) =>
    store.patchSettings(activeDir(), {
      themeId: payload.themeId,
      accent: payload.accent,
      radiusStyle: payload.radiusStyle,
      animations: payload.animations,
      topSafeInset: payload.topSafeInset,
    }),

  setTheme: (payload = {}) => store.patchSettings(activeDir(), { theme: payload.theme === 'dark' ? 'dark' : 'light' }),

  saveFolders: (payload) => store.patchSettings(activeDir(), { folders: Array.isArray(payload) ? payload : [] }).then((settings) => ({ folders: settings.folders })),

  listCustomThemes: async () => ({ files: await store.listThemeFiles(activeDir()) }),

  getLinuxSettings: async () => {
    const saved = await store.readLinuxSettings();
    const resolved = resolveTier(saved.perfMode);
    return { perfMode: saved.perfMode, effective: resolved.tier, source: resolved.source, ...describe() };
  },

  setPerfMode: async (payload = {}) => {
    const saved = await store.writeLinuxSettings({ perfMode: payload.mode });
    const resolved = resolveTier(saved.perfMode);
    return { perfMode: saved.perfMode, effective: resolved.tier, source: resolved.source };
  },

  importTheme: async (payload, event) => {
    const win = BrowserWindow.fromWebContents(event.sender);
    const result = await dialog.showOpenDialog(win, {
      title: '导入主题（.js）',
      properties: ['openFile', 'multiSelections'],
      filters: [{ name: '主题脚本', extensions: ['js'] }],
    });
    if (result.canceled || !result.filePaths.length) return null;
    const dir = path.join(activeDir(), 'appearance');
    await fs.promises.mkdir(dir, { recursive: true });
    let last = '';
    for (const file of result.filePaths) {
      last = path.basename(file);
      await fs.promises.copyFile(file, path.join(dir, last));
    }
    return { file: last, count: result.filePaths.length };
  },

  importThemeLibrary: async (payload, event) => {
    const win = BrowserWindow.fromWebContents(event.sender);
    const result = await dialog.showOpenDialog(win, {
      title: '选择主题目录（批量导入 .js）',
      properties: ['openDirectory'],
    });
    if (result.canceled || !result.filePaths.length) return null;
    const src = result.filePaths[0];
    const dir = path.join(activeDir(), 'appearance');
    await fs.promises.mkdir(dir, { recursive: true });
    const entries = await fs.promises.readdir(src).catch(() => []);
    let count = 0;
    for (const name of entries) {
      if (!name.endsWith('.js')) continue;
      await fs.promises.copyFile(path.join(src, name), path.join(dir, name));
      count += 1;
    }
    return { count, files: await store.listThemeFiles(activeDir()) };
  },

  deleteTheme: async (payload = {}) => {
    const name = path.basename(String(payload.file || ''));
    if (!name || !name.endsWith('.js')) throw new Error('无效的主题文件');
    const file = path.join(activeDir(), 'appearance', name);
    await fs.promises.rm(file, { force: true });
    return { files: await store.listThemeFiles(activeDir()) };
  },

  switchProfile: (payload = {}) => store.switchProfile(payload.id),

  createProfile: (payload = {}) => store.createProfile(payload.name),

  renameProfile: (payload = {}) => store.renameProfile(payload.id, payload.name),

  chooseDataFolder: async (payload, event) => {
    const win = BrowserWindow.fromWebContents(event.sender);
    const result = await dialog.showOpenDialog(win, {
      title: '选择数据文件夹',
      properties: ['openDirectory', 'createDirectory'],
    });
    if (result.canceled || !result.filePaths.length) return null;
    return store.useFolder(result.filePaths[0]);
  },

  openDataFolder: async () => {
    await shell.openPath(activeDir());
    return {};
  },

  openAppearanceFolder: async () => {
    await shell.openPath(path.join(activeDir(), 'appearance'));
    return {};
  },

  startupFile: () => {
    const candidate = process.argv.slice(1).find((arg) => !arg.startsWith('-') && /\.(txt|md|markdown|html|htm)$/i.test(arg));
    if (!candidate) return null;
    return fs.existsSync(candidate) ? candidate : null;
  },

  // 以下在 Phase 1 暂不实现，返回空对象让前端继续工作
  setChrome: () => ({}),
  setWindowInset: () => ({}),
  moveWindow: () => ({}),
  setOcrLanguage: () => ({}),
  moveWindowBy: () => ({}),
  pickImage: async (payload, event) => {
    const win = BrowserWindow.fromWebContents(event.sender);
    const result = await dialog.showOpenDialog(win, {
      title: '插入图片',
      properties: ['openFile'],
      filters: [{ name: '图片', extensions: IMAGE_EXT }],
    });
    if (result.canceled || !result.filePaths.length) return null;
    const imported = await importTo(imagesDir(), result.filePaths[0]);
    return pickedImage(imported.name, imported.size);
  },

  saveImage: async (payload = {}) => {
    const { mime, buffer } = dataUrlToBuffer(payload.dataUrl);
    if (buffer.length > MAX_ATTACH_BYTES) throw new Error('图片超过 512 MB 上限');
    const dir = imagesDir();
    await fs.promises.mkdir(dir, { recursive: true });
    const name = uniqueName(dir, `${safeBase(payload.name || 'image')}.${mimeToExt(mime)}`);
    await fs.promises.writeFile(path.join(dir, name), buffer);
    return pickedImage(name, buffer.length);
  },

  pickFile: async (payload, event) => {
    const win = BrowserWindow.fromWebContents(event.sender);
    const result = await dialog.showOpenDialog(win, { title: '插入附件', properties: ['openFile'] });
    if (result.canceled || !result.filePaths.length) return null;
    const source = result.filePaths[0];
    const kind = kindOf(source);
    if (kind === 'image') {
      const imported = await importTo(imagesDir(), source);
      return pickedImage(imported.name, imported.size);
    }
    const imported = await importTo(filesDir(), source);
    return pickedFile(kind, imported.name, imported.size);
  },

  openFile: async (payload = {}) => {
    const name = path.basename(String(payload.file || ''));
    if (!name) throw new Error('缺少文件名');
    for (const dir of [filesDir(), imagesDir()]) {
      const full = path.join(dir, name);
      if (fs.existsSync(full)) {
        const error = await shell.openPath(full);
        if (error) throw new Error(error);
        return {};
      }
    }
    throw new Error('找不到附件：' + name);
  },

  startRecording: async () => {
    if (recorder.process) throw new Error('正在录音中');
    await fs.promises.mkdir(filesDir(), { recursive: true });
    const tmp = path.join(filesDir(), `.recording-${Date.now()}.wav`);
    const child = spawn('arecord', ['-q', '-f', 'cd', '-t', 'wav', tmp], { stdio: ['ignore', 'ignore', 'pipe'] });
    let stderr = '';
    child.stderr.on('data', (chunk) => {
      stderr += String(chunk);
    });
    child.on('error', (error) => {
      recorder.error = error;
    });
    recorder = { process: child, tmp, stderr: () => stderr, startedAt: Date.now() };
    await new Promise((resolve) => setTimeout(resolve, 250));
    if (child.exitCode !== null && child.exitCode !== 0) {
      recorder = { process: null };
      throw new Error('无法打开麦克风：' + (stderr.trim() || 'arecord 退出码 ' + child.exitCode));
    }
    return {};
  },

  stopRecording: async () => {
    if (!recorder.process) throw new Error('当前没有在录音');
    const { process: child, tmp, stderr } = recorder;
    const finished = new Promise((resolve) => child.once('exit', (code) => resolve(code)));
    child.kill('SIGTERM');
    const code = await Promise.race([finished, new Promise((resolve) => setTimeout(() => resolve(-1), 4000))]);
    recorder = { process: null };
    if (code !== 0) throw new Error('录音失败：' + (stderr().trim() || 'recorder 退出码 ' + code));
    const stat = await fs.promises.stat(tmp).catch(() => null);
    if (!stat || stat.size < 1024) {
      await fs.promises.rm(tmp, { force: true });
      throw new Error('没有录到声音（麦克风为空或不可用）');
    }
    const stamp = new Date();
    const base = `录音 ${String(stamp.getHours()).padStart(2, '0')}${String(stamp.getMinutes()).padStart(2, '0')}${String(stamp.getSeconds()).padStart(2, '0')}.wav`;
    const name = uniqueName(filesDir(), base);
    await fs.promises.rename(tmp, path.join(filesDir(), name));
    return pickedFile('audio', name, stat.size);
  },

  exportText: async (payload = {}, event) => {
    const title = payload.title || '备忘录';
    const win = BrowserWindow.fromWebContents(event.sender);
    if (payload.path) {
      await fs.promises.writeFile(payload.path, String(payload.text || ''), 'utf8');
      return { path: payload.path };
    }
    return runExport(win, title, 'txt', '纯文本', async (target) => {
      await fs.promises.writeFile(target, String(payload.text || ''), 'utf8');
    });
  },

  exportMarkdown: async (payload = {}, event) => {
    const title = payload.title || '备忘录';
    const win = BrowserWindow.fromWebContents(event.sender);
    if (payload.path) {
      const markdown = await rewriteMarkdownImages(payload.markdown, title, path.dirname(payload.path));
      await fs.promises.writeFile(payload.path, markdown, 'utf8');
      return { path: payload.path };
    }
    return runExport(win, title, 'md', 'Markdown', async (target) => {
      const markdown = await rewriteMarkdownImages(payload.markdown, title, path.dirname(target));
      await fs.promises.writeFile(target, markdown, 'utf8');
    });
  },

  exportHtml: async (payload = {}, event) => {
    const title = payload.title || '备忘录';
    const win = BrowserWindow.fromWebContents(event.sender);
    if (payload.path) {
      const body = await inlineMediaImages(payload.html);
      const doc = `<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8"><title>${title.replace(/[<>&]/g, '')}</title></head><body>${body}</body></html>`;
      await fs.promises.writeFile(payload.path, doc, 'utf8');
      return { path: payload.path };
    }
    return runExport(win, title, 'html', 'HTML', async (target) => {
      const body = await inlineMediaImages(payload.html);
      const doc = `<!DOCTYPE html>
<html lang="zh-CN"><head><meta charset="utf-8"><title>${title.replace(/[<>&]/g, '')}</title>
<style>
body{font-family:"Noto Sans CJK SC","Noto Sans SC",system-ui,sans-serif;line-height:1.8;max-width:820px;margin:40px auto;padding:0 20px;color:#1a1a1c;background:#fff}
img{max-width:100%;height:auto;border-radius:8px}
.todo-item{display:flex;gap:8px;align-items:flex-start}
.todo-box{width:16px;height:16px;border:1px solid #999;border-radius:4px;display:inline-block;margin-top:5px}
.todo-item[data-checked="true"] .todo-box{background:#0A59F7;border-color:#0A59F7}
table{border-collapse:collapse}td,th{border:1px solid #ddd;padding:6px 8px}
</style></head><body>${body}</body></html>`;
      await fs.promises.writeFile(target, doc, 'utf8');
    });
  },

  exportPdf: async (payload = {}, event) => {
    const win = BrowserWindow.fromWebContents(event.sender);
    const webContents = win.webContents;
    const title = payload.title || '备忘录';
    const target = payload.path || (await askSavePath({ sender: webContents }, title, 'pdf', 'PDF'));
    if (!target) return null;
    const data = await webContents.printToPDF({ printBackground: true, pageSize: 'A4', margins: { marginType: 'default' } });
    await fs.promises.writeFile(target, data);
    return { path: target };
  },

  exportDocx: () => null,

  ocr: async (payload = {}) => {
    const name = path.basename(String(payload.file || ''));
    const file = path.join(imagesDir(), name);
    if (!name || !fs.existsSync(file)) throw new Error('找不到图片：' + name);

    const settings = await store.readSettings(activeDir());
    const lang = ocrLangFor(settings.ocrLanguage);
    const worker = await getOcrWorker(lang);
    const { data } = await worker.recognize(file);
    return { text: String((data && data.text) || '').trim(), lang };
  },
  // 语音：当前构建不含离线识别引擎。原因：vosk 依赖 ffi-napi，在 Node 24 下无法编译；
  // 本机也没有可用麦克风。留清晰的错误信息，避免前端只看到“操作超时”。
  voiceStart: async () => {
    throw new Error('当前 Linux 构建未包含离线语音引擎（Vosk 的 ffi-napi 绑定在 Node 24 下无法编译），且本机无可用麦克风。可用路线：vosk-browser(WASM) 或 whisper.cpp。');
  },
  voiceStop: async () => {
    throw new Error('语音识别未启用');
  },
  setPasscode: async (payload = {}) => {
    const newPasscode = String(payload.newPasscode || '');
    const oldPasscode = String(payload.oldPasscode || '');
    if (newPasscode.length < 4) throw new Error('备忘录密码至少需要 4 位。');

    const settings = await store.readSettings(activeDir());
    if (settings.lockHash) {
      if (!NoteCrypto.verify(oldPasscode, settings.lockSalt, settings.lockHash)) throw new Error('原密码不正确。');
      const notes = await store.readNotes(activeDir());
      if (notes.some((note) => note.locked)) throw new Error('请先解锁所有已锁定的备忘录，再修改密码。');
    }

    const { salt, hash } = NoteCrypto.createPasscode(newPasscode);
    await store.patchSettings(activeDir(), { lockSalt: salt, lockHash: hash });
    return { hasPasscode: true };
  },

  lockNote: async (payload = {}) => {
    const settings = await store.readSettings(activeDir());
    if (!settings.lockSalt || !NoteCrypto.verify(payload.passcode, settings.lockSalt, settings.lockHash)) {
      throw new Error('密码不正确。');
    }

    const notes = await store.readNotes(activeDir());
    const note = notes.find((item) => item.id === payload.noteId && !item.deleted);
    if (!note) throw new Error('找不到这条备忘录。');
    if (note.locked) throw new Error('这条备忘录已经锁定了。');

    note.lockedPayload = NoteCrypto.encrypt(
      {
        title: note.title,
        html: note.html,
        text: note.text,
        tags: note.tags,
        images: note.images,
        files: note.files,
      },
      payload.passcode,
      settings.lockSalt
    );
    note.locked = true;
    note.title = '';
    note.html = '';
    note.text = '';
    note.tags = [];
    note.images = [];
    note.files = [];
    note.updatedAt = new Date().toISOString();
    await store.writeNotes(activeDir(), notes);
    return note;
  },

  unlockNote: async (payload = {}) => {
    const settings = await store.readSettings(activeDir());
    if (!settings.lockSalt || !NoteCrypto.verify(payload.passcode, settings.lockSalt, settings.lockHash)) {
      throw new Error('密码不正确。');
    }

    const notes = await store.readNotes(activeDir());
    const note = notes.find((item) => item.id === payload.noteId);
    if (!note) throw new Error('找不到这条备忘录。');
    if (!note.locked || !note.lockedPayload) throw new Error('这条备忘录没有被锁定。');

    const content = NoteCrypto.decrypt(note.lockedPayload, payload.passcode, settings.lockSalt);
    note.title = content.title || '';
    note.html = content.html || '';
    note.text = content.text || '';
    note.tags = Array.isArray(content.tags) ? content.tags : [];
    note.images = Array.isArray(content.images) ? content.images : [];
    note.files = Array.isArray(content.files) ? content.files : [];
    note.locked = false;
    note.lockedPayload = null;
    note.updatedAt = new Date().toISOString();
    await store.writeNotes(activeDir(), notes);
    return note;
  },

  setOcrLanguage: async (payload = {}) => {
    await store.patchSettings(activeDir(), { ocrLanguage: payload.language || 'zh-Hans-CN' });
    return {};
  },
};

async function installBridge(options = {}) {
  store = new DataStore({ root: options.root, bundledAppearanceDir: options.bundledAppearanceDir });
  await store.init();

  ipcMain.on('winNote:call', (event, message) => {
    if (!message || typeof message !== 'object') return;
    const { id, cmd, payload } = message;
    const handler = handlers[cmd];
    if (!handler) {
      event.sender.send('winNote:reply', { id, ok: true, data: {} });
      return;
    }
    try {
      const result = handler(payload, event);
      if (result && typeof result.then === 'function') {
        register(event.sender, id, () => result);
      } else {
        event.sender.send('winNote:reply', { id, ok: true, data: result === undefined ? {} : result });
      }
    } catch (error) {
      event.sender.send('winNote:reply', { id, ok: false, error: String((error && error.message) || error) });
    }
  });

  return store;
}

function getStore() {
  return store;
}

module.exports = { installBridge, getStore };
