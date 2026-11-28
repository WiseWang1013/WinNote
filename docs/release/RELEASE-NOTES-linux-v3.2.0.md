# WinNote Linux 3.2.0

Phase 3：附件、录音、导出。

## 新增

- **图片附件**：从磁盘选择或直接粘贴，复制到当前 profile 的 `images/`，
  以 `https://media.local/` 渲染，支持删除。
- **普通文件 / 音频 / 视频附件**：复制到 `files/`，笔记里显示文件 chip /
  播放器；点击 chip 用系统默认程序打开（`xdg-open`）。
- **孤立附件清理**：保存笔记时扫描所有笔记引用，删除 10 分钟以前、没有任何笔记引用的文件，
  不会误删仍在使用的附件。
- **录音**：`arecord` 采集，停止后生成 `.wav` 插入笔记，可播放；麦克风不可用时给出明确错误。
- **导出**：
  - PDF：`webContents.printToPDF`，A4、保留背景，中文 / 表格 / 待办 / 图片正常
  - HTML：单文件，`media.local` 图片自动内联成 `data:` URL
  - Markdown：图片改写成相对路径，并复制到 `<标题>.assets/`
  - TXT：纯文本。

## 修复

- **PDF 导出失败**：之前为了绕过 AppImage 的 SUID sandbox 用了 `--no-sandbox`，
  该开关会让 Chromium 的 `printToPDF` 直接失败。改为只加 `--disable-setuid-sandbox`
  （保留命名空间沙箱），既能启动，也能正常导出 PDF。

## 安装

```bash
sudo apt install ./WinNote-Linux-amd64.deb
win-note
```

AppImage：`./WinNote.sh`（无 libfuse2 时自动解压并缓存）。

## 已知限制

- 这台测试虚拟机没有可用麦克风，录音链路只验证到「失败提示正确」；真机录音需要用户验收
- DOCX 导出未实现（不阻塞本阶段）
- OneNote / Office 导入（Phase 4）按要求跳过
- OCR / 密码锁定 / 语音识别在 Phase 5
