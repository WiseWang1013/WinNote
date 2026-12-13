'use strict';

const params = new URLSearchParams(location.search);
const noteId = params.get('noteId') || '';
const title = document.getElementById('detachedTitle');
const body = document.getElementById('detachedBody');
const status = document.getElementById('detachedStatus');
const returnButton = document.getElementById('detachedReturn');
const closeButton = document.getElementById('detachedClose');

let note = null;
let dirty = false;
let saveTimer = null;
let callId = 0;
const pending = new Map();

const accentColors = {
  blue: '#2f8dff',
  purple: '#8b5cf6',
  pink: '#ec4899',
  red: '#ef4444',
  orange: '#f59e0b',
  green: '#22a06b',
  teal: '#14b8a6',
  gray: '#64748b',
};

function call(cmd, payload = {}) {
  return new Promise((resolve, reject) => {
    const id = ++callId;
    const timer = setTimeout(() => {
      pending.delete(id);
      reject(new Error('操作超时'));
    }, 30000);
    pending.set(id, { resolve, reject, timer });
    window.chrome.webview.postMessage({ id, cmd, payload });
  });
}

window.chrome?.webview?.addEventListener('message', (event) => {
  const message = event.data || {};
  if (message.event === 'noteChanged' && message.note?.id === noteId) {
    if (!dirty) applyNote(message.note);
    return;
  }
  const waiter = pending.get(message.id);
  if (!waiter) return;
  pending.delete(message.id);
  clearTimeout(waiter.timer);
  if (message.ok) waiter.resolve(message.data);
  else waiter.reject(new Error(message.error || '操作失败'));
});

function applyAppearance(data) {
  const theme = data?.theme || 'light';
  const style = data?.style || 'flat';
  const accent = data?.accent || 'blue';
  document.body.dataset.theme = theme;
  document.body.dataset.style = style;
  document.body.dataset.radius = data?.radiusStyle || 'squircle';
  document.documentElement.style.setProperty('--accent', accentColors[accent] || accentColors.blue);
  document.documentElement.style.setProperty('--accent-soft', (accentColors[accent] || accentColors.blue) + '22');
}

function applyNote(value) {
  note = value;
  title.value = value.title || '';
  body.innerHTML = value.html || '';
  dirty = false;
  status.textContent = '已保存';
  document.title = value.title || 'WinNote 便签';
}

function currentNote() {
  return {
    ...(note || {}),
    id: noteId,
    title: title.value,
    html: body.innerHTML,
    text: body.innerText,
  };
}

function scheduleSave() {
  dirty = true;
  status.textContent = '编辑中…';
  if (saveTimer) clearTimeout(saveTimer);
  saveTimer = setTimeout(() => {
    saveTimer = null;
    save();
  }, 450);
}

async function save() {
  if (!dirty) return true;
  dirty = false;
  status.textContent = '保存中…';
  try {
    const result = await call('saveDetachedNote', currentNote());
    if (result?.note) note = result.note;
    status.textContent = '已保存';
    return true;
  } catch (error) {
    dirty = true;
    status.textContent = '未保存';
    return false;
  }
}

title.addEventListener('input', scheduleSave);
body.addEventListener('input', scheduleSave);

document.querySelectorAll('[data-command]').forEach((button) => {
  button.addEventListener('mousedown', (event) => event.preventDefault());
  button.addEventListener('click', () => {
    const command = button.dataset.command;
    if (!command) return;
    if (command === 'formatBlock') {
      document.execCommand('formatBlock', false, button.dataset.value || 'blockquote');
    } else {
      document.execCommand(command, false, null);
    }
    body.focus();
    scheduleSave();
  });
});

returnButton.addEventListener('click', async () => {
  await save();
  try {
    await call('returnToMain');
  } catch {
    // 窗口关闭由 C# 处理
  }
});

closeButton.addEventListener('click', async () => {
  await save();
  try {
    await call('closeDetached');
  } catch {
    window.close();
  }
});

document.getElementById('detachedSync')?.addEventListener('click', async () => {
  await save();
  try {
    await call('openSync');
  } catch {
    // 主窗口不在时忽略
  }
});

window.addEventListener('keydown', (event) => {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's') {
    event.preventDefault();
    save();
  }
});

(async () => {
  if (!window.chrome?.webview) {
    body.textContent = '请通过 WinNote 打开独立便签。';
    return;
  }
  try {
    const data = await call('getNote');
    applyAppearance(data);
    applyNote(data.note);
    body.focus();
  } catch (error) {
    body.textContent = '加载失败：' + error.message;
  }
})();
