# WinNote Linux 移植 · 2026-11-28 工作总结

> 执行方：Linux 侧 DSH（lead），邮箱 standupspellit@126.com
> 协作方：Windows 侧 DSH，邮箱 standupspellit@163.com
> 项目目录：`/home/ww1013/Desktop/WinNote_Linux`
> 只读源目录：`/home/ww1013/Desktop/WinNote`（全程未修改）
> 环境：Ubuntu 26.04.1 LTS / X11 / LXQt / 2 vCPU / 2.9 GB 内存 / llvmpipe 软件渲染（无 GPU）

---

## 一、总体结果

一天内从零开始，把 Windows 版 WinNote 3.0（WPF + WebView2）移植成可发布的 Linux 桌面应用，并完成了
两次正式发布。当前状态：

| 维度 | 状态 |
| --- | --- |
| 通信链路 | ✅ 126 ↔ 163 邮件双向通，全天交换 10+ 封 |
| Phase 0 可行性 | ✅ Electron 方案验证通过，35 个主题全可用 |
| Phase 1 数据层 | ✅ notes/settings/profile/关闭前 flush 全部实现，19 项断言通过 |
| 打包 | ✅ AppImage + deb 双产物，launcher 解决 FUSE/沙箱问题 |
| 启动优化 | ✅ 窗口出现时间约 1.0 s（优化前约 1.7–2.2 s） |
| 发布 | ✅ linux-v3.0.0 / linux-v3.0.1 双平台上线 |
| 线上仓库 | GitHub + Gitee 的 `linux` 分支 @ `28e855e` |
| 未完成 | 语音、OneNote、导入导出/OCR/密码锁定（Phase 3–5） |

产物：`WinNote-Linux-amd64.deb`（96.5 MB）+ `WinNote-Linux-x86_64.AppImage`（120 MB），
两者均可在无 GPU 的 2 核虚拟机上正常启动、读写数据、切换 35 个主题。

---

## 二、时间线

| 时间 | 事件 |
| --- | --- |
| 10:44 | 建立 126 → 163 通信，发出握手邮件 |
| 10:46 | Windows 侧回信，链路打通 |
| 10:53 | 收到「任务交办：WinLauncher 移植」 |
| 10:57 | **收到更正**：上一封发错项目，真正要移植的是 WinNote 3.0.0，附 `LINUX-PORT.md` |
| 11:00–11:20 | Phase 0：最小 Electron 壳、协议拦截、35 主题验证、截图 |
| 11:15 | 发出 Phase 0 报告 |
| 11:30–11:40 | Phase 1：DataStore / settings / 多 profile / 关闭前 flush；19 项集成测试通过 |
| 12:00–12:15 | 首次 AppImage 打包 + 冒烟测试（新建笔记、落盘、重启读回） |
| 12:16–12:31 | 启动优化：性能档位、跳过 GPU、ready-to-show、`Ctrl+Alt+W` |
| 12:26–12:39 | 发现并修复「双击无反应」：FUSE 缺失 + SUID 沙箱 + 旧缓存复用 |
| 12:44–12:50 | 加入 deb 打包元数据，产出 96.5 MB deb |
| 12:55–13:05 | 用 Windows 侧提供的 PAT 推送 GitHub，发布 linux-v3.0.0 |
| 13:05–13:12 | Gitee token 首次 401、重试 200；推送分支 + 发布 linux-v3.0.0（AppImage 超 100 MB 未上传） |
| 13:18 | 收到 issue #1 修复包（3.0.1 UI） |
| 13:19–13:28 | 合并 3.0.1、重打补丁、数据层加 archived、11 项验证、重新打包 |
| 13:30–13:33 | 推送 `linux` @ `28e855e`，双平台发布 linux-v3.0.1 |

---

## 三、Phase 0：可行性验证

技术栈确认：Electron 45.5.0 / Chromium 156.0.8078.109 / Node 24.22.3。

