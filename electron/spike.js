'use strict';

/* Phase 0 自动巡检：加载界面 → 测特性 / 主题 / 协议 / 帧率 → 截图 → 输出结论。
 * 只做验证，不写完整后端。
 */

const fs = require('fs');
const path = require('path');
const { app } = require('electron');

const ROOT = path.join(__dirname, '..');
const OUT_DIR = path.join(ROOT, 'docs', 'spike');

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function waitFor(fn, timeoutMs, intervalMs = 200) {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    if (await fn()) return true;
    await sleep(intervalMs);
  }
  return false;
}

async function shot(win, name) {
  const image = await win.webContents.capturePage();
  const file = path.join(OUT_DIR, name.endsWith('.png') ? name : name + '.png');
  fs.writeFileSync(file, image.toPNG());
  const size = fs.statSync(file).size;
  return { name: path.basename(file), bytes: size };
}

const FEATURE_PROBE = `(() => {
  const body = document.body;
  const probe = (prop, value) => { try { return CSS.supports(prop, value); } catch { return false; } };

  const radiusDiv = document.createElement('div');
  radiusDiv.style.cssText = 'position:absolute;left:-9999px;width:60px;height:60px;border-radius:20px;corner-shape:superellipse(4)';
  document.body.appendChild(radiusDiv);
  const cornerShape = getComputedStyle(radiusDiv).getPropertyValue('corner-shape').trim();
  radiusDiv.remove();

  const glassDiv = document.createElement('div');
  glassDiv.style.cssText = 'position:absolute;left:-9999px;width:40px;height:40px;backdrop-filter:blur(12px)';
  document.body.appendChild(glassDiv);
  const glassComputed = getComputedStyle(glassDiv).backdropFilter || getComputedStyle(glassDiv).webkitBackdropFilter || '';
  glassDiv.remove();

  const canvas = document.createElement('canvas');
  const ctx = canvas.getContext('2d');
  ctx.font = '16px sans-serif';
  const cjkWidth = ctx.measureText('备忘录').width;
  const latinWidth = ctx.measureText('Note').width;

  return {
    cornerShape: { supports: probe('corner-shape', 'superellipse(4)'), computed: cornerShape },
    backdropFilter: { supports: probe('backdrop-filter', 'blur(12px)'), computed: glassComputed },
    colorMix: probe('color', 'color-mix(in srgb, #ff0000 50%, #0000ff)'),
    cornerShapeRound: probe('corner-shape', 'round'),
    fontFamily: getComputedStyle(body).fontFamily,
    cjkWidth: Math.round(cjkWidth * 100) / 100,
    latinWidth: Math.round(latinWidth * 100) / 100,
    cjkFontDetected: cjkWidth > 40,
    dpr: window.devicePixelRatio,
    innerSize: [window.innerWidth, window.innerHeight],
    userAgent: navigator.userAgent,
    chromeVersion: (navigator.userAgent.match(/Chrome\\/([\\d.]+)/) || [])[1] || '',
  };
})()`;

const APPLY_THEME = (themeId, mode) => `(() => {
  if (typeof state === 'undefined' || typeof applyAppearance !== 'function') return { ok: false, error: 'app.js 内部函数不可见' };
  state.appearance.themeId = ${JSON.stringify(themeId)};
  ${mode ? `state.appearance.mode = ${JSON.stringify(mode)};` : ''}
  applyAppearance({ persist: false, syncChrome: false });
  renderSidebar();
  const cs = getComputedStyle(document.body);
  return {
    ok: true,
    themeId: document.body.dataset.style,
    themeMode: document.body.dataset.theme,
    radius: document.body.dataset.radius,
    appBg: cs.getPropertyValue('--app-bg').trim(),
    glassBlur: cs.getPropertyValue('--glass-blur').trim(),
    panel: cs.getPropertyValue('--panel').trim(),
  };
})()`;

const FPS_PROBE = (ms) => `new Promise((resolve) => {
  const el = document.createElement('div');
  el.style.cssText = 'position:fixed;inset:0;pointer-events:none;z-index:2147483647;backdrop-filter:blur(30px) saturate(1.5);';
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
    el.style.transform = 'translate(' + ((n % 40) * 2) + 'px,0)';
    if (t - t0 < ${ms}) {
      requestAnimationFrame(tick);
      return;
    }
    el.remove();
    deltas.sort((a, b) => a - b);
    const avg = deltas.reduce((a, b) => a + b, 0) / deltas.length;
    resolve({
      frames: n,
      fps: Math.round((n / ((t - t0) / 1000)) * 10) / 10,
      avgMs: Math.round(avg * 100) / 100,
      p95Ms: Math.round((deltas[Math.floor(deltas.length * 0.95)] || 0) * 100) / 100,
      maxMs: Math.round((deltas[deltas.length - 1] || 0) * 100) / 100,
    });
  };
  requestAnimationFrame(tick);
})`;

