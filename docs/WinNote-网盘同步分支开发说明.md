# WinNote 网盘同步分支开发说明

> 面向：准备给 WinNote 写「网盘同步」分支的朋友  
> 适用版本：**Windows 3.0.0 – 3.1.2**  
> 明确不包含：**3.2 测试分支**、Linux 分支、私密数据文件夹 / `.vault` 加密格式  
> 建议分支：`feature/cloud-sync`，从 `main` 的 3.1.2 拉出  
> 许可证：MIT（第三方主题和素材版权归原作者）

---

## 1. 先理解 WinNote 是什么结构

WinNote 是：

- **C# / .NET 10 / WPF** 桌面壳
- **WebView2** 承载 HTML/CSS/JS 前端
- 业务数据全部是本地文件，不依赖账号或云
- 前端通过 `window.chrome.webview.postMessage` 与 C# 通信

同步功能最合适的切入点不是 WebView 里的 JS，而是 **C# 的本地文件层**。Python 只负责和网盘打交道，不建议让 Python 直接改正在运行的 `notes.json`。

---

## 2. 数据文件夹长什么样

### 2.1 一个数据文件夹的典型内容

```text
<某个数据文件夹>/
  notes.json          # 所有笔记，核心数据
  settings.json       # 主题、文件夹、快捷键、笔记锁等设置
  images/             # 笔记中的图片
  files/              # 笔记中的附件、录音、文件
  appearance/          # 自定义 .js 主题（可选）
  web/                # C# 解压出来的前端缓存，不参与同步
  WebView2/           # WebView2 用户数据 / 缓存，不参与同步
```

3.0–3.1.2 没有 3.2 的 `.session`、`vault-media`、`winnote-vault`，不要按 3.2 的格式写同步逻辑。

### 2.2 `notes.json`

`notes.json` 是 UTF-8 的 JSON 数组，一个元素对应一条笔记。C# 的 `Note` 模型字段：

```json
[
  {
    "id": "seed-welcome",
    "title": "欢迎使用备忘录",
    "html": "<div>正文 HTML</div>",
    "text": "正文纯文本",
    "color": "yellow",
    "category": "life",
    "pinned": false,
    "createdAt": "2026-11-30T12:00:00+08:00",
    "updatedAt": "2026-11-30T12:00:00+08:00",
    "deleted": false,
    "deletedAt": null,
    "archived": false,
    "archivedAt": null,
    "images": ["20261130_120000_abcd.png"],
    "files": ["20261130_120100_efgh.pdf"],
    "tags": ["生活", "同步"],
    "locked": false,
    "lockedPayload": null
  }
]
```

要点：

- `id` 在同一个数据文件夹内唯一。
- `html` 是笔记正文；`text` 是给搜索/预览用的纯文本。
- `images`、`files` 是文件名，不是绝对路径；文件分别在 `images/`、`files/`。
- `deleted` 是软删除，保留一段时间；同步时要带着 tombstones 一起同步，不能直接删掉远端记录。
- `locked` / `lockedPayload` 是单条笔记密码锁；同步时**原样传递**，不要尝试解密。
- `updatedAt` 是冲突判断最重要的字段之一。

### 2.3 `settings.json`

3.0–3.1.2 的 `settings.json` 包含：

- `theme`、`themeId`、`accent`、`radiusStyle`、`animations`
- `topSafeInset`（窗口安全边距）
- `ocrLanguage`
- `folders`（工作/生活/学习/灵感等分类）
- `shortcuts`（3.1.2 新增的可自定义快捷键）
- `lockSalt`、`lockHash`（单条笔记密码锁的校验信息）

**建议默认不要整包同步 `settings.json`。**  
原因：

- 主题、窗口边距、快捷键是设备偏好，直接覆盖会让另一台机器行为突变。
- `lockHash/lockSalt` 属于本机安全信息。
- 远端笔记的 `category` 需要本地有对应文件夹；如果要跨设备保持分类，应该只同步/合并 `folders`，而不是整包 settings。

如果确实要同步设置，建议把它作为独立可选项，并明确冲突策略。

### 2.4 `appearance/`

- 存放用户导入的 `.js` 主题。
- 3.1.2 仍然兼容 `WinNote.registerTheme({...})`。
- 可以选择同步，让多台机器主题一致。
- 不建议同步 `web/` 和 `WebView2/`。

---

## 3. 多个数据文件夹怎么处理

### 3.1 数据文件夹不是「全局唯一笔记库」

WinNote 支持多个独立数据文件夹。每个文件夹是一套完全独立的数据：

- 自己的 `notes.json`
- 自己的图片/附件
- 自己的 `settings.json`
- 自己的主题目录

