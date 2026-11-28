#!/usr/bin/env bash
# WinNote 启动器（Linux）
#
# 解决的问题：
#   1. Ubuntu 24.04+ 默认没有 libfuse2，AppImage 双击没反应
#   2. AppImage / 解压目录里的 chrome-sandbox 没有 setuid 位，Chromium 直接 abort
#
# 用法：在文件管理器里双击本脚本，或 `./WinNote.sh`

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APP="$(ls -t "$HERE"/WinNote-*.AppImage 2>/dev/null | head -n 1 || true)"
CACHE_ROOT="${XDG_CACHE_HOME:-$HOME/.cache}/winnote-appimage"

if [ -z "$APP" ]; then
  echo "找不到 WinNote-*.AppImage，请把本脚本和 AppImage 放在同一个目录。" >&2
  exit 1
fi

has_fuse2() {
  [ -e /dev/fuse ] || return 1
  if command -v ldconfig >/dev/null 2>&1; then
    ldconfig -p 2>/dev/null | grep -q 'libfuse\.so\.2'
  else
    return 1
  fi
}

# 沙箱是否真的可用：chrome-sandbox 必须是 root:root + 4755
sandbox_ok() {
  local bin="$1/chrome-sandbox"
  [ -u "$bin" ] || return 1
  local owner
  owner="$(stat -c '%u' "$bin" 2>/dev/null || echo 1)"
  [ "$owner" = "0" ]
}

if has_fuse2; then
  # FUSE 正常：直接挂载运行，启动最快
  exec "$APP" "$@"
fi

# 没有 libfuse2：解压一次到缓存目录，之后每次直接跑解压后的二进制。
# 缓存 key 带上 AppImage 的大小 + 修改时间，换了包（哪怕同名）也会重新解压，
# 避免复用旧版本里那个没修过沙箱的二进制。
KEY="$(basename "$APP" .AppImage)-$(stat -c '%s-%Y' "$APP" 2>/dev/null | md5sum | cut -c1-10)"
CACHE="$CACHE_ROOT/$KEY"
BIN="$CACHE/squashfs-root/WinNote"

if [ ! -x "$BIN" ]; then
  echo "首次启动：正在解压 AppImage 到 $CACHE ..." >&2
  rm -rf "$CACHE"
  mkdir -p "$CACHE"
  ( cd "$CACHE" && "$APP" --appimage-extract >/dev/null )
  # 旧缓存清掉，省磁盘
  find "$CACHE_ROOT" -maxdepth 1 -mindepth 1 -type d ! -name "$KEY" -exec rm -rf {} + 2>/dev/null || true
fi

if sandbox_ok "$CACHE/squashfs-root"; then
  exec "$BIN" "$@"
fi

# 沙箱不可用：只关掉 setuid helper，保留命名空间沙箱
# （实测 --no-sandbox 会让 printToPDF 失败，--disable-setuid-sandbox 不会）
exec "$BIN" --disable-setuid-sandbox "$@"
