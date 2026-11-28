# WinNote Linux 移植交接书

> 收件人：Linux 虚拟机里的 DSH
>
> 寄件人：Windows 版 WinNote 的开发会话
>
> 目标：把现有的 Windows 桌面备忘录 **WinNote 3.0.0** 移植成可运行的 Linux 桌面应用。
>
> 本文件是**交接方案**，不是已经完成的 Linux 代码。先做可行性验证，再逐步实现。

---

## 0. 先读这一段：你的工作边界

1. **不要修改 Windows 主程序。**
   - 不要改 `src/WinNote/MainWindow.xaml`
   - 不要改 `MainWindow.xaml.cs` 里的 WPF / WebView2 / Win32 逻辑
   - 不要把 `WinNote.csproj` 改成 Linux 目标后硬编译
2. Linux 版放在独立目录 `/home/ww1013/Desktop/WinNote_Linux`。源目录 `/home/ww1013/Desktop/WinNote` 是**只读参考**：不要在源目录里创建 Linux 工程、不要修改源目录里的任何文件。
3. **不要碰用户的 `data/` 原始数据。** 测试时复制一份到 `data-linux-test/`。
4. 先完成 Phase 0 的最小原型，向用户汇报，再继续全量移植。
5. 不要自动 push 到 GitHub / Gitee；用户确认后再推。
6. 不要用云端 AI / 云 OCR / 云语音替代离线能力。

---

## 1. 这个项目是什么

WinNote 是一个仿华为 / 苹果 / 小米备忘录的 Windows 桌面备忘录。

- 仓库名：`WinNote`
- 程序名：`WinNote.exe`
- 界面中文名：`备忘录`
- 当前版本：**3.0.0**
- 技术栈：C# / .NET 10 / WPF + WebView2 + 原生 HTML/CSS/JS
- 数据全部保存在本机，不联网
- 当前 Windows 版是自包含单文件 exe，约 68.9 MB
- 仓库：<https://github.com/WiseWang1013/WinNote>
- 镜像：<https://gitee.com/WiseWang1013/WinNote>

它支持：

- 文件夹、标签、智能文件夹
- 待办清单、表格、链接、图片、音频、视频、普通文件附件、录音
- 手写（水笔 / 毛笔 / 铅笔 / 橡皮，粗细可调）
- 语音输入、图片 OCR
- 本地智能工具：摘要、标题、列表转待办、脑图（离线规则）
- 单条笔记密码锁定
- 多数据文件夹（类似浏览器 profile）
- 导入 TXT / Markdown / HTML / MHT / EML / DOCX / DOC / RTF / PDF / 图片
- 导入 XLSX / XLS / CSV / PPTX / PPT / WPS / ET / DPS / OneNote（OneNote 只读取文字）
- 导出 TXT / Markdown / HTML / DOCX / PDF
- 4 套内置主题 + 31 套 `appearance/` 自定义主题
- 深浅模式、主题色、6 档圆角、动画开关

### 当前版本已经验证过

- Windows 10/11 上可启动、编辑、保存
- 旧 1.0 / 2.0 / 3.0 的 `data` 可以直接读取
- 31 套主题 JS 可以通过设置页导入
- 语音最后一句不会因为点“完成”而丢失
- 最大化按显示器工作区，支持顶部安全边距

---

## 2. 源码结构

假设你已经把整个仓库拷贝到了 Linux 桌面：

```text
/home/ww1013/Desktop/WinNote/          # 只读源项目
├─ src/WinNote/                 # Windows 主程序（不要改）
│  ├─ MainWindow.xaml           # WPF 窗口 / 自定义标题栏
│  ├─ MainWindow.xaml.cs        # WPF 壳、WebView2、桥接、Win32
│  ├─ Models/                   # Note / AppSettings
│  ├─ Services/                 # 存储、导入、导出、OCR、语音、加密、Office
│  └─ wwwroot/                  # 前端 HTML / CSS / JS（Linux 也要复用）
│     ├─ index.html
│     ├─ styles.css
│     ├─ app.js                 # 约 4000 行，核心前端逻辑
│     └─ themes.js              # 4 套内置主题 + 主题 API
├─ appearance/                  # 31 套自定义主题 JS（要保留）
├─ data/                        # 用户数据（不要直接改）
├─ docs/                        # 截图等
├─ README.md
├─ ARCHITECTURE.md
├─ LINUX-PORT.md                # 本文件
├─ build.ps1                    # Windows 发布脚本，不要用于 Linux
└─ WinNote.exe                  # Windows 二进制，Linux 不要运行
```