笔记 ID 只在**同一个数据文件夹内**唯一，不同数据文件夹可以出现相同的 `id`。  
**绝对不要把两个数据文件夹的 `notes.json` 合并成一个数组。**

### 3.2 `profiles.json`

数据文件夹列表保存在程序旁边的 `profiles.json`（不可写时在用户本地数据目录）：

```json
{
  "activeId": "p_fee1dee61c",
  "profiles": [
    {
      "id": "p_fee1dee61c",
      "name": "私人",
      "path": "D:\\app\\WinNote\\data-私人"
    },
    {
      "id": "p_abc1234567",
      "name": "工作",
      "path": "D:\\app\\WinNote\\data-工作"
    }
  ]
}
```

关键：

- `id` 是数据文件夹的稳定身份，`name` 只是显示名。
- `path` 是当前机器上的绝对路径，换电脑可能不同。
- **不要同步 `profiles.json`**；它描述的是本机安装了哪些数据文件夹。
- 云端命名空间建议使用**同步 ID**，不要直接用文件夹名或绝对路径。
  - 可以在同步配置里为每个 profile 分配一个 `syncId`（默认可以用 profile id，但允许用户改）。
  - 这样即使两台电脑的数据文件夹路径不同，也能对应到同一个远端目录。

### 3.3 同步配置建议单独存放

不要把同步配置塞进 `settings.json`。建议放在：

```text
<程序目录>/sync-config.json
```

示例：

```json
{
  "version": 1,
  "profiles": [
    {
      "profileId": "p_fee1dee61c",
      "syncId": "personal-main",
      "dataDir": "D:\\app\\WinNote\\data-私人",
      "remoteNamespace": "winnote/personal-main",
      "enabled": true,
      "mode": "two-way"
    },
    {
      "profileId": "p_abc1234567",
      "syncId": "work-main",
      "dataDir": "D:\\app\\WinNote\\data-工作",
      "remoteNamespace": "winnote/work-main",
      "enabled": true,
      "mode": "two-way"
    }
  ]
}
```

每个 profile 独立同步、独立冲突、独立 manifest。  
一个 profile 同步失败，不应该影响另一个 profile。

---

## 4. 同步功能的基本运行逻辑

### 4.1 推荐的分层

```text
WebView 设置页
    │  syncNow / syncStatus
    ▼
C# SyncService
    │  启动 / 通信 / 状态 / 文件锁
    ▼
Python 同步脚本（独立进程）
    │  WebDAV / S3 / OneDrive / 其它
    ▼
网盘
```

- **C# 是 WinNote 数据文件的唯一写入者。**
- Python 负责：列远端文件、下载、上传、计算哈希、生成 manifest。
- Python 不建议直接写正在使用的 `notes.json`。它应该把远端内容下载到 staging，返回给 C#，由 C# 通过 `NoteStore` 合并和保存。

### 4.2 一次同步的步骤

以「双向同步」为例：

1. 用户点「立即同步」，或定时器/FileSystemWatcher 触发。
2. C# 先 `flushSave()`，确保当前编辑内容已经落盘。
3. C# 给 Python 一个稳定的快照目录（或让 Python 只读复制）。
4. Python 下载远端 manifest。
5. 对比三份状态：
   - 本地当前
   - 上次同步时的本地 manifest
   - 远端 manifest
6. 计算：
   - 只本地新增/修改 → 上传
   - 只远端新增/修改 → 下载
   - 两边都改 → 冲突处理
7. Python 把远端变更放到 staging，并输出结果。
8. C# 在数据文件夹锁内应用：
   - 合并 `notes.json`
   - 复制 `images/`、`files/`
   - 可选同步 `appearance/`
9. C# 写新的本地 manifest / 同步状态。
10. Python 上传本地新增/修改。
11. 更新远端 manifest。
12. UI 显示结果。

### 4.3 不建议的简单做法

以下做法能跑 Demo，但容易丢数据：

- 直接把远端 `notes.json` 覆盖本地。
- 直接把本地 `notes.json` 覆盖远端。
- 只比较文件修改时间，不比较内容哈希。
- 在 WinNote 正在写 `notes.json` 时直接读。
- 把多个数据文件夹混进一个远端目录。
- 把 `web/`、`WebView2/` 上传到网盘。

---

## 5. 文件同步范围

