'use strict';

/* Phase 3 验证 · 第二轮：重启后附件仍在且可渲染 */

const path = require('path');
const fs = require('fs');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const ROOT = process.env.WINNOTE_DATA_DIR || '/tmp/winnote-320';

module.exports = {
  async runSpike(win) {
    const checks = [];
    const check = (name, pass, detail) => checks.push({ name, pass: !!pass, detail });

    for (let i = 0; i < 120; i++) {
      try { if (await win.webContents.executeJavaScript("document.body.classList.contains('ready')")) break; } catch {}
      await sleep(150);
    }
    await sleep(700);

    const state = await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-welcome');
      await openNote(note.id);
      await new Promise(r => setTimeout(r, 900));
      const img = document.querySelector('#body img[data-file]');
      const audio = document.querySelector('#body audio');
      const chip = document.querySelector('#body .file-chip');
      return {
        images: note.images, files: note.files,
        htmlHasMedia: String(note.html).includes('https://media.local/'),
        imgOk: !!(img && img.naturalWidth > 0 && img.complete),
        imgW: img && img.naturalWidth,
        audioOk: !!audio,
        audioSrc: audio && audio.getAttribute('src'),
        chipOk: !!chip && chip.querySelector('.file-chip-name')?.textContent,
      };
    })()`);

    check('重启后图片引用还在', (state.images || []).includes('p3-image.png'), state.images);
    check('重启后图片能渲染', state.imgOk === true, { w: state.imgW });
    check('重启后文件附件还在', (state.files || []).some((f) => f.endsWith('.txt')), state.files);
    check('重启后文件 chip 正常', !!state.chipOk, state.chipOk);
    check('重启后音频块还在', state.audioOk === true, state.audioSrc);

    // 磁盘核对
    const onDisk = JSON.parse(fs.readFileSync(path.join(ROOT, 'data', 'notes.json'), 'utf8'));
    const diskNote = onDisk.find((n) => n.id === 'sample-welcome');
    check('notes.json 保留图片与附件数组', Array.isArray(diskNote.images) && diskNote.images.length >= 1 && Array.isArray(diskNote.files) && diskNote.files.length >= 2, { images: diskNote.images, files: diskNote.files });

    const shot = await win.webContents.capturePage();
    fs.mkdirSync(path.join(__dirname, '..', 'docs', 'release'), { recursive: true });
    fs.writeFileSync(path.join(__dirname, '..', 'docs', 'release', '320-restart.png'), shot.toPNG());

    return { ok: checks.every((c) => c.pass), checks };
  },
};
