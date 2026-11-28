'use strict';

/* Phase 1 数据层：notes.json / settings.json / profiles.json。
 * 契约（与 Windows 3.0.0 一致）：
 *   - data/ 下放 notes.json、settings.json、images/、files/、appearance/
 *   - notes.json 是笔记数组；旧数据缺字段按 [] / false / null 补齐，未知字段原样保留
 *   - settings.json 是扁平结构（theme / themeId / accent / radiusStyle / animations /
 *     topSafeInset / ocrLanguage / folders / lockSalt / lockHash），未知字段同样保留
 *   - profiles.json 记录 activeId 与每个数据文件夹的 path，旧文件夹不移动、不删除
 */

const fs = require('fs');
const fsp = fs.promises;
const os = require('os');
const path = require('path');

const DEFAULT_ROOT = path.join(
  process.env.WINNOTE_DATA_DIR || path.join(os.homedir(), '.local', 'share', 'WinNote')
);

const NOTE_DEFAULTS = {
  title: '',
  html: '',
  text: '',
  color: 'default',
  category: null,
  pinned: false,
  deleted: false,
  deletedAt: null,
  archived: false,
  archivedAt: null,
  images: [],
  tags: [],
  files: [],
  locked: false,
  lockedPayload: null,
};

const SETTINGS_DEFAULTS = {
  theme: 'light',
  themeId: 'flat',
  accent: 'blue',
  radiusStyle: 'squircle',
  animations: true,
  topSafeInset: 0,
  ocrLanguage: 'zh-Hans-CN',
  folders: [],
  lockSalt: null,
  lockHash: null,
};

function isPlainObject(value) {
  return !!value && typeof value === 'object' && !Array.isArray(value);
}

function isoNow() {
  return new Date().toISOString();
}

async function readJson(file, fallback) {
  try {
    const raw = (await fsp.readFile(file, 'utf8')).replace(/^\uFEFF/, '');
    if (!raw.trim()) return fallback;
    return JSON.parse(raw);
  } catch (error) {
    if (error.code === 'ENOENT') return fallback;
    // 坏文件不要静默覆盖用户数据：备份后返回 fallback
    try {
      await fsp.rename(file, `${file}.broken-${Date.now()}`);
    } catch {
      /* ignore */
    }
    return fallback;
  }
}

async function writeJsonAtomic(file, value) {
  await fsp.mkdir(path.dirname(file), { recursive: true });
  const tmp = `${file}.tmp-${process.pid}-${Date.now()}`;
  const body = JSON.stringify(value, null, 2) + '\n';
  await fsp.writeFile(tmp, body, 'utf8');
  await fsp.rename(tmp, file);
}

function normalizeNote(raw) {
  const note = isPlainObject(raw) ? { ...raw } : {};
  for (const [key, fallback] of Object.entries(NOTE_DEFAULTS)) {
    if (note[key] === undefined) note[key] = Array.isArray(fallback) ? [] : fallback;
  }
  if (!Array.isArray(note.images)) note.images = [];
  if (!Array.isArray(note.tags)) note.tags = [];
  if (!Array.isArray(note.files)) note.files = [];
  if (typeof note.id !== 'string' || !note.id) note.id = 'n' + Date.now().toString(36) + Math.random().toString(36).slice(2, 7);
  if (typeof note.createdAt !== 'string') note.createdAt = isoNow();
  if (typeof note.updatedAt !== 'string') note.updatedAt = note.createdAt;
  return note;
}

/** 兼容两种形状：裸数组，或 { notes: [...] }。 */
function notesFromRaw(raw) {
  const list = Array.isArray(raw) ? raw : isPlainObject(raw) && Array.isArray(raw.notes) ? raw.notes : [];
  return list.map(normalizeNote);
}

function settingsFromRaw(raw) {
  const source = isPlainObject(raw) ? { ...raw } : {};
  const settings = { ...source };
  for (const [key, fallback] of Object.entries(SETTINGS_DEFAULTS)) {
    if (settings[key] === undefined) settings[key] = Array.isArray(fallback) ? [] : fallback;
  }
  if (!Array.isArray(settings.folders)) settings.folders = [];

  // 前端要 settings.appearance；Windows 存的是扁平字段，这里按需派生，不写回文件
  const flat = {
    mode: settings.theme === 'dark' ? 'dark' : 'light',
    themeId: settings.themeId || 'flat',
    accent: settings.accent || 'blue',
    radiusStyle: settings.radiusStyle || 'squircle',
    animations: settings.animations !== false,
    topSafeInset: Math.max(0, Math.min(80, Number(settings.topSafeInset) || 0)),
  };
  settings.appearance = Object.assign(flat, isPlainObject(source.appearance) ? source.appearance : {});
  settings.hasPasscode = !!settings.lockHash;

  // OCR 语言下拉框用（Windows 端由 OcrService 提供，这里给等价列表）
  settings.ocrLanguages = [
    { tag: 'zh-Hans-CN', name: '简体中文 + 英语' },
    { tag: 'en-US', name: '英语' },
  ];
  if (!['zh-Hans-CN', 'en-US'].includes(settings.ocrLanguage)) settings.ocrLanguage = 'zh-Hans-CN';

  return settings;
}