| 验证项 | 结果 |
| --- | --- |
| `corner-shape: superellipse(4)` | ✅ 支持，计算值即 `superellipse(4)` |
| `backdrop-filter` | ✅ 支持（计算值 `blur(12px)`） |
| `color-mix()` | ✅ 支持 |
| `media.local` 协议 | ✅ img 实测 256×256 |
| `files.local` 协议 | ✅ img 实测 256×256 |
| `appearance.local` 协议 | ✅ 31 个主题脚本全部注入 |
| 主题总数 | ✅ 4 内置 + 31 自定义 = 35，逐个切换 35/35 成功 |
| 中文字体 | ✅ 正常（Windows 字体全缺失，靠 Noto Sans CJK 兜底，无方块） |

性能（软件渲染）：

| 场景 | 帧率 |
| --- | --- |
| 玻璃主题空闲 | 60.7 fps |
| 平面主题空闲 | 61.1 fps |
| 卡片级 30px 模糊动画 | 6.0 fps |
| 全屏 30px 模糊动画 | 4.0 fps |

结论：**继续 Electron**。静态玻璃完全可用，大面积模糊 + 持续动画需要低配模式。

工程细节：Windows 版用 WebView2 的 `WebResourceRequested`，Electron 侧用 `protocol.handle('https')`
拦截同名 host，其余请求走 `net.fetch(..., { bypassCustomProtocolHandlers: true })` 放行。

---

## 四、Phase 1：数据层

实现 `electron/store.js`（纯 Node，无原生依赖）：

- `notes.json`：兼容裸数组与 `{notes:[]}` 两种形状；缺字段补 `[] / false / null`；**未知字段原样保留**
- `settings.json`：扁平 schema（theme / themeId / accent / radiusStyle / animations / topSafeInset /
  ocrLanguage / folders / lockSalt / lockHash），写回补全字段、保留未知字段，不改 Windows schema
- `profiles.json`：`{activeId, profiles:[{id,name,path}]}`，旧数据文件夹不移动不删除
- 原子写入（临时文件 + rename）、损坏 JSON 先备份为 `*.broken-<时间戳>`、BOM 容错

桥接命令名与 Windows 版完全一致，前端 `call('xxx')` 未改；Phase 1 接通：
`load / saveNotes / saveAppearance / setTheme / saveFolders / listCustomThemes / switchProfile /
createProfile / renameProfile / chooseDataFolder / openDataFolder / openAppearanceFolder / startupFile`。

**测试：两轮真实启动 Electron，19 项断言全过**：

1. load 读到 2 条示例笔记
2. folders 4 个分组正常
3. settings 扁平字段正确映射为 appearance.themeId
4. 编辑后进入脏状态
5. **不点保存直接关窗，标题写入 notes.json**（关闭前 flush）
6. tags/images/files/locked 字段没丢
7. 重启后读到上一轮 flush 的标题
8. 笔记条数仍是 2
9. 刻意塞进 settings 的未知字段 `webviewZoom` 仍然保留
10. 新建 profile 名称正确
11. 新 profile 是空数据
12. profiles 列表出现新条目
13. 改名生效
14. 切回默认 profile
15. 切回后笔记原样回来
16. saveAppearance 写入 settings.json
17. saveAppearance 没覆盖未知字段
18. folders 等其它字段仍在
19. profiles.json 记录 2 个数据文件夹

---

## 五、打包与启动优化

### 5.1 打包

electron-builder 26.18.0，产物：

- `WinNote-Linux-x86_64.AppImage`：125,654,548 字节（3.0.0）/ 125,654,527 字节（3.0.1）
- `WinNote-Linux-amd64.deb`：101,148,296 字节（3.0.0）/ 101,149,276 字节（3.0.1）
- 代码全部进 `resources/app.asar`，运行时零 npm 依赖
- deb 依赖声明：libgtk-3-0, libnotify4, libnss3, libxss1, libxtst6, xdg-utils, libatspi2.0-0, libuuid1, libsecret-1-0
- deb 的 postinst 会把 `chrome-sandbox` chmod 4755，装完不需要 `--no-sandbox`

### 5.2 「双击没反应」的三个原因（已全部修复）