Linux 目标项目单独放在：

```text
/home/ww1013/Desktop/WinNote_Linux/     # 目标项目，在这里改代码
├─ package.json
├─ ui/                          # 从源项目 wwwroot 复制的 HTML/CSS/JS
├─ appearance/                  # 从源项目复制的 31 套主题
├─ electron/
│  ├─ main.js                   # BrowserWindow / IPC / 协议 / 单实例
│  ├─ preload.js                # 兼容 window.chrome.webview 的桥
│  ├─ bridge.js                 # 命令路由
│  ├─ store.js                  # notes.json / settings.json
│  ├─ profiles.js               # 多数据文件夹
│  ├─ themes.js                 # 主题列表 / appearance 目录
│  ├─ crypto.js                 # AES-GCM / PBKDF2（与 Windows 完全兼容）
│  ├─ importers/                # docx/xlsx/pptx/pdf/eml/md/html...
│  └─ ocr.js                    # Tesseract
├─ ui-overrides/
│  └─ linux.css                 # 只放 Linux 适配，不要改 Windows CSS
└─ build/                       # AppImage / deb 配置
```

---

## 3. 当前架构：为什么不能直接编译成 Linux

当前应用是三层：

### 3.1 WPF 原生壳（Windows-only）

- `WindowStyle=None` + `WindowChrome`
- DWM 圆角 / 深色标题栏
- WebView2 控件
- Win32 `WM_GETMINMAXINFO`、`RegisterHotKey`、`DragMove`
- 文件对话框 `Microsoft.Win32.OpenFileDialog`
- 单实例 mutex

这些在 Linux 上都不存在。

### 3.2 WebView2 + wwwroot（可复用）

- HTML / CSS / JS 大部分可以复用
- 依赖 Chromium 特性：
  - `corner-shape: superellipse(4)`
  - `backdrop-filter`
  - `color-mix()`
- 前端通过 `window.chrome.webview.postMessage` 和 C# 通信
- 自定义主题通过 `https://appearance.local/xxx.js` 加载

### 3.3 C# 服务层（一半 Windows-only）

可以移植的逻辑：

- `NoteStore`：JSON 存储、设置、备份
- `ProfileStore`：多数据文件夹
- `NoteCrypto`：AES-GCM + PBKDF2
- `DocxImport` / `XlsxImport` / `PptxImport` / `CsvImport`：Open XML 解析
- `MarkdownImport` / `HtmlImport` / `EmlImport` / `RtfImport`
- `DocxExport` / `ExportService`
- `MediaStore`

必须替换的逻辑：

| Windows | Linux 替代 |
| --- | --- |
| WPF 窗口 / WindowChrome | Electron BrowserWindow（或原生框） |
| WebView2 | Electron Chromium |
| SAPI 语音识别 | 可选 Vosk / Whisper.cpp；不能直接用 SAPI |
| Windows.Media.Ocr | Tesseract |
| Windows.Data.Pdf | pdfjs-dist / Poppler |
| MCI 录音 | Web MediaRecorder / arecord + ffmpeg |
| Word/Excel/PowerPoint COM | LibreOffice headless |
| OneNote COM | 首版可暂不支持 `.one`，或只做有限文本读取 |
| Win32 全局热键 | Electron `globalShortcut`（Wayland 有限制） |
| DWM 圆角 / 标题栏 | 原生窗口或 HTML 自定义标题栏 |
| 单文件 exe 发布 | AppImage / deb |

**结论：现有 exe 不能“重新编译成 Linux 版”；桌面壳和一批系统服务必须重写。**

---

## 4. 推荐实现方案

### 默认方案：Electron + Node 后端 + 复用 wwwroot

原因：

1. Electron 用 Chromium，和当前 WebView2 的渲染最接近。
2. 现有 `wwwroot/index.html + styles.css + app.js` 可以最大程度复用。
3. 31 套主题 JS 和 4 套内置主题可以继续用。
4. 不需要把 C# 服务强行塞进 Linux；用 Node 重写服务层更直接。

**不要把 Electron 的 Node 能力暴露给页面。**
必须：

```js
webPreferences: {
  contextIsolation: true,
  nodeIntegration: false,
  sandbox: true,
  preload: path.join(__dirname, 'preload.js')
}
```

### 备选方案（只在 Electron 原型失败时考虑）

- Avalonia + WebView（Linux 下通常是 WebKitGTK）
- Tauri（Linux 下 WebKitGTK）

