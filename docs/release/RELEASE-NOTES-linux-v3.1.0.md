# WinNote Linux 3.1.0

Phase 2：设置页从「能看」变成「完整可用」。

## 新增

- **性能四档**：自动 / 高性能 / 均衡 / 低配。设置页新增「Linux 性能」区，
  按 GPU、CPU 核数、内存自动建议，也可手动指定；配置保存在 `~/.local/share/WinNote/linux-settings.json`，
  不污染 Windows 的 `settings.json` 结构。`WINNOTE_PERF=low|balanced|high` 环境变量优先级最高。
  - 低配：关闭玻璃模糊与过渡动画，跳过 GPU 初始化
  - 均衡：模糊降到 10px、过渡缩短到 90ms
  - 高性能：保留主题原始效果
- **主题管理**：导入单个 `.js` 主题、从任意目录批量导入、删除当前 profile 的主题文件
  （只删数据目录里的副本，不动仓库自带的 31 套）。主题脚本继续在 `contextIsolation` 下运行，拿不到 Node 权限。
- **设置页校对**：外观 / 主题 / 数据 / 隐私 / 窗口 / 快捷键 / Linux / 关于 八个区块，
  四档性能、主题色、圆角、深浅、动画、顶部安全边距都能持久化。
- 版本号与关于页改为 Linux 标识（`Linux (Electron)`）。

## 安装

```bash
sudo apt install ./WinNote-Linux-amd64.deb
win-note
```

或免安装：

```bash
chmod +x WinNote-Linux-x86_64.AppImage
./WinNote.sh          # 没有 libfuse2 时用启动器（自动解压并缓存）
```

数据目录默认 `~/.local/share/WinNote/`；Windows 版 `data/` 可直接拷过来。

## 已知限制

- 首版没有语音输入；OneNote `.one` 不支持（Phase 4 按要求跳过）
- 导入 / 导出 / OCR / 密码锁定仍是占位（Phase 3、Phase 5 再做）
- 窗口使用系统原生框；Wayland 下全局快捷键不可用
- 低配的 GPU 开关在切换后需要重启才完全生效（模糊与动画即时生效）
