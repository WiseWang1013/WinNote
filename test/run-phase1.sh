#!/usr/bin/env bash
# Phase 1 集成测试
# 第一轮：注入示例数据 → 打开界面 → 改标题 → 立刻关窗（验证关闭前 flush）
# 第二轮：重启 → 校验落盘、未知字段保留、多 profile、saveAppearance
set -u

HERE="$(cd "$(dirname "$0")" && pwd)"
PROJECT="$(cd "$HERE/.." && pwd)"
ROOT="${WINNOTE_TEST_ROOT:-/tmp/winnote-p1}"

rm -rf "$ROOT"
mkdir -p "$ROOT/data"
cp "$PROJECT/test-data/notes.sample.json" "$ROOT/data/notes.json"

# 造一份 settings：拿到示例的字段，再塞一个 Windows 侧才有的未知字段，用来验证“未知字段原样保留”
node -e '
const fs = require("fs");
const [src, dst] = process.argv.slice(1);
const raw = JSON.parse(fs.readFileSync(src, "utf8").replace(/^\uFEFF/, ""));
raw.webviewZoom = 1;
fs.writeFileSync(dst, JSON.stringify(raw, null, 2) + "\n");
' "$PROJECT/test-data/settings.sample.json" "$ROOT/data/settings.json"

export WINNOTE_DATA_DIR="$ROOT"
export WINNOTE_SPIKE=1
export DISPLAY="${DISPLAY:-:0}"

run_phase() {
  local script="$1"
  local label="$2"
  echo "=== $label ==="
  WINNOTE_SPIKE_SCRIPT="../test/$script" "$PROJECT/node_modules/.bin/electron" "$PROJECT" 2>&1 \
    | grep -E 'SPIKE_RESULT|SPIKE_ERROR|WinNote data root' | sed 's/^SPIKE_RESULT //'
}

run_phase phase1-run1 "第一轮：load → 编辑 → 关窗 flush"
run_phase phase1-run2 "第二轮：重启校验 / 多 profile / saveAppearance"

echo "=== 磁盘上的文件 ==="
ls -la "$ROOT" "$ROOT/data"