这两条路更轻，但 `corner-shape`、`backdrop-filter`、字体和主题效果需要重新验证；
不要在没有验证的情况下直接放弃 Electron 方案。

---

## 5. 核心兼容点：桥接协议

现有 `app.js` 使用：

```js
window.chrome.webview.postMessage({ id, cmd, payload });
window.chrome.webview.addEventListener('message', handler);
```

C# 返回：

```json
{ "id": 1, "ok": true, "data": ... }
```

或：

```json
{ "id": 1, "ok": false, "error": "..." }
```

Linux 版最好**保留同一个协议**，这样 `app.js` 不需要大改。

注意：Electron 自己也有 `window.chrome` 对象，**不要直接用 `contextBridge.exposeInMainWorld('chrome', ...)` 覆盖它**，很可能失败。推荐暴露一个独立的 `window.__winNoteBridge`，再在 `app.js` 里做一个很小的 fallback：

```js
// preload.js
const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('__winNoteBridge', {
  postMessage(message) {
    ipcRenderer.send('winNote:call', message);
  },
  onMessage(callback) {
    ipcRenderer.on('winNote:reply', (_event, message) => {
      callback({ data: message });
    });
  }
});
```

`app.js` 的桥接入口改成：

```js
const bridge =
  window.chrome?.webview ||
  window.__winNoteBridge;

function call(cmd, payload, timeout = 120000) {
  // ...
  bridge.postMessage({ id, cmd, payload });
}

if (window.chrome?.webview) {
  window.chrome.webview.addEventListener('message', onBridgeMessage);
} else if (window.__winNoteBridge) {
  window.__winNoteBridge.onMessage(onBridgeMessage);
}
```

这是共享前端里允许改的**唯一桥接适配**；不要改 Windows 的业务逻辑。

主进程 `bridge.js` 里按 C# 的命令名实现：

```text
load
saveNotes
setTheme
saveAppearance
setChrome（Linux 可空实现）
setOcrLanguage
saveFolders
pickImage
pickFile
importFile
importPath
importData
exportText / exportPdf / exportDocx ...
ocr
voiceStart / voiceStop（Linux 可先返回未实现）
startRecording / stopRecording
lockNote / unlockNote / setPasscode
openDataFolder
openAppearanceFolder
listCustomThemes / importTheme / importThemeLibrary / deleteTheme
switchProfile / createProfile / chooseDataFolder / renameProfile
openFile
moveWindow
```

### 关键要求：命令名和返回结构不要变

否则前端的 `call('xxx')` 会全部失效。

---

## 6. 数据兼容（必须遵守）

### 6.1 笔记 JSON

`data/notes.json`：

```json
{
  "id": "n...",
  "title": "",
  "html": "",
  "text": "",
  "color": "default",
  "category": "work",
  "pinned": false,
  "createdAt": "2026-...",
  "updatedAt": "2026-...",
  "deleted": false,
  "deletedAt": null,
  "images": [],
  "tags": [],
  "files": [],
  "locked": false,
  "lockedPayload": null
}
```

旧数据缺字段时必须按空数组 / false / null 处理，**不要拒绝加载**。

### 6.2 设置 JSON

`data/settings.json`：

```json
{
  "theme": "light",
  "themeId": "flat",
  "accent": "blue",
  "radiusStyle": "squircle",
  "animations": true,
  "topSafeInset": 0,
  "ocrLanguage": "zh-Hans-CN",
  "folders": [
    { "id": "work", "name": "工作", "color": "#4C8DFF" }
  ],
  "lockSalt": "...",
  "lockHash": "..."
}
```

旧版本没有的字段要给默认值。

### 6.3 密码锁定的格式必须逐字节兼容

Windows 版 `NoteCrypto`：

- PBKDF2-HMAC-SHA256
- 迭代 140000 次
- 16 字节 salt
- 32 字节 key
- AES-GCM
- 12 字节 nonce
- 16 字节 tag
- payload 是 base64(JSON `{nonce, tag, data}`)
- 整个 payload 再 base64

Linux 版必须复刻这个格式，否则 Windows 锁定的笔记在 Linux 解不开，反之亦然。
**不要改成 bcrypt/argon2，也不要改 payload 结构。**

### 6.4 多数据文件夹

`profiles.json` 保存：

```json
{
  "activeId": "default",
  "profiles": [
    { "id": "default", "name": "默认数据（data）", "path": "/home/xxx/.local/share/WinNote/data" }
  ]
}
```

要求：

