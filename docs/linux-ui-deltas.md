# Linux 侧对共享 UI 的改动清单

`ui/` 是从 Windows 的 `src/WinNote/wwwroot` 复制的。以下差异是 Linux 必需的，
**Windows 侧更新 UI（如 3.0.1 补丁）覆盖后，需要重新应用**：

## ui/app.js（必须）

WebView2 与 Electron 的桥接兼容，共两处：

1. 顶部新增
   ```js
   const nativeBridge = (window.chrome && window.chrome.webview) || window.__winNoteBridge;
   ```
2. `call()` 里 `window.chrome.webview.postMessage(...)` → `nativeBridge.postMessage(...)`
3. `init()` 里

   ```js
   if (!nativeBridge) { ...提示...; return; }
   if (window.chrome && window.chrome.webview) window.chrome.webview.addEventListener('message', onBridgeMessage);
   else nativeBridge.onMessage(onBridgeMessage);
   ```

一次覆盖后检查：`grep -n "nativeBridge" ui/app.js` 应有 4 处命中。

## ui/index.html（仅显示文案，可选）

- 侧栏与设置页版本号：`WinNote 3.0.x` → 当前 Linux 版本（如 `WinNote 3.1.0`）
- 关于页：`Windows 10 / 11` → `Linux (Electron)`

这些只是文案，覆盖后不影响功能。

## 不需要改、也不应该改的

- `ui/styles.css`、`ui/themes.js`：Linux 的字体与低配覆盖都在 `ui-overrides/linux.css`，
  通过 `webContents.insertCSS` 注入
- Linux 专属设置区（性能四档）在 `ui-overrides/linux-settings.js`，运行时注入，
  不改 `index.html`

## 覆盖后的自检

```bash
grep -c nativeBridge ui/app.js          # 应为 4
npm test                                # 19 项 Phase 1 回归
WINNOTE_SPIKE=1 WINNOTE_SPIKE_SCRIPT=../test/check310-set ./node_modules/.bin/electron .
```
