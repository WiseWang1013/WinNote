'use strict';

/* Linux 专属设置区（注入到设置页）
 * 目的：把「性能四档 / 系统信息」放进设置页，同时不修改 Windows 的 index.html，
 * 这样 Windows 侧 UI 再更新时不会冲突。
 *
 * 运行方式：main.js 在 did-finish-load 后 executeJavaScript 本文件内容。
 */

(function () {
  if (window.__winnoteLinuxSettingsInstalled) return;
  window.__winnoteLinuxSettingsInstalled = true;

  const bridge = window.__winNoteBridge;
  if (!bridge) return;

  let seq = 900000;
  const pending = new Map();
  bridge.onMessage((event) => {
    const message = event && event.data;
    if (!message || !pending.has(message.id)) return;
    const entry = pending.get(message.id);
    pending.delete(message.id);
    if (message.ok) entry.resolve(message.data);
    else entry.reject(new Error(message.error || '调用失败'));
  });

  function rpc(cmd, payload) {
    return new Promise((resolve, reject) => {
      const id = ++seq;
      pending.set(id, { resolve, reject });
      bridge.postMessage({ id, cmd, payload });
    });
  }

  const MODES = [
    { id: 'auto', label: '自动', desc: '按 GPU / 核数 / 内存自动选' },
    { id: 'high', label: '高性能', desc: '保留全部模糊与动画' },
    { id: 'balanced', label: '均衡', desc: '模糊降到 10px，过渡更短' },
    { id: 'low', label: '低配', desc: '关闭模糊与动画，最省 CPU' },
  ];

  const SECTION_ID = 'linux';
  const SECTION_DOM_ID = 'secLinux';

  function buildNavButton() {
    const nav = document.getElementById('settingsNav');
    if (!nav || nav.querySelector(`[data-settings-section="${SECTION_ID}"]`)) return;
    const button = document.createElement('button');
    button.type = 'button';
    button.dataset.settingsSection = SECTION_ID;
    button.innerHTML = '<svg class="icon"><use href="#i-settings"/></svg><span>Linux</span>';
    const about = nav.querySelector('[data-settings-section="about"]');
    nav.insertBefore(button, about || null);
  }

  function buildSection() {
    const scroll = document.getElementById('settingsScroll');
    if (!scroll || document.getElementById(SECTION_DOM_ID)) return;
    const section = document.createElement('section');
    section.className = 'settings-section';
    section.dataset.settingsSection = SECTION_ID;
    section.id = SECTION_DOM_ID;
    section.innerHTML = `
      <div class="settings-section-title">
        <h2>Linux 性能</h2>
        <p>按机器能力选择渲染档位，设置会保存在本机，重启后继续生效</p>
      </div>
      <div class="setting-card">
        <div class="setting-card-head">
          <div><h3>性能档位</h3><p>低配会关闭玻璃模糊与过渡动画；GPU 相关开关在下次启动时完全生效。</p></div>
          <b id="linuxPerfCurrent">自动</b>
        </div>
        <div class="linux-perf-options" id="linuxPerfOptions">
          ${MODES.map(
            (mode) => `<button class="linux-perf-option" type="button" data-perf-mode="${mode.id}"><strong>${mode.label}</strong><span>${mode.desc}</span></button>`
          ).join('')}
        </div>
        <p class="setting-note" id="linuxPerfNote">正在读取系统信息…</p>
      </div>
      <div class="setting-card">
        <h3>系统信息</h3>
        <p class="setting-note" id="linuxSystemInfo">-</p>
      </div>
    `;
    scroll.appendChild(section);

    section.addEventListener('click', async (event) => {
      const button = event.target.closest('[data-perf-mode]');
      if (!button) return;
      const mode = button.dataset.perfMode;
      try {
        const result = await rpc('setPerfMode', { mode });
        applyTier(result.effective);
        await refresh();
        if (typeof window.toast === 'function') {
          window.toast(`性能档位已切换为「${MODES.find((m) => m.id === mode).label}」${mode === 'low' || result.effective === 'low' ? '，GPU 开关重启后完全生效' : ''}`, 'info');
        }
      } catch (error) {
        if (typeof window.toast === 'function') window.toast('切换失败：' + error.message, 'error');
      }
    });
  }

  function applyTier(tier) {
    document.body.dataset.perf = tier;
  }

  function paint(state) {
    const current = document.getElementById('linuxPerfCurrent');
    const label = (MODES.find((m) => m.id === state.perfMode) || MODES[0]).label;
    if (current) current.textContent = state.perfMode === 'auto' ? `自动（实际 ${'high' === state.effective ? '高性能' : state.effective === 'balanced' ? '均衡' : '低配'}）` : label;

    document.querySelectorAll('#linuxPerfOptions [data-perf-mode]').forEach((button) => {
      button.classList.toggle('active', button.dataset.perfMode === state.perfMode);
      button.setAttribute('aria-pressed', String(button.dataset.perfMode === state.perfMode));
    });

    const note = document.getElementById('linuxPerfNote');
    if (note) {
      const parts = [`生效档位：${state.effective}（来源：${state.source === 'env' ? 'WINNOTE_PERF 环境变量' : state.source === 'setting' ? '本机设置' : '自动检测'}）`];
      if (state.env) parts.push('环境变量覆盖已开启，设置页选择会被忽略');
      if (state.auto) parts.push(`自动检测建议：${state.auto.tier}（${state.auto.reason}）`);
      note.textContent = parts.join(' · ');
    }

    const info = document.getElementById('linuxSystemInfo');
    if (info) {
      info.textContent = `平台 ${state.platform} · ${state.cores} 核 · ${state.memGB} GB 内存 · GPU 设备 ${state.gpuDevice ? '有' : '无'} · 打包 ${window.__WINNOTE_PACKAGED__ ? '是' : '否'}`;
    }
  }

  async function refresh() {
    try {
      const state = await rpc('getLinuxSettings');
      paint(state);
      applyTier(state.effective);
    } catch (error) {
      const note = document.getElementById('linuxPerfNote');
      if (note) note.textContent = '读取性能设置失败：' + error.message;
    }
  }

  function install() {
    buildNavButton();
    buildSection();
    const style = document.createElement('style');
    style.textContent = `
      .linux-perf-options { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 10px; margin: 14px 0 10px; }
      .linux-perf-option { display: flex; flex-direction: column; align-items: flex-start; gap: 4px; padding: 12px 14px;
        border: 1px solid var(--line); border-radius: 12px; background: var(--panel-2); color: var(--text);
        text-align: left; cursor: pointer; transition: border-color .15s, background .15s; }
      .linux-perf-option strong { font-size: 13px; font-weight: 600; }
      .linux-perf-option span { font-size: 11px; line-height: 1.45; color: var(--text-3); }
      .linux-perf-option:hover { border-color: var(--line-strong); }
      .linux-perf-option.active { border-color: var(--accent); background: var(--accent-soft); }
      .linux-perf-option.active strong { color: var(--accent); }
      @media (max-width: 900px) { .linux-perf-options { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
    `;
    document.head.appendChild(style);
    refresh();
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', install, { once: true });
  } else {
    install();
  }
})();
