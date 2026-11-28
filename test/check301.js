'use strict';

/* 3.0.1 同步验证：待办方框顺序 + 归档链路 + 主题回归 */

const fs = require('fs');
const path = require('path');

const ROOT = process.env.WINNOTE_DATA_DIR || '/tmp/winnote-301';
const OUT = path.join(__dirname, '..', 'docs', 'release');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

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
    const t0 = global.__WINNOTE_T0 || Date.now();
    const checks = [];
    const check = (name, pass, detail) => checks.push({ name, pass: !!pass, detail });

    if (!(await waitReady(win))) return { ok: false, error: '界面未 ready' };

    // 打开带待办的第一条示例笔记
    await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-welcome') || state.notes[0];
      await openNote(note.id);
      await new Promise(r => setTimeout(r, 400));
      return note.id;
    })()`);
    await sleep(600);

    const todo = await win.webContents.executeJavaScript(`(() => {
      const box = document.querySelector('#body .todo-item .todo-box');
      const text = document.querySelector('#body .todo-item .todo-text');
      if (!box || !text) return { found: false };
      const br = box.getBoundingClientRect(), tr = text.getBoundingClientRect();
      const item = box.closest('.todo-item');
      const order = (el) => getComputedStyle(el).order;
      return {
        found: true,
        boxOrder: order(box),
        textOrder: order(text),
        boxX: Math.round(br.x), textX: Math.round(tr.x),
        boxWidth: Math.round(br.width),
        display: getComputedStyle(item).display,
        flexDirection: getComputedStyle(item).flexDirection,
        html: item.outerHTML.slice(0, 160),
      };
    })()`);
    check('待办方框在文字左侧', todo.found && todo.boxX < todo.textX, todo);
    check('todo-box order = 0', todo.found && String(todo.boxOrder) === '0', todo.boxOrder);
    check('todo-text order = 1', todo.found && String(todo.textOrder) === '1', todo.textOrder);

    // 归档：把另一条笔记归档
    const arch = await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-work');
      await setArchivedNote(note, true);
      await new Promise(r => setTimeout(r, 300));
      const archivedObj = state.notes.find(n => n.id === 'sample-work');
      return {
        archived: archivedObj.archived,
        archivedAt: archivedObj.archivedAt,
        visibleInAll: visibleNotes().some(n => n.id === 'sample-work'),
        smartCount: (document.querySelector('[data-smart="archived"] span:last-child') || {}).textContent || null,
        smartInSidebar: !!document.querySelector('[data-smart="archived"]'),
      };
    })()`);
    check('归档字段写入对象', arch.archived === true && !!arch.archivedAt, arch);
    check('归档后从全部笔记移出', arch.visibleInAll === false, arch.visibleInAll);
    check('侧栏出现「已归档」入口', arch.smartInSidebar === true, arch.smartInSidebar);

    // 切到已归档视图并截图
    await win.webContents.executeJavaScript(`setView('smart', null, null, 'archived')`);
    await sleep(700);
    const archivedView = await win.webContents.executeJavaScript(`(() => ({
      count: visibleNotes().length,
      ids: visibleNotes().map(n => n.id),
      title: dom.viewTitle.textContent,
    }))()`);
    check('已归档视图有内容', archivedView.count === 1 && archivedView.ids.includes('sample-work'), archivedView);

    fs.mkdirSync(OUT, { recursive: true });
    const shot = await win.webContents.capturePage();
    fs.writeFileSync(path.join(OUT, '301-archived-view.png'), shot.toPNG());

    // 回列表，检查磁盘上 archived 字段
    await win.webContents.executeJavaScript(`setView('all')`);
    await sleep(500);
    let onDisk = null;
    try {
      onDisk = JSON.parse(fs.readFileSync(path.join(ROOT, 'data', 'notes.json'), 'utf8'));
    } catch (error) {
      onDisk = null;
    }
    const diskNote = Array.isArray(onDisk) ? onDisk.find((n) => n.id === 'sample-work') : null;
    check('notes.json 保留 archived 字段', !!(diskNote && diskNote.archived === true && diskNote.archivedAt), diskNote && { archived: diskNote.archived, archivedAt: diskNote.archivedAt });
    check('旧字段没有被丢', !!(diskNote && Array.isArray(diskNote.tags) && Array.isArray(diskNote.images) && diskNote.locked === false), diskNote && Object.keys(diskNote).length);

    // 取消归档
    const unarch = await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-work');
      await setArchivedNote(note, false);
      await new Promise(r => setTimeout(r, 200));
      const n2 = state.notes.find(n => n.id === 'sample-work');
      return { archived: n2.archived, archivedAt: n2.archivedAt, visible: visibleNotes().some(x => x.id === 'sample-work') };
    })()`);
    check('取消归档恢复', unarch.archived === false && unarch.archivedAt === null && unarch.visible === true, unarch);

    // 主题回归
    const themes = await win.webContents.executeJavaScript(`(() => ({
      cards: document.querySelectorAll('#themeGrid .theme-card').length,
      custom: (state.customThemes || []).length,
      builtin: (window.WinNoteThemeKit && window.WinNoteThemeKit.builtinThemes || []).length,
    }))()`);
    check('主题数量仍是 4 + 31', themes.custom === 31 && themes.builtin === 4, themes);

    // 待办视图截图
    await win.webContents.executeJavaScript(`(async () => {
      const note = state.notes.find(n => n.id === 'sample-welcome') || state.notes[0];
      await openNote(note.id);
    })()`);
    await sleep(800);
    const shot2 = await win.webContents.capturePage();
    fs.writeFileSync(path.join(OUT, '301-todo-order.png'), shot2.toPNG());

    const result = {
      ok: checks.every((c) => c.pass),
      checks,
      startupMs: Date.now() - t0,
      version: await win.webContents.executeJavaScript("document.querySelector('.app-version, .about-version')?.textContent || ''"),
    };
    return result;
  },
};
