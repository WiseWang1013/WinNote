# Phase 1 报告：壳 + 数据 + 设置 + 多 profile

> 项目：`/home/ww1013/Desktop/WinNote_Linux`
> 源项目 `/home/ww1013/Desktop/WinNote` 全程只读，未修改任何文件；用户真实 `data/` 未触碰。
> 测试数据：Windows 侧提供的 `notes.sample.json` / `settings.sample.json`（脱敏），放在 `test-data/`。

## 完成了什么

### 1. 数据层 `electron/store.js`

- `notes.json`：裸数组或 `{ notes: [...] }` 两种形状都能读；缺字段补 `[] / false / null`，**未知字段原样保留**
- `settings.json`：扁平 schema（`theme / themeId / accent / radiusStyle / animations / topSafeInset / ocrLanguage / folders / lockSalt / lockHash`），写回时补齐完整字段、保留未知字段；读取时派生出前端要的 `settings.appearance` 与 `hasPasscode`（不写回文件，不改 Windows schema）
- `profiles.json`：`{ activeId, profiles: [{ id, name, path }] }`，旧数据文件夹不移动、不删除
- 写文件用「临时文件 + rename」原子替换；遇到损坏 JSON 先备份成 `*.broken-<时间戳>`，不静默覆盖
- BOM 容错（Windows 侧导出的 JSON 带 BOM）

### 2. 桥接 `electron/bridge.js`

命令名与 Windows 版完全一致，前端 `call('xxx')` 一个字没改。Phase 1 真正接通：

`load` / `saveNotes` / `saveAppearance` / `setTheme` / `saveFolders` / `listCustomThemes` /
`switchProfile` / `createProfile` / `renameProfile` / `chooseDataFolder` / `openDataFolder` /
`openAppearanceFolder` / `startupFile` / `setChrome`

其余命令（导入导出、OCR、语音、录音、锁定）先返回 `null`，不打断前端。

### 3. 本地协议 `electron/protocols.js`

按当前 profile 动态解析：`media.local → <数据文件夹>/images`、`files.local → <数据文件夹>/files`、
`appearance.local → <数据文件夹>/appearance`，找不到再落到仓库 `appearance/`（随包主题）。

### 4. 壳 `electron/main.js`

- 单实例锁（第二个实例只聚焦已有窗口）
- 原生窗口框（先保证能拖动，自定义标题栏留给后续阶段）
- **关闭前 flush**：拦 `close` 事件 → 让渲染进程执行 `window.__flushSave()` → 最多等 2 秒 → 再真正关闭
- `ui-overrides/linux.css` 通过 `insertCSS` 注入，不改 `index.html`、不动 CSP
- 低配模式自动检测：`gpu_compositing / rasterization` 为 `disabled_software` 时给 `body` 挂 `data-perf="low"`，关掉 backdrop-filter 与过渡

### 5. 字体

`ui-overrides/linux.css` 覆盖为 `"Noto Sans CJK SC", "Noto Sans SC", "Source Han Sans SC", …`，
等宽用 `"Noto Sans Mono", "DejaVu Sans Mono"`。Windows 的 `styles.css` / `themes.js` 一行未改。

## 怎么验证的

`bash test/run-phase1.sh`，两轮真实启动 Electron，共 19 项断言全过。

第一轮（`test/phase1-run1.js`）：
1. `load` 读到 2 条示例笔记
2. `folders` 4 个分组正常
3. settings 的扁平字段正确映射成 `appearance.themeId`
4. 编辑标题后进入脏状态
5. **不点保存直接关窗**，标题写入 `notes.json`
6. 字段没丢（`tags / images / files / locked` 仍在）

第二轮（`test/phase1-run2.js`）：
7. 重启后读到上一轮 flush 的标题
8. 笔记条数仍是 2
9. `settings.json` 里刻意塞的未知字段 `webviewZoom` 仍然保留
10. 新建 profile 名称正确
11. 新 profile 是空数据
12. profiles 列表出现新条目
13. 改名生效
14. 切回默认 profile
15. 切回后笔记原样回来
16. `saveAppearance` 写入 settings.json（themeId/accent/animations/topSafeInset）
17. `saveAppearance` 没覆盖未知字段
18. `folders` 等其它字段仍在
19. `profiles.json` 记录 2 个数据文件夹

测试结束后磁盘状态：`/tmp/winnote-p1/{profiles.json, data/{notes.json, settings.json, images/, files/, appearance/}, profiles/<id>/}`。

截图：`docs/phase1/01-loaded-samples.png`、`02-settings-data.png`。

## 还缺什么（下一步）

- 导入导出 / 附件 / 录音 / OCR / 语音 / 密码锁定仍是占位命令 —— 按计划 Phase 3–5
- 窗口仍是系统原生框，`WindowChrome` 那套圆角与深色标题栏未复刻
- 自定义主题的导入 / 删除 / 批量导入还没接（Phase 2）
- 低配模式现在只有「自动」一档，设置页的「高性能 / 自动 / 低配」三档留到 Phase 2

## 下一阶段建议

Phase 2：主题与设置页 —— `themes.js` 加载、31 套主题持久化、圆角/主题色/深浅/动画、
设置页完整可用、主题导入删除、低配三档开关。