| 路径 | 是否同步 | 说明 |
| --- | --- | --- |
| `notes.json` | 是 | 核心数据，整包 JSON |
| `images/` | 是 | 笔记图片 |
| `files/` | 是 | 附件、录音、文件 |
| `appearance/` | 可选 | 自定义主题；默认建议同步 |
| `settings.json` | 默认否 | 设备偏好 + 密码锁信息，建议只选择性合并 `folders` |
| `web/` | 否 | 启动缓存，可重新生成 |
| `WebView2/` | 否 | WebView2 用户数据和缓存 |
| `*.tmp`、`*.bad-*` | 否 | 临时文件/损坏备份 |
| `profiles.json` | 否 | 本机数据文件夹列表 |
| 3.2 的 `.session/`、`vault-media/` | 否 | 不属于本分支范围 |

媒体文件通过 `images/`、`files/` 中的文件名被 `notes.json` 引用。同步时保持文件名不变即可，不需要改 HTML 里的 `https://media.local/...` 或 `https://files.local/...`。

---

## 6. 原子性、并发和文件锁

WinNote 的 `NoteStore` 写 `notes.json` 的方式是：

```text
写 notes.json.tmp
File.Move(tmp, notes.json, overwrite: true)
```

所以读取方可能看到旧文件或新文件，但正常情况下不会看到半个 JSON。

同步侧仍然要做：

1. **等待写入稳定**：检测 `.tmp` 消失、文件大小/时间稳定后再读。
2. **读取后校验 JSON**：解析失败就重试，不要上传损坏内容。
3. **C# 内使用数据文件夹锁**：应用远端变更时，和 `NoteStore` 的保存走同一把锁。
4. **不要同时让两个 Python 进程处理同一个 profile**。
5. **一个 profile 一个锁**，profile 之间可以并行。

推荐给每个数据文件夹一个锁文件：

```text
<dataDir>/.winnote-sync.lock
```

但注意：这个文件不要上传到网盘，也不要放进 `notes.json` 所在目录参与同步。

---

## 7. 冲突判断

### 7.1 manifest

不要只依赖 mtime。建议每个远端命名空间维护：

```json
{
  "version": 1,
  "syncId": "personal-main",
  "generatedAt": "2026-12-02T22:00:00+08:00",
  "files": {
    "notes.json": {
      "sha256": "...",
      "size": 12345
    },
    "images/20261130_120000_abcd.png": {
      "sha256": "...",
      "size": 34567
    }
  }
}
```

同步状态保存在本地 `sync-state/<syncId>.json`，不要写入数据文件夹。

### 7.2 笔记级冲突

`notes.json` 是整包文件，但合并应该按笔记 `id` 做：

- 本地新增、远端没有 → 上传
- 远端新增、本地没有 → 下载
- 两边同 id、内容一样 → 不动
- 两边同 id、只有一边 `updatedAt` 变化 → 取新
- 两边同 id、两边都变化 → **不要静默覆盖**
  - 保留本地版本
  - 把远端版本另存为一条新笔记，例如：
    - 标题后加 `（冲突副本 2026-12-02 22:00）`
    - 新 `id`
    - 保留原 `createdAt`
  - 在同步结果里告诉用户

### 7.3 附件冲突

附件优先按内容哈希处理：

- 远端已有相同 hash → 不重复上传
- 文件名相同但 hash 不同 → 改名保存，例如 `name_冲突_<hash8>.ext`
- 更新引用该文件的笔记 HTML 时，要同步替换文件名

不要在文件名冲突时直接覆盖，否则可能把另一条笔记的图片换掉。

### 7.4 删除

- `notes.json` 里的 `deleted: true` 是软删除。
- 同步时要传播软删除，不要直接把记录从数组里删掉。
- 删除附件要谨慎：只有确认没有任何笔记引用时才能清理。
- 3.0–3.1.2 会保留最近删除一段时间，跟随现有逻辑即可。

---

## 8. Python 脚本怎么接进 WinNote

### 8.1 推荐方案：独立 sidecar 进程，JSON Lines 通信

这是最稳、最容易维护的方式：

```text
WinNote.exe
  └── 启动 winnote-sync.exe 或 python.exe winnote_sync.py
        stdin/stdout 用一行一个 JSON 通信
```

优点：

- Python 崩溃不会拖死 WPF。
- Python 依赖（WebDAV/S3 SDK）独立安装。
- 不需要把 CPython 嵌进 .NET。
- 可以直接用 PyInstaller 打包成单文件。

### 8.2 C# 侧启动方式

```csharp
var psi = new ProcessStartInfo
{
    FileName = pythonPath, // 或 winnote-sync.exe
    Arguments = $"\"{scriptPath}\" --config \"{configPath}\"",
    UseShellExecute = false,
    RedirectStandardInput = true,
    RedirectStandardOutput = true,
    RedirectStandardError = true,
    CreateNoWindow = true,
    StandardOutputEncoding = Encoding.UTF8,
    StandardErrorEncoding = Encoding.UTF8,
};

var process = Process.Start(psi);
```

