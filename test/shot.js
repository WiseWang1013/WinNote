'use strict';

/* Phase 1 截图：用脱敏示例数据启动真实数据层，确认界面与字体覆盖生效 */

const fs = require('fs');
const path = require('path');

const ROOT = path.join(__dirname, '..');
const OUT = path.join(ROOT, 'docs', 'phase1');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

module.exports = {
  async runSpike(win) {
    fs.mkdirSync(OUT, { recursive: true });
    for (let i = 0; i < 100; i++) {
      try {
        if (await win.webContents.executeJavaScript("document.body.classList.contains('ready')")) break;
      } catch {}
      await sleep(200);
    }
    await sleep(3000);

    const info = await win.webContents.executeJavaScript(`(() => ({
      notes: state.notes.map(n => n.title),
      font: getComputedStyle(document.body).fontFamily,
      theme: document.body.dataset.style,
      mode: document.body.dataset.theme,
      profile: state.profile.name,
      dataPath: state.profile.path,
      profileCount: (state.profile.profiles || []).length,
    }))()`);

    const shot1 = await win.webContents.capturePage();
    fs.writeFileSync(path.join(OUT, '01-loaded-samples.png'), shot1.toPNG());

    await win.webContents.executeJavaScript("openSettingsPage('data')");
    await sleep(1500);
    const shot2 = await win.webContents.capturePage();
    fs.writeFileSync(path.join(OUT, '02-settings-data.png'), shot2.toPNG());

    return { ok: true, info };
  },
};
