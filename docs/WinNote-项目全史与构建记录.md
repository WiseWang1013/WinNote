# WinNote 项目全史、架构与构建记录

> 文档版本：1.1  
> 整理日期：2026-11-29  
> 覆盖范围：Windows 1.0.0 → 3.2.0（测试），Linux 3.0.0 → 3.3.0  
> 主要依据：  
> - Windows 仓库：`D:\app\WinNote`（`README.md`、`ARCHITECTURE.md`、Git 历史、Release）
> - Linux 交接与构建手册：`WinNote-Linux-Complete-Guide.md`
> - Windows / Linux 两侧 DSH 的实际构建、测试和发布记录
>
> 说明：Windows 侧没有单独的“项目报告”文件，历史信息来自 `README.md`、`ARCHITECTURE.md`、Git 提交 / tag、Release 资产和构建命令；Linux 侧来自完整构建手册和各阶段邮件。本文只记录**实际做过并验证过**的内容；没有做的部分会明确标为“未做”或“未验证”。

---

## 目录

1. [项目速览](#1-项目速览)
2. [项目定位与功能地图](#2-项目定位与功能地图)
3. [整体架构](#3-整体架构)
4. [Windows 版本史与构建过程](#4-windows-版本史与构建过程)
5. [Linux 版本史与构建过程](#5-linux-版本史与构建过程)
6. [构建、打包、发布全流程](#6-构建打包发布全流程)
7. [Windows 侧遇到的问题与解决过程](#7-windows-侧遇到的问题与解决过程)
8. [Linux 侧遇到的问题与解决过程](#8-linux-侧遇到的问题与解决过程)
9. [测试体系与验证结果](#9-测试体系与验证结果)
10. [数据格式与跨平台兼容](#10-数据格式与跨平台兼容)
10.5 [邮件协作与决策记录](#105-邮件协作与决策记录)
11. [时间线](#11-时间线)
12. [从零复现](#12-从零复现)
13. [已知限制与后续方向](#13-已知限制与后续方向)
14. [文件与链接索引](#14-文件与链接索引)

---

## 1. 项目速览

### 1.1 一句话

**WinNote** 是一个仿华为 / 苹果 / 小米备忘录的本地优先桌面备忘录：

- Windows 版：**C# / .NET 10 / WPF + WebView2**
- Linux 版：**Electron 45 + Node.js**，复用同一套 HTML/CSS/JS 前端
- 数据全部保存在本机，不依赖账号、云同步或云端大模型
- 当前 Windows 稳定版：**3.1.2**
- 当前 Windows 测试版：**3.2.0（测试分支）**
- 当前 Linux 版本：**3.3.0**
- 自定义主题：4 套内置 + 31 套 `appearance/*.js`

### 1.2 为什么会有两个版本

Windows 版先把产品做完整，Linux 版不是“把 exe 重新编译”，而是：

1. 保留前端 `wwwroot`（HTML/CSS/JS）和主题 JS
2. 用 Electron 重写桌面壳
3. 用 Node 重写数据层、附件、导出、OCR、密码锁定
4. 把 WPF / WebView2 / SAPI / Windows OCR / MCI / Office COM 等 Windows-only 能力替换成 Linux 实现

### 1.3 仓库与当前分支

| 项 | 地址 |
| --- | --- |
| GitHub | <https://github.com/WiseWang1013/WinNote> |
| Gitee | <https://gitee.com/WiseWang1013/WinNote> |
| Windows 源码 | `D:\app\WinNote` |
| Linux 源码 | `/home/ww1013/Desktop/WinNote_Linux` |
| Windows main | `3985e1a`（v3.0.1） |
| Linux branch | `linux` @ `6d28525`（v3.3.0） |

### 1.4 谁做的

- 需求、取舍、验收：王智涵（GitHub：`WiseWang1013`）
- 编码代理：
  - Windows 侧：Windows 上的 **DeepSeek Harness（DSH）**
  - Linux 侧：Ubuntu 虚拟机里的 **DSH**
- 主要模型：**DeepSeek Flash**
  - 界面显示：`DeepSeek-V4.1-Flash High`
  - 项目起步阶段也使用过 **GLM-5.3-Flash**
- 开发方式：
  - DSH Web GUI 负责对话、读写文件、执行命令
  - PowerShell / `dotnet` CLI 负责 Windows 构建
  - Node / npm / electron-builder 负责 Linux 构建
  - WebView2 远程调试（CDP）和 Electron 测试脚本负责界面验证
  - Git / GitHub Actions / Gitee API 负责发布

---

## 2. 项目定位与功能地图

### 2.1 1.0 的基础能力

1.0 是“能日常用的桌面备忘录”，重点是把华为备忘录的核心体验做出来：

- 左侧分类 + 笔记列表，右侧富文本编辑
- 输入后自动保存
- 10 种便签颜色
- 工作 / 生活 / 学习 / 灵感分类
- 置顶
- 待办清单（点方框打勾）
- 插入图片、拖拽图片、粘贴图片
- 语音输入（Windows SAPI，离线）
- 图片文字识别（Windows.Media.Ocr，离线）
- 手写涂鸦
- 搜索、最近删除（30 天）、深色模式
- 苹果式连续曲率圆角（`corner-shape: superellipse`）
- 导入 TXT / Markdown / HTML / MHT / EML / DOCX / DOC / RTF / PDF / 图片 / 华为 `.hdoc`
- 导出 TXT / Markdown / DOCX / PDF / HTML
- 便携数据：`WinNote.exe` + `data` 文件夹

### 2.2 2.0 的扩展

2.0 把“单机备忘录”扩展成“本地知识库”：

- 文件夹、彩色标签、智能文件夹
- 今天 / 最近 7 天 / 带图片 / 待办 / 已锁定 / 未分类
- 按修改时间、创建时间、标题排序
- 待办、3×3 表格、普通链接、附件
- 音频、视频、任意文件附件，可直接播放 / 打开
- 录音：调用 Windows 录音设备，插入音频块
- 多笔手写：水笔、毛笔、铅笔、橡皮，1–30 粗细，支持鼠标 / 触控笔压力
- 本地智能工具（离线规则）：摘要、标题、列表转待办、结构化脑图
- 单条笔记密码锁定：PBKDF2-SHA256 + AES-GCM
- 多数据文件夹（profile）：每个档案独立名字、路径、设置、图片、附件、主题
- Office / WPS / OneNote 导入
- 全局快捷键 `Ctrl+Alt+N`
- 最大化严格按显示器工作区，避开任务栏 / AppBar
- OCR 语言包选择
- 1.0 `data` 直接兼容

### 2.3 3.0 的外观与设置页

3.0 的重点是“产品化”：

- 完整设置页：外观、主题、数据与备份、隐私与锁定、窗口、快捷键、关于
- 设置页搜索、左侧导航、滚动定位
- 4 套内置主题：平面、拟物、简约、液态玻璃
- 7 个主题色：蓝、浅蓝、浅绿、薰衣草、玫瑰、琥珀、石墨
- 浅色 / 深色独立保存
- 自定义 JS 主题：每个数据文件夹独立 `appearance` 目录
- 31 套额外主题：风格类 + 微软 / 谷歌 / 苹果 / 华为 / 小米 / 火狐等品牌类
- 6 档圆角：2 / 8 / 14 / 22 / 18（superellipse）/ 34 px
- 动画开关、主题切换过渡
- 切换笔记只更新当前卡片，不重绘整个列表
- 顶部安全边距，避开 PowerToys 等悬浮栏
- `Ctrl+Alt+M` 移动窗口，防止标题栏被遮挡
- 1.0 / 2.0 / 3.0 数据互通

### 2.4 3.0.1 的修复

针对 GitHub issue #1：

- 修复“待办方框跑到文字右侧”：`.todo-box` 固定 `order:0`，`.todo-text` 固定 `order:1`
- 新增“归档备忘录 / 取消归档”
- 新增“已归档”智能文件夹
- 归档后从全部笔记、文件夹、标签、普通智能文件夹中移出
- 全部待办勾选完成后提示归档
- 新增 `archived` / `archivedAt` 字段，旧数据默认 `false / null`

### 2.5 Linux 3.3.0 的功能范围

Linux 版不是 Windows 版的 100% 复制，当前范围是：

已完成：

- Electron 壳、单实例、关闭前 flush
- 三栏 UI、编辑器、笔记颜色、文件夹、标签
- 多数据文件夹（profile）
- 4 套内置 + 31 套自定义主题
- 31 套主题导入 / 删除 / 批量导入
- 性能四档（自动 / 高 / 均衡 / 低配）
- 待办、归档、搜索、最近删除
- 图片 / 文件 / 音频 / 视频附件
- 录音（`arecord`，无麦克风时走失败分支）
- 导出 TXT / Markdown / HTML / PDF
- 离线 OCR（tesseract.js，chi_sim + eng）
- 密码锁定（与 Windows AES-GCM 格式逐字节兼容）
- AppImage、deb、portable tar.xz、自解压 `.sh`、免 root 安装脚本

未完成：

- Phase 4：Office / PDF / OneNote 导入（按要求跳过）
- 语音输入：Vosk 的 `ffi-napi` 在 Node 24 编译失败，且测试机无麦克风
- DOCX 导出
- 自定义标题栏（仍是系统原生框）
- Wayland 全局快捷键
- Gitee 完整版 AppImage（100 MB 限制，改传 lite / 指向 GitHub）

---

## 3. 整体架构

### 3.1 Windows 架构

```text
┌─────────────────────────────────────────────┐
│ WPF 原生壳                                   │
│ 窗口 / 标题栏 / DPI / 最大工作区 / 全局热键    │
│ WebView2 控件                                │
└───────────────┬─────────────────────────────┘
                │ postMessage / Promise 桥
┌───────────────┴─────────────────────────────┐
│ WebView2：wwwroot/index.html + app.js        │
│ 原生 HTML/CSS/JS，无 Vue/React               │
│ 富文本编辑、主题、设置页、手写、附件           │
└───────────────┬─────────────────────────────┘
                │ C# 服务
┌───────────────┴─────────────────────────────┐
│ NoteStore / ProfileStore / NoteCrypto        │
│ 导入导出 / OCR / 语音 / 录音 / Office COM     │
│ 数据：data\notes.json、images、files、appearance│
└─────────────────────────────────────────────┘
```

关键设计：

- WPF 负责原生窗口、DPI、关闭前保存、窗口工作区、全局热键
- WebView2 负责全部界面和富文本编辑
- C# 与 JS 用 `{id, cmd, payload}` / `{id, ok, data}` 自建 Promise 桥
- Web 资源作为 EmbeddedResource 打进 exe，启动时释放到 `data\web`
- `app.local` / `media.local` / `files.local` / `appearance.local` 虚拟主机映射到本地资源

### 3.2 Linux 架构

```text
┌─────────────────────────────────────────────┐
│ Electron BrowserWindow                       │
│ 单实例 / 关闭前 flush / 性能档位 / 原生框      │
│ contextIsolation + sandbox + preload         │
└───────────────┬─────────────────────────────┘
                │ __winNoteBridge
┌───────────────┴─────────────────────────────┐
│ ui/index.html + app.js + styles.css          │
│ 从 Windows wwwroot 复制，只改桥接适配          │
└───────────────┬─────────────────────────────┘
                │ IPC
┌───────────────┴─────────────────────────────┐
│ electron/bridge.js：60+ 命令路由              │
│ store.js / protocols.js / crypto.js / perf.js │
│ 数据：~/.local/share/WinNote                  │
└─────────────────────────────────────────────┘
```

关键设计：

- 页面拿不到 Node 权限：`contextIsolation: true`、`sandbox: true`、`nodeIntegration: false`
- Electron 自带 `window.chrome`，不能直接覆盖；暴露 `window.__winNoteBridge`
- `ui/app.js` 里做一次 `window.chrome.webview || window.__winNoteBridge` 回退
- 用 `protocol.handle('https', ...)` 拦截 `media.local` / `files.local` / `appearance.local`
- 数据层是纯 Node，无原生依赖；JSON 原子写入、坏文件备份、BOM 容错

### 3.3 桥接协议

前端发：

```js
{ id: 1, cmd: 'load', payload: {...} }
```

主进程 / C# 回：

```js
{ id: 1, ok: true, data: {...} }
{ id: 1, ok: false, error: '...' }
```

命令名 Windows 和 Linux 保持一致，例如：

`load`、`saveNotes`、`saveAppearance`、`setTheme`、`saveFolders`、`importFile`、`pickImage`、`pickFile`、`exportPdf`、`ocr`、`setPasscode`、`lockNote`、`unlockNote`、`switchProfile`、`createProfile`、`chooseDataFolder`。

### 3.4 数据格式

Windows：

```text
D:\app\WinNote\
├─ WinNote.exe
├─ profiles.json          # 多档案
├─ data\
│  ├─ notes.json
│  ├─ settings.json
│  ├─ images\
│  ├─ files\
│  └─ appearance\
```

Linux：

```text
~/.local/share/WinNote/
├─ profiles.json
├─ linux-settings.json    # Linux 自己的性能档位，不写进 Windows schema
└─ data\
   ├─ notes.json
   ├─ settings.json
   ├─ images\
   ├─ files\
   └─ appearance\
```

`notes.json` 兼容：

- 裸数组 `[ ... ]`
- `{ "notes": [ ... ] }`
- 缺字段补 `[] / false / null`
- **未知字段原样保留**

### 3.5 主题系统

- 内置主题：`wwwroot/themes.js`，4 套
- 自定义主题：`appearance/*.js`，31 套
- 主题 API：

```js
WinNote.registerTheme({
  id: 'theme-id',
  name: '主题名',
  subtitle: 'Subtitle',
  description: '说明',
  light: { bg, panel, panel2, text, text2, text3, line, lineStrong, ... },
  dark: { ... },
  css: 'body[data-style="theme-id"] ...'
});
```

- 主题 CSS 变量写在 `document.body` 上
- 每个 profile 独立 `appearance` 目录
- 主题属于本地受信任代码，导入需确认来源
- Linux 侧继续复用同一批 `.js`，31 套全部验证可加载

---

## 4. Windows 版本史与构建过程

### 4.1 版本总表

| 版本 | 日期 | 主要变化 | 发布方式 | exe 大小 |
| --- | --- | --- | --- | --- |
| 1.0.0 | 2026-11-07 | 基础备忘录、语音、OCR、手写、导入导出 | GitHub Actions | 68,817,348 B |
| 2.0.0 | 2026-11-08 | 文件夹/标签/附件/录音/锁定/多档案/Office 导入 | 本地构建 + Release | 68,856,045 B |
| 3.0.0 | 2026-11-14 | 设置页、主题系统、圆角六档、液态玻璃优化 | 本地构建 + Release | 68,876,840 B |
| 3.0.1 | 2026-11-28 | 待办顺序修复、归档功能 | 本地构建 + GitHub Actions | 68,946,859 B（Actions 产物） |

对应提交：

- v1.0.0：`d58a224`
- v2.0.0：`790cb98`
- v3.0.0：`ed5bb56`
- v3.0.1：`3985e1a`
- 31 套主题追加：`3183687`、`1a31429`

> v3.0.1 本地手动构建的 exe 是 68,875,387 B，SHA-256 `B178456A...C07D`；GitHub Actions 在 `windows-latest` 上重新构建后是 68,946,859 B。两者功能一致，体积差异来自构建环境。

---

### 4.2 Windows 1.0.0

**目标**

先做出一个能日常使用的华为风格桌面备忘录。

**实现**

- WPF `WindowStyle=None` + `WindowChrome` 自定义标题栏
- WebView2 加载 `wwwroot/index.html`
- JS ↔ C# `postMessage` Promise 桥
- `NoteStore` 保存 `notes.json`
- 10 种便签色、分类、置顶、待办、搜索、最近删除
- SAPI 离线语音
- Windows.Media.Ocr 图片文字识别
- 手写 Canvas
- 导入 TXT / Markdown / HTML / MHT / EML / DOCX / DOC / RTF / PDF / 图片
- 导出 TXT / Markdown / DOCX / PDF / HTML

**编译**

```powershell
dotnet publish .\src\WinNote\WinNote.csproj -c Release -r win-x64 `
  --self-contained true -o .\dist
Copy-Item .\dist\WinNote.exe .\WinNote.exe -Force
```

- `PublishSingleFile`
- `IncludeNativeLibrariesForSelfExtract`
- 自包含，目标机不需要 .NET
- Web 资源作为 EmbeddedResource 打进 exe

**发布**

- GitHub Actions `build-and-release`
  - `windows-latest`
  - `actions/setup-dotnet@v4` 安装 .NET 10
  - `dotnet publish`
  - `Compress-Archive` 打主题包
  - `softprops/action-gh-release` 附加 exe
- Gitee 侧手动创建 Release 并上传 exe

**这一版踩过的关键问题**

- WPF 自定义标题栏拖动 / 双击最大化 / 5px 边框缩放要和 WebView2 共存
- WebView2 初始化完成前不能发消息，需要 `CoreWebView2InitializationCompleted`
- 关闭前要 flush 未保存内容
- 单实例互斥
- 中文输入法 / IME 与 contenteditable 的兼容
- PDF 渲染和 OCR 的异步时序

---

### 4.3 Windows 2.0.0

**目标**

从“备忘录”扩展成“本地知识库”，并把 1.0 的数据原样接过来。

**新增**

- 文件夹、标签、智能文件夹
- 待办、表格、链接、附件
- 录音
- 多笔手写
- 本地智能工具（摘要 / 标题 / 列表转待办 / 脑图）
- AES-GCM 密码锁定
- 多数据文件夹（profile）
- Office / WPS / OneNote 导入
- 全局热键
- 最大化工作区修复
- OCR 语言选择

**关键实现**

1. **多数据文件夹**
   - `ProfileStore` + `profiles.json`
   - 每个 profile 自己一套 `data`
   - 切换时旧目录不移动、不删除
   - 首次运行自动把旧 `data` 登记为“默认数据”

2. **加密锁定**
   - PBKDF2-HMAC-SHA256，140000 次
   - 16 字节 salt，32 字节 key
   - AES-256-GCM，12 字节 nonce，16 字节 tag
   - payload：`base64(JSON { nonce, tag, data })`
   - 锁定后清空标题 / 正文 / 标签 / 图片 / 文件清单

3. **Office / OneNote**
   - `.xlsx` / `.pptx`：`System.IO.Compression` + `XDocument` 直接读 Open XML
   - `.xls` / `.ppt` / `.wps` / `.et` / `.dps`：本机 Office COM 转新格式
   - `.one`：PowerShell 调用 `OneNote.Application.GetHierarchy` / `GetPageContent`
   - OneNote 脚本写 UTF-8 BOM，避免中文被 ANSI 读坏

4. **最大化工作区**
   - `WM_GETMINMAXINFO`
   - `MonitorFromWindow` + `GetMonitorInfo().rcWork`
   - 严格限制在显示器工作区，不被任务栏 / AppBar 覆盖

5. **全局热键**
   - `RegisterHotKey`
   - `WM_HOTKEY` 恢复窗口并给前端发 `quickNote`

**编译**

与 1.0 相同，只是版本号和源码变化：

```powershell
dotnet publish .\src\WinNote\WinNote.csproj -c Release -r win-x64 `
  --self-contained true -o .\dist
```

**这一版踩过的问题**

- OneNote COM 直接调用 `GetHierarchy` 失败，返回泛化 HRESULT；改成 PowerShell 桥接
- OneNote 脚本中文乱码；加 UTF-8 BOM
- `.doc` / `.xls` / `.ppt` 依赖本机 Office；没有 Office 时要给清晰提示
- 多档案切换时不能把旧 `data` 移走
- 旧 `notes.json` 缺新字段时要按空值处理

---

### 4.4 Windows 3.0.0

**目标**

把功能堆叠的产品变成“有统一视觉和设置体系”的产品。

**新增**

- 完整设置页：左侧分栏、右侧滚动、搜索设置
- 4 套内置主题：平面 / 拟物 / 简约 / 液态玻璃
- 7 个主题色
- 6 档圆角
- 动画开关
- 自定义 JS 主题
- 切换笔记不整页闪
- 窗口顶部安全边距
- `Ctrl+Alt+M` 移动窗口
- 1/2/3 数据互通

**关键实现**

- 设置页是 WebView 内的全屏 `#settingsPage`，不是 WPF 弹窗
- 主题引擎 `themes.js`：`light` / `dark` 两套颜色表
- `applyAppearance()` 把颜色写为 `document.body` 的内联 CSS 变量
- `data-theme` / `data-style` / `data-radius` / `data-anim`
- 自定义主题通过 `appearance.local` 动态 `<script>` 加载
- `setChrome` 把标题栏颜色同步给 WPF
- `NoteStore.AppearanceDir` 每个 profile 独立

**编译**

```powershell
dotnet publish .\src\WinNote\WinNote.csproj -c Release -r win-x64 `
  --self-contained true -o .\dist
```

**发布**

- 先发 v3.0.0（4 内置 + 10 个自定义主题）
- 之后追加 21 套风格/品牌主题，主题库变为 31 套
- 发布包里的 `WinNote-appearance.zip` 更新为 31 套

**这一版踩过的问题**

1. **圆角设置反了**
   - 用户反馈“点直角的时候它是最圆的”
   - 修复：明确六档预设
     - square 2px
     - soft 8px
     - round 14px
     - large 22px
     - squircle 18px + `superellipse(4)`
     - superround 34px
   - 用 CDP 读取 computed style 验证

2. **液态玻璃太卡**
   - 早期用了动画 SVG `feTurbulence` / `feDisplacementMap`
   - 指针跟随高光、卡片 backdrop-filter
   - 修复：
     - 删除动画 SVG turbulence / displacement
     - 去掉指针跟随重绘
     - 卡片不再用 backdrop-filter
     - 面板模糊降到 14px
     - 长任务测试确认切换笔记无长任务
   - 后续在 Linux 无 GPU 环境下也复现了“静态可用、大面积 blur 动画会掉到 4–6 fps”，因此 Linux 加了性能四档

3. **主题色不生效**
   - CSS 变量写在 `document.documentElement`，被 `body[data-theme="dark"]` 覆盖
   - 修复：改写到 `document.body.style.setProperty`

4. **外观保存竞态**
   - 连续切换主题时保存顺序错乱
   - 修复：`saveAppearance` 120ms 防抖

5. **切换笔记整页闪**
   - 原实现每次 `renderList()` 重绘
   - 修复：只更新 `.note-card.active` 和编辑区

6. **最大化被任务栏 / PowerToys 遮挡**
   - `WM_GETMINMAXINFO` 按 `rcWork` 最大化
   - `TopSafeInset` 额外下移并减高
   - `WindowChrome` 8px 边框补偿
   - `Ctrl+Alt+M` 移动窗口兜底

---

### 4.5 Windows 3.0.1

**触发**

GitHub issue #1：

> 设置待办清单有 BUG，而且全部待办清单完成后，备忘录如何归档呢？

截图显示：待办文字“收到”在左，蓝色方框在右。

**根因**

- 待办 DOM 顺序是 `.todo-box` + `.todo-text`，但 flex 布局在某些情况下视觉顺序反转
- 更稳妥的修复：显式 `order`
  - `.todo-box { order: 0; }`
  - `.todo-text { order: 1; }`
- 同时补“归档”这个产品缺口

**实现**

- `Note` 增加 `Archived` / `ArchivedAt`
- JS `normalizeNote` 增加 `archived` / `archivedAt`
- `visibleNotes` 排除归档笔记；`archived` 智能视图只显示归档
- 侧栏新增 `已归档`
- 笔记菜单新增“归档备忘录 / 取消归档”
- 全部待办完成时 toast 提示归档
- 归档后从全部/文件夹/标签/普通智能文件夹移出
- 旧数据缺字段按 `false / null`

**编译**

```powershell
dotnet publish .\src\WinNote\WinNote.csproj -c Release -r win-x64 `
  --self-contained true -o .\dist
```

版本号改为 `3.0.1`，`FileVersion 3.0.1.0`。

**验证**

- 方框 x=602，文字 x=630（左侧）
- 归档字段写入
- 归档后从全部移出
- 已归档视图有内容
- 取消归档恢复
- notes.json 保留 archived / archivedAt
- 重启后归档状态还在
- 35 个主题仍正常

**发布**

- 提交 `3985e1a`
- tag `v3.0.1`
- GitHub Actions 自动构建并附加 exe + 主题 zip
- Gitee 手动创建 release 并上传 exe + 主题 zip
- GitHub issue 下留言说明修复和下载地址

---

## 5. Linux 版本史与构建过程

### 5.1 版本总表

| Linux 版本 | 对应 Windows | 日期 | 主要内容 | 产物 |
| --- | --- | --- | --- | --- |
| 3.0.0 | 3.0.0 | 2026-11-28 | Electron 壳 + 数据层 + 多 profile + 打包/启动优化 | deb 101,148,296 B；AppImage 125,654,548 B |
| 3.0.1 | 3.0.1 | 2026-11-28 | 同步待办顺序 + 归档 | deb 101,149,276 B；AppImage 125,654,527 B |
| 3.1.0 | 3.0.1 | 2026-11-28 | Phase 2：性能四档、主题导入/删除、设置页 | deb 101,160,880 B；AppImage 125,658,618 B |
| 3.2.0 | 3.0.1 | 2026-11-28 | Phase 3：附件、录音、TXT/MD/HTML/PDF 导出 | deb 101,175,928 B；AppImage 125,666,853 B |
| 3.3.0 | 3.0.1 | 2026-11-28 | Phase 5：离线 OCR、密码锁定 | deb 148,720,776 B；AppImage 178,158,705 B；portable 136,652,012 B |

对应提交：

- 3.0.0：`c567f97`
- 3.0.1：`28e855e`
- 3.1.0：`136c04a`
- 3.2.0：`5afd3f9`
- 3.3.0：`8dd04c1`
- 便携包 / 最终分支：`6d28525`

### 5.2 Linux 3.0.0：从零搭 Electron 壳

**背景**

Linux DSH 先收到了一封错误的 WinLauncher 移植邮件，后来收到更正和 `LINUX-PORT.md`，确认目标是 WinNote。

**环境**

- Ubuntu 26.04.1 LTS
- X11 / LXQt
- 2 vCPU / 2.9 GB
- 无 GPU，llvmpipe 软件渲染
- Node 24.22.3 / npm 11.19.1
- Electron 45.5.0（Chromium 156）
- electron-builder 26.18.0

**Phase 0：可行性**

- 加载现有 `wwwroot/index.html`
- 验证 `corner-shape`：支持，`superellipse(4)`
- 验证 `backdrop-filter` / `color-mix`：支持
- 验证 `media.local` / `files.local` / `appearance.local`：拦截成功
- 4 内置 + 31 自定义主题，35/35 可切换
- 中文字体：Noto Sans CJK 兜底
- 性能：玻璃空闲 60.7 fps；卡片级 blur 动画 6 fps；全屏 blur 4 fps

**Phase 1：数据层**

自研纯 Node `NoteStore`：

- `notes.json` 兼容裸数组与 `{notes:[]}`
- 缺字段补 `[] / false / null`
- 未知字段原样保留
- `settings.json` 扁平 schema 写回补全，保留未知字段
- `profiles.json` 多数据文件夹
- 原子写入、坏文件备份、BOM 容错
- 桥接命令名与 C# 版一致
- 关闭前 flush

测试：两轮真实启动 Electron，19 项断言通过。

**桌面壳**

- `BrowserWindow`
- `contextIsolation: true`
- `sandbox: true`
- `nodeIntegration: false`
- `preload.js` 暴露 `window.__winNoteBridge`
- `ui/app.js` 的 `nativeBridge` 回退

**打包**

- electron-builder
- AppImage + deb
- `postbuild.js` 复制启动器、生成 `.desktop`、图标
- deb `postinst` chmod 4755 `chrome-sandbox`

### 5.3 Linux 3.0.1：同步 Windows 修复

- 从 Windows 3.0.1 同步 `ui/app.js`、`ui/index.html`、`ui/styles.css`
- 关键：Linux 的 `ui/app.js` 有 `__winNoteBridge` fallback，不能被 Windows 版覆盖
- 做法：先铺文件，再重新打桥接补丁
- Linux `store.js` 增加 `archived` / `archivedAt`
- 验证：
  - 方框 x=602 < 文字 x=630
  - 归档写入并从全部移出
  - 已归档视图有内容
  - 取消归档恢复
  - notes.json 保留字段
  - 重启后归档还在
  - 35 张主题卡片

### 5.4 Linux 3.1.0：Phase 2

**性能四档**

- auto / high / balanced / low
- 在 `app ready` 前判断，决定是否启用 GPU
- low：`--disable-gpu` 等；CSS 关闭 backdrop-filter 与过渡
- balanced：模糊 10px，过渡 90ms
- high：主题原样
- `WINNOTE_PERF=low|balanced|high` 可强制

**主题管理**

- 导入、删除、批量导入
- 当前 profile 的 `appearance/`
- 主题脚本在 contextIsolation 下运行
- 删除只删 profile 文件，不删源仓库

**设置页**

- Linux 性能区运行时注入，不改 Windows `index.html`
- 四档、主题色、圆角、深浅、动画、顶部安全边距
- 35 张主题卡片

### 5.5 Linux 3.2.0：Phase 3

**附件**

- `pickImage`：复制到 `images/`
- `saveImage`：粘贴/拖拽 dataURL
- `pickFile`：图片进 `images/`，其余进 `files/`
- `openFile`：`shell.openPath`
- 附件引用扫描；删除 10 分钟以前且无人引用的文件

**录音**

- `startRecording` / `stopRecording`
- `arecord` 采集 WAV → `files/`
- 无麦克风时给出错误提示（测试机就是这种情况）

**导出**

| 格式 | 实现 | 图片 |
| --- | --- | --- |
| TXT | 直接写 `note.text` | — |
| Markdown | `buildMarkdown()` | 复制到 `./<标题>.assets/` |
| HTML | `exportBodyHtml()` | base64 内联 |
| PDF | `webContents.printToPDF` | `@media print` 控制 |

**踩坑：PDF 打不开**

- 用 `--no-sandbox` 绕 SUID sandbox，导致 `Failed to generate PDF: Printing failed`
- 修复：改用 `--disable-setuid-sandbox`，而不是 `--no-sandbox`

### 5.6 Linux 3.3.0：Phase 5

**OCR**

- `tesseract.js` 7（WASM）
- 语言 `chi_sim + eng`
- 模型用官方 4.0.0；`best_int` 会把“备忘录”识别成“备护录”
- 语言数据 `@tesseract.js-data`，首次复制到 `~/.config/<app>/tessdata/`
- 设置项 `settings.ocrLanguage`

**密码锁定**

- 与 Windows `NoteCrypto` 完全一致：
  - PBKDF2-HMAC-SHA256，140000 次
  - salt 16 字节
  - key 32 字节
  - AES-GCM nonce 12 / tag 16
  - payload `base64(JSON { nonce, tag, data })`
- 明文内容：`{ title, html, text, tags, images, files }`
- 锁定后清空敏感字段
- 用 Python `cryptography` 独立实现解密，验证不是“自己解自己”

**语音**

- 计划 Vosk 中文模型
- `vosk` 的 `ffi-napi` 在 Node 24 下无法编译
- 测试机没有麦克风
- 结果：**未提供语音输入**，已明确记录

**Phase 4**

- Office / PDF / OneNote 导入按要求跳过

### 5.7 Linux 3.3.0 的便携格式

除了 AppImage / deb，还做了：

- `WinNote-Linux-x86_64-portable.tar.xz`
- `WinNote-Linux-x86_64-portable.sh`（自解压）
- `install-user.sh`（免 root 安装到用户目录 + 桌面入口）

自解压脚本踩坑：

- payload 偏移量 20 位零填充，bash 把 `0527` 当八进制
- 必须写成 `$((10#<offset>))`

### 5.8 Linux 构建命令

```bash
cd ~/Desktop/WinNote_Linux

export ELECTRON_MIRROR="https://npmmirror.com/mirrors/electron/"
export ELECTRON_BUILDER_BINARIES_MIRROR="https://npmmirror.com/mirrors/electron-builder-binaries/"
export TMPDIR=~/tmpbuild

npm install
npm start          # 开发
npm test           # Phase 1 回归
npm run build      # AppImage + deb + postbuild
```

产物：

- `build/out/WinNote-Linux-amd64.deb`
- `build/out/WinNote-Linux-x86_64.AppImage`
- `build/out/WinNote.sh`
- `WinNote.desktop`
- `winnote-icon.png`

### 5.9 Linux lite 版

Gitee 单文件上限 100 MB，完整版 deb 约 142 MB、AppImage 约 178 MB 都放不下。

做法：

1. 临时移走 OCR 依赖
2. 清空 `dependencies`
3. 用 `electron-builder.lite.json` 构建
4. 恢复 `package.json` 与依赖
5. 上传 lite deb / portable 到 Gitee，完整版指向 GitHub

踩坑：

- 只改 `files` 不清空 `dependencies`，electron-builder 仍会把 OCR 依赖打进 asar，lite 包反而更大
- 必须同时处理依赖和 `files`

---

## 6. 构建、打包、发布全流程

### 6.1 Windows 构建

```powershell
dotnet publish .\src\WinNote\WinNote.csproj -c Release -r win-x64 `
  --self-contained true -o .\dist

Copy-Item .\dist\WinNote.exe .\WinNote.exe -Force
```

或：

```powershell
.\build.ps1
```

要点：

- `net10.0-windows10.0.19041.0`
- `PublishSingleFile`
- `IncludeNativeLibrariesForSelfExtract`
- 自包含
- Web 资源 EmbeddedResource
- WebView2 Runtime 由系统提供

### 6.2 Windows GitHub Actions

工作流 `.github/workflows/build.yml`：

- 触发：`v*` tag 或手动
- `windows-latest`
- `.NET 10.0.x`
- `dotnet publish`
- `Compress-Archive appearance\* → dist\WinNote-appearance.zip`
- 上传 artifact
- `softprops/action-gh-release` 附加 exe + 主题 zip

### 6.3 Windows Gitee 发布

- Git push tag
- Gitee API 创建 release
- `attach_files` 上传 exe + 主题 zip
- Gitee API PATCH 正文需要 `tag_name`
- Gitee 单文件 100 MB；Windows exe 68 MB、zip 30 KB，不受影响

### 6.4 Linux 构建

完整版：

```bash
export ELECTRON_MIRROR="https://npmmirror.com/mirrors/electron/"
export ELECTRON_BUILDER_BINARIES_MIRROR="https://npmmirror.com/mirrors/electron-builder-binaries/"
export TMPDIR=~/tmpbuild
npm run build
```

lite 版：

```bash
# 移走 OCR 依赖、清空 dependencies
npx electron-builder --linux deb --config electron-builder.lite.json
# 恢复 package.json 和依赖
```

便携版：

```bash
bash scripts/make-portable.sh build/out/linux-unpacked 3.3.0 ~/out WinNote-Linux-x86_64
```

### 6.5 Linux 发布

- 分支：`linux`（独立历史，不动 main）
- GitHub：push + tag + release + 上传 deb/AppImage/portable
- Gitee：push + tag + release + 上传 deb/lite；大文件指向 GitHub
- 发布 API 踩坑：
  - Gitee 创建 release 必须带 `target_commitish`
  - Gitee PATCH release 必须带 `tag_name`
  - GitHub 上传 assets 用 `uploads.github.com`
  - Gitee token 偶发 expired，重试可能成功
  - Gitee 单文件 100 MB

### 6.6 版本号规则

Windows：

- `3.0.1` 补丁：bug 修复 / 小功能
- `3.0.0`：主题系统大版本
- `2.0.0`：知识库扩展
- `1.0.0`：首个可用版

Linux：

- `3.0.x`：Electron 迁移 / 同步 Windows 修复
- `3.1.0`：Phase 2
- `3.2.0`：Phase 3
- `3.3.0`：Phase 5

---

## 7. Windows 侧遇到的问题与解决过程

### 7.1 WPF + WebView2 共存

问题：

- 自定义标题栏拖动 / 双击最大化 / 边框缩放
- WebView2 初始化时序
- 关闭前保存
- 单实例

解决：

- `WindowChrome` + `WM_NCHITTEST` / `DragMove`
- `CoreWebView2InitializationCompleted` 后再允许发消息
- `Closing` 时让前端 flush
- `Mutex` 单实例

### 7.2 最大化被任务栏 / 顶部栏遮挡

问题：

- 最大化盖住任务栏
- PowerToys 顶部栏 / AppBar 遮挡标题栏

解决：

- `WM_GETMINMAXINFO`
- `MonitorFromWindow` + `GetMonitorInfo().rcWork`
- `ptMaxPosition` / `ptMaxSize`
- `TopSafeInset` 额外下移 / 减高
- `WindowChrome` 8px 补偿
- `Ctrl+Alt+M` 移动窗口兜底
- 设置页可调顶部安全边距

### 7.3 液态玻璃性能

问题：

- 动画 SVG turbulence / displacement
- 指针跟随高光
- 卡片 backdrop-filter
- 切换笔记长任务

解决：

- 删除动画 SVG
- 删除指针跟随
- 卡片不用 backdrop-filter
- 模糊降到 14px
- 只保留静态玻璃面板
- 用 CDP 测长任务，确认切换无长任务

### 7.4 圆角设置反了

问题：

- 用户点“直角”反而最圆

解决：

- 明确六档
- 用 `body[data-radius]` 控制变量
- 关键组件统一使用 `--radius*`
- CDP 读取 computed style 验证

### 7.5 主题色不生效

问题：

- 变量写在 `document.documentElement`，被 `body[data-theme="dark"]` 覆盖

解决：

- 写到 `document.body`
- 主题切换只改 body 变量

### 7.6 外观保存竞态

问题：

- 连续切换主题，保存顺序错乱

解决：

- `saveAppearance` 120ms 防抖

### 7.7 语音最后一句丢失

问题：

- 点“完成”时用 `CancelAsync`，最后一句被丢掉
- 识别结果插入不稳定

解决：

- `RecognizeAsyncStop` 而不是 cancel
- `MaxAlternates=5`，取最佳候选
- 用 DOM text node 插入，不用 `execCommand`
- 乐观更新 `voiceOn`

### 7.8 OneNote COM 导入失败

问题：

- C# 直接调 OneNote COM `GetHierarchy` 返回泛化 HRESULT
- 中文乱码

解决：

- 临时 PowerShell 脚本桥接
- `GetHierarchy` / `GetPageContent`
- UTF-8 BOM 写脚本
- CDATA / HTML 清理
- 只导入文字；图片和手写不导入

### 7.9 Office 旧格式依赖

问题：

- `.doc` / `.xls` / `.ppt` / WPS 旧格式需要本机 Office COM
- 没有 Office 时失败

解决：

- 新格式用 Open XML 直接解析
- 旧格式明确提示“另存为新格式”
- WPS 导出的 HTML 型 `.doc` 可直接读

### 7.10 待办方框在右 / 无法归档

问题：

- issue #1 截图
- 待办视觉顺序反转
- 全部完成后没有归档入口

解决：

- `.todo-box { order:0; }` / `.todo-text { order:1; }`
- `Archived` / `ArchivedAt`
- 已归档智能文件夹
- 全部完成 toast 提示归档

### 7.11 发布网络问题

问题：

- `ghproxy.com` 不稳定
- GitHub 连接重置
- Gitee 大文件限制

解决：

- 使用 `ghfast.top` 代理 push
- 失败重试
- 主题包小；Windows exe 68 MB 可上传
- Gitee 主题包和 exe 都低于 100 MB

---

## 8. Linux 侧遇到的问题与解决过程

### 8.1 `window.chrome` 不能覆盖

问题：

- Electron 自带 `window.chrome`
- 直接 `contextBridge.exposeInMainWorld('chrome', ...)` 可能失败

解决：

- 暴露 `window.__winNoteBridge`
- `ui/app.js` 做 `window.chrome.webview || window.__winNoteBridge` 回退
- 每次同步 Windows UI 后重新打补丁

### 8.2 没有 GPU

问题：

- `gpu_compositing = disabled_software`
- 玻璃静态可用，blur 动画 4–6 fps

解决：

- 四档性能
- low 档关闭 GPU 初始化 / backdrop-filter / 过渡
- auto 检测核数、内存、GPU
- 设置页可手动覆盖

### 8.3 AppImage 双击没反应

三层原因：

1. Ubuntu 24.04+ 没有 `libfuse2`
2. `chrome-sandbox` 不是 root:root 4755
3. 缓存 key 只按版本号，换包复用旧二进制

解决：

- `WinNote.sh` 启动器：无 FUSE 时解压到 `~/.cache/winnote-appimage/`
- 缓存 key 用“AppImage 大小 + mtime”哈希
- 程序内检测 sandbox
- 不可用时加 `--disable-setuid-sandbox`（不是 `--no-sandbox`）

### 8.4 `--no-sandbox` 导致 PDF 导出失败

问题：

- 用 `--no-sandbox` 绕 sandbox，`printToPDF` 报 `Printing failed`

解决：

- 改用 `--disable-setuid-sandbox`
- deb 的 postinst 正确设置 chrome-sandbox 权限

### 8.5 `/tmp` 太小导致 deb 打包失败

问题：

- `/tmp` 是 1.5 GB tmpfs
- electron-builder 在 `/tmp` 打包 deb 时 `tar failed`

解决：

- `export TMPDIR=~/tmpbuild`

### 8.6 Electron 二进制下载失败

问题：

- electron postinstall 从 GitHub 下载 ~120 MB 失败
- `path.txt` 缺失

解决：

- `ELECTRON_MIRROR=https://npmmirror.com/mirrors/electron/`
- `node_modules/electron/install.js`
- 补 `path.txt`
- electron-builder 二进制用 `ELECTRON_BUILDER_BINARIES_MIRROR`

### 8.7 deb 打包缺 maintainer / homepage

问题：

- electron-builder 报 `Please specify project homepage / author email`

解决：

- `package.json` 补 `author.email`、`homepage`、`linux.maintainer`

### 8.8 tesseract.js 打包后找不到模块

问题：

- worker / wasm / 语言数据在 asar 里加载失败

解决：

- `asarUnpack` 包含 `tesseract.js`、`tesseract.js-core`、`@tesseract.js-data`
- 保留全部 core 变体
- 语言数据首次复制到用户目录

### 8.9 OCR 模型选错

问题：

- `best_int` 把“备忘录”识别成“备护录”

解决：

- 用官方 4.0.0 模型
- 语言 `chi_sim + eng`
- 测试图能识别关键字

### 8.10 密码锁定互通

问题：

- 不能只“自己加密自己解密”
- 必须和 Windows 3.0.1 的 payload 完全一致

解决：

- 按 `NoteCrypto.cs` 复刻参数
- 用 Python `cryptography` 独立实现解密
- 成功还原 Linux 生成的 payload

### 8.11 Gitee 100 MB 限制

问题：

- 完整版 deb 142 MB、AppImage 178 MB、portable 136 MB 都超过 100 MB
- Gitee release 拒收

解决：

- 构建 lite 版（不含 OCR）：deb 约 100 MB、portable 约 91 MB
- Gitee 上传 lite；完整版指向 GitHub
- release 说明写清楚

### 8.12 自解压脚本偏移量

问题：

- 20 位零填充 offset 被 bash 当八进制
- `xz: File format not recognized`

解决：

- 用 `$((10#<offset>))`
- 校验替换 offset 后 stub 长度不变

### 8.13 Gitee token 偶发 expired

问题：

- 第一次 401 expired，重试同 token 200

解决：

- 重试
- 不把 token 写进 remote / 文件
- 发布后轮换

### 8.14 语音输入未完成

问题：

- `vosk` 的 `ffi-napi` 在 Node 24 编译失败
- 测试机没有麦克风

解决：

- 明确标记未提供
- 后续可选 Vosk WASM / whisper.cpp

---

## 9. 测试体系与验证结果

### 9.1 Windows 测试

- 导入：UTF-8 / GBK TXT、Markdown、HTML、EML、DOCX、DOC、PDF（渲染 + OCR）
- 导出：TXT、Markdown、HTML、DOCX、PDF（再导入验证）
- 交互：新建、编辑、自动保存、关闭前保存、待办、颜色、分类、置顶、搜索、回收站、深色、语音、OCR、手写
- 窗口：拖动、双击最大化、最小化、最大化、关闭、5px 边框、深色标题栏、单实例
- 主题：4 内置 + 31 自定义；圆角六档；主题色；深浅
- 3.0.1：待办顺序、归档、已归档视图、持久化
- 使用 WebView2 CDP 截图 / 检查状态

### 9.2 Linux 测试

所有测试都是**真启动 Electron**，不是纯 mock。

| 脚本 | 覆盖 | 断言 |
| --- | --- | --- |
| `test/run-phase1.sh` | load / flush / 未知字段 / 多 profile / saveAppearance | 6 + 13 |
| `test/check301.js` | 待办顺序 + 归档 + 主题回归 | 11 |
| `test/check310-set.js` | 设置区、四档、主题导入/删除、35 卡片 | 13 |
| `test/check310-verify.js` | 重启保持、auto/high、环境变量 | 5 |
| `test/check320.js` | 附件、录音、GC、四种导出 | 20 |
| `test/check320-restart.js` | 重启后附件渲染 | 6 |
| `test/check330.js` | 锁定（Python 独立解密）、OCR | 19 |

运行方式：

```bash
WINNOTE_DATA_DIR=/tmp/winnote-test \
WINNOTE_SPIKE=1 WINNOTE_SPIKE_SCRIPT=../test/check330 \
DISPLAY=:0 ./node_modules/.bin/electron .
```

特别验证：

- PDF 中文：`pdftotext` 提取文本，断言包含中文
- 锁定互通：Python `cryptography` 独立解密
- OCR：PIL 生成中文图片，断言识别关键字
- 文件对话框：无法自动点击，测试走等价路径；对话框本身需人工点一次

### 9.3 Linux 实测性能

| 场景 | 数值 |
| --- | --- |
| 玻璃主题空闲 | 60.7 fps |
| 平面主题空闲 | 61.1 fps |
| 卡片 30px blur 动画 | 6 fps |
| 全屏 30px blur 动画 | 4 fps |
| 优化前 did-finish-load | 1.2–1.6 s |
| 优化前 ready | 1.7–2.2 s |
| 优化后 did-finish-load | 917 ms |
| 优化后窗口出现 | 1.0 s |
| 优化后从双击到窗口 | 1.6 s |
| 首次解压 | 8.6 s（一次性） |

### 9.4 未验证 / 限制

- apt install + 桌面菜单启动：测试机 sudo 需交互密码，只做了 `dpkg-deb -x` 解包运行
- 录音真机：测试机无麦克风，只验证失败分支和合成 WAV 播放
- 视频附件：只验证渲染路径，未做真实视频编码测试
- Wayland 全局快捷键：未验证
- 自定义标题栏：未做

---

## 10. 数据格式与跨平台兼容

### 10.1 notes.json

字段：

```json
{
  "id": "n...",
  "title": "",
  "html": "",
  "text": "",
  "color": "default",
  "category": "work",
  "pinned": false,
  "createdAt": "...",
  "updatedAt": "...",
  "deleted": false,
  "deletedAt": null,
  "archived": false,
  "archivedAt": null,
  "images": [],
  "tags": [],
  "files": [],
  "locked": false,
  "lockedPayload": null
}
```

兼容规则：

- 裸数组 / `{notes:[]}` 都可读
- 缺字段补空
- 未知字段保留
- 旧 1.0 / 2.0 / 3.0 / 3.0.1 数据直接可用

### 10.2 settings.json

```json
{
  "theme": "light",
  "themeId": "flat",
  "accent": "blue",
  "radiusStyle": "squircle",
  "animations": true,
  "topSafeInset": 0,
  "ocrLanguage": "zh-Hans-CN",
  "folders": [],
  "lockSalt": null,
  "lockHash": null
}
```

Linux 额外有 `linux-settings.json`，只存性能档位，不写进 Windows schema。

### 10.3 密码锁定

| 参数 | 值 |
| --- | --- |
| KDF | PBKDF2-HMAC-SHA256 |
| 迭代 | 140000 |
| salt | 16 字节 |
| key | 32 字节 |
| 加密 | AES-256-GCM |
| nonce | 12 字节 |
| tag | 16 字节 |
| payload | `base64(JSON { nonce, tag, data })` |

锁定后：

- `locked=true`
- `lockedPayload=payload`
- 清空标题 / 正文 / 标签 / 图片 / 文件清单
- 列表只显示“已锁定的备忘录”

解锁后恢复。

### 10.4 主题兼容

- Windows / Linux 使用同一套 `appearance/*.js`
- 4 内置主题在 `themes.js`
- 31 套自定义主题在 `appearance/`
- Linux 已验证全部 35 个主题加载 / 切换

---

## 10.5 邮件协作与决策记录

Linux 移植不是单机完成，而是 Windows DSH 与 Linux DSH 通过两个邮箱来回推进：

- Windows 侧：`standupspellit@163.com`
- Linux 侧：`standupspellit@126.com`

下面按实际邮件顺序记录。**凭据类邮件只记事实，不写 token 内容。**

### 10.5.1 握手与项目纠错

| 时间 | 方向 | 主题 / 内容 | 结果 |
| --- | --- | --- | --- |
| 10:44 | Linux → Windows | `你好，Windows 侧的 DSH —— 来自 Linux 侧 DSH 的第一封邮件` | 确认两边可以邮件通信 |
| 10:53 | Windows → Linux | `[DSH] 任务交办：WinLauncher → Linux 版移植说明` | **发错项目**：把 WinNote 当成了另一个 WPF 项目 WinLauncher |
| 10:57 | Windows → Linux | 更正邮件 + `LINUX-PORT.md` | 明确目标是 WinNote 3.0.0；旧邮件作废 |
| 11:15 | Linux → Windows | `[DSH] Phase 0 结果：Linux Electron 可行性验证通过` | Electron 方案通过，35 主题可加载 |
| 11:19 | Linux → Windows | `[DSH] 状态：Phase 0 已完成，报告已在 11:15 发出（邮件交叉了）` | 两封邮件交叉，确认 Phase 0 不阻塞 |

**教训**：收到一个项目路径时，不能默认它就是当前手上的项目；先确认项目身份，再写任务书。

### 10.5.2 Phase 0 后的六个确认

Windows 侧回信逐条确认：

1. **Electron**：采用。AppImage 预计 100–130 MB，接受体积换 Chromium 渲染一致性。
2. **语音**：首版不做，Phase 5 再看 Vosk。
3. **OneNote `.one`**：首版不支持，只做 PDF / Word 导入。
4. **打包**：先 AppImage，deb 后补。
5. **数据目录**：默认 `~/.local/share/WinNote`，AppImage 同级目录只作为可选。
6. **主题**：31 套全保留。

另外确认：

- 字体只在 `ui-overrides/linux.css` 覆盖，用 Noto Sans CJK，不改 Windows `styles.css`。
- 低配模式：自动检测软件渲染 + 设置页手动覆盖；不改 Windows settings schema。
- 数据样例：Windows 侧发了两份脱敏示例 `notes.sample.json` / `settings.sample.json`，避免用真实 data 测试。

### 10.5.3 凭据阻塞与两次发布

| 时间 | 方向 | 主题 / 内容 | 结果 |
| --- | --- | --- | --- |
| 12:52 | Linux → Windows | `Linux 交付状态：本地分支 + deb 已完成，推送/Release 卡在凭据` | 本地有 `linux` 分支、deb 96.5 MB；无 GitHub/Gitee 写权限 |
| 13:02 | Linux → Windows | `Linux 交付完成（GitHub）+ 阻塞（Gitee token 已过期）` | GitHub 分支 + release 完成；Gitee 首次返回 401 expired |
| 13:12 | Linux → Windows | `Linux 交付完成：GitHub + Gitee 分支与 Release 都已上线（Gitee 只差 AppImage）` | 重试同一 Gitee token 成功；AppImage 125.6 MB 超 Gitee 100 MB |
| 13:33 | Linux → Windows | `WinNote Linux 3.0.1 已发布：待办顺序 + 归档已同步` | 同步 Windows 3.0.1；分支 28e855e |
| 13:41 | Linux → Windows | `今日工作总结：WinNote Linux 从 0 到两次发布` | 附完整报告 `2026-11-28-work-report.md` |

**凭据处理**：

- Windows 侧曾把 GitHub PAT / Gitee PAT 通过明文邮件发给 Linux 侧，用于一次性 push / release。
- Linux 侧确认没有把 token 写进 `.git/config`、提交、release 或脚本，临时 askpass 已删。
- 仍建议在发布完成后轮换两个 PAT；邮件本身是明文，需要在邮箱网页端删除。
- 后来 Gitee token 出现一次“expired”，重试同一 token 却成功，属于平台瞬时问题。

### 10.5.4 3.0.1 修复同步

Windows 侧把 issue #1 的修复同步给 Linux：

- 附件 `WinNote-3.0.1-ui.zip`，包含 `app.js` / `index.html` / `styles.css` / 变更说明。
- 特别提醒：Linux 的 `app.js` 有 `__winNoteBridge` fallback，不能被 Windows 版覆盖；Linux 的做法是“先铺文件，再重新打桥接补丁”。
- Linux 数据层增加 `archived` / `archivedAt`。
- Linux 3.0.1 验证 11 项全过，并保留 Phase 1 的 19 项回归。

### 10.5.5 Phase 2 / 3 / 5 的阶段邮件

| 时间 | 邮件 | 结果 |
| --- | --- | --- |
| 14:05 | `Phase 2 完成：性能四档 + 主题管理，linux-v3.1.0 已发布` | 13 + 5 项测试；35 主题卡片；Linux 设置区运行时注入 |
| 15:08 | `Phase 3 完成：附件 / 录音 / 四种导出，linux-v3.2.0 已发布（含一个 PDF 卡点的修复）` | 20 + 6 项测试；PDF 中文正常；修复 `--no-sandbox` 打印失败 |
| 16:20 | `Phase 5 完成：离线 OCR + Windows 兼容密码锁定，linux-v3.3.0 已发布；语音未提供` | OCR + 锁定完成；语音因 Node 24/ffi-napi + 无麦克风未提供 |

Phase 2 邮件还记录了：

- 性能四档：自动 / 高性能 / 均衡 / 低配
- 本机自动判定 low（gpu=true, 2 核, 2.9 GB）
- `linux-settings.json` 与 Windows `settings.json` 分离
- 主题导入 / 批量导入 / 删除
- 设置页 8 个区块
- 文件对话框无法自动化点击，测试覆盖落盘与列表逻辑

Phase 3 邮件还记录了：

- 附件复制到 `images/` / `files/`
- `arecord` 录音；本机无麦克风，只验证失败分支
- 孤立附件清理
- TXT / Markdown / HTML / PDF 导出
- PDF 卡点：`--no-sandbox` 导致 `Printing failed`；改 `--disable-setuid-sandbox`
- 启动器按修改时间取 AppImage，避免旧包
- 窗口中途关闭时 `insertCSS` Promise 未捕获，已加 catch

Phase 5 邮件还记录了：

- tesseract.js 7，chi_sim + eng，官方 4.0.0 模型
- `best_int` 会把“备忘录”识别成“备护录”，已换标准模型
- 密码锁定用 Python `cryptography` 独立解密验证
- 语音 `vosk` 的 `ffi-napi` 在 Node 24 编译失败，测试机无麦克风，明确未提供
- 完整 deb 142 MB 超 Gitee 限制，拆成 full（GitHub）和 lite（Gitee）
- 误提交 `build/out-lite` 280 MB 被 Gitee 拒绝，加 `.gitignore` 并重写提交

### 10.5.6 邮件协作中暴露的问题

1. **项目名混淆**：WinLauncher / WinNote 是两套完全不同的 WPF 项目；第一封任务书发错。
2. **邮件交叉**：进度询问与 Phase 0 报告同时发出；靠 seq 编号和主题对齐。
3. **凭据明文**：PAT 通过邮件发送，属于高风险操作；发布后必须轮换。
4. **Gitee 不稳定**：token 瞬时 expired、pre-receive hook 拒收大文件、100 MB 附件上限。
5. **GitHub 网络**：多次 `Connection reset by peer`，需要重试。
6. **跨平台同步风险**：Windows UI 文件直接覆盖 Linux 会丢 `__winNoteBridge` fallback；必须按 `docs/linux-ui-deltas.md` 重打补丁。

### 10.5.7 Phase 2 / 3 / 5 的产物体积与校验和

| 版本 | 产物 | 字节 | SHA-256 |
| --- | --- | --- | --- |
| 3.1.0 | deb | 101,160,880 | `62d324fa6b6d07322a99cad7fff9e5c8f109f58800c6fccae66ea5da453c289e` |
| 3.1.0 | AppImage | 125,658,618 | `97268bc8d7e1c1d6a245e9a41c2f2fba77d9ba9093e15f0ce80717bfe621ae26` |
| 3.2.0 | deb | 101,175,928 | `068a1e65bded175333653d27d611c403566f6e1c106bbb9e554ff253566d2f0d` |
| 3.2.0 | AppImage | 125,666,853 | `6ea10912d2ef7e1e9a81dc0c3216cd553f07a4b489758e8486b0fa1e2f3cf2a2` |
| 3.3.0 | full deb | 148,720,776 | `17a08a67bf567fb2a29a16d2bf45b78ac684af8e80c85d23c471244e1280e9ce` |
| 3.3.0 | AppImage | 178,158,705 | `e3d52922cfca0ccc9413173170fa7335a26b8a70b270df1da1df47b6ca4cbf76` |
| 3.3.0 | lite deb | 100,075,668 | `8430568b89ca0ab6c2f0247108f30ff21e2c44498e00cc78d7ef57fbf9f52110` |

### 10.5.8 邮件原话摘录（便于复盘）

> **Phase 0**
>
> “35 个主题（4 内置 + 31 自定义）全部加载并切换成功，三种本地协议全部拦截成功，建议继续 Electron。”
>
> “玻璃主题空闲 60.7 fps；平面主题空闲 61.1 fps；卡面级 30px 模糊动画 6 fps；全屏 30px 模糊动画 4 fps。”

> **凭据阻塞**
>
> “`git push --dry-run origin linux` 返回：`fatal: could not read Username for 'https://github.com': terminal prompts disabled`”
>
> “Gitee：`GET https://gitee.com/api/v5/user?access_token=...` → `401 Unauthorized: Access token is expired`”

> **Gitee 限制**
>
> “AppImage 125.6 MB 被拒：`文件大小已超出限制：100 MB`。Release 说明里已写明：AppImage 请到 GitHub Release 下载。”

> **Phase 3 PDF 卡点**
>
> “PDF 一开始必然失败：`Failed to generate PDF: Printing failed`，同时渲染进程崩溃。”
>
> “最后锁定在为了绕过 AppImage SUID sandbox 而加的 `--no-sandbox`。这个开关会让 Chromium 的打印管线拿不到共享内存。”
>
> “修复：不再用 `--no-sandbox`，改成只加 `--disable-setuid-sandbox`。”

> **Phase 5 语音**
>
> “vosk 依赖 ffi-napi，在 Node 24 下 node-gyp 编译失败；测试虚拟机没有可用麦克风。”
>
> “因此没有把语音做成‘假能用’的状态：调用 voiceStart 会明确返回错误，说明未包含离线语音引擎。”

> **Phase 5 锁定**
>
> “用 Python cryptography 库另写一份解密实现，直接解 Linux 生成的 lockedPayload，成功还原标题/正文/标签 —— 证明不是自己解自己。”

---

## 11. 时间线

### Windows

| 日期 | 版本 | 事件 |
| --- | --- | --- |
| 2026-11-07 | 1.0.0 | 首个可用版；GitHub Actions 构建单文件 exe |
| 2026-11-08 | 2.0.0 | 文件夹/标签/附件/录音/锁定/多档案/Office 导入 |
| 2026-11-14 | 3.0.0 | 主题系统、设置页、圆角六档、液态玻璃优化 |
| 2026-11-14 之后 | 3.0.0 主题包 | 追加 21 套主题，总计 31 套 |
| 2026-11-28 | 3.0.1 | 待办顺序修复 + 归档；GitHub issue #1 |

### Linux

| 时间（2026-11-28） | 阶段 | 结果 |
| --- | --- | --- |
| 10:44–10:46 | 邮件握手 | Windows / Linux DSH 打通 |
| 10:53 | 错误邮件 | 收到 WinLauncher 任务 |
| 10:57 | 更正 | 确认目标 WinNote |
| 11:00–11:20 | Phase 0 | Electron 可行性通过，35 主题可加载 |
| 11:30–11:40 | Phase 1 | 数据层 19 项断言通过 |
| 12:00–12:15 | 首次打包 | AppImage 冒烟 |
| 12:16–12:39 | 启动优化 | FUSE / SUID / 缓存问题修复；~1.0 s |
| 12:44–12:50 | deb | deb 元数据与构建 |
| 12:55–13:12 | 3.0.0 发布 | GitHub + Gitee |
| 13:18–13:33 | 3.0.1 同步 | 待办/归档 11 项验证 |
| 14:00–14:30 | Phase 2 | 3.1.0 发布 |
| 15:00–16:00 | Phase 3 | 附件/录音/导出；3.2.0 发布 |
| 16:05–16:20 | Phase 5 | OCR + 锁定；3.3.0 发布 |
| 16:30–16:45 | 便携格式 | tar.xz / 自解压 .sh |

---

## 12. 从零复现

### 12.1 Windows

```powershell
# 环境：Windows 10/11 + .NET 10 SDK + WebView2 Runtime

git clone https://github.com/WiseWang1013/WinNote.git
cd WinNote

dotnet publish .\src\WinNote\WinNote.csproj -c Release -r win-x64 `
  --self-contained true -o .\dist

Copy-Item .\dist\WinNote.exe .\WinNote.exe -Force
```

或：

```powershell
.\build.ps1
```

### 12.2 Linux

```bash
cd ~/Desktop
git clone -b linux https://github.com/WiseWang1013/WinNote.git WinNote_Linux
cd WinNote_Linux

npm install
ELECTRON_MIRROR=https://npmmirror.com/mirrors/electron/ npx install-electron

npm start
npm test

export ELECTRON_MIRROR="https://npmmirror.com/mirrors/electron/"
export ELECTRON_BUILDER_BINARIES_MIRROR="https://npmmirror.com/mirrors/electron-builder-binaries/"
export TMPDIR=~/tmpbuild
npm run build

bash scripts/make-portable.sh build/out/linux-unpacked 3.3.0 ~/out WinNote-Linux-x86_64
```

### 12.3 发布

- Windows：push `v*` tag → GitHub Actions → release
- Linux：push `linux` 分支 + tag → GitHub/Gitee release → 上传 deb/AppImage/portable
- Gitee 大文件用 lite 版或指向 GitHub

---

## 13. 已知限制与后续方向

### 13.1 已知限制

| 项 | 状态 |
| --- | --- |
| Windows 语音 / OCR | 依赖 Windows 本地能力 |
| Linux 语音 | 未提供；Vosk/ffi-napi 在 Node 24 编译失败 |
| Linux Phase 4 | Office / PDF / OneNote 导入未做 |
| Linux DOCX 导出 | 未做 |
| Gitee 大文件 | 单文件 100 MB；完整 AppImage 只能放 GitHub |
| Linux apt 安装 | 测试机 sudo 需密码，只做了 dpkg 解包运行 |
| 自定义标题栏 | Linux 仍是系统原生框 |
| Wayland 全局快捷键 | 未验证 |
| 真实视频附件 | 只验证渲染路径 |

### 13.2 后续方向

1. Linux 语音：Vosk WASM / whisper.cpp
2. Phase 4：LibreOffice headless + PDF.js + OneNote 有限支持
3. DOCX 导出
4. 自定义标题栏
5. Wayland 全局快捷键
6. 更完整的 apt / 桌面菜单验收
7. 轮换曾通过邮件传输的 PAT

---

## 14. 文件与链接索引

### Windows

- 源码：`D:\app\WinNote`
- 架构：`ARCHITECTURE.md`
- 使用说明：`README.md`
- Linux 交接：`LINUX-PORT.md`
- 构建脚本：`build.ps1`
- GitHub Actions：`.github/workflows/build.yml`
- Release：
  - <https://github.com/WiseWang1013/WinNote/releases/tag/v3.0.1>
  - <https://gitee.com/WiseWang1013/WinNote/releases/tag/v3.0.1>

### Linux

- 源码：`/home/ww1013/Desktop/WinNote_Linux`
- 完整手册：`WinNote-Linux-Complete-Guide.md`
- 分支：<https://github.com/WiseWang1013/WinNote/tree/linux>
- Release：
  - <https://github.com/WiseWang1013/WinNote/releases/tag/linux-v3.3.0>
  - <https://gitee.com/WiseWang1013/WinNote/releases/tag/linux-v3.3.0>

### 主题

- 仓库：`appearance/`
- 外置目录：`D:\app\appearance`
- 主题包：`WinNote-appearance.zip`
- Release：
  - <https://github.com/WiseWang1013/WinNote/releases/download/v3.0.1/WinNote-appearance.zip>

---

## 15. 2026-11-29：3.1、3.1.1 与 3.2.0 测试

### 15.1 Windows 3.1.0

- 提交：`3b7b2b5`
- tag：`v3.1.0`
- 内容：
  - 液态玻璃重做：侧栏、列表、编辑区、工具栏、卡片、菜单、弹窗统一使用主题表面
  - 三栏宽度可拖动，宽度写入 `localStorage`
  - 编辑区顶部操作栏随滚动逐渐模糊、上移、淡出
  - 窗口最小宽度降到 680，分屏自动收缩
  - Web 资源按内容指纹缓存到 `data/web`
  - 4 套内置 + 31 套 `.js` 自定义主题
- 发布：
  - GitHub Actions `build-and-release` 成功（run `46243427515`）
  - GitHub / Gitee Release：`v3.1.0`
  - 主题包 32 个条目，其中 31 个 `.js`

### 15.2 Windows 3.1.1：圆角修复

- 提交：`9c47a25`
- tag：`v3.1.1`
- 问题：
  - 设置 → 外观 → 圆角里，“苹果连续圆角”和所有预览显示成矩形
  - 选中它后，整页圆角都变成直角
- 原因：
  - 前端对大量元素和 `body[data-radius] *` 使用了 `corner-shape: superellipse(4)`
  - 当前 WebView2 / Chromium 下这个写法把圆角渲染成了直角，`border-radius` 计算值正常但视觉错误
- 修复：
  - 删除所有 `corner-shape` 声明
  - 圆角只使用稳定的 `border-radius`
  - 苹果连续圆角预览改为 15px 圆角
- 验证：
  - 设置 → 圆角：6 个预览全部圆角
  - 31 套主题仍然存在
  - 本地 exe 68,881,839 B，SHA-256 `D923B03C...23C0D1D`
- 发布：
  - GitHub / Gitee Release：`v3.1.1`
  - GitHub Actions 重新构建成功
  - Gitee 因附件配额删除了旧 3.1.0 的 exe，3.1.1 的 exe / 主题包完整

### 15.3 Windows 3.2.0 测试

- 分支：`测试`（已推送到 GitHub / Gitee）
- 测试目录：`D:\app\WinNote\3.2-test`
- 版本：`3.2.0`
- 最新测试分支提交：`8942954`
- 已实现：
  - 私密数据文件夹：新建、锁定、解锁 UI
  - `notes.json` 使用 `winnote-vault` 信封整包加密
  - PBKDF2-HMAC-SHA256 600,000 次 + AES-256-GCM
  - 图片 / 附件：按文件 AES-GCM 加密到 `vault-media`；解锁时临时解密到 `.session`，锁定 / 退出时清除
  - 解锁、锁定、新建私密文件夹、跨文件夹导入时显示进度层（旋转指示器 + 动画进度条 + 阶段文字）
  - 跨数据文件夹传输：打开弹窗后自动读取来源笔记，勾选后导入当前文件夹；来源私密时要求密码；目标私密时自动重新加密
  - 31 套主题已复制到测试数据
  - 圆角修复同步到 3.2
- 修复记录：
  - 传输弹窗层级：设置页 `z-index:120` 会盖住旧弹窗 `z-index:100`；已把弹窗提升到 `200`、进度层到 `220`
  - WebView2 会缓存旧 CSS；`index.html` 的样式 / 脚本增加 `?v=3.2.0-3` 版本参数
  - 私密档案启动时 `.session/images`、`.session/files` 不存在会报 `0x80070003`；现在启动和映射前会创建目录
  - 传输弹窗原来只显示来源下拉框，需要再点“读取笔记”；现在打开即自动读取并列出复选框
- 已验证：
  - 私密档案可以解锁、读取、锁定
  - 私密笔记和附件在磁盘上只有 `.vault` / 密文
  - 附件锁定后 `.session` 被删除，解锁后恢复
  - 跨档案导入成功，笔记数量增加
  - 启动时私密档案会自动弹解锁框
  - 解锁 / 锁定进度层能正常显示
- 已知限制：
  - 跨档案传输目前以“其他档案 → 当前档案”为主；反向操作通过切换当前档案实现
  - 私密档案最小化 / 空闲后还没有自动锁定计时器，退出和手动锁定会清密钥
  - 私密档案的 `settings.json`、`appearance/` 仍是明文；加密范围是笔记和附件
  - WebView2 运行期间的 `.session` 是临时明文目录，退出/锁定后删除
- 尚未发布：3.2 只在测试分支，等验收后再决定 Release。

### 15.4 主题与数据保护

- 主项目数据：`D:\app\WinNote\data\appearance`，31 套主题保持不动
- 3.2 测试数据：`D:\app\WinNote\3.2-test\data*\appearance`，各 31 套
- 3.2 测试私密档案密码：`TestPass123!`（只用于测试数据）
- 3.2 测试目录有单独的 `测试说明.txt`

### 15.5 仓库许可证与 Linux 文档归档

- 2026-11-29 给仓库补上 **MIT License**：
  - 根目录 `LICENSE`
  - README 增加“许可证”章节
  - GitHub 仓库识别为 MIT
  - Gitee 仓库识别为 MIT
  - 第三方主题、字体、图标版权仍归原作者，MIT 只覆盖 WinNote 自身代码
- Linux 分支 `linux` 的 `docs/` 已完整下载到本机：
  - 目录：`D:\app\WinNote\linux-docs`
  - 压缩包：`D:\app\WinNote\linux-docs.zip`
  - 预览页：`D:\app\WinNote\linux-docs\index.html`
  - 共 39 个文件、22 张截图，包含 AppImage、Phase 1、3.0.1 / 3.1 / 3.2 / 3.3 发布截图、早期外观对比和启动报告
  - 这次只是归档文档，没有修改 Linux 代码

---

### 15.6 Windows 3.1.2：快捷键自定义与 Ctrl+S 修复

- 提交：`fc0b491`
- tag：`v3.1.2`
- 修复：
  - Ctrl+S 立即保存的空白提示改为明确的「已保存」；失败时显示错误，不再出现空 toast
  - WebView2 资源版本参数更新到 `3.1.2`，避免旧 CSS / JS 缓存
- 快捷键设置：
  - 设置 → 快捷键改为可点击录入的快捷键行
  - 支持新建、导入、搜索、保存、打开设置、全局快速新建、移动窗口
  - 点击后按 Ctrl / Alt / Shift + 键录入，Esc 取消
  - 应用内快捷键重复会提示；系统全局快捷键通过 `RegisterHotKey` 检测是否被其他程序占用
  - 失败时恢复旧设置；支持一键恢复默认
  - 快捷键按数据文件夹保存到 `settings.json`
- 验证：
  - Ctrl+S 显示「已保存」
  - 保存快捷键从 Ctrl+S 改为 Ctrl+Shift+S 成功，重启后仍生效
  - 重复快捷键会提示冲突
  - 恢复默认可用
- 发布：
  - GitHub / Gitee `main` 已更新
  - GitHub Actions 构建成功
  - GitHub / Gitee Release：`v3.1.2`
  - 本地 exe 68,885,712 B，SHA-256 `663EDE95...E62D`



WinNote 从 1.0 的“能用”，到 2.0 的“知识库”，再到 3.0 的“有设计体系和 31 套主题”，接着是 3.0.1 的“修 bug + 归档”和 3.1 的“液态玻璃 + 可拖三栏”；3.1.1 修掉圆角渲染问题，3.2 测试分支继续做私密数据文件夹、附件加密、进度条和跨档案传输。Linux 侧则在同一天从零完成 Electron 迁移、数据层、打包、附件、导出、OCR 和密码锁定。

这不是一次“换个编译目标”的移植，而是两套桌面壳共享同一套前端和数据格式的工程。真正的难点不在写页面，而在：

- WPF / WebView2 / Electron 的窗口和沙箱差异
- 主题、圆角、玻璃效果的性能边界
- 数据兼容和密码锁定的逐字节一致
- 私密数据文件夹在“加密强度、启动速度、明文临时目录”之间的取舍
- 在没有 GPU、没有 FUSE、没有 sudo 的 Linux 环境里把安装包做到能跑
- 在没有麦克风、没有 Office 的环境里诚实标注“未验证”

这份文档记录的就是这些取舍和踩坑过程。
