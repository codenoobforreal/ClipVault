# testdata：测试素材

本目录的 `*.mp4` **不入库**（`.gitignore` 已忽略），由 `dotnet run scripts/make-testdata.cs` 生成。本文件说明素材来源与用途。

## 素材来源（真实拍摄内容，非测试图案）

| 项 | 内容 |
|---|---|
| 原始序列 | `Neon1224_3840x2160_30fps.y4m.mp4` |
| 来源 URL | https://media.xiph.org/video/av2/av1/Neon1224_3840x2160_30fps.y4m.mp4 |
| 提交方 | Tencent（Xiph.org AV2 测试序列仓库） |
| 许可 | **CC BY-SA 4.0**（目录页标注：https://media.xiph.org/video/av2/ ，许可全文 https://creativecommons.org/licenses/by-sa/4.0/） |
| 原始属性 | 3840×2160，AV1 Main，29.97 fps，10.01 s，38.9 MB |
| SHA-256 | `9f45ba9e09ae60b20d37ae450398fe77a5436f213ebd485d6688fd332e396a41` |

下载与派生都在本地完成：源文件缓存于 `.artifacts/corpus/`（同样不入库），`make-testdata.cs` 校验 SHA-256 后派生，**不重复下载**；`--offline` 可强制只用缓存。

原片是 AV1，而多数消费级 GPU 没有 AV1 硬解（本项目验证机 RX 6500 XT 就没有），所以派生时统一转成 H.264 / HEVC，内容仍是同一段真实画面。

## 派生出的测试片

| 文件 | 编码 | 分辨率 | 时长 | 关键帧 | 音轨 |
|---|---|---|---|---|---|
| `clip_4k_h264.mp4` | H.264 High / yuv420p | 3840×2160 | 12.000 s | 0/2/4/6/8/10 s | AAC 48 kHz 单声道 |
| `clip_4k_hevc10.mp4` | HEVC Main10 / yuv420p10le | 3840×2160 | 12.000 s | 0/2/4/6/8/10 s | 无 |
| `clip_2k_h264.mp4` | H.264 High / yuv420p | 2560×1440 | 12.000 s | 0/2/4/6/8/10 s | AAC 48 kHz 单声道 |
| `clip_1080p_h264.mp4` | H.264 High / yuv420p | 1920×1080 | 12.000 s | 0/2/4/6/8/10 s | AAC 48 kHz 单声道 |

派生参数（全部固定，改动会破坏自测断言）：

- 帧率重采样为 **30 fps**：源是 29.97，30 fps 才能让关键帧精确落在整秒。
- `-g 60 -keyint_min 60 -sc_threshold 0` → 每 2.000 s 一个关键帧。
- 源序列只有 10.01 s，循环一遍截到 **12.000 s**：剪辑台自测要求「关键帧 ≥ 6 个且含 10.0 s」，这条契约与时长绑定。
- 音轨：源序列无声，补一条 440 Hz 正弦 AAC——播放与剪辑台自测需要真实可解码的音轨，画面内容与音频无关。

## 契约（改素材前先读）

下面这些值被自测和验证脚本写死，换素材必须同时改它们，否则 `doctor` 与 selftest 会失败：

- `doctor` 的 `TestClips`（`.agents/skills/verify-clipvault/scripts/control_clipvault.cs`）：分辨率、编码、时长（±0.3 s）。
- 播放自测：渲染尺寸 `≥ 3840×2160`、硬件解码 `hwdec-current` 非空且非 `no`/`sw*`。
- 剪辑台自测（M4）：关键帧 ≥ 6 个且含 2.0 s 与 10.0 s、吸附断言容差 0.002 s、默认整片片段 `0.000 → 12.000`。
- 媒体库自测：技术参数摘要含 `3840×2160`。

`clip_2k_h264.mp4` / `clip_1080p_h264.mp4` 只用于分辨率相关验证，**不要**拿去跑默认播放场景（那条断言要求 4K 渲染尺寸）。

## 许可说明

测试素材**不入库、不随绿色目录分发**，只在本机测试时使用。CC BY-SA 4.0 的 ShareAlike 义务作用于素材本身的衍生作品，不传染到 ClipVault 的源代码；如果将来要把素材或派生片随包分发，必须同时提供署名与 CC BY-SA 4.0 全文。
