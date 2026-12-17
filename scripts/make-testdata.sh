#!/usr/bin/env bash
# 生成 M0 自测用 4K 测试片（H.264 8-bit 4K 12s，含 AAC 音频；HEVC Main10 4K 8s）
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/testdata"
mkdir -p "$OUT"

echo "[testdata] clip_4k_h264.mp4 (3840x2160@30, H.264 High, yuv420p, 12s, AAC)"
ffmpeg -hide_banner -loglevel error -y \
  -f lavfi -i "testsrc2=size=3840x2160:rate=30" \
  -f lavfi -i "sine=frequency=440:sample_rate=48000" \
  -t 12 \
  -c:v libx264 -preset veryfast -crf 26 -pix_fmt yuv420p \
  -g 60 -keyint_min 60 -sc_threshold 0 \
  -c:a aac -b:a 128k -shortest \
  "$OUT/clip_4k_h264.mp4"

echo "[testdata] clip_4k_hevc10.mp4 (3840x2160@30, HEVC Main10, yuv420p10le, 8s, no audio)"
ffmpeg -hide_banner -loglevel error -y \
  -f lavfi -i "testsrc2=size=3840x2160:rate=30" \
  -t 8 \
  -c:v libx265 -preset ultrafast -crf 28 -pix_fmt yuv420p10le \
  -x265-params "keyint=60:min-keyint=60:scenecut=0:log-level=error" \
  -tag:v hvc1 -an \
  "$OUT/clip_4k_hevc10.mp4"

ls -la "$OUT"