class DataStore {
  constructor(options = {}) {
    this.root = options.root || DEFAULT_ROOT;
    this.bundledAppearanceDir = options.bundledAppearanceDir || path.join(__dirname, '..', 'appearance');
    this.profilesFile = path.join(this.root, 'profiles.json');
    this.linuxSettingsFile = path.join(this.root, 'linux-settings.json');
    this.profiles = null;
    this.activeId = 'default';
    this._writeQueue = Promise.resolve();
  }

  defaultProfile() {
    return { id: 'default', name: '默认数据', path: path.join(this.root, 'data') };
  }

  async init() {
    await fsp.mkdir(this.root, { recursive: true });
    const raw = await readJson(this.profilesFile, null);
    const list = isPlainObject(raw) && Array.isArray(raw.profiles) ? raw.profiles : [];
    const cleaned = list
      .filter((item) => isPlainObject(item) && typeof item.path === 'string' && item.path.trim())
      .map((item) => ({
        id: String(item.id || path.basename(item.path)),
        name: String(item.name || path.basename(item.path)),
        path: item.path,
      }));

    if (!cleaned.length) cleaned.push(this.defaultProfile());

    this.profiles = cleaned;
    this.activeId = cleaned.some((p) => p.id === raw?.activeId) ? raw.activeId : cleaned[0].id;

    for (const profile of cleaned) {
      await fsp.mkdir(profile.path, { recursive: true });
      await fsp.mkdir(path.join(profile.path, 'images'), { recursive: true });
      await fsp.mkdir(path.join(profile.path, 'files'), { recursive: true });
      await fsp.mkdir(path.join(profile.path, 'appearance'), { recursive: true });
    }

    await this.saveProfilesFile();
    return this;
  }

  async saveProfilesFile() {
    await writeJsonAtomic(this.profilesFile, { activeId: this.activeId, profiles: this.profiles });
  }

  activeProfile() {
    return this.profiles.find((p) => p.id === this.activeId) || this.profiles[0] || this.defaultProfile();
  }

  profilePayload() {
    const active = this.activeProfile();
    return { id: active.id, name: active.name, path: active.path, profiles: this.profiles.map((p) => ({ ...p })) };
  }

  notesFile(dir) {
    return path.join(dir, 'notes.json');
  }

  settingsFile(dir) {
    return path.join(dir, 'settings.json');
  }

  async readNotes(dir) {
    return notesFromRaw(await readJson(this.notesFile(dir), []));
  }

  async writeNotes(dir, notes) {
    const list = (Array.isArray(notes) ? notes : []).map(normalizeNote);
    await writeJsonAtomic(this.notesFile(dir), list);
    return list;
  }

  /** Linux 自己的配置（不进 Windows 的 settings.json，避免污染 schema） */
  async readLinuxSettings() {
    const raw = await readJson(this.linuxSettingsFile, {});
    return {
      perfMode: ['auto', 'high', 'balanced', 'low'].includes(raw && raw.perfMode) ? raw.perfMode : 'auto',
      ...(isPlainObject(raw) ? { unknown: Object.fromEntries(Object.entries(raw).filter(([k]) => k !== 'perfMode')) } : {}),
    };
  }

  async writeLinuxSettings(patch) {
    const current = await readJson(this.linuxSettingsFile, {});
    const merged = isPlainObject(current) ? { ...current } : {};
    if (patch && patch.perfMode !== undefined) {
      if (!['auto', 'high', 'balanced', 'low'].includes(patch.perfMode)) throw new Error('无效的性能档位：' + patch.perfMode);
      merged.perfMode = patch.perfMode;
    }
    await writeJsonAtomic(this.linuxSettingsFile, merged);
    return this.readLinuxSettings();
  }

  async readSettings(dir) {
    return settingsFromRaw(await readJson(this.settingsFile(dir), {}));
  }

