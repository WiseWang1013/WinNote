# WinNote Linux 3.3.0

Phase 5：OCR、密码锁定（与 Windows 逐字节兼容）。语音未随包提供，原因见下。

## 新增

- **离线 OCR**：内置 Tesseract（chi_sim + eng，WASM 版 tesseract.js），
  图片右键/工具栏「识图」识别后按行插入当前笔记。语言可在设置里切换（简体中文+英语 / 英语）。
  全程本地，不调用云 OCR。
- **密码锁定**：与 Windows 3.0.1 完全同格式
  - PBKDF2-HMAC-SHA256，140000 次，16 字节 salt，32 字节 key
  - AES-256-GCM，12 字节 nonce，16 字节 tag
  - payload = base64(JSON `{nonce, tag, data}`)
  - 已用独立的 Python 实现（cryptography 库）解密验证互通
  - 锁定后标题/正文/标签/图片/附件全部清空，解锁恢复
- 设置页保留 OCR 语言选择与密码入口。

## 两个 deb 版本（受 Gitee 100 MB 单文件限制）

| 版本 | 大小 | 内容 | 在哪 |
| --- | --- | --- | --- |
| `WinNote-Linux-amd64.deb`（完整） | 141.8 MB | 含 OCR 引擎与语言数据 | GitHub |
| `WinNote-Linux-amd64-lite.deb`（精简） | 95.4 MB | 不含 OCR（其余功能相同） | Gitee |

AppImage（169.9 MB，含 OCR）只在 GitHub 提供。

## 语音：未提供，原因

- `vosk` 依赖 `ffi-napi`，在 Node 24 下无法编译（node-gyp 失败），本机无法产出离线识别引擎
- 测试虚拟机也没有可用麦克风
- 备选路线：vosk-browser（WASM）+ 独立模型文件，或 whisper.cpp；需要在有麦克风的机器上验收
- 当前调用语音会得到明确错误提示，不会静默失败

## 安装

```bash
sudo apt install ./WinNote-Linux-amd64.deb     # 完整版
sudo apt install ./WinNote-Linux-amd64-lite.deb # 精简版
win-note
```

## 已知限制

- 语音输入未提供（见上）
- 录音需要可用麦克风（本机没有，只验证了失败提示）
- OCR 首次识别需要解压语言数据（约 1–3 秒），之后常驻内存
- OneNote / Office 导入（Phase 4）按要求跳过