const PROTOCOL_PROBE = `(async () => {
  const probe = (src) => new Promise((resolve) => {
    const img = new Image();
    const timer = setTimeout(() => resolve({ src, ok: false, reason: 'timeout' }), 5000);
    img.onload = () => { clearTimeout(timer); resolve({ src, ok: true, width: img.naturalWidth, height: img.naturalHeight }); };
    img.onerror = () => { clearTimeout(timer); resolve({ src, ok: false, reason: 'error' }); };
    img.src = src;
    document.body.appendChild(img);
  });
  return {
    media: await probe('https://media.local/icon.png?v=' + Date.now()),
    files: await probe('https://files.local/icon.png?v=' + Date.now()),
    external: await probe('https://example.com/favicon.ico'),
  };
})()`;

const THEME_COUNT = `(() => ({
  builtin: (window.WinNoteThemeKit && window.WinNoteThemeKit.builtinThemes || []).map(t => t.id),
  customRegistered: Object.keys(window.__WINNOTE_CUSTOM_THEMES__ || {}).length,
  customList: (typeof state !== 'undefined' ? state.customThemes : []).map(t => t.id),
  customThemeFiles: (typeof state !== 'undefined' ? state.customThemeFiles : []).length,
  themeCards: document.querySelectorAll('.theme-card').length,
}))()`;

async function runSpike(win) {
  fs.mkdirSync(OUT_DIR, { recursive: true });

  const consoleMessages = [];
  win.webContents.on('console-message', (...args) => {
    const first = args[0];
    if (first && typeof first === 'object' && 'message' in first) {
      consoleMessages.push({ level: String(first.level), message: String(first.message) });
    } else {
      consoleMessages.push({ level: String(args[1]), message: String(args[2]) });
    }
  });

  const ready = await waitFor(async () => {
    try {
      return await win.webContents.executeJavaScript("document.body.classList.contains('ready')");
    } catch {
      return false;
    }
  }, 20000);

  if (!ready) {
    return { ok: false, error: '界面 20 秒内没有进入 ready 状态', consoleMessages };
  }

  await sleep(600);
  const result = { ok: true, readyAt: new Date().toISOString(), screenshots: [] };

  result.screenshots.push(await shot(win, '01-main-flat-light'));

  result.features = await win.webContents.executeJavaScript(FEATURE_PROBE);

  const gpu = {
    featureStatus: app.getGPUFeatureStatus(),
  };
  try {
    gpu.info = await app.getGPUInfo('basic');
  } catch (error) {
    gpu.infoError = String(error && error.message);
  }
  result.gpu = gpu;

  result.themesLoaded = await win.webContents.executeJavaScript(THEME_COUNT);

  // 依次切换所有主题，记录每个主题计算出的底色，确认 31 套都能生效
  const themeIds = [
    ...(result.themesLoaded.builtin || []),
    ...(result.themesLoaded.customList || []),
  ];
  const themeResults = [];
  for (const id of themeIds) {
    try {
      const applied = await win.webContents.executeJavaScript(APPLY_THEME(id));
      themeResults.push({ id, ...applied });
    } catch (error) {
      themeResults.push({ id, ok: false, error: String(error && error.message) });
    }
  }
  result.themeSwitch = {
    total: themeIds.length,
    ok: themeResults.filter((t) => t.ok).length,
    failed: themeResults.filter((t) => !t.ok),
    applied: themeResults,
  };

  // 玻璃主题（浅色 / 深色）
  await win.webContents.executeJavaScript(APPLY_THEME('glass', 'light'));
  await sleep(700);
  result.screenshots.push(await shot(win, '02-main-glass-light'));
  result.fpsGlassLight = await win.webContents.executeJavaScript(FPS_PROBE(2000));

  await win.webContents.executeJavaScript(APPLY_THEME('glass', 'dark'));
  await sleep(700);
  result.screenshots.push(await shot(win, '03-main-glass-dark'));

  // 自定义主题（亚克力）
  await win.webContents.executeJavaScript(APPLY_THEME('acrylic', 'light'));
  await sleep(500);
  result.screenshots.push(await shot(win, '04-main-acrylic'));

  // 回到平面主题测基准帧率
  await win.webContents.executeJavaScript(APPLY_THEME('flat', 'light'));
  await sleep(500);
  result.fpsFlat = await win.webContents.executeJavaScript(FPS_PROBE(2000));

  // 协议拦截
  result.protocols = await win.webContents.executeJavaScript(PROTOCOL_PROBE);

  // 设置页主题网格
  await win.webContents.executeJavaScript("openSettingsPage('appearance'); true");
  await sleep(900);
  result.themeCardsInSettings = await win.webContents.executeJavaScript("document.querySelectorAll('#themeGrid .theme-card').length");
  result.screenshots.push(await shot(win, '05-settings-appearance'));

  result.consoleMessages = consoleMessages.slice(0, 60);
  result.consoleErrors = consoleMessages.filter((m) => /error|warn/i.test(m.level) || /Content Security Policy|Refused to/i.test(m.message));

  return result;
}

module.exports = { runSpike };
