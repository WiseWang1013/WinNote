# 启动速度与「打不开」问题

## 一、为什么你双击打不开

不是程序本身没起来，是被两个系统级门槛挡在外面了：

| 现象 | 原因 | 现在怎么解决 |
| --- | --- | --- |
| 双击 AppImage 毫无反应 | Ubuntu 24.04+ 默认没有 `libfuse2`，AppImage 挂载失败 | 新增 `WinNote.sh` 启动器：检测不到 FUSE 就解压一次到 `~/.cache` 再运行，之后复用 |
| 终端里跑报 `SUID sandbox helper binary` / 直接退出 | AppImage 里的 `chrome-sandbox` 没有 setuid 位 | 程序内自动检测：沙箱不可用才关闭（`no-sandbox`），正常安装 deb 时仍启用沙箱 |

所以现在正确的双击对象是 **`WinNote.sh`**（或 `WinNote.desktop`），不是 AppImage 本身。

## 二、做了什么优化

1. **性能档位（低 / 中 / 高）**
   启动前按 `GPU 设备 + CPU 核数 + 内存` 判定，写进 `body[data-perf]`：
   - 低配：禁用 GPU 进程、关掉 backdrop-filter 与过渡
   - 中配：保留玻璃，模糊半径降到 10px，过渡 90ms
   - 高配：完全交给主题自己
   也可以用 `WINNOTE_PERF=low|mid|high` 强制指定。

2. **低配直接跳过 GPU 初始化**
   这台机器没有独立 GPU，Chromium 每次启动都要尝试一次注定失败的 GPU 进程。判定为低配时加 `--disable-gpu` 等开关，省掉这段等待。

3. **窗口先隐藏，画好再显示**
   `show: false` + `ready-to-show`，避免白屏闪烁，用户感知是「一出现就是画好的界面」。

4. **启动器缓存解压**
   没有 FUSE 时只解压一次（约 8.6 秒），之后直接跑解压后的二进制。

## 三、实测数据

环境：Ubuntu 26.04 / 2 vCPU / 2.9 GB 内存 / llvmpipe 软件渲染。

| 场景 | app-ready | did-finish-load | 窗口出现（进程内） | 从双击到窗口 |
| --- | --- | --- | --- | --- |
| 优化前（开发模式，3 次） | 187–563 ms | 1245–1625 ms | ~1.7–2.2 s | — |
| 优化后（打包版 + 启动器缓存命中） | 174 ms | 917 ms | 1001 ms | **1592 ms** |
| 优化后（打包版，首次解压） | 711 ms | 2776 ms | — | **8572 ms**（含一次性解压 ~6.8 s） |

低配 vs 高配（打包版，各 3 次）：

| 档位 | did-finish-load |
| --- | --- |
| 低配（跳过 GPU） | 1.8 – 2.7 s |
| 高配（起 GPU 进程但不可用） | 2.1 – 4.4 s |

说明：这台机器是 2 核 + 软件渲染，数字抖动很大；趋势是低配档明显更稳更快。

## 四、SUID sandbox 报错（你遇到的那个）

你看到的这一行：

```
FATAL:sandbox/linux/suid/client/setuid_sandbox_host.cc:172] The SUID sandbox helper binary
was found, but is not configured correctly ... chrome-sandbox is owned by root and has mode 4755
```

原因是 AppImage 解压出来的 `chrome-sandbox` 是普通 0755、属主是当前用户，而 Chromium 要求
「root 所有 + 4755」。它比起「不带沙箱跑」宁可直接 abort，所以表现就是启动即退。

三层修复：

1. **启动器**：解压后检查 `chrome-sandbox` 是否 setuid 且属主 root，不满足就显式加 `--no-sandbox`
2. **程序内**：`main.js` 在 app ready 前做同样的检测（setuid 位 + uid==0），不满足就
   `appendSwitch('no-sandbox')` / `disable-setuid-sandbox`，日志会打印
   `[linux] chrome-sandbox 不可用，已关闭沙箱（portable=true）`
3. **缓存 key**：以前缓存只按版本号命名，换了包但文件名没变时会复用旧二进制——你很可能就是
   撞到了这一点（旧缓存里没有修复）。现在 key 里带上 AppImage 的「大小 + mtime」，换包必重新解压，
   旧缓存自动清理。

补充：用 `kill` / 超时强杀时日志里还会出现
`FATAL:content/browser/gpu/gpu_data_manager_impl_private.cc GPU process isn't usable`，
那是 SIGTERM 把 GPU 子进程一起杀掉导致的，正常点窗口关闭按钮不会出现（已验证）。

## 五、还有一个已知限制

用 `kill` / 终端 Ctrl+C 结束时，渲染进程先被销毁，关闭前 flush 会失败（日志里是
`flush before close failed: Render frame was disposed`）。正常点窗口关闭按钮不受影响。