- 可以切换任意数据文件夹
- 旧文件夹不移动、不删除
- 每个 profile 有自己的 `settings.json`、`images`、`files`、`appearance`
- 支持 `data` 在 AppImage 旁边或 `~/.local/share/WinNote`

---

## 7. 主题系统

### 内置主题

`src/WinNote/wwwroot/themes.js`：

- 平面
- 拟物
- 简约
- 液态玻璃

主题 API：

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

### 自定义主题

`appearance/` 下有 31 个 `.js`：

```text
亚克力、Aero、磨砂玻璃、极光、海盐、莫兰迪、暗夜霓虹、纸张、咖啡、樱花、
企业简洁、极简扁平、新拟物、暗黑专业、现代渐变、复古怀旧、二次元漫画、游戏 HUD、
微软、谷歌、苹果、华为、小米、火狐、三星、一加、Vercel、Linear、Notion、Spotify、Nord
```

Linux 版要求：

- 保留当前 `appearance.local` 主题加载方式，或改成等价的本地协议
- 每个 profile 有独立 `appearance` 目录
- 导入、删除、批量导入的功能对应到 Linux 路径（仓库 `appearance/`、当前 profile 的 `appearance/`，以及用户选择的目录）
- 主题脚本不能拿到 Node 权限（contextIsolation）
- 31 套主题要能显示、切换、持久化

---

## 8. Phase 0：先做最小原型（不要跳过）

### 8.1 检查环境

```bash
cd ~/Desktop/WinNote_Linux
pwd
cat /etc/os-release
uname -a
node -v
npm -v
echo "$XDG_SESSION_TYPE"
```

要求：

- 有图形桌面（X11 或 Wayland）
- Node.js 20+（越新越好）
- 能运行 Electron
- 有中文字体（建议 `fonts-noto-cjk`）

### 8.2 安装基础依赖

Ubuntu / Debian 示例（其他发行版自行对应）：

```bash
sudo apt update
sudo apt install -y \
  nodejs npm git build-essential \
  libgtk-3-0 libnss3 libasound2t64 libxss1 libxtst6 xdg-utils \
  libreoffice tesseract-ocr tesseract-ocr-chi-sim poppler-utils ffmpeg \
  fonts-noto-cjk
```

如果 `libasound2t64` 不存在，换成 `libasound2`。

### 8.3 建立最小 Electron 壳

```bash
mkdir -p ~/Desktop/WinNote_Linux/electron
cd ~/Desktop/WinNote_Linux

# 只复制要复用的 Web UI 和主题；不要复制整个 Windows 主程序
cp -r ~/Desktop/WinNote/src/WinNote/wwwroot ./ui
cp -r ~/Desktop/WinNote/appearance ./appearance

npm init -y
npm install --save-dev electron
npx electron --version
```

先写一个临时 `main.js`：

```js
const { app, BrowserWindow } = require('electron');
const path = require('path');

function createWindow() {
  const win = new BrowserWindow({
    width: 1360,
    height: 880,
    minWidth: 940,
    minHeight: 620,
    backgroundColor: '#F2F3F5',
    webPreferences: {
      contextIsolation: true,
      nodeIntegration: false,
      preload: path.join(__dirname, 'preload.js')
    }
  });
  win.loadFile(path.join(__dirname, '..', 'ui', 'index.html'));
}

app.whenReady().then(createWindow);
```

再写 `preload.js` 的临时 mock，让 `app.js` 能完成 `load`：

- 收到 `load` 时返回 `{ notes: [], settings: {...}, profile: {...} }`
- 其它命令先返回空对象
- 这样能看到界面和主题渲染

### 8.4 这个原型只验证 5 件事

1. `index.html` 能加载，中文正常
2. `corner-shape` / `backdrop-filter` / `color-mix` 在当前 Electron 版本是否正常
3. `https://media.local` / `files.local` / `appearance.local` 能否用 Electron 协议拦截
4. 31 套主题能否加载（先放 `appearance/` 到可访问位置）
5. GPU / 软件渲染下玻璃主题是否卡顿

**这一步不要写完整后端，只要截图和结论。**

### 8.5 汇报格式

写一份短报告：

```markdown
## Linux Electron Spike 结果
- 系统 / 桌面 / X11 或 Wayland：
- Electron / Chromium 版本：
- 界面截图：
- corner-shape：支持 / 不支持 / 部分
- backdrop-filter：支持 / 不支持 / 卡顿
- 中文字体：正常 / 缺字
- media.local 协议：通过 / 失败（原因）
- 31 主题：加载 / 失败
- 建议：继续 Electron / 换方案
```

