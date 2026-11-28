'use strict';

/* 启动耗时测量：从进程引导到 body.ready，再到首帧。 */

const fs = require('fs');
const path = require('path');

const OUT = path.join(__dirname, '..', 'docs', 'startup');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

module.exports = {
  async runSpike(win) {
    fs.mkdirSync(OUT, { recursive: true });
    const t0 = global.__WINNOTE_T0 || Date.now();
    const startedAt = Date.now();

    let ready = false;
    for (let i = 0; i < 200; i++) {
      try {
        ready = await win.webContents.executeJavaScript("document.body.classList.contains('ready')");
      } catch {
        ready = false;
      }
      if (ready) break;
      await sleep(50);
    }
    const readyMs = Date.now() - t0;

    let metrics = null;
    try {
      metrics = await win.webContents.executeJavaScript(`(() => {
        const nav = performance.getEntriesByType('navigation')[0] || {};
        const paints = performance.getEntriesByType('paint').map(p => ({ name: p.name, t: Math.round(p.startTime) }));
        const res = performance.getEntriesByType('resource').map(r => ({ name: r.name.split('/').pop(), dur: Math.round(r.duration), start: Math.round(r.startTime) }));
        return {
          domContentLoaded: Math.round(nav.domContentLoadedEventEnd || 0),
          loadEvent: Math.round(nav.loadEventEnd || 0),
          paints,
          slowest: res.sort((a, b) => b.dur - a.dur).slice(0, 6),
          resourceCount: res.length,
          scripts: res.filter(r => r.name.endsWith('.js')).length,
        };
      })()`);
    } catch (error) {
      metrics = { error: String(error && error.message) };
    }

    const result = {
      readyMs,
      sinceSpike: Date.now() - startedAt,
      bodyReady: ready,
      metrics,
      gpu: (() => {
        const { app } = require('electron');
        const s = app.getGPUFeatureStatus() || {};
        return { gpu_compositing: s.gpu_compositing, rasterization: s.rasterization };
      })(),
    };

    fs.writeFileSync(path.join(OUT, `run-${Date.now()}.json`), JSON.stringify(result, null, 2));
    return { ok: true, ...result };
  },
};
