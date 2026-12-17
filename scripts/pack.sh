#!/usr/bin/env bash
# ClipVault 绿色目录打包（Windows x64）
# 产物：dist/ClipVault/ （整目录拷贝即用，不写注册表/AppData）
#   ClipVault.exe + .NET 自包含运行时
#   runtime/ffmpeg/{ffmpeg.exe,ffprobe.exe}
#   runtime/libmpv/win-x64/libmpv-2.dll
#   data/ proxies/ thumbs/ backups/ config.json
#
# 可选环境变量：
#   CONFIG=Release|Debug       构建配置（默认 Release）
#   FFMPEG_DIR=<dir>           ffmpeg.exe / ffprobe.exe 所在目录（默认从 PATH 查找）
#   LIBMPV_DLL=<path>          libmpv-2.dll 路径（默认 runtime/libmpv/win-x64/libmpv-2.dll）
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

CONFIG="${CONFIG:-Release}"
RID="win-x64"
OUT="$ROOT/dist/ClipVault"

echo "[pack] target: $OUT"
rm -rf "$OUT"
mkdir -p "$OUT"

echo "[pack] dotnet publish ($CONFIG, $RID, self-contained)"
dotnet publish "src/ClipVault/ClipVault.csproj" -c "$CONFIG" -r "$RID" --self-contained true \
  -p:PublishSingleFile=false -o "$OUT" -v minimal

# --- FFmpeg / FFprobe 随包分发 ---
if [ -z "${FFMPEG_DIR:-}" ]; then
  FFMPEG_BIN="$(command -v ffmpeg || true)"
  FFPROBE_BIN="$(command -v ffprobe || true)"
  if [ -z "$FFMPEG_BIN" ] || [ -z "$FFPROBE_BIN" ]; then
    echo "[pack] 错误：PATH 中找不到 ffmpeg/ffprobe，请设置 FFMPEG_DIR" >&2
    exit 1
  fi
  FFMPEG_DIR="$(dirname "$FFMPEG_BIN")"
fi
for f in ffmpeg.exe ffprobe.exe; do
  if [ ! -f "$FFMPEG_DIR/$f" ]; then
    echo "[pack] 错误：缺少 $FFMPEG_DIR/$f" >&2
    exit 1
  fi
done
mkdir -p "$OUT/runtime/ffmpeg"
cp -f "$FFMPEG_DIR/ffmpeg.exe" "$OUT/runtime/ffmpeg/ffmpeg.exe"
cp -f "$FFMPEG_DIR/ffprobe.exe" "$OUT/runtime/ffmpeg/ffprobe.exe"

# --- libmpv ---
LIBMPV_SRC="${LIBMPV_DLL:-$ROOT/runtime/libmpv/win-x64/libmpv-2.dll}"
if [ ! -f "$LIBMPV_SRC" ]; then
  echo "[pack] 错误：缺少 $LIBMPV_SRC" >&2
  exit 1
fi
mkdir -p "$OUT/runtime/libmpv/win-x64"
cp -f "$LIBMPV_SRC" "$OUT/runtime/libmpv/win-x64/libmpv-2.dll"

# --- 可写目录与默认配置 ---
mkdir -p "$OUT/data" "$OUT/proxies" "$OUT/thumbs" "$OUT/backups"
cat > "$OUT/config.json" <<'EOF'
{
  "ffmpegPath": null,
  "ffprobePath": null,
  "libmpvPath": null,
  "defaultQuality": "source"
}
EOF

echo "[pack] done. size:"
du -sh "$OUT"
ls -1 "$OUT" | head -20
