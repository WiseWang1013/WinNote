# WinNote Linux 3.0.1

同步 Windows 版 3.0.1 的两个修复（对应 issue #1）：

- **待办方框位置**：`.todo-box` 固定 `order: 0`、`.todo-text` 固定 `order: 1`，
  从普通行转成待办后，复选框始终在文字左侧。
- **归档**：笔记菜单新增「归档备忘录 / 取消归档」；侧栏新增「已归档」智能文件夹；
  归档后自动从全部 / 文件夹 / 标签 / 普通智能文件夹移出；全部待办勾选完成时提示归档。
- 数据结构新增 `archived` / `archivedAt`，旧数据缺失按 `false` / `null` 处理，无需迁移。

## 安装

### deb（推荐）

```bash
sudo apt install ./WinNote-Linux-amd64.deb
win-note            # 或从应用菜单点「WinNote / 备忘录」
```

包内已把 `chrome-sandbox` 设成 4755，安装后不需要 `--no-sandbox`；数据目录默认
`~/.local/share/WinNote/`，Windows 版的 `data/` 可直接拷过来。

### AppImage（免安装）

```bash
chmod +x WinNote-Linux-x86_64.AppImage
./WinNote-Linux-x86_64.AppImage            # 需要 libfuse2
./WinNote.sh                               # 没有 libfuse2 时用启动器（自动解压并缓存）
```

## 已知限制

- 首版没有语音输入（计划 Vosk）；OneNote `.one` 不支持
- 导入 / 导出 / OCR / 密码锁定仍是占位实现
- 窗口使用系统原生框；Wayland 下全局快捷键不可用
