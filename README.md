# WinNote Linux

WinNote 3.0 的 Linux 版（Electron + 复用原 `wwwroot` 前端）。
源项目 `/home/ww1013/Desktop/WinNote` 是只读参考，本目录才写 Linux 代码。

## 当前进度

| 阶段 | 状态 |
| --- | --- |
| Phase 0 可行性验证 | ✅ Electron 45 / Chromium 156，corner-shape、backdrop-filter、color-mix 全部支持，31 套主题可加载 |
| Phase 1 壳 + 数据 | ✅ NoteStore / settings.json / 多 profile / 关闭前 flush / 字体覆盖 / 低配模式自动检测 |
| Phase 2 主题 + 设置页 | 待开始 |
| Phase 3 附件 / 录音 / 导出 | 待开始 |
| Phase 4 导入 | 待开始 |
| Phase 5 OCR / 锁定 / 打包 | 打包（AppImage）已提前完成，其余待开始 |

## 运行

```bash
npm install          # 首次
npm start            # 开发模式
```

数据默认放在 `~/.local/share/WinNote/`（可用 `WINNOTE_DATA_DIR` 覆盖）：

```
~/.local/share/WinNote/
├─ profiles.json          # 多数据文件夹
├─ data/                  # 默认 profile
│  ├─ notes.json
│  ├─ settings.json
│  ├─ images/  files/  appearance/
```

## 测试

```bash
npm test             # Phase 1 集成测试：load → 编辑 → 关窗 flush → 重启校验 → profile 切换
```

## 打包

```bash
npm run build        # 产出 build/out/WinNote-<version>-x86_64.AppImage
npm run build:dir    # 只产出未打包目录 build/out/linux-unpacked
```

### 运行 AppImage 的两个坑

1. **FUSE**：Ubuntu 24.04 / 26.04 默认没有 `libfuse2`，直接双击会报
   `dlopen(): error loading libfuse.so.2`。装 `libfuse2` 即可，或临时这样跑：

   ```bash
   ./WinNote-1.0.0-x86_64.AppImage --appimage-extract-and-run
   ```

2. **沙箱**：AppImage 里 `chrome-sandbox` 没有 setuid 位，内核会拒绝

   ```bash
   ./WinNote-1.0.0-x86_64.AppImage --no-sandbox
   ```

   长期方案是把 AppImage 安装到系统（用 AppImageLauncher 之类），或者改成 deb 包由包管理器设置 setuid。

## 目录

```
electron/         主进程：main / preload / bridge / store / protocols / spike
ui/               从 wwwroot 复制的 HTML/CSS/JS（只改了 app.js 那处桥接适配）
ui-overrides/     Linux 适配层（字体栈、低配模式），用 insertCSS 注入
appearance/       31 套主题
test/             Phase 1 集成测试与截图脚本
test-data/        脱敏示例数据（来自 Windows 侧）
docs/             Phase 0 / Phase 1 / AppImage 的截图与报告
mock-data/        Phase 0 协议测试素材
```
