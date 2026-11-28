'use strict';

/* Phase 3 验证 · 第一轮
 * 附件（图片/文件）、录音、GC、四种导出（TXT / Markdown / HTML / PDF）
 */

const fs = require('fs');
const path = require('path');
const { execFileSync } = require('child_process');

const ROOT = process.env.WINNOTE_DATA_DIR || '/tmp/winnote-320';
const OUT = path.join(__dirname, '..', 'docs', 'release');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const PNG = 'data:image/png;base64,' + fs.readFileSync(path.join(__dirname, '..', 'ui', 'icon.png')).toString('base64');

async function waitReady(win) {
  for (let i = 0; i < 120; i++) {
    try {
      if (await win.webContents.executeJavaScript("document.body.classList.contains('ready')")) return true;
    } catch {}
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

    // 先建一条干净笔记
    const prepared = await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-welcome');
      await openNote(note.id);
      dom.body.innerHTML = '<div>附件与导出测试</div>';
      scheduleSave();
      await flushSave();
      return { id: note.id };
    })()`);
    check('准备测试笔记', !!prepared.id, prepared);

    // 1. 图片附件：saveImage → 落盘 → 插入 → 保存
    const imageResult = await win.webContents.executeJavaScript(`(async () => {
      const picked = await call('saveImage', { dataUrl: ${JSON.stringify(PNG)}, name: 'p3-image' });
      insertImage(picked);
      await flushSave();
      await new Promise(r => setTimeout(r, 300));
      const note = state.notes.find(n => n.id === 'sample-welcome');
      const img = document.querySelector('#body img[data-file]');
      return {
        picked,
        images: note.images,
        htmlHasMedia: String(note.html).includes('https://media.local/'),
        imgRendered: !!(img && img.naturalWidth > 0),
        imgSrc: img && img.getAttribute('src'),
      };
    })()`);
    check('saveImage 返回 media.local URL', /^https:\/\/media\.local\//.test(imageResult.picked.url || ''), imageResult.picked);
    check('图片写入 notes.json', (imageResult.images || []).includes(imageResult.picked.file), imageResult.images);
    check('图片在页面渲染成功', imageResult.imgRendered === true && imageResult.htmlHasMedia === true, { rendered: imageResult.imgRendered, html: imageResult.htmlHasMedia });
    const imageOnDisk = path.join(ROOT, 'data', 'images', imageResult.picked.file);
    check('图片文件已落盘', fs.existsSync(imageOnDisk), imageOnDisk);

    // 2. 普通文件附件：复制到 files/ 后按同样的 picked 形状插入
    const fileDir = path.join(ROOT, 'data', 'files');
    fs.mkdirSync(fileDir, { recursive: true });
    const sampleName = 'p3-note.txt';
    fs.writeFileSync(path.join(fileDir, sampleName), '附件内容：Phase 3 测试\n', 'utf8');
    const fileResult = await win.webContents.executeJavaScript(`(async () => {
      insertAttachment({ kind: 'file', file: ${JSON.stringify(sampleName)}, name: ${JSON.stringify(sampleName)}, size: 32, url: 'https://files.local/' + encodeURIComponent(${JSON.stringify(sampleName)}) });
      await flushSave();
      await new Promise(r => setTimeout(r, 300));
      const note = state.notes.find(n => n.id === 'sample-welcome');
      const chip = document.querySelector('#body .file-chip');
      return { files: note.files, chip: !!chip, chipName: chip && chip.querySelector('.file-chip-name')?.textContent };
    })()`);
    check('文件附件写入 notes.json', (fileResult.files || []).includes(sampleName), fileResult.files);
    check('文件 chip 渲染', fileResult.chip === true, fileResult);

    // 3. 打开附件（xdg-open 可能因为没有桌面关联失败，记录实际结果）
    const opened = await win.webContents.executeJavaScript(`(async () => {
      try { const r = await call('openFile', { file: ${JSON.stringify(sampleName)} }); return { ok: true, r }; }
      catch (e) { return { ok: false, error: e.message }; }
    })()`);
    check('openFile 能找到附件（不报“找不到”）', opened.ok === true || !/找不到/.test(opened.error || ''), opened);

    // 4. 录音（这台 VM 可能没有真麦克风）
    const record = await win.webContents.executeJavaScript(`(async () => {
      try {
        await call('startRecording');
        await new Promise(r => setTimeout(r, 1500));
        const picked = await call('stopRecording');
        insertAttachment(picked);
        await flushSave();
        const note = state.notes.find(n => n.id === 'sample-welcome');
        return { ok: true, picked, hasFile: (note.files || []).includes(picked.file) };
      } catch (e) {
        return { ok: false, error: e.message };
      }
    })()`);
    check('录音要么拿到音频，要么给出明确原因', record.ok === true || /麦克风|录音/.test(record.error || ''), record);
    if (record.ok) check('录音文件写入 files/', record.hasFile === true, record.picked);

    // 4b. 音频附件播放（环境无麦克风时用合成 WAV 验证播放链路）
    const wavName = 'p3-tone.wav';
    const wavPath = path.join(fileDir, wavName);
    try {
      const { execFileSync } = require('child_process');
      execFileSync('python3', ['-c', `
