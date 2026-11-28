#!/usr/bin/env bash
# WinNote 启动器（Linux）
#
# 解决的问题：
#   1. Ubuntu 24.04+ 默认没有 libfuse2，AppImage 双击没反应
#   2. AppImage 里的 chrome-sandbox 没有 setuid 位，Chromium 拒绝启动
#
# 用法：在文件管理器里双击本脚本，或 `./WinNote.sh`

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APP="$(ls "$HERE"/WinNote-*.AppImage 2>/dev/null | head -n 1 || true)"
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

if has_fuse2; then
  # FUSE 正常：直接挂载运行，启动最快
  exec "$APP" "$@"
fi

# 没有 libfuse2：解压一次到缓存目录，之后每次直接跑解压后的二进制
CACHE="$CACHE_ROOT/$(basename "$APP" .AppImage)"
BIN="$CACHE/squashfs-root/WinNote"

if [ ! -x "$BIN" ] || [ "$APP" -nt "$CACHE/.stamp" ]; then
  echo "首次启动：正在解压 AppImage 到 $CACHE ..." >&2
  rm -rf "$CACHE"
  mkdir -p "$CACHE"
  ( cd "$CACHE" && "$APP" --appimage-extract >/dev/null )
  touch "$CACHE/.stamp"
fi

exec "$BIN" "$@"
