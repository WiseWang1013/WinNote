'use strict';

/* WinNote Linux —— Phase 1 壳
 * - 单实例锁
 * - 原生窗口框（先保证能拖动，自定义标题栏留给后续阶段）
 * - 数据层走 DataStore（notes.json / settings.json / profiles.json）
 * - 关闭前 flush 未保存内容
 */

const { app, BrowserWindow, globalShortcut } = require('electron');
const fs = require('fs');
const path = require('path');

const { registerProtocols } = require('./protocols');
const { installBridge, getStore } = require('./bridge');

const ROOT = path.join(__dirname, '..');
const T_BOOT = Date.now();
global.__WINNOTE_T0 = T_BOOT;

let win = null;
let allowClose = false;

/* 性能档位：低配 / 中配 / 高配。
 * 优先看 WINNOTE_PERF（auto 或显式 low/mid/high），否则按 GPU + 核数 + 内存自动判定。
 * 判定必须在 app ready 之前完成，才能决定 Chromium 要不要起 GPU 进程。 */
const { DEFAULT_ROOT } = require('./store');
const { resolveTier } = require('./perf');

// 性能模式必须在 app ready 之前读出来，才能决定 Chromium 要不要起 GPU 进程
function readPerfModeSync() {
  try {
    const root = process.env.WINNOTE_DATA_DIR || DEFAULT_ROOT;
    const raw = JSON.parse(fs.readFileSync(path.join(root, 'linux-settings.json'), 'utf8'));
    return raw && raw.perfMode ? raw.perfMode : 'auto';
  } catch {
    return 'auto';
  }
}

const PERF = resolveTier(readPerfModeSync());

/* AppImage 里的 chrome-sandbox 没有 setuid 位时，Chromium 会直接拒绝启动。
 * 这里检测一下：只有沙箱确实不可用才关掉它，正常安装（deb / setuid）不受影响。 */
function sandboxUsable() {
  try {
    const file = path.join(path.dirname(process.execPath), 'chrome-sandbox');
    const st = fs.statSync(file);
    // Chromium 要求 chrome-sandbox 是 root 所有且带 setuid 位，否则宁可直接 abort
    return (st.mode & 0o4000) !== 0 && st.uid === 0;
  } catch {
    return false;
  }
}

const portable = !!process.env.APPIMAGE || /squashfs-root/.test(process.execPath);
if (!sandboxUsable()) {
  // 只关掉 setuid helper，保留命名空间沙箱：既避免 SUID abort，也不影响 printToPDF
  app.commandLine.appendSwitch('disable-setuid-sandbox');
  console.log(`[linux] chrome-sandbox 不可用，已关闭 setuid 沙箱（保留命名空间沙箱，portable=${portable}）`);
}

/* 启动加速 + 低配兼容：
 * - 没有 GPU 时直接禁用 GPU 进程，省掉一次必失败的光栅初始化（本机实测能省数百毫秒）
 * - 禁用 crashpad / 崩溃上报，减少启动时的子进程与磁盘 IO
 * - 小内存机器避免 /dev/shm 不够导致的异常 */
if (PERF.tier === 'low') {
  app.commandLine.appendSwitch('disable-gpu');
  app.commandLine.appendSwitch('disable-gpu-compositing');
  app.commandLine.appendSwitch('disable-accelerated-2d-canvas');
  app.commandLine.appendSwitch('disable-accelerated-video-decode');
}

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
    show: false,
    webPreferences: {
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
      preload: path.join(__dirname, 'preload.js'),
    },
  });

  win.loadFile(path.join(ROOT, 'ui', 'index.html'));

  win.once('ready-to-show', () => {
    win.show();
    console.log(`[startup] window-shown ${Date.now() - T_BOOT}ms`);
  });

  // Linux 适配层：字体栈 + 低配模式，放在 ui-overrides/linux.css，用 insertCSS 注入，
  // 这样 page 的 CSP 与 Windows 的 index.html 都不用动。
  win.webContents.on('did-finish-load', () => {
    try {
      const css = fs.readFileSync(path.join(ROOT, 'ui-overrides', 'linux.css'), 'utf8');
      win.webContents.insertCSS(css).catch(() => {});
    } catch (error) {
      console.error('linux.css 注入失败:', error && error.message);
    }

    // 把性能档位挂到 body 上，ui-overrides/linux.css 按档位调模糊与过渡
    win.webContents
      .executeJavaScript(`document.body.dataset.perf = ${JSON.stringify(PERF.tier)}`)
      .catch(() => {});
    console.log(`[startup] perf-tier ${PERF.tier} (source=${PERF.source})`);

    // Linux 专属设置区（性能四档 / 系统信息），以脚本注入方式追加到设置页，
    // 不改 Windows 的 index.html，避免下次同步 UI 时冲突
    try {
      const script = fs.readFileSync(path.join(ROOT, 'ui-overrides', 'linux-settings.js'), 'utf8');
      win.webContents.executeJavaScript(script).catch((error) => console.error('linux-settings 注入失败:', error && error.message));
    } catch (error) {
      console.error('linux-settings.js 读取失败:', error && error.message);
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
  const tReady = Date.now();
  console.log(`[startup] app-ready ${tReady - T_BOOT}ms`);
  const store = await installBridge({
    root: process.env.WINNOTE_DATA_DIR || undefined,
    bundledAppearanceDir: path.join(ROOT, 'appearance'),
  });
  console.log('WinNote data root:', store.root, '| active profile:', store.activeProfile().id);

  registerProtocols(getStore);

  const window = createWindow();

  // Linux 小功能：Ctrl+Alt+W 在任意窗口下方呼出 / 收起备忘录（X11 可用，Wayland 会被拒绝）
  const shortcutOk = globalShortcut.register('Control+Alt+W', () => {
    if (!win || win.isDestroyed()) return;
    if (win.isVisible() && !win.isMinimized()) win.hide();
    else {
      win.show();
      win.focus();
    }
  });
  console.log(`[linux] global-shortcut Ctrl+Alt+W ${shortcutOk ? 'ok' : 'unavailable (Wayland?)'}`);
  window.webContents.once('did-finish-load', () => {
    console.log(`[startup] did-finish-load ${Date.now() - T_BOOT}ms`);
  });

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

  app.on('will-quit', () => globalShortcut.unregisterAll());

  app.on('window-all-closed', () => {
    if (process.env.WINNOTE_SPIKE === '1') return;
    app.quit();
  });
});
