'use strict';

/* Phase 2 验证 · 第一轮：设置页 Linux 区、四档切换、主题导入/删除 */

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

    // 1. 设置页导航出现 Linux 区
    const navInfo = await win.webContents.executeJavaScript(`(() => {
      openSettingsPage('appearance');
      return {
        navItems: Array.from(document.querySelectorAll('#settingsNav [data-settings-section]')).map(b => b.dataset.settingsSection),
        hasSection: !!document.getElementById('secLinux'),
        hasOptions: document.querySelectorAll('#linuxPerfOptions [data-perf-mode]').length,
        current: (document.getElementById('linuxPerfCurrent') || {}).textContent,
      };
    })()`);
    check('设置页出现 Linux 区', navInfo.navItems.includes('linux') && navInfo.hasSection, navInfo.navItems);
    check('四档选项齐全', navInfo.hasOptions === 4, navInfo.hasOptions);

    // 2. 切到「均衡」
    const balanced = await win.webContents.executeJavaScript(`(async () => {
      document.querySelector('[data-perf-mode="balanced"]').click();
      await new Promise(r => setTimeout(r, 800));
      const state = await call('getLinuxSettings');
      return { perf: document.body.dataset.perf, mode: state.perfMode, effective: state.effective, source: state.source };
    })()`);
    check('切到均衡后 body 档位正确', balanced.perf === 'balanced' && balanced.mode === 'balanced' && balanced.effective === 'balanced', balanced);

    // 3. 切到「低配」
    const low = await win.webContents.executeJavaScript(`(async () => {
      document.querySelector('[data-perf-mode="low"]').click();
      await new Promise(r => setTimeout(r, 800));
      const state = await call('getLinuxSettings');
      return { perf: document.body.dataset.perf, mode: state.perfMode, effective: state.effective };
    })()`);
    check('切到低配后 body 档位正确', low.perf === 'low' && low.mode === 'low' && low.effective === 'low', low);

    // 4. 配置文件落盘（Linux 自己的文件，不写 Windows settings.json）
    const linuxFile = path.join(ROOT, 'linux-settings.json');
    const onDisk = await win.webContents.executeJavaScript("call('getLinuxSettings')").catch(() => null);
    let raw = null;
    try {
      raw = JSON.parse(fs.readFileSync(linuxFile, 'utf8'));
    } catch {}
    check('linux-settings.json 记录档位', !!raw && raw.perfMode === 'low', raw && raw.perfMode);
    check('没有污染 Windows settings.json', (() => {
      try {
        const s = JSON.parse(fs.readFileSync(path.join(ROOT, 'data', 'settings.json'), 'utf8'));
        return s.perfMode === undefined && s.linuxPerf === undefined;
      } catch { return false; }
    })(), 'settings.json 无 perfMode 字段');
    check('getLinuxSettings 返回结构完整', !!(onDisk && onDisk.modes && onDisk.auto && onDisk.cores), onDisk && Object.keys(onDisk));

    // 5. 主题导入模拟：往 profile appearance 放一个 .js，再 listCustomThemes
    const importTest = await win.webContents.executeJavaScript(`(async () => {
      const before = (await call('listCustomThemes')).files.length;
      return { before };
    })()`);
    const themeDir = path.join(ROOT, 'data', 'appearance');
    fs.mkdirSync(themeDir, { recursive: true });
    fs.writeFileSync(
      path.join(themeDir, 'zz-import-test.js'),
      "WinNote.registerTheme({id:'zz-import-test',name:'导入测试',subtitle:'Import Test',light:{bg:'#fff',panel:'#fff',panel2:'#eee',text:'#111',text2:'#555',text3:'#888',line:'#ddd',lineStrong:'#ccc',hover:'#eee',active:'#ddd',danger:'#e00',dangerSoft:'#fee',searchBg:'#f5f5f5',cardLine:'#eee',cardShadow:'none',cardShadowHover:'none',shadowLg:'none',toolbarShadow:'none',scrollThumb:'#ccc',appBg:'#fff'},dark:{bg:'#111',panel:'#222',panel2:'#1a1a1a',text:'#eee',text2:'#aaa',text3:'#888',line:'#333',lineStrong:'#444',hover:'#333',active:'#444',danger:'#f66',dangerSoft:'#500',searchBg:'#222',cardLine:'#333',cardShadow:'none',cardShadowHover:'none',shadowLg:'none',toolbarShadow:'none',scrollThumb:'#555',appBg:'#111'}});"
    );
    const imported = await win.webContents.executeJavaScript(`(async () => {
      const files = (await call('listCustomThemes')).files;
      return { files: files.length, hasNew: files.includes('zz-import-test.js') };
    })()`);
    check('导入主题后列表出现新文件', imported.hasNew === true, imported);
    check('主题文件数 +1', imported.files === importTest.before + 1, { before: importTest.before, after: imported.files });

    // 6. 删除刚导入的主题
    const deleted = await win.webContents.executeJavaScript(`(async () => {
      const out = await call('deleteTheme', { file: 'zz-import-test.js' });
      return { files: out.files.length, stillThere: out.files.includes('zz-import-test.js') };
    })()`);
    check('删除主题恢复到 31 套', deleted.files === 31 && deleted.stillThere === false, deleted);
    check('源仓库主题未被删', fs.existsSync(path.join(__dirname, '..', 'appearance', 'acrylic.js')), true);

    // 7. 35 张主题卡片
    const cards = await win.webContents.executeJavaScript(`(() => {
      renderSettingsPage();
      return { cards: document.querySelectorAll('#themeGrid .theme-card').length, sections: Array.from(document.querySelectorAll('#settingsScroll .settings-section')).map(s => s.dataset.settingsSection) };
    })()`);
    check('35 张主题卡片', cards.cards === 35, cards.cards);
    check('设置页七个区块 + Linux 区', cards.sections.length >= 8, cards.sections);

    return { ok: checks.every((c) => c.pass), checks, perfFile: raw };
  },
};
