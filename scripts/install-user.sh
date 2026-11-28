#!/usr/bin/env bash
# 免 root 安装：把便携包装到当前用户目录，并注册桌面入口。
# 适用于没有 sudo 权限、或 deb 安装时报认证失败的环境。
#
# 用法：./install-user.sh WinNote-Linux-x86_64-portable.tar.xz

set -euo pipefail

PKG="${1:?用法: install-user.sh <portable.tar.xz>}"
[ -f "$PKG" ] || { echo "找不到包：$PKG" >&2; exit 1; }

BASE="${WINNOTE_HOME:-$HOME/.local/share/WinNote}"
APP="$BASE/app"
BIN="$APP/WinNote"

if [ ! -x "$BIN" ]; then
  echo "正在解压到 $APP ..."
  mkdir -p "$APP"
  tar -xJf "$PKG" -C "$BASE" --strip-components=1 --keep-newer-files 2>/dev/null || tar -xJf "$PKG" -C "$BASE" --strip-components=1
fi

chmod +x "$APP/WinNote.sh" 2>/dev/null || true

# 桌面入口
DESKTOP_DIR="$HOME/.local/share/applications"
ICON_DIR="$HOME/.local/share/icons/hicolor/256x256/apps"
mkdir -p "$DESKTOP_DIR" "$ICON_DIR"

if [ -f "$APP/resources/app.asar" ] && [ -f "$PKG" ]; then
  # 图标从 AppImage/包里没有单独文件，用内嵌的一份
  :
fi

cat > "$DESKTOP_DIR/winnote.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=WinNote
Name[zh_CN]=备忘录
Comment=本地优先的桌面备忘录
Exec=$APP/WinNote.sh
Icon=$ICON_DIR/winnote.png
Terminal=false
Categories=Office;Utility;
StartupWMClass=WinNote
EOF
chmod +x "$DESKTOP_DIR/winnote.desktop"

# 图标：从仓库或包目录找一个
for candidate in "$APP/icon.png" "$(dirname "$PKG")/winnote-icon.png"; do
  if [ -f "$candidate" ]; then
    cp "$candidate" "$ICON_DIR/winnote.png"
    break
  fi
done

command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$DESKTOP_DIR" >/dev/null 2>&1 || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -f -t "$HOME/.local/share/icons/hicolor" >/dev/null 2>&1 || true

echo "已安装到：$APP"
echo "启动方式："
echo "  1) 应用菜单里搜索 WinNote / 备忘录"
echo "  2) 终端执行：$APP/WinNote.sh"
echo "卸载：rm -rf \"$BASE\" \"$DESKTOP_DIR/winnote.desktop\" \"$ICON_DIR/winnote.png\""
