'use strict';

/* 拦截 https://media.local / https://files.local / https://appearance.local。
 * Windows 版是 WebView2 的 WebResourceRequested；Electron 这边用 protocol.handle 等价实现。
 * 路径按当前 profile 动态解析：<数据文件夹>/images、<数据文件夹>/files、
 * <数据文件夹>/appearance（自定义主题）→ 仓库 appearance（随包主题）。
 */

const { protocol, net } = require('electron');
const path = require('path');
const fs = require('fs');

const MIME = {
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.html': 'text/html; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg',
  '.gif': 'image/gif',
  '.webp': 'image/webp',
  '.svg': 'image/svg+xml',
  '.mp3': 'audio/mpeg',
  '.wav': 'audio/wav',
  '.ogg': 'audio/ogg',
  '.mp4': 'video/mp4',
  '.webm': 'video/webm',
  '.pdf': 'application/pdf',
  '.txt': 'text/plain; charset=utf-8',
};

function isInside(base, target) {
  const rel = path.relative(base, target);
  return rel === '' || (!rel.startsWith('..') && !path.isAbsolute(rel));
}

function notFound() {
  return new Response('not found', { status: 404 });
}

async function serveFile(file) {
  try {
    const data = await fs.promises.readFile(file);
    return new Response(data, {
      status: 200,
      headers: { 'content-type': MIME[path.extname(file).toLowerCase()] || 'application/octet-stream', 'cache-control': 'no-store' },
    });
  } catch {
    return notFound();
  }
}

async function serveDir(baseDir, url) {
  const rel = decodeURIComponent(url.pathname.replace(/^\/+/, ''));
  const file = path.join(baseDir, rel);
  if (!isInside(baseDir, file)) return new Response('forbidden', { status: 403 });
  return serveFile(file);
}

function registerProtocols(getStore) {
  protocol.handle('https', async (request) => {
    let url;
    try {
      url = new URL(request.url);
    } catch {
      return new Response('bad request', { status: 400 });
    }

    const store = getStore ? getStore() : null;
    const dataDir = store ? store.activeProfile().path : null;

    if (url.hostname === 'appearance.local') {
      const name = decodeURIComponent(url.pathname.replace(/^\/+/, ''));
      if (!store) return notFound();
      const file = store.resolveAppearanceFile(dataDir, name);
      return file ? serveFile(file) : notFound();
    }
    if (url.hostname === 'media.local') {
      return dataDir ? serveDir(path.join(dataDir, 'images'), url) : notFound();
    }
    if (url.hostname === 'files.local') {
      return dataDir ? serveDir(path.join(dataDir, 'files'), url) : notFound();
    }

    return net.fetch(request, { bypassCustomProtocolHandlers: true });
  });
}

module.exports = { registerProtocols };