每行发一个请求：

```json
{"id":1,"cmd":"sync","syncId":"personal-main","dataDir":"D:\\app\\WinNote\\data-私人","mode":"two-way"}
```

Python 每行回一个响应/进度：

```json
{"id":1,"event":"progress","phase":"upload","done":3,"total":10}
{"id":1,"ok":true,"uploaded":7,"downloaded":2,"conflicts":1,"message":"完成"}
```

失败：

```json
{"id":1,"ok":false,"error":"WebDAV 401 Unauthorized"}
```

C# 用后台线程读取 stdout，不要阻塞 UI；设置超时和取消。

### 8.3 Python 侧骨架

```python
import json
import sys

def sync(request):
    send({"id": request["id"], "event": "progress", "phase": "scan", "done": 0, "total": 1})
    # 1. 读本地 notes.json
    # 2. 读远端 manifest
    # 3. 下载/上传/冲突
    # 4. 输出 staging 结果给 C#
    return {"id": request["id"], "ok": True, "uploaded": 0, "downloaded": 0, "conflicts": 0}

def send(obj):
    print(json.dumps(obj, ensure_ascii=False), flush=True)

for line in sys.stdin:
    line = line.strip()
    if not line:
        continue
    try:
        request = json.loads(line)
        if request.get("cmd") == "sync":
            send(sync(request))
        else:
            send({"id": request.get("id"), "ok": False, "error": "unknown cmd"})
    except Exception as exc:
        send({"id": None, "ok": False, "error": str(exc)})
```

### 8.4 更好的边界：Python 只做「远端 I/O」，C# 做「本地合并」

建议 Python 的职责限制在：

- 认证
- 列远端文件
- 下载到 staging
- 上传
- 生成远端 manifest
- 计算哈希

C# 的 `SyncService` 负责：

- 读取本地 `notes.json`
- 按笔记 ID 合并
- 写入 staging 后的 `notes.json`
- 复制媒体
- 更新 `NoteStore`
- 给前端发状态

这样不会出现两个进程同时写 `notes.json` 的问题。

### 8.5 部署 Python 的三种方式

#### 方式 A：用户安装 Python（最简单）

- 程序设置里配置 `python.exe` 路径。
- 需要 `requirements.txt` 里的依赖。
- 适合开发者自己和愿意装 Python 的用户。

#### 方式 B：PyInstaller 打包成 `winnote-sync.exe`（推荐分发）

```powershell
pyinstaller --onefile --name winnote-sync winnote_sync.py
```

- 把 exe 放到 `tools/winnote-sync/winnote-sync.exe`。
- C# 不需要知道 Python 安装位置。
- 体积会增加，但用户体验最好。

#### 方式 C：嵌入便携 Python 运行时

- 把 Python embeddable 包放到 `tools/python/`。
- C# 调用 `tools/python/python.exe tools/winnote-sync/winnote_sync.py`。
- 比 PyInstaller 更可控，但目录更大。

#### 不推荐：pythonnet 直接嵌入 WPF

`pythonnet` 可以让 C# 直接调用 Python，但会带来：

- Python 运行时部署
- GIL
- 崩溃影响主进程
- 打包和版本兼容问题

除非有非常强的理由，否则优先 sidecar。

### 8.6 也可以走本地 HTTP

Python 起一个只监听 `127.0.0.1` 的服务，C# 用 HTTP 调用：

- 好处：调试方便，语言边界清楚
- 风险：端口占用、需要本地 token、不能暴露到局域网

如果走 HTTP，至少：

- 只绑定 `127.0.0.1`
- 每次启动生成随机 token
- 校验 `Origin` / token
- 不要监听 `0.0.0.0`

---

## 9. C# 侧接入点

### 9.1 需要新增的东西

建议新增：

```text
src/WinNote/Services/SyncService.cs
src/WinNote/Models/SyncModels.cs
tools/winnote-sync/winnote_sync.py
tools/winnote-sync/requirements.txt
```

### 9.2 桥接命令

前端设置页新增「网盘同步」区块，通过现有 bridge 调用：

```text
syncStatus      查询当前 profile 的同步状态
syncNow         立即同步
syncSelectProfiles  选择哪些数据文件夹参与同步
syncOpenConfig  打开同步配置/日志
```

C# 在 `MainWindow` 的 `switch (message.Cmd)` 中处理，沿用现有的：

```csharp
Reply(message, new { ... });
```

不要新开一套 WebSocket 或另写一个前端。