  /** 只接受已知的扁平字段，其余（含未知字段）原样保留。 */
  async patchSettings(dir, patch) {
    const current = await readJson(this.settingsFile(dir), {});
    const allowed = ['theme', 'themeId', 'accent', 'radiusStyle', 'animations', 'topSafeInset', 'ocrLanguage', 'folders', 'lockSalt', 'lockHash'];

    // 以完整 schema 为底：旧文件缺的字段补默认值，未知字段仍然保留
    const merged = settingsFromRaw(current);
    delete merged.appearance;
    delete merged.hasPasscode;

    for (const key of allowed) {
      if (patch && patch[key] !== undefined) merged[key] = patch[key];
    }
    await writeJsonAtomic(this.settingsFile(dir), merged);
    return settingsFromRaw(merged);
  }

  async listThemeFiles(dir) {
    const names = [];
    for (const base of [dir ? path.join(dir, 'appearance') : null, this.bundledAppearanceDir]) {
      if (!base) continue;
      let entries = [];
      try {
        entries = await fsp.readdir(base);
      } catch {
        continue;
      }
      for (const name of entries) {
        if (!name.endsWith('.js')) continue;
        if (!names.includes(name)) names.push(name);
      }
    }
    return names.sort();
  }

  resolveAppearanceFile(dir, name) {
    const safe = path.basename(String(name || ''));
    if (!safe || !safe.endsWith('.js')) return null;
    const candidates = [dir ? path.join(dir, 'appearance', safe) : null, path.join(this.bundledAppearanceDir, safe)].filter(Boolean);
    for (const file of candidates) {
      try {
        if (fs.statSync(file).isFile()) return file;
      } catch {
        /* next */
      }
    }
    return null;
  }

  /** 组装前端 load()/switchProfile() 需要的 { notes, settings, profile }。 */
  async bundle(dir) {
    const notes = await this.readNotes(dir);
    const settings = await this.readSettings(dir);
    settings.customThemes = await this.listThemeFiles(dir);
    settings.appearanceDir = path.join(dir, 'appearance');
    return { notes, settings, profile: this.profilePayload() };
  }

  async load() {
    return this.bundle(this.activeProfile().path);
  }

  async switchProfile(id) {
    const target = this.profiles.find((p) => p.id === id);
    if (!target) throw new Error('数据文件夹不存在：' + id);
    this.activeId = target.id;
    await fsp.mkdir(target.path, { recursive: true });
    await this.saveProfilesFile();
    return this.bundle(target.path);
  }

  async createProfile(name) {
    const label = String(name || '').trim();
    if (!label) throw new Error('请填写数据文件夹名称');
    const id = 'p' + Date.now().toString(36);
    const dir = path.join(this.root, 'profiles', id);
    await fsp.mkdir(dir, { recursive: true });
    this.profiles.push({ id, name: label, path: dir });
    this.activeId = id;
    await this.saveProfilesFile();
    const settings = await this.readSettings(dir);
    await this.patchSettings(dir, {
      theme: settings.theme,
      themeId: settings.themeId,
      accent: settings.accent,
      radiusStyle: settings.radiusStyle,
      animations: settings.animations,
      topSafeInset: settings.topSafeInset,
      ocrLanguage: settings.ocrLanguage,
      folders: settings.folders,
    });
    await this.writeNotes(dir, []);
    return this.bundle(dir);
  }

  async renameProfile(id, name) {
    const label = String(name || '').trim();
    if (!label) throw new Error('请填写新名称');
    const profile = this.profiles.find((p) => p.id === id);
    if (!profile) throw new Error('数据文件夹不存在：' + id);
    profile.name = label;
    await this.saveProfilesFile();
    return { profile: this.profilePayload() };
  }

  /** 用任意目录当数据文件夹（chooseDataFolder）。 */
  async useFolder(dir, name) {
    const target = path.resolve(String(dir || ''));
    const stat = await fsp.stat(target).catch(() => null);
    if (!stat || !stat.isDirectory()) throw new Error('不是有效目录：' + target);
    let profile = this.profiles.find((p) => path.resolve(p.path) === target);
    if (!profile) {
      profile = { id: 'p' + Date.now().toString(36), name: String(name || path.basename(target) || '数据文件夹'), path: target };
      this.profiles.push(profile);
    }
    this.activeId = profile.id;
    await fsp.mkdir(path.join(target, 'appearance'), { recursive: true });
    await this.saveProfilesFile();
    return this.bundle(target);
  }
}

module.exports = { DataStore, DEFAULT_ROOT, normalizeNote, settingsFromRaw, notesFromRaw, isPlainObject };
