#!/usr/bin/env bash
# 把 electron-builder 的 linux-unpacked 目录打成：
#   1) 便携 tar.xz（解压即用）
#   2) 自解压 .sh（单个文件，双击/执行即可运行，不需要安装、不需要 root）
#
# 用法：scripts/make-portable.sh <unpacked 目录> <版本标签> <输出目录> [输出前缀]

set -euo pipefail

SRC="${1:?需要 unpacked 目录}"
LABEL="${2:?需要版本标签}"
OUT="${3:?需要输出目录}"
PREFIX="${4:-WinNote-Linux-x86_64}"

[ -x "$SRC/WinNote" ] || { echo "找不到 $SRC/WinNote" >&2; exit 1; }
mkdir -p "$OUT"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

STAGE="$WORK/app"
cp -a "$SRC" "$STAGE"

# 便携目录里的启动脚本：不依赖 FUSE，也不需要 root
cat > "$STAGE/WinNote.sh" <<'LAUNCH'
#!/usr/bin/env bash
# 便携版启动器：直接运行本目录里的 WinNote，不需要安装、不需要 root
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN="$HERE/WinNote"

# 沙箱检查：chrome-sandbox 必须是 root:root + 4755，否则只关 setuid 沙箱
SANDBOX="$HERE/chrome-sandbox"
EXTRA=()
if [ ! -u "$SANDBOX" ] || [ "$(stat -c '%u' "$SANDBOX" 2>/dev/null || echo 1)" != "0" ]; then
  EXTRA+=(--disable-setuid-sandbox)
fi

exec "$BIN" "${EXTRA[@]}" "$@"
LAUNCH
chmod +x "$STAGE/WinNote.sh"

if [ "${REUSE:-0}" = "1" ] && [ -f "$OUT/${PREFIX}-portable.tar.xz" ]; then
  echo "复用已有的 tar.xz"
else
  echo "打包 tar.xz（这一步慢一点，正常）..."
  tar -C "$WORK" -cJf "$OUT/${PREFIX}-portable.tar.xz" app
fi

# 自解压 .sh：stub + 同一份 tar.xz 拼接
STUB="$WORK/stub.sh"
cat > "$STUB" <<'STUBEOF'
#!/usr/bin/env bash
# WinNote 便携版自解压启动器
# 首次运行会把程序解压到 ~/.local/share/WinNote/portable-<version>，之后直接复用。
set -euo pipefail

VERSION="__VERSION__"
DEST="${WINNOTE_HOME:-$HOME/.local/share/WinNote}/portable-$VERSION"
PAYLOAD_OFFSET=$((10#__OFFSET__))

if [ ! -x "$DEST/app/WinNote" ]; then
  echo "首次运行：正在解压 WinNote $VERSION 到 $DEST ..." >&2
  mkdir -p "$DEST"
  tail -c +$((PAYLOAD_OFFSET + 1)) "$0" | tar xJ -C "$DEST"
fi

exec "$DEST/app/WinNote.sh" "$@"
STUBEOF

# 计算 stub 实际长度（替换占位符后长度会变，所以先替换版本号，offset 用固定宽度占位）
sed -i "s/__VERSION__/${LABEL}/" "$STUB"
# 用 20 位零填充占位 offset，算好后再替换，保证长度不变
sed -i "s/__OFFSET__/00000000000000000000/" "$STUB"
STUB_SIZE=$(stat -c '%s' "$STUB")
OFFSET=$STUB_SIZE
PADDED=$(printf '%020d' "$OFFSET")
sed -i "s/00000000000000000000/${PADDED}/" "$STUB"
# 校验替换后长度没变
[ "$(stat -c '%s' "$STUB")" = "$STUB_SIZE" ] || { echo "stub offset 替换后长度变化，构建失败" >&2; exit 1; }

cat "$STUB" "$OUT/${PREFIX}-portable.tar.xz" > "$OUT/${PREFIX}-portable.sh"
chmod +x "$OUT/${PREFIX}-portable.sh"

ls -lh "$OUT/${PREFIX}-portable.tar.xz" "$OUT/${PREFIX}-portable.sh"
