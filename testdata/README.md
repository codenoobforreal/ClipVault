# testdata：测试素材

本目录的 `*.mp4` **不入库**（`.gitignore` 已忽略），由 `dotnet run scripts/make-testdata.cs` 生成。本文件说明素材来源与用途。

## 素材来源（真实拍摄内容，非测试图案）

| 项 | 内容 |
|---|---|
| 作品 | **Tears of Steel**（Mango Open Movie Project，Blender Foundation，2012） |
| 原始文件 | `tearsofsteel_4k.mov` |
| 官方地址 | https://download.blender.org/demo/movies/ToS/tearsofsteel_4k.mov.zip |
| 本机可用镜像 | http://dk.archive.ubuntu.com/mirrors/pub/pub/mirrors/blender/demo/movies/ToS/tearsofsteel_4k.mov.zip |
| 许可 | **CC BY 3.0**（Creative Commons Attribution 3.0；归属 Blender Foundation / Mango Open Movie Project） |
| 许可全文 | https://creativecommons.org/licenses/by/3.0/ |
| 原始属性 | 3840×1714（2.35:1 宽银幕），H.264 High，24 fps，734 s，AAC 44.1 kHz 立体声 |
| 压缩包 SHA-256 | `9c0b8df301d254e83d0046c530a71438bbfc42d2b7000366edde1596616bad05` |

下载方式（本机 `download.blender.org` 返回 403，需用镜像）：

```powershell
curl.exe -L -o .artifacts/corpus/tearsofsteel_4k.mov.zip `
  http://dk.archive.ubuntu.com/mirrors/pub/pub/mirrors/blender/demo/movies/ToS/tearsofsteel_4k.mov.zip
```

解压到 `.artifacts/corpus/mov/tearsofsteel_4k.mov`（6.27 GB，解压后可删除 zip）。

## 派生出的测试片

从源片 **25 秒处**（跳过片头 logo/字幕）截取 12 秒：

| 文件 | 编码 | 分辨率 | 时长 | 关键帧 | 音轨 |
|---|---|---|---|---|---|
| `clip_4k_h264.mp4` | H.264 High / yuv420p | 3840×2160 | 12.000 s | 0/2/4/6/8/10 s | AAC 48 kHz 单声道（真实音轨下混） |
| `clip_4k_hevc10.mp4` | HEVC Main10 / yuv420p10le | 3840×2160 | 12.000 s | 0/2/4/6/8/10 s | 无 |
| `clip_2k_h264.mp4` | H.264 High / yuv420p | 2560×1440 | 12.000 s | 0/2/4/6/8/10 s | AAC 48 kHz 单声道 |
| `clip_1080p_h264.mp4` | H.264 High / yuv420p | 1920×1080 | 12.000 s | 0/2/4/6/8/10 s | AAC 48 kHz 单声道 |

派生参数（全部固定，改动会破坏自测断言）：

- **帧率重采样为 30 fps**：源是 24 fps，30 fps 才能让关键帧精确落在整秒。
- `-g 60 -keyint_min 60 -sc_threshold 0` → 每 2.000 s 一个关键帧。
- **12.000 s**：剪辑台自测要求「关键帧 ≥ 6 个且含 10.0 s」，这条契约与时长绑定。
- **scale + pad 而不是 crop**：源是 2.35:1（3840×1714），16:9 输出时上下补黑边，保留完整画面。
- **音轨保留真实音频**：源自带 AAC 立体声，下混为 48 kHz 单声道；只有无声源才会补 440 Hz 正弦。
- **片头偏移 25 s**：源前 25 秒是 logo/字幕（全黑），截取正片内容让缩略图条有实际画面。

## 契约（改素材前先读）

下面这些值被自测和验证脚本写死，换素材必须同时改它们，否则 `doctor` 与 selftest 会失败：

- `doctor` 的 `TestClips`（`.agents/skills/verify-clipvault/scripts/control_clipvault.cs`）：分辨率、编码、时长（±0.3 s）。
- 播放自测：渲染尺寸 `≥ 3840×2160`、硬件解码 `hwdec-current` 非空且非 `no`/`sw*`。
- 剪辑台自测（`edit-desk`）：关键帧 ≥ 6 个且含 2.0 s 与 10.0 s、吸附断言容差 0.002 s、默认整片片段 `0.000 → 12.000`。
- 媒体库自测：技术参数摘要含 `3840×2160`。

`clip_2k_h264.mp4` / `clip_1080p_h264.mp4` 只用于分辨率相关验证，**不要**拿去跑默认播放场景（那条断言要求 4K 渲染尺寸）。

## 换素材

```powershell
# 用本地已下载的素材派生（跳过下载与 SHA256 校验）
dotnet run scripts/make-testdata.cs -- --source .artifacts/corpus/mov/tearsofsteel_4k.mov

# 跳过片头秒数（默认 25）
dotnet run scripts/make-testdata.cs -- --source <file> --start 40

# 只派生某一档
dotnet run scripts/make-testdata.cs -- --source <file> --only 4k
```

脚本会用 ffprobe 探测源的帧率/宽高比/有无音轨，自动决定是否循环补足 12 秒、是否 pad、是否保留音轨。

## 许可说明

测试素材**不入库、不随绿色目录分发**，只在本机测试时使用。CC BY 3.0 只要求署名，不传染到 ClipVault 的源代码；若将来要把素材或派生片随包分发，需在 `THIRD-PARTY-NOTICES.md` 中保留对 Blender Foundation / Mango Open Movie Project 的署名与许可链接。
