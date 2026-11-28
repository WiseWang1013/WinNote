'use strict';

/* Phase 1 桥接：命令名与 Windows 版 C# 保持一致，前端 call('xxx') 不需要改。
 * 已实现：load / saveNotes / saveAppearance / setTheme / saveFolders / listCustomThemes
 *         switchProfile / createProfile / renameProfile / chooseDataFolder / openDataFolder
 * 其余命令（语音 / OCR / 导入导出 / 锁定）在后续阶段实现，现在返回空对象，不打断前端。
 */

const { ipcMain, dialog, shell, BrowserWindow } = require('electron');
const path = require('path');
const fs = require('fs');

const { DataStore } = require('./store');

let store = null;

function activeDir() {
  return store.activeProfile().path;
}

function register(sender, id, fn) {
  Promise.resolve()
    .then(fn)
    .then((data) => sender.send('winNote:reply', { id, ok: true, data: data === undefined ? {} : data }))
    .catch((error) => sender.send('winNote:reply', { id, ok: false, error: String((error && error.message) || error) }));
}

const handlers = {
  load: (payload, event) => store.load(),

  saveNotes: (payload) => store.writeNotes(activeDir(), payload).then((list) => ({ saved: list.length })),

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
  pickImage: () => null,
  pickFile: () => null,
  importFile: () => null,
  importPath: () => null,
  importData: () => null,
  saveImage: () => null,
  exportText: () => null,
  exportPdf: () => null,
  exportMarkdown: () => null,
  exportHtml: () => null,
  exportDocx: () => null,
  ocr: () => null,
  voiceStart: () => null,
  voiceStop: () => null,
  startRecording: () => null,
  stopRecording: () => null,
  lockNote: () => null,
  unlockNote: () => null,
  setPasscode: () => null,
  importTheme: () => null,
  importThemeLibrary: () => null,
  deleteTheme: () => null,
  openFile: () => null,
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
