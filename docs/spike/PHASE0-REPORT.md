# Linux Electron Spike 结果（Phase 0）

> 项目：`/home/ww1013/Desktop/WinNote_Linux`（源项目 `/home/ww1013/Desktop/WinNote` 只读，未改动）
> 时间：2026-11-28 11:1x（Asia/Shanghai）
> 范围：只做 Phase 0 最小原型，没有写完整后端；`data/` 未触碰，测试数据全部是内存 mock。

## 结论一览

| 项目 | 结果 |
| --- | --- |
| 系统 / 桌面 | Ubuntu 26.04.1 LTS / X11 / LXQt，2 vCPU + 2 GB 内存，**无 GPU**（llvmpipe 软件渲染） |
| Electron / Chromium | Electron 45.5.0，Chromium 156.0.8078.109，Node 24.22.3 |
| 界面截图 | `docs/spike/01-main-flat-light.png` … `14-acrylic-light.png` |
| corner-shape | 支持（`CSS.supports` 为 true，计算值 `superellipse(4)`） |
| backdrop-filter | 支持（计算值 `blur(12px)`）；空闲 60 fps，模糊动画时明显掉帧，见下 |
| color-mix | 支持 |
| 中文字体 | 正常（系统只有 Noto Sans CJK，Windows 字体全部缺失，靠兜底） |
| media.local 协议 | 通过（img 加载 256×256） |
| files.local 协议 | 通过（img 加载 256×256） |
| appearance.local 协议 | 通过（31 个自定义主题脚本全部注入成功） |
| 31 套主题 | 全部加载、全部切换成功（设置页 35 张卡片 = 4 内置 + 31 自定义） |
| 建议 | 继续 Electron |

## 具体数据

### 1. 特性支持

```
corner-shape: superellipse(4)   -> CSS.supports = true, 计算值 = superellipse(4)
corner-shape: round             -> CSS.supports = true
backdrop-filter: blur(12px)     -> CSS.supports = true, 计算值 = blur(12px)
color-mix(in srgb, ...)         -> CSS.supports = true
```

Chromium 156 已经把这几个特性全部落地，Windows 上用的 CSS 不需要降级。

### 2. 主题

- 内置：`flat` / `skeuo` / `minimal` / `glass`
- 自定义：31 个，全部注册成功（`acrylic`、`aero`、`anime-manga`、`apple`、`aurora`、`coffee`、`corporate-clean`、`dark-pro`、`firefox`、`frosted`、`game-hud`、`google`、`huawei`、`linear`、`microsoft`、`minimalist-flat`、`modern-gradient`、`morandi`、`neon`、`neumorphism`、`nord`、`notion`、`oneplus`、`paper`、`retro-vintage`、`sakura`、`samsung`、`seasalt`、`spotify`、`vercel`、`xiaomi`）
- 逐个切换 35 个主题：35/35 成功，`body[data-style]`、`--app-bg`、`--panel`、`--glass-blur` 都按主题正确变化
- 深色 / 浅色都验证过（`11-flat-dark.png`、`13-glass-dark.png`）

### 3. 协议拦截

Windows 版是 WebView2 的 `WebResourceRequested`；Electron 用 `protocol.handle('https', ...)` 拦截同名 host：

- `https://appearance.local/<file>` → 目标项目 `appearance/`
- `https://media.local/<file>` → 数据目录 `images/`
- `https://files.local/<file>` → 数据目录 `files/`
- 其余 https 走 `net.fetch(..., { bypassCustomProtocolHandlers: true })` 放行

三种协议全部命中，CSP（`script-src 'self' https://appearance.local`）没有报违规，控制台无 error / warning。

### 4. 性能（这台机器没有 GPU）

`app.getGPUFeatureStatus()`：`gpu_compositing = disabled_software`、`rasterization = disabled_software`、`opengl = disabled_off`，Electron 直接禁用了 GPU 合成（"GPU access is disabled due to frequent crashes"），实际是 llvmpipe 纯 CPU 光栅。

| 场景 | 帧率 |
| --- | --- |
| 玻璃主题空闲（不叠加额外模糊层） | 60.7 fps |
| 平面主题空闲 | 61.1 fps |
| 卡片级 30px 模糊动画（420×260 区域） | 6.0 fps（平均 168 ms/帧） |
| 全屏 30px 模糊动画 | 4.0 fps（平均 252 ms/帧） |

结论：静态玻璃主题完全可用；**大面积模糊 + 持续动画**在这台无 GPU 的机器上会卡。建议 Phase 2 加一个「低配模式」：检测到软件合成时把 `--glass-blur` 降到 0 或 8px，并且只在面板出现时做一次过渡，不做持续 blur 动画。

### 5. 字体

`getComputedStyle(body).fontFamily` = `"HarmonyOS Sans SC", "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", sans-serif`，这些字体在 Linux 上全部不存在，最终落到 fontconfig 的 `Noto Sans CJK SC`（`fc-match sans-serif` 也指向它）。中文显示正常、无方块（截图为证）。建议在 `ui-overrides/linux.css` 里补一条 Linux 字体栈，例如：

```css
body { font-family: "HarmonyOS Sans SC", "Noto Sans CJK SC", "Source Han Sans SC", "Noto Sans", system-ui, sans-serif; }
```

## 代码改动（只动了最小范围）

```
WinNote_Linux/
├─ electron/main.js        # BrowserWindow + 单窗口 + spike 入口
├─ electron/preload.js     # contextBridge 暴露 __winNoteBridge（不覆盖 window.chrome）
├─ electron/protocols.js   # media/files/appearance 三个 host 的 https 拦截
├─ electron/bridge.js      # mock 命令表：load / saveNotes / setTheme / saveAppearance...
├─ electron/spike.js       # Phase 0 自动巡检（特性 / 主题 / 协议 / 帧率 / 截图）
├─ electron/spike2.js      # 第二轮：等足渲染时间再截图，区分模糊负载
├─ ui/                     # 从 wwwroot 原样复制，仅改 app.js 两处桥接
├─ appearance/             # 31 套主题原样复制
├─ mock-data/              # 协议测试用的 icon.png，不是用户数据
└─ docs/spike/             # 截图与报告
```

`ui/app.js` 只改了两处（交接书允许的唯一桥接适配）：

1. `call()` 里的 `window.chrome.webview.postMessage` → `nativeBridge.postMessage`，其中 `nativeBridge = window.chrome?.webview || window.__winNoteBridge`
2. `init()` 里的存在性判断与事件绑定，改为按 `window.chrome.webview` 是否存在分别走 WebView2 / preload 桥

Windows 业务逻辑、`styles.css`、`themes.js`、`index.html` 一行未改；`src/WinNote` 与 `data/` 未触碰。

## 待确认（回复邮件即可）

1. Electron：接受吗？（本机 274 MB 运行时，AppImage 预计 100–130 MB）
2. 语音输入：首版必须吗？必须的话接受 Vosk 中文模型约 40 MB？
3. OneNote `.one`：首版先不支持，只做 PDF / Word 导入，可以吗？
4. 打包：先 AppImage，之后再补 deb，可以吗？
5. 数据目录：默认 `~/.local/share/WinNote`，AppImage 同级目录只作为选项？
6. 31 套主题：全部保留（已验证可行），还是先保留内置 4 套 + 常用？
