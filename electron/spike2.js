'use strict';

/* 第二轮验证：放大等待时间，确认深色 / 玻璃主题的最终画面，
 * 并区分「全屏模糊」与「卡片级模糊」两种负载。
 */

const fs = require('fs');
const path = require('path');
const { app } = require('electron');

const ROOT = path.join(__dirname, '..');
const OUT_DIR = path.join(ROOT, 'docs', 'spike');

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

const APPLY = (id, mode) => `(() => {
  state.appearance.themeId = ${JSON.stringify(id)};
  state.appearance.mode = ${JSON.stringify(mode)};
  applyAppearance({ persist: false, syncChrome: false });
  renderSidebar();
  renderList();
  const cs = getComputedStyle(document.body);
  return {
    themeId: document.body.dataset.style,
    mode: document.body.dataset.theme,
    bg: cs.getPropertyValue('--bg').trim(),
    appBg: cs.getPropertyValue('--app-bg').trim().slice(0, 90),
    panel: cs.getPropertyValue('--panel').trim(),
    text: cs.getPropertyValue('--text').trim(),
    blur: cs.getPropertyValue('--glass-blur').trim(),
    bodyBg: getComputedStyle(document.body).backgroundColor,
  };
})()`;

const FPS = (ms, fullscreen) => `new Promise((resolve) => {
  const el = document.createElement('div');
  el.style.cssText = ${JSON.stringify(
    'position:fixed;pointer-events:none;z-index:2147483647;backdrop-filter:blur(30px) saturate(1.5);'
  )} + ${JSON.stringify('')} + (${fullscreen}
    ? 'inset:0;'
    : 'left:300px;top:200px;width:420px;height:260px;border-radius:18px;');
  document.body.appendChild(el);
  const deltas = [];
  let n = 0;
  const t0 = performance.now();
  let last = t0;
  const tick = () => {
    const t = performance.now();
    deltas.push(t - last);
    last = t;
    n++;
    el.style.transform = 'translate(' + ((n % 40) * 3) + 'px,0)';
    if (t - t0 < ${ms}) { requestAnimationFrame(tick); return; }
    el.remove();
    deltas.sort((a, b) => a - b);
    resolve({
      frames: n,
      fps: Math.round((n / ((t - t0) / 1000)) * 10) / 10,
      avgMs: Math.round((deltas.reduce((a, b) => a + b, 0) / deltas.length) * 100) / 100,
      p95Ms: Math.round((deltas[Math.floor(deltas.length * 0.95)] || 0) * 100) / 100,
    });
  };
  requestAnimationFrame(tick);
})`;

const BASIC_PAINT = `new Promise((resolve) => {
  const t0 = performance.now();
  let n = 0;
  const tick = () => { n++; if (performance.now() - t0 < 1500) requestAnimationFrame(tick); else resolve({ fps: Math.round((n / ((performance.now() - t0) / 1000)) * 10) / 10 }); };
  requestAnimationFrame(tick);
})`;

async function runSpike(win) {
  fs.mkdirSync(OUT_DIR, { recursive: true });
  if (!(await waitReady(win))) return { ok: false, error: 'not ready' };
  await sleep(800);

  const result = { ok: true, shots: [], states: {}, fps: {} };

  const matrix = [
    ['flat', 'light', '10-flat-light'],
    ['flat', 'dark', '11-flat-dark'],
    ['glass', 'light', '12-glass-light'],
    ['glass', 'dark', '13-glass-dark'],
    ['acrylic', 'light', '14-acrylic-light'],
  ];

  for (const [id, mode, name] of matrix) {
    result.states[name] = await win.webContents.executeJavaScript(APPLY(id, mode));
    await sleep(3200);
    const img = await win.webContents.capturePage();
    fs.writeFileSync(path.join(OUT_DIR, name + '.png'), img.toPNG());
    result.shots.push(name + '.png');
  }

  // 空闲时的基础帧率（不叠加额外模糊层）
  await win.webContents.executeJavaScript(APPLY('glass', 'light'));
  await sleep(2500);
  result.fps.idleGlass = await win.webContents.executeJavaScript(BASIC_PAINT);
  result.fps.blurCard = await win.webContents.executeJavaScript(FPS(2000, false));
  result.fps.blurFull = await win.webContents.executeJavaScript(FPS(2000, true));

  await win.webContents.executeJavaScript(APPLY('flat', 'light'));
  await sleep(1200);
  result.fps.idleFlat = await win.webContents.executeJavaScript(BASIC_PAINT);

  result.gpu = { featureStatus: app.getGPUFeatureStatus() };
  return result;
}

module.exports = { runSpike };
