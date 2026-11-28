'use strict';

/* 性能档位：auto / high / balanced / low
 * 判定发生在 app ready 之前，用来决定 Chromium 要不要起 GPU 进程；
 * 判定结果同时写进 body[data-perf]，由 ui-overrides/linux.css 调整模糊与过渡。
 */

const os = require('os');
const fs = require('fs');

const MODES = ['auto', 'high', 'balanced', 'low'];
const LABELS = { auto: '自动', high: '高性能', balanced: '均衡', low: '低配' };

function hasGpuDevice() {
  try {
    return fs.existsSync('/dev/dri/renderD128') || fs.existsSync('/dev/dri/card0');
  } catch {
    return false;
  }
}

function detectTier() {
  const cores = (os.cpus() || []).length || 1;
  const memGB = os.totalmem() / 1024 / 1024 / 1024;
  const gpu = hasGpuDevice();

  if (!gpu || cores <= 2 || memGB < 4) return { tier: 'low', reason: `gpu=${gpu} cores=${cores} mem=${memGB.toFixed(1)}GB` };
  if (cores < 6 || memGB < 8) return { tier: 'balanced', reason: `gpu=${gpu} cores=${cores} mem=${memGB.toFixed(1)}GB` };
  return { tier: 'high', reason: `gpu=${gpu} cores=${cores} mem=${memGB.toFixed(1)}GB` };
}

function envMode() {
  const value = String(process.env.WINNOTE_PERF || '').trim().toLowerCase();
  return MODES.includes(value) && value !== 'auto' ? value : '';
}

/** 返回最终生效的档位：环境变量 > 用户设置（非 auto）> 自动检测 */
function resolveTier(savedMode) {
  const env = envMode();
  if (env) return { tier: env, source: 'env' };
  const mode = MODES.includes(savedMode) ? savedMode : 'auto';
  if (mode !== 'auto') return { tier: mode, source: 'setting' };
  const auto = detectTier();
  return { tier: auto.tier, source: 'auto', reason: auto.reason };
}

function describe() {
  return {
    modes: MODES.map((id) => ({ id, label: LABELS[id] })),
    auto: detectTier(),
    env: envMode(),
    platform: process.platform,
    cores: (os.cpus() || []).length,
    memGB: Math.round((os.totalmem() / 1024 / 1024 / 1024) * 10) / 10,
    gpuDevice: hasGpuDevice(),
  };
}

module.exports = { MODES, LABELS, detectTier, resolveTier, describe, envMode };
