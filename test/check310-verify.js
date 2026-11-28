'use strict';

/* Phase 2 验证 · 第二轮：重启后档位保持 + auto/high 切换 + 环境变量覆盖 */

const fs = require('fs');
const path = require('path');

const ROOT = process.env.WINNOTE_DATA_DIR || '/tmp/winnote-310';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function waitReady(win) {
  for (let i = 0; i < 120; i++) {
    try {
      if (await win.webContents.executeJavaScript("document.body.classList.contains('ready')")) return true;
    } catch {}
    await sleep(150);
  }
  return false;
}

module.exports = {
  async runSpike(win) {
    const checks = [];
    const check = (name, pass, detail) => checks.push({ name, pass: !!pass, detail });

    if (!(await waitReady(win))) return { ok: false, error: '界面未 ready' };
    await sleep(800);

    const boot = await win.webContents.executeJavaScript(`(async () => {
      const s = await call('getLinuxSettings');
      return { perf: document.body.dataset.perf, mode: s.perfMode, effective: s.effective, source: s.source };
    })()`);
    check('重启后沿用上次的档位', boot.mode === 'low' && boot.effective === 'low' && boot.perf === 'low', boot);

    const auto = await win.webContents.executeJavaScript(`(async () => {
      openSettingsPage('appearance');
      document.querySelector('[data-perf-mode="auto"]').click();
      await new Promise(r => setTimeout(r, 800));
      const s = await call('getLinuxSettings');
      return { perf: document.body.dataset.perf, mode: s.perfMode, effective: s.effective, source: s.source, auto: s.auto };
    })()`);
    check('切回自动后按检测结果生效', auto.mode === 'auto' && auto.source === 'auto' && auto.perf === auto.effective, auto);
    check('自动检测给出理由', !!(auto.auto && auto.auto.reason), auto.auto);

    const high = await win.webContents.executeJavaScript(`(async () => {
      document.querySelector('[data-perf-mode="high"]').click();
      await new Promise(r => setTimeout(r, 800));
      const s = await call('getLinuxSettings');
      return { perf: document.body.dataset.perf, mode: s.perfMode, effective: s.effective };
    })()`);
    check('切到高性能', high.mode === 'high' && high.perf === 'high', high);

    let raw = null;
    try {
      raw = JSON.parse(fs.readFileSync(path.join(ROOT, 'linux-settings.json'), 'utf8'));
    } catch {}
    check('高性能写回配置文件', !!raw && raw.perfMode === 'high', raw && raw.perfMode);

    // 环境变量覆盖：由 launcher 侧用 WINNOTE_PERF=balanced 启动时这里会读到 source=env
    const env = await win.webContents.executeJavaScript("call('getLinuxSettings')");
    if (process.env.WINNOTE_PERF) {
      check('WINNOTE_PERF 覆盖生效', env.source === 'env' && env.effective === process.env.WINNOTE_PERF, { source: env.source, effective: env.effective, env: process.env.WINNOTE_PERF });
    }

    return { ok: checks.every((c) => c.pass), checks, file: raw };
  },
};