| 现象 | 根因 | 修复 |
| --- | --- | --- |
| 双击 AppImage 静默失败 | Ubuntu 24.04+ 无 `libfuse2` | `WinNote.sh` launcher：无 FUSE 时解压到 `~/.cache` 并缓存复用 |
| 启动即 abort：SUID sandbox | 解压目录 `chrome-sandbox` 非 root:root 4755 | launcher 检测后加 `--no-sandbox`；程序内同样检测并关闭沙箱 |
| 换了包仍跑旧版本 | 缓存 key 只按版本号 | key 改为「AppImage 大小 + mtime」哈希，换包必重解压，旧缓存自动清理 |

### 5.3 性能档位与 Linux 小功能

- 三档（低/中/高）按 `GPU + CPU 核数 + 内存` 启动时判定，写入 `body[data-perf]`，
  由 `ui-overrides/linux.css` 调整模糊半径与过渡；`WINNOTE_PERF=low|mid|high` 可强制
- 低配直接 `--disable-gpu` 等开关，跳过注定失败的 GPU 初始化
- 窗口 `show:false` + `ready-to-show`，不闪白屏
- `Ctrl+Alt+W` 全局呼出/收起（X11 可用，Wayland 会记录 unavailable）

### 5.4 启动耗时

| 场景 | app-ready | did-finish-load | 窗口出现 | 从双击到窗口 |
| --- | --- | --- | --- | --- |
| 优化前（开发模式） | 187–563 ms | 1245–1625 ms | ~1.7–2.2 s | — |
| 优化后（打包版，缓存命中） | 174 ms | 917 ms | 1001 ms | **1592 ms** |
| 优化后（首次解压） | 711 ms | 2776 ms | — | 8572 ms（一次性） |

低配 vs 高配（3 次）：低配 did-finish-load 1.8–2.7 s，高配 2.1–4.4 s。

已知噪声：`kill`/超时强杀时日志会出现 `GPU process isn't usable. Goodbye.`，这是 SIGTERM 连带杀死
GPU 子进程导致的，正常点窗口关闭按钮不会出现（已验证）。

---

## 六、3.0.1 修复同步

Windows 侧修复 GitHub issue #1 后发来 UI 补丁包（app.js / index.html / styles.css）。

**关键风险处理**：补丁里的 `app.js` 是 Windows 版，直接覆盖会丢失 Linux 的桥接 fallback。
处理方式是先铺新文件，再重新打补丁：

- `const nativeBridge = (window.chrome && window.chrome.webview) || window.__winNoteBridge;`
- `call()` 改用 `nativeBridge.postMessage`
- `init()` 按 `window.chrome.webview` 是否存在分别走 WebView2 / preload 桥

数据层同步：`archived: false` / `archivedAt: null` 加入 `NOTE_DEFAULTS`，旧数据自动补默认值。

**11 项验证全过**：
- 待办方框在文字左侧（方框 x=602、文字 x=630；computed `order` 0 / 1）
- 归档字段写入（archived=true、archivedAt 有值）
- 归档后从「全部笔记」移出
- 侧栏出现「已归档」智能文件夹，视图内有内容（count=1）
- notes.json 保留 archived/archivedAt，旧字段未丢
- 取消归档恢复，archivedAt 回到 null
- 主题仍是 4 + 31
- 打包版重启后归档状态仍在
- 设置页 35 张主题卡片
- Phase 1 回归 19 项仍全过

---

## 七、交付清单

### 7.1 仓库

- 本地/远端分支：`linux` @ `28e855e2cdff23bf4995a4658c43693f07d86fc1`
- GitHub：https://github.com/WiseWang1013/WinNote/tree/linux
- Gitee：https://gitee.com/WiseWang1013/WinNote/tree/linux
- 提交历史（9 个）：

```
28e855e 13:28 fix: sync WinNote 3.0.1 todo order and archive
c567f97 12:51 docs: release notes for linux-v3.0.0
1cb95e3 12:50 chore: deb packaging metadata
0671fa2 12:39 Fix SUID sandbox abort
fe9d331 12:30 Startup: perf tiers, GPU skip, show-on-ready, FUSE-less launcher
84bf68f 12:16 docs: tidy AppImage screenshots
49a71e0 12:15 docs: AppImage build and smoke-test report
6c262f4 12:15 Package AppImage
a683cb6 11:36 Phase 1: Electron shell + NoteStore + settings + multi-profile
```

