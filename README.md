# WinNote Linux

WinNote 3.0 的 Linux 版（Electron + 复用原 `wwwroot` 前端）。
源项目 `/home/ww1013/Desktop/WinNote` 是只读参考，本目录才写 Linux 代码。

## 当前进度

| 阶段 | 状态 |
| --- | --- |
| Phase 0 可行性验证 | ✅ Electron 45 / Chromium 156，corner-shape、backdrop-filter、color-mix 全部支持，31 套主题可加载 |
| Phase 1 壳 + 数据 | ✅ NoteStore / settings.json / 多 profile / 关闭前 flush / 字体覆盖 / 低配模式自动检测 |
| Phase 2 主题 + 设置页 | ✅ 性能四档、主题导入/删除/批量导入、设置页 8 个区块 |
| Phase 3 附件 / 录音 / 导出 | ✅ 图片/文件/音频/视频附件、录音、TXT/Markdown/HTML/PDF 导出 |
| Phase 4 导入 | 按用户要求跳过 |
| Phase 5 OCR / 锁定 / 语音 | ✅ OCR、密码锁定；⚠️ 语音未提供（vosk 原生绑定在 Node 24 无法编译，且无麦克风） |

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

## OCR 与密码锁定

- OCR：内置 tesseract.js（chi_sim + eng，离线），设置里可切换语言
- 密码锁定：PBKDF2-HMAC-SHA256 140000 次 + AES-256-GCM，与 Windows 版 payload 格式完全一致
  （已用独立 Python 实现验证互通）
- 语音：未提供。`vosk` 依赖的 `ffi-napi` 在 Node 24 下无法编译，测试机也无麦克风

## 两个 deb 版本

- `WinNote-Linux-amd64.deb`（完整，含 OCR，~142 MB）：GitHub
- `WinNote-Linux-amd64-lite.deb`（无 OCR，~95 MB）：Gitee（100 MB 限制）

## 四种安装/运行方式

| 方式 | 需要 root | 适用 |
| --- | --- | --- |
| deb | 是（`sudo apt install ./xxx.deb`） | 常规 Ubuntu 安装 |
| AppImage | 否 | 单文件、免安装 |
| 便携 tar.xz | 否 | 解压即用，可放 U 盘 |
| 自解压 .sh | 否 | 单个文件，双击/执行即可 |

### 免 root 运行（deb 装不上时用这个）

```bash
# 方案 A：自解压脚本，首次运行解压到 ~/.local/share/WinNote/portable-<版本>
chmod +x WinNote-Linux-x86_64-portable.sh
./WinNote-Linux-x86_64-portable.sh

# 方案 B：解压后直接跑
tar -xJf WinNote-Linux-x86_64-portable.tar.xz
./app/WinNote.sh

# 方案 C：注册到应用菜单（仍然不需要 root）
./install-user.sh WinNote-Linux-x86_64-portable.tar.xz
```

如果 `sudo apt install ./xxx.deb` 报认证失败，通常是没有 sudo 权限、密码没通过、
或缺少依赖；这三条都不需要 root。

## 附件与导出

- 图片：选择或粘贴，写入 `images/`，以 `https://media.local/` 显示
- 文件 / 音频 / 视频：写入 `files/`，显示 chip 或播放器，点击用系统默认程序打开
- 孤立附件：保存笔记时清理 10 分钟以前、没有任何笔记引用的文件
- 导出：TXT、Markdown（图片复制到 `<标题>.assets/`）、HTML（图片内联 data URL）、
  PDF（`printToPDF`，A4，中文/表格/待办/图片）
- 录音：`arecord` 采集，需要可用麦克风；没有设备时会明确提示

## 打包

```bash
npm run build        # 产出 build/out/WinNote-<version>-x86_64.AppImage
npm run build:dir    # 只产出未打包目录 build/out/linux-unpacked
```

### 怎么启动（不要直接双击 AppImage）

产物目录里给了一个启动器，**双击 `WinNote.sh`**（或 `WinNote.desktop`）就行：

- 系统有 `libfuse2` → 直接挂载 AppImage，最快
- 没有 `libfuse2`（Ubuntu 24.04+ 默认没有）→ 自动解压到 `~/.cache/winnote-appimage/`，只解一次，之后复用
- AppImage 里的 `chrome-sandbox` 没有 setuid 位 → 程序自动检测，只关闭 **setuid 沙箱**，
  保留命名空间沙箱。不要用 `--no-sandbox`：实测它会让 `printToPDF` 直接失败，`--disable-setuid-sandbox` 不会。

如果看到 `The SUID sandbox helper binary was found, but is not configured correctly`：
这是解压目录里的 `chrome-sandbox` 没有 root:root + 4755。启动器和程序里都会自动检测并关掉沙箱；
若仍报错，说明你跑的是旧缓存，删掉 `~/.cache/winnote-appimage/` 再启动即可。

手工跑也可以：

```bash
./WinNote.sh                       # 推荐
./WinNote-1.0.0-x86_64.AppImage --appimage-extract-and-run   # 等价，但不缓存
```

### 性能档位

启动时按 `GPU + CPU 核数 + 内存` 自动选低配 / 中配 / 高配，写进 `body[data-perf]`，
由 `ui-overrides/linux.css` 调整模糊半径与过渡。也可以强制指定：

```bash
WINNOTE_PERF=mid ./WinNote.sh
```

### Linux 小功能

- `Ctrl+Alt+W`：任意窗口下呼出 / 收起备忘录（X11 可用，Wayland 会被系统拒绝，日志里会写 unavailable）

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
