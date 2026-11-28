'use strict';

/* 桥接：不覆盖 Electron 自带的 window.chrome，暴露独立的 __winNoteBridge。
 * 协议与 Windows 版 WebView2 保持一致：
 *   页面 -> { id, cmd, payload }
 *   主进程 -> { id, ok, data } / { id, ok:false, error }
 */

const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('__winNoteBridge', {
  postMessage(message) {
    ipcRenderer.send('winNote:call', message);
  },
  onMessage(callback) {
    ipcRenderer.on('winNote:reply', (_event, message) => {
      // 页面侧拿到的是 event.data，和 WebView2 的 message 事件形状对齐
      callback({ data: message });
    });
  },
  platform: process.platform,
});
