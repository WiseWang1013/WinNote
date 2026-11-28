'use strict';

/* 定位 printToPDF：先在独立隐藏窗口上试，再用主窗口试 */

const fs = require('fs');
const { BrowserWindow, app } = require('electron');

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

module.exports = {
  async runSpike(win) {
    const steps = [];
    const t = () => new Date().toISOString().slice(11, 23);

    // 1) 独立隐藏窗口 + data URL
    try {
      const test = new BrowserWindow({ show: false, width: 800, height: 600, webPreferences: { sandbox: true } });
      await test.loadURL('data:text/html;charset=utf-8,' + encodeURIComponent('<html><body><h1>中文打印测试</h1><p>hello</p></body></html>'));
      await sleep(500);
      const t0 = Date.now();
      const data = await Promise.race([
        test.webContents.printToPDF({ printBackground: true, pageSize: 'A4' }),
        new Promise((r) => setTimeout(() => r(null), 15000)),
      ]);
      steps.push([t(), 'hidden-window print', Date.now() - t0, data ? data.length : 'timeout']);
      if (data) fs.writeFileSync('/tmp/debug-hidden.pdf', data);
      test.destroy();
    } catch (error) {
      steps.push([t(), 'hidden-window error', String(error && error.message)]);
    }

    // 2) 主窗口
    try {
      const t0 = Date.now();
      const data = await Promise.race([
        win.webContents.printToPDF({ printBackground: true, pageSize: 'A4' }),
        new Promise((r) => setTimeout(() => r(null), 15000)),
      ]);
      steps.push([t(), 'main-window print', Date.now() - t0, data ? data.length : 'timeout']);
      if (data) fs.writeFileSync('/tmp/debug-main.pdf', data);
    } catch (error) {
      steps.push([t(), 'main-window error', String(error && error.message)]);
    }

    steps.push([t(), 'versions', process.versions.electron, process.versions.chrome, app.getPath('temp')]);
    return { ok: true, steps };
  },
};
