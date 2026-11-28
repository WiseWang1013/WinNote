# WinNote Linux 3.0.0

Windows 版 WinNote 3.0 的 Linux 移植（Electron + 复用原 `wwwroot` 前端），与 Windows 版数据格式互通。

## 安装

### deb（推荐）

```bash
sudo apt install ./WinNote-Linux-amd64.deb
win-note            # 或从应用菜单点「WinNote / 备忘录」
```

包内已把 `chrome-sandbox` 设成 4755，安装后**不需要** `--no-sandbox`。

### AppImage（免安装）

```bash
chmod +x WinNote-Linux-x86_64.AppImage
```

- 系统有 `libfuse2`：可直接运行
- Ubuntu 24.04+ 默认没有 `libfuse2`：用同目录的 `WinNote.sh` 启动器（自动解压到 `~/.cache`，只解一次）
- 也可以 `./WinNote-Linux-x86_64.AppImage --appimage-extract-and-run`

## 数据目录

默认 `~/.local/share/WinNote/`：

```
~/.local/share/WinNote/
├─ profiles.json      # 多数据文件夹
├─ data/
│  ├─ notes.json      # 与 Windows 版同结构
│  ├─ settings.json   # 扁平 schema，与 Windows 版一致
│  ├─ images/  files/  appearance/
```

用 `WINNOTE_DATA_DIR=/path` 可以换目录。Windows 的 `data/` 直接拷过来就能读。

## 功能

- 文件夹、标签、智能文件夹、置顶、最近删除
- 31 套自定义主题 + 4 套内置主题，深浅色、主题色、6 档圆角、动画开关
- 多数据文件夹（profile）切换
- 待办、图片、附件（导入导出在后续版本）
- 三档性能模式（低/中/高，自动检测，`WINNOTE_PERF` 可强制）
- `Ctrl+Alt+W` 呼出/收起（X11）

## 已知限制

- 首版**没有语音输入**（计划 Vosk，Phase 5）
- **OneNote `.one` 不支持**，只支持 PDF / Word 导入
- 导入 / 导出 / OCR / 密码锁定仍是占位实现（Phase 3–5）
- 窗口使用系统原生框，未复刻 Windows 的自定义标题栏
- Wayland 下全局快捷键不可用

## 技术栈

Electron 45.5.0 / Chromium 156 / Node 24；数据层为纯 Node 实现，无原生依赖；打包用 electron-builder 26.18.0。