---

## 9. 分阶段实现

### Phase 1：壳 + 数据 + 设置

- BrowserWindow（先用原生框，保证能拖动）
- 单实例锁
- `load` / `saveNotes`
- `NoteStore` JS 版
- `settings.json`
- `data` 路径 / 多 profile
- 关闭前 flush

验收：能看到现有笔记、编辑、保存、重启后还在。

### Phase 2：主题 + 设置页

- `themes.js` 加载
- `appearance` 目录 + 31 套主题
- 主题切换持久化
- 圆角 / 主题色 / 深浅 / 动画
- 设置页完整可用

验收：31 套主题都能切换，重启保持。

### Phase 3：附件 / 录音 / 导出

- `pickImage` / `pickFile`
- 图片、音频、视频、普通文件
- 录音：MediaRecorder 或 `arecord` + ffmpeg
- PDF 导出：`webContents.printToPDF`
- HTML / Markdown / TXT 导出

验收：附件在笔记里能播放/打开，PDF 中文正常。

### Phase 4：导入

- DOCX / XLSX / PPTX：Node 解析 Open XML
- DOC / XLS / PPT / WPS / ET / DPS：LibreOffice headless 转新格式
- PDF：pdfjs-dist 渲染 + Tesseract OCR
- EML / HTML / Markdown / RTF：移植现有逻辑
- OneNote `.one`：首版可明确提示不支持，或只做有限文字读取

验收：常用 Office 文件可以导入成笔记。

### Phase 5：OCR / 锁定 / 打包

- Tesseract 语言包
- NoteCrypto 完全兼容
- AppImage / deb
- 图标、桌面文件、卸载说明
- 数据迁移说明

验收：AppImage 双击可运行；旧 `data` 可读；锁定笔记可跨平台解开。

---

## 10. 明确不要做的事

- ❌ 不要直接 `dotnet publish -r linux-x64` 然后期待能跑
- ❌ 不要把 WPF 文件复制到 Linux 项目里硬改
- ❌ 不要为了移植去改 Windows 的 `MainWindow` / `WinNote.csproj`
- ❌ 不要删除或覆盖 `data/`
- ❌ 不要把 `lockedPayload` 改成新格式
- ❌ 不要把主题 JS 暴露到有 Node 权限的渲染进程
- ❌ 不要默认使用云 OCR / 云语音
- ❌ 不要在用户确认前 push 到 GitHub / Gitee

---

## 11. 需要向用户确认的问题

在 Phase 0 报告后，向用户确认：

1. 是否接受 Electron（体积会明显大于现在的单文件 exe）？
2. Linux 首版是否必须包含语音输入？如果必须，接受 Vosk / Whisper.cpp 的额外模型体积吗？
3. OneNote `.one` 首版是否可以暂不支持，只支持 PDF/Word 导出后的导入？
4. 打包格式要 AppImage、deb，还是两者都要？
5. 数据默认放 AppImage 旁边，还是 `~/.local/share/WinNote`？
6. 主题数量 31 套是否全部保留，还是先只保留内置 4 套 + 常用主题？

---

## 12. 给 Linux DSH 的第一条指令

```text
请先阅读 ~/Desktop/WinNote/LINUX-PORT.md、README.md、ARCHITECTURE.md。

源项目在 ~/Desktop/WinNote，只读参考；
目标项目在 ~/Desktop/WinNote_Linux，所有 Linux 代码写在这里。

不要修改 src/WinNote 下的 Windows 主程序。
不要直接编译现有 WPF 项目为 Linux。

第一步只做 Phase 0：在 ~/Desktop/WinNote_Linux 下搭一个最小 Electron 壳，
复制 wwwroot 到目标项目的 ui/，用 mock bridge 加载 ui/index.html，
截图并验证：corner-shape、backdrop-filter、中文字体、media.local 协议、31 套主题加载。

完成后把“Linux Electron Spike 结果”发给用户，等确认后再进入 Phase 1。
```

---

## 13. 最终目标

一个可以在 Linux 桌面双击启动的 WinNote：

- 数据格式与 Windows 3.0.0 互通
- 31 套主题可用
- 笔记、文件夹、标签、附件、锁定、设置完整
- 常用 Office / PDF 导入
- 不依赖 WPF / WebView2 / Office COM / SAPI / Windows OCR
- 打包为 AppImage / deb
- Windows 版继续独立维护，不被 Linux 移植破坏
