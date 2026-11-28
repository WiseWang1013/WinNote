'use strict';

/* WinNote Linux —— Phase 1 壳
 * - 单实例锁
 * - 原生窗口框（先保证能拖动，自定义标题栏留给后续阶段）
 * - 数据层走 DataStore（notes.json / settings.json / profiles.json）
 * - 关闭前 flush 未保存内容
 */

const { app, BrowserWindow } = require('electron');
const fs = require('fs');
const path = require('path');

const { registerProtocols } = require('./protocols');
const { installBridge, getStore } = require('./bridge');

const ROOT = path.join(__dirname, '..');

let win = null;
let allowClose = false;

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on('second-instance', () => {
    if (!win) return;
    if (win.isMinimized()) win.restore();
    win.focus();
  });
}

function createWindow() {
  win = new BrowserWindow({
    width: 1360,
    height: 880,
    minWidth: 940,
    minHeight: 620,
    title: '备忘录',
    backgroundColor: '#F2F3F5',
    show: true,
    webPreferences: {
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
      preload: path.join(__dirname, 'preload.js'),
    },
  });

  win.loadFile(path.join(ROOT, 'ui', 'index.html'));

  // Linux 适配层：字体栈 + 低配模式，放在 ui-overrides/linux.css，用 insertCSS 注入，
  // 这样 page 的 CSP 与 Windows 的 index.html 都不用动。
  win.webContents.on('did-finish-load', () => {
    try {
      const css = fs.readFileSync(path.join(ROOT, 'ui-overrides', 'linux.css'), 'utf8');
      win.webContents.insertCSS(css);
    } catch (error) {
      console.error('linux.css 注入失败:', error && error.message);
    }

    // 低配模式：没有 GPU / 软件光栅时自动关掉大blur与过渡，避免整窗重绘卡顿
    const status = app.getGPUFeatureStatus() || {};
    const software = /disabled_software/.test(String(status.gpu_compositing || '')) ||
      /disabled_software/.test(String(status.rasterization || ''));
    if (software) {
      win.webContents.executeJavaScript("document.body.dataset.perf = 'low'").catch(() => {});
    }
  });

  win.on('close', (event) => {
    if (allowClose) return;
    event.preventDefault();
    flushAndClose();
  });

  return win;
}

async function flushAndClose() {
  const target = win;
  try {
    await Promise.race([
      target.webContents.executeJavaScript(
        'window.__flushSave ? Promise.resolve(window.__flushSave()).then(() => true) : true'
      ),
      new Promise((resolve) => setTimeout(() => resolve('timeout'), 2000)),
    ]);
  } catch (error) {
    console.error('flush before close failed:', error && error.message);
  }
  allowClose = true;
  if (target && !target.isDestroyed()) target.close();
}

app.whenReady().then(async () => {
  const store = await installBridge({
    root: process.env.WINNOTE_DATA_DIR || undefined,
    bundledAppearanceDir: path.join(ROOT, 'appearance'),
  });
  console.log('WinNote data root:', store.root, '| active profile:', store.activeProfile().id);

  registerProtocols(getStore);

  const window = createWindow();

  if (process.env.WINNOTE_SPIKE === '1') {
    const spikePath = process.env.WINNOTE_SPIKE_SCRIPT || './spike';
    const { runSpike } = require(spikePath);
    window.webContents.once('did-finish-load', () => {
      runSpike(window)
        .then((result) => {
          console.log('SPIKE_RESULT ' + JSON.stringify(result));
          allowClose = true;
          app.exit(0);
        })
        .catch((error) => {
          console.error('SPIKE_ERROR', error && error.stack ? error.stack : error);
          app.exit(1);
        });
    });
  }

  app.on('window-all-closed', () => {
    if (process.env.WINNOTE_SPIKE === '1') return;
    app.quit();
  });
});
