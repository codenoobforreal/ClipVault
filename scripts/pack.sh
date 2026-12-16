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
#   FFMPEG_DIR=<dir>           ffmpeg.exe / ffprobe.exe 所在目录（默认优先 runtime/ffmpeg，再从 PATH 查找）
#                              支持静态构建（仅 exe）与 shared 构建（额外复制 av*/sw* 运行时 DLL）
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

echo "[pack] dotnet publish ($CONFIG, $RID, self-contained, trimmed, R2R, single-file compressed)"
dotnet publish "src/ClipVault/ClipVault.csproj" -c "$CONFIG" -r "$RID" --self-contained true \
  -p:PublishTrimmed=true -p:PublishReadyToRun=true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -o "$OUT" -v minimal

# --- FFmpeg / FFprobe 随包分发 ---
if [ -z "${FFMPEG_DIR:-}" ]; then
  if [ -f "$ROOT/runtime/ffmpeg/ffmpeg.exe" ] && [ -f "$ROOT/runtime/ffmpeg/ffprobe.exe" ]; then
    FFMPEG_DIR="$ROOT/runtime/ffmpeg"
  else
    FFMPEG_BIN="$(command -v ffmpeg || true)"
    FFPROBE_BIN="$(command -v ffprobe || true)"
    if [ -z "$FFMPEG_BIN" ] || [ -z "$FFPROBE_BIN" ]; then
      echo "[pack] 错误：PATH 中找不到 ffmpeg/ffprobe，请设置 FFMPEG_DIR" >&2
      exit 1
    fi
    FFMPEG_DIR="$(dirname "$FFMPEG_BIN")"
  fi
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
FFMPEG_DLL_COUNT=0
shopt -s nullglob
for dll in "$FFMPEG_DIR"/avcodec-*.dll "$FFMPEG_DIR"/avdevice-*.dll "$FFMPEG_DIR"/avfilter-*.dll \
  "$FFMPEG_DIR"/avformat-*.dll "$FFMPEG_DIR"/avutil-*.dll "$FFMPEG_DIR"/postproc-*.dll \
  "$FFMPEG_DIR"/swresample-*.dll "$FFMPEG_DIR"/swscale-*.dll; do
  cp -f "$dll" "$OUT/runtime/ffmpeg/"
  FFMPEG_DLL_COUNT=$((FFMPEG_DLL_COUNT + 1))
done
shopt -u nullglob
if [ "$FFMPEG_DLL_COUNT" -gt 0 ]; then
  FFMPEG_LAYOUT="shared ($FFMPEG_DLL_COUNT dll)"
else
  FFMPEG_LAYOUT="static"
fi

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

# --- 依赖版本与校验记录 ---
APP_VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/ClipVault/ClipVault.csproj | head -1)"
SQLITE_CS_VER="$(sed -n 's:.*<PackageReference Include="Microsoft.Data.Sqlite" Version="\([^"]*\)".*:\1:p' src/ClipVault/ClipVault.csproj | head -1)"
SQLITE_BUNDLE_VER="$(sed -n 's:.*"SQLitePCLRaw.bundle_e_sqlite3/\([^"]*\)".*:\1:p' src/ClipVault/obj/project.assets.json 2>/dev/null | head -1)"
FFMPEG_VER="$("$OUT/runtime/ffmpeg/ffmpeg.exe" -version 2>/dev/null | head -1 || true)"
FFPROBE_VER="$("$OUT/runtime/ffmpeg/ffprobe.exe" -version 2>/dev/null | head -1 || true)"
LIBMPV_SHA="$(sha256sum "$OUT/runtime/libmpv/win-x64/libmpv-2.dll" | awk '{print $1}')"
FFMPEG_SHA="$(sha256sum "$OUT/runtime/ffmpeg/ffmpeg.exe" | awk '{print $1}')"
FFPROBE_SHA="$(sha256sum "$OUT/runtime/ffmpeg/ffprobe.exe" | awk '{print $1}')"
SQLITE_SHA="$(sha256sum "$OUT/e_sqlite3.dll" 2>/dev/null | awk '{print $1}' || true)"
DOTNET_VER="$(dotnet --version 2>/dev/null || echo unknown)"
cat > "$OUT/runtime/VERSIONS.txt" <<EOF
ClipVault portable package (Windows x64)
app_version: $APP_VERSION
build_config: $CONFIG
app_publish: self-contained trimmed r2r single-file compressed
built_at_utc: $(date -u +%Y-%m-%dT%H:%M:%SZ)
dotnet_sdk: $DOTNET_VER
ffmpeg: $FFMPEG_VER
ffmpeg_layout: $FFMPEG_LAYOUT
ffmpeg_sha256: $FFMPEG_SHA
ffprobe: $FFPROBE_VER
ffprobe_sha256: $FFPROBE_SHA
libmpv_dll_sha256: $LIBMPV_SHA
sqlite: Microsoft.Data.Sqlite $SQLITE_CS_VER / SQLitePCLRaw.bundle_e_sqlite3 $SQLITE_BUNDLE_VER
e_sqlite3_dll_sha256: $SQLITE_SHA
EOF

# --- 打包后必需文件校验 ---
REQUIRED=(
  "ClipVault.exe"
  "e_sqlite3.dll"
  "libSkiaSharp.dll"
  "libHarfBuzzSharp.dll"
  "av_libglesv2.dll"
  "config.json"
  "runtime/ffmpeg/ffmpeg.exe"
  "runtime/ffmpeg/ffprobe.exe"
  "runtime/libmpv/win-x64/libmpv-2.dll"
  "runtime/VERSIONS.txt"
)
for rel in "${REQUIRED[@]}"; do
  if [ ! -f "$OUT/$rel" ]; then
    echo "[pack] 错误：打包产物缺少 $rel" >&2
    exit 1
  fi
done
for d in data proxies thumbs backups; do
  if [ ! -d "$OUT/$d" ]; then
    echo "[pack] 错误：打包产物缺少目录 $d" >&2
    exit 1
  fi
done

echo "[pack] done. size:"
du -sh "$OUT"
ls -1 "$OUT" | head -20
