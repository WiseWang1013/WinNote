'use strict';

/* 打包后处理：把启动器和 .desktop 放到产物目录，用户拿到 build/out 就能直接用。 */

const fs = require('fs');
const path = require('path');

const ROOT = path.join(__dirname, '..');
const OUT = path.join(ROOT, 'build', 'out');
const version = require(path.join(ROOT, 'package.json')).version;

fs.mkdirSync(OUT, { recursive: true });

// 1. 启动器
const launcherSrc = path.join(ROOT, 'scripts', 'WinNote.sh');
const launcherDst = path.join(OUT, 'WinNote.sh');
fs.copyFileSync(launcherSrc, launcherDst);
fs.chmodSync(launcherDst, 0o755);

// 2. 桌面入口（用户可以拖到桌面 / 应用菜单）
const desktop = `[Desktop Entry]
Type=Application
Name=WinNote
Name[zh_CN]=备忘录
Comment=本地优先的桌面备忘录
Exec=${launcherDst}
Icon=${path.join(OUT, 'winnote-icon.png')}
Terminal=false
Categories=Office;Utility;
StartupWMClass=WinNote
`;
fs.writeFileSync(path.join(OUT, 'WinNote.desktop'), desktop);
fs.chmodSync(path.join(OUT, 'WinNote.desktop'), 0o755);

// 3. 图标（终端里也能看到）
const iconSrc = path.join(ROOT, 'build', 'icon.png');
if (fs.existsSync(iconSrc)) fs.copyFileSync(iconSrc, path.join(OUT, 'winnote-icon.png'));

console.log(`postbuild: launcher + desktop entry ready in ${OUT} (v${version})`);