### 9.3 与 NoteStore 协作

同步应用远端变更时：

```csharp
// 伪代码
lock (_store.Gate)
{
    // 1. 校验远端 notes.json
    // 2. 按 id 合并
    // 3. 复制媒体到 ImagesDir / FilesDir
    // 4. _store.SaveAll(mergedNotes)
}
```

注意 `NoteStore` 目前没有公开的 `Gate`；实际实现时可以在 `NoteStore` 增加一个 `MergeFromSync` 方法，或者给 `SyncService` 提供受控的合并入口。不要在外部绕过 `NoteStore` 直接写 `notes.json`。

### 9.4 触发时机

推荐：

1. 用户点「立即同步」
2. 应用启动后延迟几秒
3. 笔记保存后 debounce（例如 5–10 秒）
4. 应用退出前尝试一次（可取消）
5. 可选：定时（15/30 分钟）

不要在用户正在输入时频繁上传。

### 9.5 切换数据文件夹

切换 profile 时：

- 先 `flushSave()` 当前 profile
- 停止/暂停当前 profile 的同步任务
- 按新的 `profile.path` 启动对应同步
- 不要把 A profile 的 manifest 用到 B profile

---

## 10. 多设备、多数据文件夹的推荐约定

1. **一个数据文件夹对应一个远端命名空间**。
2. 远端 namespace 用 `syncId`，默认可以是 profile id，但允许用户命名。
3. 两个不同 profile 不要共用同一个 namespace。
4. 不要同步 `profiles.json`。
5. 不要用绝对路径作为远端 key；不同电脑路径不同。
6. 每台设备保留自己的 `sync-state/<syncId>.json`。
7. 远端 manifest 放在命名空间根目录，例如：

```text
<remote>/winnote/personal-main/
  .winnote/manifest.json
  notes.json
  images/
  files/
  appearance/
```

8. `.winnote/` 是同步元数据，不要放进 WinNote 数据文件夹，也不要让 WinNote 读取。
9. 远端目录如果被其他程序改名/移动，同步应提示「远端命名空间不存在」，不要自动重建后覆盖。

---

## 11. 安全注意事项

- 网盘 token / 密码不要写进 `settings.json`。
- 使用 Windows Credential Manager 或 DPAPI 保存凭据。
- 日志里不要打印 token、密码、完整笔记正文。
- 单条笔记的 `lockedPayload` 是密文，同步时原样传输；不要为了调试去解密。
- 不建议同步 `lockHash/lockSalt`；如果同步，必须明确告知用户。
- 不要把私密文件夹的 `.vault` 内容当成普通笔记同步；本分支不支持 3.2。
- 如果以后支持 3.2，必须单独设计，不要混进 3.0–3.1.2 的 manifest。

---

## 12. 建议的实现顺序

1. 从 `main` 的 3.1.2 拉 `feature/cloud-sync`。
2. 先做**只读扫描 + manifest**，不写任何文件。
3. 做单向「本地 → 远端」上传。
4. 做单向「远端 → 本地」下载到 staging，人工确认后应用。
5. 做双向同步和三方 manifest。
6. 做笔记级冲突副本。
7. 做附件 hash 去重和重命名。
8. 接入设置页状态、进度和错误提示。
9. 用两个真实数据文件夹副本测试，不要直接拿唯一数据测试。
10. 最后再接自动同步/定时同步。

---

## 13. 测试清单

至少覆盖：

- 单个 profile 双向同步
- 两个 profile 各自同步，互不污染
- 本地新增笔记
- 远端新增笔记
- 两边同时改同一条笔记（冲突副本）
- 删除和恢复
- 图片/附件新增、同名不同内容
- 笔记锁未解锁时同步
- 应用正在编辑时触发同步
- 切换数据文件夹时同步
- 网盘 401/超时/半途失败
- 同步过程中关闭应用
- `notes.json` 损坏/半截 JSON
- 数据文件夹路径移动
- 不同电脑路径不同但 `syncId` 相同

---

## 14. 最后强调的边界

- **只针对 3.0–3.1.2。**
- **不包含 3.2 测试分支**：3.2 的私密文件夹、`winnote-vault`、`vault-media`、`.session` 是另一套加密格式。
- **不包含 Linux 分支。**
- 不要修改 `profiles.json` 的语义。
- 不要让 Python 直接覆盖正在运行的 `notes.json`。
- 不要把 `web/`、`WebView2/`、`.tmp` 上传。
- 不要合并不同数据文件夹的笔记数组。

如果这几点守住，这个同步分支可以稳定地挂在 WinNote 现有数据层旁边，而不需要重写 WinNote。
