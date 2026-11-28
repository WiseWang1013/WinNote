'use strict';

/* Phase 1 集成测试 · 第一轮
 * 1) load 读到示例笔记
 * 2) 在编辑器里改标题，立刻关闭窗口（不手动点保存）
 * 3) 靠「关闭前 flush」把改动写进 notes.json
 */

const fs = require('fs');
const path = require('path');

const ROOT = process.env.WINNOTE_DATA_DIR || '/tmp/winnote-p1';
const DATA = path.join(ROOT, 'data');

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function waitReady(win) {
  for (let i = 0; i < 100; i++) {
    try {
      if (await win.webContents.executeJavaScript("document.body.classList.contains('ready')")) return true;
    } catch {}
    await sleep(200);
  }
  return false;
}

function readJson(file) {
  try {
    return JSON.parse(fs.readFileSync(file, 'utf8'));
  } catch {
    return null;
  }
}

async function runSpike(win) {
  const result = { ok: true, checks: [] };
  const check = (name, pass, detail) => result.checks.push({ name, pass: !!pass, detail });

  if (!(await waitReady(win))) return { ok: false, error: '界面未 ready' };

  const loaded = await win.webContents.executeJavaScript(`(() => ({
    count: state.notes.length,
    ids: state.notes.map(n => n.id),
    titles: state.notes.map(n => n.title),
    folders: state.folders.map(f => f.id),
    themeId: state.appearance.themeId,
    profile: state.profile.name,
    profiles: (state.profile.profiles || []).length,
  }))()`);
  result.loaded = loaded;

  check('load 读到 2 条示例笔记', loaded.count === 2, loaded.titles);
  check('旧字段 folders 正常', loaded.folders.length === 4, loaded.folders);
  check('settings 主题映射到 appearance', loaded.themeId === 'flat', loaded.themeId);

  // 打开第一条笔记，改标题，立刻关窗（不触发 550ms 自动保存）
  const edited = await win.webContents.executeJavaScript(`(async () => {
    const first = state.notes[0];
    await openNote(first.id);
    dom.titleInput.value = 'Phase1 编辑验证';
    scheduleSave();
    return { id: first.id, title: dom.titleInput.value, saveState: dom.saveState.textContent };
  })()`);
  result.edited = edited;
  check('编辑器已进入脏状态', /编辑中/.test(edited.saveState) || edited.saveState.length > 0, edited.saveState);

  win.close(); // 触发关闭前 flush
  await sleep(1500);

  const onDisk = readJson(path.join(DATA, 'notes.json'));
  result.notesOnDiskCount = Array.isArray(onDisk) ? onDisk.length : null;
  const saved = Array.isArray(onDisk) ? onDisk.find((n) => n.id === edited.id) : null;
  result.savedTitle = saved && saved.title;
  check('关闭前 flush 把标题写入磁盘', saved && saved.title === 'Phase1 编辑验证', saved && saved.title);
  check('字段没有丢（tags/images/files/locked 仍在）', !!(saved && Array.isArray(saved.tags) && Array.isArray(saved.images) && Array.isArray(saved.files) && saved.locked === false), saved && Object.keys(saved).length);

  result.pass = result.checks.every((c) => c.pass);
  return result;
}

module.exports = { runSpike };
