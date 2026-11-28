'use strict';

/* 截取 Linux 设置区（性能四档） */

const fs = require('fs');
const path = require('path');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

module.exports = {
  async runSpike(win) {
    const out = path.join(__dirname, '..', 'docs', 'release');
    fs.mkdirSync(out, { recursive: true });
    for (let i = 0; i < 120; i++) {
      try {
        if (await win.webContents.executeJavaScript("document.body.classList.contains('ready')")) break;
      } catch {}
      await sleep(150);
    }
    await sleep(800);
    await win.webContents.executeJavaScript("openSettingsPage('linux')");
    await sleep(1800);
    const info = await win.webContents.executeJavaScript(`({
      modes: document.querySelectorAll('#linuxPerfOptions [data-perf-mode]').length,
      current: (document.getElementById('linuxPerfCurrent')||{}).textContent,
      note: (document.getElementById('linuxPerfNote')||{}).textContent,
      perf: document.body.dataset.perf,
    })`);
    const shot = await win.webContents.capturePage();
    fs.writeFileSync(path.join(out, '310-linux-perf-settings.png'), shot.toPNG());
    return { ok: true, ...info };
  },
};
