'use strict';

/* Phase 1 集成测试 · 第二轮（重启之后）
 * 1) 重启后能读到上一轮 flush 的内容
 * 2) settings.json 的未知字段仍然保留
 * 3) createProfile / renameProfile / switchProfile 正常工作
 * 4) saveAppearance 写回 settings.json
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
    firstTitle: state.notes[0] && state.notes[0].title,
    themeId: state.appearance.themeId,
    profile: state.profile.name,
    profiles: state.profile.profiles.map(p => p.name),
  }))()`);
  result.loaded = loaded;
  check('重启后读到上轮保存的标题', loaded.firstTitle === 'Phase1 编辑验证', loaded.firstTitle);
  check('笔记条数仍是 2', loaded.count === 2, loaded.count);

  const settingsFile = readJson(path.join(DATA, 'settings.json'));
  check('settings.json 未知字段保留', settingsFile && settingsFile.webviewZoom === 1, settingsFile && settingsFile.webviewZoom);

  // 多 profile：新建 → 改名 → 切回默认
  const created = await win.webContents.executeJavaScript(`(async () => {
    const data = await call('createProfile', { name: '测试配置' });
    return { name: data.profile.name, notes: data.notes.length, id: data.profile.id, profiles: data.profile.profiles.map(p => p.name) };
  })()`);
  result.created = created;
  check('新建 profile 名称正确', /测试配置/.test(created.name), created.name);
  check('新 profile 是空数据', created.notes === 0, created.notes);
  check('profiles 列表里出现新条目', created.profiles.includes('测试配置'), created.profiles);

  const renamed = await win.webContents.executeJavaScript(`(async () => {
    const out = await call('renameProfile', { id: ${JSON.stringify(created.id)}, name: '改名后的配置' });
    return out.profile.profiles.map(p => p.name);
  })()`);
  result.renamed = renamed;
  check('改名生效', renamed.includes('改名后的配置'), renamed);

  const switched = await win.webContents.executeJavaScript(`(async () => {
    const data = await call('switchProfile', { id: 'default' });
    return { name: data.profile.name, notes: data.notes.length, firstTitle: data.notes[0] && data.notes[0].title };
  })()`);
  result.switched = switched;
  check('切回默认 profile', /默认数据/.test(switched.name), switched.name);
  check('切回后笔记回来', switched.notes === 2 && switched.firstTitle === 'Phase1 编辑验证', switched);

  await win.webContents.executeJavaScript(`call('saveAppearance', { themeId: 'glass', accent: 'rose', radiusStyle: 'round', animations: false, topSafeInset: 12 })`);
  await sleep(300);
  const afterAppearance = readJson(path.join(DATA, 'settings.json'));
  result.afterAppearance = afterAppearance && {
    themeId: afterAppearance.themeId,
    accent: afterAppearance.accent,
    radiusStyle: afterAppearance.radiusStyle,
    animations: afterAppearance.animations,
    topSafeInset: afterAppearance.topSafeInset,
    unknown: afterAppearance.webviewZoom,
  };
  check('saveAppearance 写入 settings.json', afterAppearance && afterAppearance.themeId === 'glass' && afterAppearance.accent === 'rose' && afterAppearance.animations === false, result.afterAppearance);
  check('saveAppearance 没覆盖未知字段', afterAppearance && afterAppearance.webviewZoom === 1, afterAppearance && afterAppearance.webviewZoom);
  check('folders 等其它字段仍在', afterAppearance && Array.isArray(afterAppearance.folders) && afterAppearance.folders.length === 4, afterAppearance && afterAppearance.folders && afterAppearance.folders.length);

  const profilesFile = readJson(path.join(ROOT, 'profiles.json'));
  result.profilesFile = profilesFile;
  check('profiles.json 记录 2 个数据文件夹', profilesFile && Array.isArray(profilesFile.profiles) && profilesFile.profiles.length === 2, profilesFile && profilesFile.profiles && profilesFile.profiles.length);

  result.pass = result.checks.every((c) => c.pass);
  return result;
}

module.exports = { runSpike };