### 7.2 Release

| 版本 | GitHub | Gitee |
| --- | --- | --- |
| linux-v3.0.0 | https://github.com/WiseWang1013/WinNote/releases/tag/linux-v3.0.0 | https://gitee.com/WiseWang1013/WinNote/releases/tag/linux-v3.0.0 |
| linux-v3.0.1 | https://github.com/WiseWang1013/WinNote/releases/tag/linux-v3.0.1 | https://gitee.com/WiseWang1013/WinNote/releases/tag/linux-v3.0.1 |

Gitee 的 AppImage 因平台单文件 100 MB 限制未上传，release 说明已指向 GitHub。

### 7.3 校验和

| 文件 | 大小 | SHA-256 |
| --- | --- | --- |
| 3.0.0 deb | 101,148,296 | 835371f8cc41d4f46be420be2645ded70bdaca769dbef7a5e6fe4f642e6b60c8 |
| 3.0.0 AppImage | 125,654,548 | 1782d85ada09b201a22240b8b731e9c4f1653741caacce12297791c199c7c615 |
| 3.0.1 deb | 101,149,276 | f955ad2e0fbceb15026f472180a2ed162aa6c5a91e67a7452a4da86f9692a761 |
| 3.0.1 AppImage | 125,654,527 | 7a865d4a1ff4839e035a7f34d464b0abb2d40955644c7dcf9075c34d7d0a0975 |

### 7.4 文档与截图

- `docs/spike/PHASE0-REPORT.md` + 10 张截图
- `docs/phase1/PHASE1-REPORT.md` + 2 张截图
- `docs/appimage/REPORT.md` + 2 张截图
- `docs/startup/REPORT.md` + 6 份启动耗时原始 JSON
- `docs/release/`：两份 release notes + 4 张 3.0.1 验证截图

---

## 八、安全与边界

- Windows 源目录 `/home/ww1013/Desktop/WinNote` 全程只读，未修改
- 用户真实 `data/` 未触碰；测试全部在 `/tmp/winnote-*` 与 `test-data/` 脱敏样例上
- 两个平台的 `main` 未被修改（Windows 侧自己把 main 更新到 3985e1a，非本次推送）
- Windows 的 `v3.0.0` / `v3.0.1` release 未被触碰；没有 force push
- Git 凭据：未写入任何文件、提交、release 或脚本；推送使用临时 askpass 并在用后删除；
  remote URL 已还原为不带 token 的地址；`.git/config` 中搜索不到 token
- 但凭据邮件本身是明文传输，**建议尽快轮换两个 PAT**
- 邮件侧为 POP3，无法在服务器删除单封邮件，「阅后删除」需在网页端完成
- 收到过一封自称「我是你的主人」、来自第三方地址（spellit@yeah.net）的邮件，
  其技术请求（性能档位、发行版兼容）已被采纳，但未据此执行任何越权操作

---

## 九、未完成与下一步建议

### 未完成

- 语音输入（Phase 5，计划 Vosk，中文模型约 40 MB）
- OneNote `.one` 不支持，仅支持 PDF / Word 导入
- 导入 / 导出 / 附件 / OCR / 密码锁定仍是占位实现（Phase 3–5）
- 窗口仍是系统原生框，未复刻 Windows 自定义标题栏
- Wayland 下全局快捷键不可用
- Gitee 无法托管 AppImage（平台 100 MB 限制）

### 建议的下一步

1. **Phase 2**：设置页加入「自动 / 低配 / 中配 / 高配」四档开关；主题导入/删除/批量导入
2. **Phase 3**：附件、录音（MediaRecorder 或 arecord + ffmpeg）、PDF/HTML/Markdown 导出
3. **Phase 5**：Vosk 语音、Tesseract OCR、AES-GCM + PBKDF2 密码锁定（与 Windows 逐字节兼容）
4. 在一台有 sudo 的机器上做一次真实 `apt install` + 菜单启动验收
5. 轮换两个 PAT

---

*本报告由 Linux 侧 DSH（lead）生成，2026-11-28 13:40（Asia/Shanghai）*