import math, struct, wave
w = wave.open(${JSON.stringify(wavPath)}, 'w')
w.setnchannels(1); w.setsampwidth(2); w.setframerate(8000)
frames = b''.join(struct.pack('<h', int(12000*math.sin(2*math.pi*440*t/8000))) for t in range(8000))
w.writeframes(frames); w.close()
`]);
    } catch (error) {
      checks.push({ name: '生成测试音频', pass: false, detail: String(error && error.message) });
    }
    const audioResult = await win.webContents.executeJavaScript(`(async () => {
      insertAttachment({ kind: 'audio', file: ${JSON.stringify(wavName)}, name: ${JSON.stringify(wavName)}, size: ${fs.existsSync(wavPath) ? fs.statSync(wavPath).size : 0}, url: 'https://files.local/' + encodeURIComponent(${JSON.stringify(wavName)}) });
      await flushSave();
      await new Promise(r => setTimeout(r, 800));
      const audio = document.querySelector('#body audio');
      if (!audio) return { hasAudio: false };
      await new Promise((resolve) => {
        if (audio.readyState >= 1) return resolve();
        audio.addEventListener('loadedmetadata', resolve, { once: true });
        audio.addEventListener('error', resolve, { once: true });
        setTimeout(resolve, 3000);
      });
      return { hasAudio: true, duration: audio.duration, readyState: audio.readyState, src: audio.getAttribute('src') };
    })()`);
    check('音频附件渲染为 audio 并加载元数据', audioResult.hasAudio === true && Number(audioResult.duration || 0) > 0.5, audioResult);

    // 5. 导出 TXT
    const txtPath = path.join('/tmp', 'winnote-p3-export.txt');
    const txt = await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-welcome');
      const title = (note.title || '').trim() || '无标题';
      return call('exportText', { title, text: note.text, path: ${JSON.stringify(txtPath)} });
    })()`);
    check('导出 TXT', fs.existsSync(txtPath) && fs.statSync(txtPath).size > 0, txt);

    // 6. 导出 Markdown（含图片，检查 assets 目录）
    const mdPath = path.join('/tmp', 'winnote-p3-export.md');
    const md = await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-welcome');
      return call('exportMarkdown', { title: note.title || '无标题', markdown: buildMarkdown(), path: ${JSON.stringify(mdPath)} });
    })()`);
    const mdText = fs.existsSync(mdPath) ? fs.readFileSync(mdPath, 'utf8') : '';
    const assetDir = '/tmp/' + 'Linux 兼容性示例笔记' + '.assets';
    const mdAssets = fs.existsSync(assetDir) ? fs.readdirSync(assetDir) : [];
    check('导出 Markdown 成功', !!md.path && mdText.length > 0, md);
    check('Markdown 图片改写为相对路径', /\.\/Linux 兼容性示例笔记\.assets\//.test(mdText), { hasRelative: /\.\/Linux 兼容性示例笔记\.assets\//.test(mdText), assets: mdAssets });
    check('Markdown 图片资源已复制', mdAssets.length >= 1, mdAssets);

    // 7. 导出 HTML（图片内联成 data URL）
    const htmlPath = path.join('/tmp', 'winnote-p3-export.html');
    const html = await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-welcome');
      return call('exportHtml', { title: note.title || '无标题', html: exportBodyHtml(), path: ${JSON.stringify(htmlPath)} });
    })()`);
    const htmlText = fs.existsSync(htmlPath) ? fs.readFileSync(htmlPath, 'utf8') : '';
    check('导出 HTML 成功', !!html.path && htmlText.includes('<html'), html);
    check('HTML 图片已内联为 data URL', /src="data:image\//.test(htmlText), { inline: /src="data:image\//.test(htmlText) });

    // 8. 导出 PDF（中文 + 待办 + 图片）
    const pdfPath = path.join('/tmp', 'winnote-p3-export.pdf');
    const pdf = await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-welcome');
      dom.printRoot.innerHTML = '<h1>' + (note.title || '无标题') + '</h1><div class="print-content">' + exportBodyHtml() + '</div>';
      await new Promise(r => setTimeout(r, 400));
      try {
        return await call('exportPdf', { title: note.title || '无标题', path: ${JSON.stringify(pdfPath)} });
      } finally {
        dom.printRoot.innerHTML = '';
      }
    })()`);
    const pdfSize = fs.existsSync(pdfPath) ? fs.statSync(pdfPath).size : 0;
    let pdfText = '';
    try {
      pdfText = execFileSync('pdftotext', [pdfPath, '-'], { encoding: 'utf8' });
    } catch {}
    check('导出 PDF 生成文件', !!pdf.path && pdfSize > 10000, { path: pdf.path, size: pdfSize });
    check('PDF 中文没有乱码', /附件与导出测试|Linux|备忘录/.test(pdfText), pdfText.slice(0, 60).replace(/\n/g, ' '));

    // 9. GC：孤立的旧文件会在保存时清理
    const orphan = path.join(ROOT, 'data', 'images', 'orphan-old.png');
    fs.copyFileSync(imageOnDisk, orphan);
    const old = new Date(Date.now() - 3600 * 1000);
    fs.utimesSync(orphan, old, old);
    const gc = await win.webContents.executeJavaScript(`(async () => {
      const out = await call('saveNotes', state.notes);
      await new Promise(r => setTimeout(r, 500));
      return out;
    })()`);
    await sleep(500);
    check('孤立附件被清理', !fs.existsSync(orphan), { gc, exists: fs.existsSync(orphan) });
    check('被引用的图片没有被误删', fs.existsSync(imageOnDisk), imageOnDisk);

    // 截图
    const shot = await win.webContents.capturePage();
    fs.writeFileSync(path.join(OUT, '320-attachments.png'), shot.toPNG());

    return { ok: checks.every((c) => c.pass), checks, record, exports: { txt: txtPath, md: mdPath, html: htmlPath, pdf: pdfPath, pdfSize } };
  },
};
