'use strict';

/* 调试：分别测 printToPDF 与录音，定位卡点 */

const fs = require('fs');
const path = require('path');
const { app } = require('electron');

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

module.exports = {
  async runSpike(win) {
    const out = { steps: [] };
    const t = () => new Date().toISOString().slice(11, 23);

    for (let i = 0; i < 100; i++) {
      try { if (await win.webContents.executeJavaScript("document.body.classList.contains('ready')")) break; } catch {}
      await sleep(150);
    }
    out.steps.push([t(), 'ready']);

    // 设置 print 内容
    await win.webContents.executeJavaScript(`(() => {
      const note = state.notes[0];
      dom.printRoot.innerHTML = '<h1>打印测试</h1><div class="print-content"><div>中文内容 待办 test</div></div>';
      return true;
    })()`);
    out.steps.push([t(), 'printRoot filled']);
    await sleep(300);

    try {
      const t0 = Date.now();
      const data = await Promise.race([
        win.webContents.printToPDF({ printBackground: true, pageSize: 'A4' }),
        new Promise((resolve) => setTimeout(() => resolve(null), 20000)),
      ]);
      out.steps.push([t(), 'printToPDF done', Date.now() - t0, data ? data.length : 'timeout']);
      if (data) fs.writeFileSync('/tmp/debug-print.pdf', data);
    } catch (error) {
      out.steps.push([t(), 'printToPDF error', String(error && error.message)]);
    }

    // 录音
    try {
      const t0 = Date.now();
      await win.webContents.executeJavaScript("call('startRecording')");
      out.steps.push([t(), 'recording started', Date.now() - t0]);
      await sleep(1200);
      const t1 = Date.now();
      const picked = await Promise.race([
        win.webContents.executeJavaScript("call('stopRecording')"),
        new Promise((resolve) => setTimeout(() => resolve({ timeout: true }), 15000)),
      ]);
      out.steps.push([t(), 'recording stopped', Date.now() - t1, picked]);
    } catch (error) {
      out.steps.push([t(), 'recording error', String(error && error.message)]);
    }

    out.gpu = app.getGPUFeatureStatus();
    return { ok: true, ...out };
  },
};
