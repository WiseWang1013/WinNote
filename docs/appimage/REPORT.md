# AppImage 打包与冒烟测试

> 产物：`build/out/WinNote-1.0.0-x86_64.AppImage`（120 MB / 125,654,543 字节）
> 工具：electron-builder 26.18.0 + Electron 45.5.0
> 打包命令：`npm run build`（`npx electron-builder --linux AppImage`）

## 打包结果

- 代码全部打进 `resources/app.asar`，前端 `ui/`、31 套 `appearance/`、`ui-overrides/` 一起进包
- 运行时不依赖任何 npm 包（只用 Electron 内置模块），所以包里没有 `node_modules`
- 可执行名 `WinNote`，图标取 `ui/icon.png`（256×256）
- 未打包目录 `build/out/linux-unpacked/` 可用来排查启动问题

## 冒烟测试（真机跑的，不是只看构建成功）

1. 启动 AppImage → 窗口标题「备忘录」，页面从 `file:///…/app.asar/ui/index.html` 加载（asar 内读取正常）
2. 首次启动自动创建 `~/.local/share/WinNote/{profiles.json, data/{images,files,appearance}}`
3. 在打包版里点「新建备忘录」、填标题和正文 → `data/notes.json` 立刻落盘
4. 关闭窗口（走关闭前 flush）→ 重新启动 AppImage → 笔记还在，内容完整
5. 低配模式自动生效：`body[data-perf="low"]`（这台机器软件渲染）
6. 字体覆盖生效：`Noto Sans CJK SC` 排在最前
7. `app.asar` 里的 `appearance.local` 协议正常，主题能加载

截图：`01-appimage-running.png`（重启后读回笔记）、`02-appimage-new-note.png`（新建保存后的界面）、`03-rebuilt-original-theme.png`（改名重建后的最终包）。

## 两个必须知道的坑

### 1. FUSE

这台 Ubuntu 26.04 没有 `libfuse2`，直接运行会失败：

```
dlopen(): error loading libfuse.so.2
AppImages require FUSE to run.
```

解决办法二选一：

- 装依赖：`sudo apt install libfuse2`（推荐，装完双击就能跑）
- 不装依赖，临时跑：`./WinNote-1.0.0-x86_64.AppImage --appimage-extract-and-run`

### 2. chrome-sandbox 权限

AppImage 里的 `chrome-sandbox` 没有 setuid 位，Chromium 沙箱会拒绝启动，需要：

```bash
./WinNote-1.0.0-x86_64.AppImage --no-sandbox
```

更干净的做法是后续出 deb 包，由包管理器给 `chrome-sandbox` 设 setuid，用户就不需要加参数。

## 还没做的

- deb 包（按确认，Phase 5 再补）
- 自定义标题栏（现在用系统原生框，能拖动、能缩放）
- 桌面集成（`.desktop` 已生成，但 `Categories` / 图标缓存还没在系统里安装）
