using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ClipVault.Editing;
using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Views;

/// <summary>
/// M4 自测：剪辑台进入/退出、关键帧列表与播放头吸附、缩略图条预抽缓存、
/// 片段增删与时间轴区间、剪辑中 720p 代理预览切换、
/// 单段无损裁剪、参数一致多段无损合并、参数不一致重编码合并、导出取消与清理、
/// 真实外部播放器进程与播放失败系统播放器兜底。
/// </summary>
public partial class MainWindow
{
    private async Task RunM4SelfTestAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = new SelfTestReport { VideoPath = videoPath, LibmpvPath = _tools.LibmpvPath };
        report.Metrics["selftest_mode"] = "m4";
        var total = Stopwatch.StartNew();
        var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        int exitCode = 1;

        string tempDir = Path.Combine(AppPaths.DataDir, $"selftest-m4-{Guid.NewGuid():N}");
        string outDir = Path.Combine(tempDir, "out");
        string fixtureDir = Path.Combine(tempDir, "fixtures");
        string hevcPath = Path.Combine(Path.GetDirectoryName(videoPath)!, "clip_4k_hevc10.mp4");

        try
        {
            Directory.CreateDirectory(outDir);
            Directory.CreateDirectory(fixtureDir);
            if (_tools.FfmpegPath.Length == 0 || _tools.FfprobePath.Length == 0)
                throw new InvalidOperationException("未找到 ffmpeg/ffprobe，无法运行 M4 自测");

            bool ready = await WaitUntilAsync(() => _player is { IsInitialized: true }, 8000);
            if (_player != null) report.MpvApiVersion = _player.ApiVersionText;
            report.AddCheck("libmpv 初始化", ready, ready
                ? $"client API {report.MpvApiVersion}；{_tools.LibmpvPath}"
                : "初始化失败");
            if (!ready) throw new InvalidOperationException("libmpv 初始化失败");
            var player = _player!;

            double sourceDuration = 0;
            long seqBeforeOpen = _source.FileLoadedSeq;
            var swOpen = Stopwatch.StartNew();
            await OpenFileAsync(videoPath);
            bool loaded = await WaitForFileLoadedAsync(seqBeforeOpen, 15000, videoPath);
            if (loaded)
            {
                sourceDuration = _source.Duration;
                await WaitUntilAsync(() => player.HwdecCurrent.Length > 0 && player.VideoWidth > 0, 4000);
                await Task.Delay(500);
            }
            report.Metrics["source_source.Duration_s"] = Math.Round(_source.Duration, 3);
            report.AddCheck("原片加载", loaded,
                $"加载耗时 {swOpen.ElapsedMilliseconds} ms；时长 {_source.Duration:0.000}s；{MediaProbe.BuildSummary(_mediaInfo)}");
            if (!loaded) throw new InvalidOperationException("原片加载超时");
            player.SetPaused(true);
            ApplyPlaybackUi(true, false);

            // ---------- 1. 进入剪辑台 ----------
            bool entered = await EnterEditModeAsync();
            bool panelOk = entered && _edit.IsEditing && _vm.IsEditing && EditPanel.IsVisible && Timeline.Height == 68
                           && _vm.EditButtonLabel == "退出剪辑";
            var kfs = _vm.Keyframes;
            bool kfOk = kfs.Count >= 6 && kfs[0] <= 0.01 && kfs.Any(k => Math.Abs(k - 2.0) < 0.01)
                        && kfs.Any(k => Math.Abs(k - 10.0) < 0.01);
            double startVal = 0, endVal = 0;
            TryParseSeconds(_vm.EditStartText, out startVal);
            TryParseSeconds(_vm.EditEndText, out endVal);
            bool defaultsOk = Math.Abs(startVal - kfs.FirstOrDefault()) < 0.002
                              && Math.Abs(endVal - sourceDuration) < 0.002
                              && _vm.Segments.Count == 0 && Timeline.Segments != null && Timeline.Segments!.Count == 0;
            report.AddCheck("进入剪辑台：面板/关键帧列表/默认裁剪点", panelOk && kfOk && defaultsOk,
                $"进入={entered}，EditPanel.Visible={EditPanel.IsVisible}，Timeline.Height={Timeline.Height}，按钮={_vm.EditButtonLabel}；关键帧 {kfs.Count} 个 [{string.Join(", ", kfs.Select(k => k.ToString("0.000", CultureInfo.InvariantCulture)))}]；起点={_vm.EditStartText}，终点={_vm.EditEndText}，时长={sourceDuration:0.000}s；{_vm.EditSourceText}");

            // ---------- 2. 缩略图条预抽与缓存 ----------
            bool thumbLoaded = await WaitUntilAsync(() => Timeline.ThumbnailStrip != null, 15000, 50);
            string stripPath = ThumbnailService.StripPath(_source.Fingerprint);
            var bmp = Timeline.ThumbnailStrip;
            bool stripFileOk = ThumbnailService.IsUsableFile(stripPath)
                               && Path.GetFileName(stripPath) == $"{_source.Fingerprint}{ThumbnailService.Suffix}";
            DateTime mtime1 = stripFileOk ? File.GetLastWriteTimeUtc(stripPath) : default;
            string cachedPath = "";
            DateTime mtime2 = default;
            if (stripFileOk)
            {
                cachedPath = await ThumbnailService.EnsureStripAsync(_tools.FfmpegPath, videoPath, _source.Fingerprint, _source.Duration);
                mtime2 = File.GetLastWriteTimeUtc(stripPath);
            }
            bool thumbOk = thumbLoaded && stripFileOk && bmp != null
                           && bmp!.PixelSize.Width == ThumbnailService.StripFrames * ThumbnailService.FrameWidth
                           && bmp.PixelSize.Height == ThumbnailService.FrameHeight
                           && cachedPath == stripPath && mtime2 == mtime1;
            report.Metrics["thumbnail_strip_path"] = stripPath;
            report.Metrics["thumbnail_strip_size"] = stripFileOk ? new FileInfo(stripPath).Length : 0;
            report.AddCheck("时间轴缩略图条：FFmpeg 预抽 10 帧并缓存复用", thumbOk,
                $"加载={thumbLoaded}，Bitmap={(bmp == null ? "无" : $"{bmp.PixelSize.Width}×{bmp.PixelSize.Height}")}，文件={stripPath}（{(stripFileOk ? new FileInfo(stripPath).Length : 0)} bytes），缓存命中={cachedPath == stripPath && mtime2 == mtime1}，提示={_vm.EditKeyframeText}");

            // ---------- 3. 裁剪点 = 播放头吸附 ----------
            player.SetPaused(true);
            player.SeekExact(2.5);
            await WaitSeekSettledAsync(2.5, 0.25, 3000);
            double? s1 = _edit.SetCutStartFromPlayhead();
            string startMsg = _vm.EditMessage;
            bool startSnapOk = s1 is double s1v && Math.Abs(s1v - 2.0) < 0.002 && _vm.EditStartText == "2.000"
                               && startMsg.Contains("吸附") && startMsg.Contains("偏移");

            player.SeekExact(5.6);
            await WaitSeekSettledAsync(5.6, 0.25, 3000);
            double? e1 = _edit.SetCutEndFromPlayhead();
            string endMsg = _vm.EditMessage;
            bool endSnapOk = e1 is double e1v && Math.Abs(e1v - 6.0) < 0.002 && _vm.EditEndText == "6.000"
                             && endMsg.Contains("吸附");

            player.SeekExact(Math.Max(0.1, sourceDuration - 0.2));
            await WaitUntilAsync(() => player.Position >= sourceDuration - 0.55, 2000, 40);
            double? e2 = _edit.SetCutEndFromPlayhead();
            string eofMsg = _vm.EditMessage;
            bool eofOk = e2 is double e2v && Math.Abs(e2v - sourceDuration) < 0.002 && _vm.EditEndText == sourceDuration.ToString("0.000", CultureInfo.InvariantCulture)
                         && eofMsg.Contains("片尾");
            report.AddCheck("裁剪点 = 播放头：起点/终点吸附关键帧，终点可吸附片尾", startSnapOk && endSnapOk && eofOk,
                $"起点：播放头 2.5s → {_vm.EditStartText}（{startMsg}）；终点：播放头 5.6s → {_vm.EditEndText}（{endMsg}）；终点近片尾 → 片尾={eofOk}（{eofMsg}）");

            // ---------- 4. 非关键帧 / 非法区间拒绝 ----------
            _vm.EditStartText = "2.500";
            _vm.EditEndText = "6.000";
            bool addBad1 = _edit.AddSegmentFromFields();
            string msgBad1 = _vm.EditMessage;
            _vm.EditStartText = "2.000";
            _vm.EditEndText = "5.500";
            bool addBad2 = _edit.AddSegmentFromFields();
            string msgBad2 = _vm.EditMessage;
            _vm.EditStartText = "6.000";
            _vm.EditEndText = "4.000";
            bool addBad3 = _edit.AddSegmentFromFields();
            string msgBad3 = _vm.EditMessage;
            _vm.EditStartText = "abc";
            _vm.EditEndText = "6.000";
            bool addBad4 = _edit.AddSegmentFromFields();
            string msgBad4 = _vm.EditMessage;
            bool rejectOk = !addBad1 && msgBad1.Contains("不在关键帧上")
                            && !addBad2 && msgBad2.Contains("终点") && msgBad2.Contains("不在关键帧上")
                            && !addBad3 && msgBad3.Contains("起点必须早于终点")
                            && !addBad4 && msgBad4.Contains("数字")
                            && _vm.Segments.Count == 0;
            report.AddCheck("非关键帧裁剪点与非法区间被拒绝并提示", rejectOk,
                $"起点2.5→拒绝={!addBad1}「{msgBad1}」；终点5.5→拒绝={!addBad2}「{msgBad2}」；起≥终→拒绝={!addBad3}「{msgBad3}」；非数字→拒绝={!addBad4}「{msgBad4}」；片段数={_vm.Segments.Count}");

            // ---------- 5. 手动字段添加多段片段 + 时间轴区间 ----------
            _vm.EditStartText = "2.000";
            _vm.EditEndText = "6.000";
            bool addA = _edit.AddSegmentFromFields();
            _vm.EditStartText = "8.000";
            _vm.EditEndText = "12.000";
            bool addB = _edit.AddSegmentFromFields();
            bool segsOk = addA && addB && _vm.Segments.Count == 2
                          && _vm.Segments[0].Index == 1 && Math.Abs(_vm.Segments[0].StartSeconds - 2) < 0.001
                          && Math.Abs(_vm.Segments[0].EndSeconds - 6) < 0.001
                          && _vm.Segments[1].Index == 2 && Math.Abs(_vm.Segments[1].StartSeconds - 8) < 0.001
                          && Math.Abs(_vm.Segments[1].EndSeconds - 12) < 0.001
                          && _vm.SelectedSegment == _vm.Segments[1]
                          && _vm.SegmentCountText.Contains("片段 2 个") && _vm.SegmentCountText.Contains("8.00s")
                          && Timeline.Segments != null && Timeline.Segments!.Count == 2
                          && Math.Abs(Timeline.Segments![0].Start - 2) < 0.001 && Math.Abs(Timeline.Segments![1].End - 12) < 0.001
                          && SegmentList.ItemCount == 2;
            report.AddCheck("手动字段添加多段片段并显示在列表与时间轴", segsOk,
                $"添加={addA}/{addB}，片段数={_vm.Segments.Count}，摘要=[{string.Join(" | ", _vm.Segments.Select(s => s.SummaryText))}]，计数={_vm.SegmentCountText}，时间轴区间={Timeline.Segments?.Count}，列表项={SegmentList.ItemCount}");

            // ---------- 6. 移除 / 清空 / 无片段导出拒绝 ----------
            bool removed = _edit.RemoveSegmentAt(1);
            bool removeOk = removed && _vm.Segments.Count == 1 && _vm.Segments[0].Index == 1
                            && _vm.SegmentCountText.Contains("片段 1 个")
                            && Timeline.Segments != null && Timeline.Segments!.Count == 1;
            _edit.ClearSegments();
            bool clearOk = _vm.Segments.Count == 0 && _vm.SelectedSegment == null && !_vm.HasSegments
                           && _vm.SegmentCountText == "片段 0 个"
                           && Timeline.Segments != null && Timeline.Segments!.Count == 0;
            bool pickerCalledOnEmpty = false;
            EditExportPathOverride = () =>
            {
                pickerCalledOnEmpty = true;
                return Task.FromResult<string?>(Path.Combine(outDir, "none.mp4"));
            };
            var emptyExport = await _edit.ExportWithPickerAsync();
            EditExportPathOverride = null;
            bool emptyOk = emptyExport == null && !pickerCalledOnEmpty
                           && _vm.EditMessage.Contains("没有可导出的片段");
            report.AddCheck("移除/清空片段同步列表与时间轴；无片段导出被拒绝", removeOk && clearOk && emptyOk,
                $"移除={removeOk}（余 {1} 段），清空={clearOk}，无片段导出={emptyExport == null}，未弹选择器={!pickerCalledOnEmpty}，提示=「{_vm.EditMessage}」");

            // 重新添加两段供后续代理、单段、合并测试使用
            _vm.EditStartText = "2.000";
            _vm.EditEndText = "6.000";
            _edit.AddSegmentFromFields();
            _vm.EditStartText = "8.000";
            _vm.EditEndText = "12.000";
            _edit.AddSegmentFromFields();

            // ---------- 7. 剪辑中切换 720p 代理预览并切回原片 ----------
            player.SetPaused(true);
            var opt720 = _vm.QualityOptions.First(o => o.Key == "720p");
            long seqBeforeProxy = _source.FileLoadedSeq;
            var swProxy = Stopwatch.StartNew();
            QualityBox.SelectedItem = opt720;
            bool proxyReady = await WaitUntilAsync(
                () => _source.IsCurrentProxy && _vm.ProxyStatusText.Contains("已就绪")
                      && _source.FileLoadedSeq > seqBeforeProxy
                      && _player != null && _player.CurrentPath.Contains("720p"),
                90000, 100);
            long proxyMs = swProxy.ElapsedMilliseconds;
            if (proxyReady) await Task.Delay(300);
            bool editKept = _edit.IsEditing && _vm.IsEditing && EditPanel.IsVisible && Timeline.Height == 68
                            && Timeline.ThumbnailStrip != null && _vm.Segments.Count == 2;
            string proxyBadge = _vm.PlaybackBadge;
            bool proxyBadgeOk = proxyReady && _source.CurrentSourceLabel.Contains("720p 代理")
                                && (proxyBadge.Contains("720p 代理") || proxyBadge.Contains("代理"));
            bool proxySnapOk = false;
            string proxySnapMsg = "";
            if (proxyReady)
            {
                player.SetPaused(true);
                player.SeekExact(4.4);
                await WaitSeekSettledAsync(4.4, 0.3, 3000);
                double? ps = _edit.SetCutStartFromPlayhead();
                proxySnapMsg = _vm.EditMessage;
                proxySnapOk = ps is double pv && Math.Abs(pv - 4.0) < 0.002 && _vm.EditStartText == "4.000";
            }

            var optSource = _vm.QualityOptions.First(o => o.Key == "source");
            long seqBeforeSource = _source.FileLoadedSeq;
            QualityBox.SelectedItem = optSource;
            bool sourceBack = await WaitUntilAsync(
                () => !_source.IsCurrentProxy && _source.CurrentSourceLabel == "原片" && _source.FileLoadedSeq > seqBeforeSource
                      && _player != null && PathEquals(_player.CurrentPath, videoPath),
                10000, 50);
            if (sourceBack)
            {
                await WaitUntilAsync(() =>
                    _player != null && _player.VideoWidth >= 3840 && _player.HwdecCurrent.Length > 0
                    && _player.HwdecCurrent != "no" && !_player.HwdecCurrent.StartsWith("sw", StringComparison.OrdinalIgnoreCase),
                    4000, 50);
            }
            bool sourceKept = sourceBack && _edit.IsEditing && EditPanel.IsVisible && Timeline.Height == 68
                              && Timeline.ThumbnailStrip != null && _vm.Segments.Count == 2
                              && _player != null && _player.VideoWidth >= 3840;
            report.AddCheck("剪辑中切换 720p 代理预览（生成/保持剪辑状态/坐标一致）并切回原片",
                proxyReady && proxyBadgeOk && editKept && proxySnapOk && sourceKept,
                $"代理就绪={proxyReady}（{proxyMs} ms），播放源={_source.CurrentSourceLabel}，徽标=「{proxyBadge}」，剪辑状态保留={editKept}，代理下吸附={proxySnapMsg}，切回原片={sourceKept}，最终播放源={_source.CurrentSourceLabel}，渲染={_player?.VideoWidth}×{_player?.VideoHeight}，hwdec={_player?.HwdecCurrent}");

            // 源参数（用于比对无损输出）
            var sourceTech = await ClipProbe.ProbeAsync(_tools.FfprobePath, videoPath);
            report.Metrics["source_signature"] = sourceTech.Signature;

            // ---------- 8. 单段无损裁剪（经导出选择器按钮路径） ----------
            _edit.ClearSegments();
            _vm.EditStartText = "2.000";
            _vm.EditEndText = "6.000";
            _edit.AddSegmentFromFields();
            string cutOut = Path.Combine(outDir, "cut_single.mp4");
            bool cutPickerCalled = false;
            EditExportPathOverride = () =>
            {
                cutPickerCalled = true;
                return Task.FromResult<string?>(cutOut);
            };
            var cutRes = await _edit.ExportWithPickerAsync();
            EditExportPathOverride = null;
            ClipTechInfo? cutTech = null;
            var cutKfs = new List<double>();
            if (cutRes != null && File.Exists(cutOut))
            {
                cutTech = await ClipProbe.ProbeAsync(_tools.FfprobePath, cutOut);
                cutKfs = (await KeyframeService.GetKeyframesAsync(_tools.FfprobePath, cutOut)).ToList();
            }
            bool cutOk = cutPickerCalled && cutRes != null && LastMergeResult == cutRes
                         && cutRes!.Mode == "single-cut" && cutRes.Lossless && cutRes.SegmentCount == 1
                         && cutRes.DurationSeconds is >= 3.8 and <= 4.5
                         && cutRes.SizeBytes == new FileInfo(cutOut).Length && cutRes.SizeBytes > 10000
                         && cutTech != null && cutTech.VideoCodec == "h264" && cutTech.Width == 3840 && cutTech.Height == 2160
                         && cutTech.HasAudio && cutTech.AudioCodec == "aac"
                         && cutTech.Signature == sourceTech.Signature
                         && cutKfs.Count >= 1 && cutKfs[0] <= 0.2
                         && _vm.StatusText.Contains("导出完成（无损裁剪）")
                         && _vm.ExportStatusText.Contains("无损裁剪完成");
            report.Metrics["single_cut_source.Duration_s"] = cutRes?.DurationSeconds ?? 0;
            report.Metrics["single_cut_size_bytes"] = cutRes?.SizeBytes ?? 0;
            report.AddCheck("单段无损裁剪导出（-ss/-to -c copy，参数不变）", cutOk,
                cutRes == null
                    ? $"导出失败：{_vm.ExportStatusText}"
                    : $"模式={cutRes.Mode}，无损={cutRes.Lossless}，时长={cutRes.DurationSeconds:0.000}s，大小={MediaProbe.FormatSize(cutRes.SizeBytes)}，耗时={cutRes.ElapsedMs} ms；输出={cutTech?.Summary}；参数签名一致={cutTech?.Signature == sourceTech.Signature}；关键帧 {cutKfs.Count} 个 [首 {cutKfs.FirstOrDefault():0.000}s]；路径={cutOut}");

            // ---------- 9. 参数一致多段无损合并 ----------
            _edit.ClearSegments();
            _vm.EditStartText = "2.000";
            _vm.EditEndText = "6.000";
            _edit.AddSegmentFromFields();
            _vm.EditStartText = "8.000";
            _vm.EditEndText = "12.000";
            _edit.AddSegmentFromFields();
            string mergeOut = Path.Combine(outDir, "merged_lossless.mp4");
            EditExportPathOverride = () => Task.FromResult<string?>(mergeOut);
            var mergeRes = await _edit.ExportWithPickerAsync();
            EditExportPathOverride = null;
            ClipTechInfo? mergeTech = null;
            if (mergeRes != null && File.Exists(mergeOut))
                mergeTech = await ClipProbe.ProbeAsync(_tools.FfprobePath, mergeOut);
            bool mergeOk = mergeRes != null && mergeRes.Mode == "concat-copy" && mergeRes.Lossless
                           && mergeRes.SegmentCount == 2 && mergeRes.Segments.Count == 2
                           && mergeRes.DurationSeconds is >= 7.7 and <= 8.7
                           && mergeRes.Message.Contains("无损合并")
                           && mergeTech != null && mergeTech.VideoCodec == "h264" && mergeTech.Width == 3840 && mergeTech.Height == 2160
                           && mergeTech.HasAudio && mergeTech.AudioCodec == "aac"
                           && mergeTech.Signature == sourceTech.Signature
                           && mergeRes.Signatures.Count == 2 && mergeRes.Signatures.All(s => s == sourceTech.Signature)
                           && _vm.StatusText.Contains("导出完成（无损合并）")
                           && _vm.ExportStatusText.Contains("无损合并完成");
            report.Metrics["lossless_merge_source.Duration_s"] = mergeRes?.DurationSeconds ?? 0;
            report.Metrics["lossless_merge_size_bytes"] = mergeRes?.SizeBytes ?? 0;
            report.AddCheck("多段参数一致无损合并（裁剪多段 → concat demuxer -c copy）", mergeOk,
                mergeRes == null
                    ? $"导出失败：{_vm.ExportStatusText}"
                    : $"模式={mergeRes.Mode}，无损={mergeRes.Lossless}，段数={mergeRes.SegmentCount}，时长={mergeRes.DurationSeconds:0.000}s，大小={MediaProbe.FormatSize(mergeRes.SizeBytes)}，耗时={mergeRes.ElapsedMs} ms；输出={mergeTech?.Summary}；参数签名一致={mergeTech?.Signature == sourceTech.Signature}；消息={mergeRes.Message}");

            // ---------- 10. 参数不一致自动重编码合并（小夹具） ----------
            string fixA = Path.Combine(fixtureDir, "mismatch_a.mp4");
            string fixB = Path.Combine(fixtureDir, "mismatch_b.mp4");
            await RunFfmpegFixtureAsync(new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
                "-t", "2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "30",
                "-c:a", "aac", "-b:a", "96k", "-shortest", fixA,
            });
            await RunFfmpegFixtureAsync(new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=25",
                "-t", "2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "25", "-an", fixB,
            });
            var fixATech = await ClipProbe.ProbeAsync(_tools.FfprobePath, fixA);
            var fixBTech = await ClipProbe.ProbeAsync(_tools.FfprobePath, fixB);
            string reencOut = Path.Combine(outDir, "merged_reencode.mp4");
            var reencRes = await EditService.ExportSegmentsAsync(_tools.FfprobePath.Length > 0 ? _tools.FfmpegPath : "", _tools.FfprobePath,
                new[]
                {
                    new ClipSegment { SourcePath = fixA, StartSeconds = 0, EndSeconds = fixATech.DurationSeconds, Index = 1 },
                    new ClipSegment { SourcePath = fixB, StartSeconds = 0, EndSeconds = fixBTech.DurationSeconds, Index = 2 },
                }, reencOut);
            ClipTechInfo? reencTech = null;
            if (reencRes != null && File.Exists(reencOut))
                reencTech = await ClipProbe.ProbeAsync(_tools.FfprobePath, reencOut);
            bool reencOk = reencRes != null && reencRes.Mode == "reencode-concat" && !reencRes.Lossless && reencRes.SegmentCount == 2
                           && reencRes.Message.Contains("重编码合并")
                           && reencRes.MismatchSummary.Contains("分辨率") && reencRes.MismatchSummary.Contains("音频")
                           && reencRes.DurationSeconds is >= 3.7 and <= 4.7
                           && reencTech != null && reencTech.VideoCodec == "h264" && reencTech.Width == 640 && reencTech.Height == 360
                           && reencTech.PixelFormat == "yuv420p" && reencTech.HasAudio && reencTech.AudioCodec == "aac"
                           && reencTech.AudioSampleRate == 48000 && reencTech.AudioChannels == 2
                           && Math.Abs(reencTech.FpsValue - 30) < 0.1;
            var reenc = reencRes!;
            report.Metrics["reencode_merge_source.Duration_s"] = reenc.DurationSeconds;
            report.Metrics["reencode_mismatch"] = reenc.MismatchSummary;
            report.AddCheck("参数不一致自动降级重编码合并（concat 滤镜 x264/AAC，明确标注）", reencOk,
                $"模式={reenc.Mode}，无损={reenc.Lossless}，时长={reenc.DurationSeconds:0.000}s，耗时={reenc.ElapsedMs} ms，差异=[{reenc.MismatchSummary}]；输出={reencTech?.Summary}；消息={reenc.Message}");

            // ---------- 11. 导出取消（4K 参差合并需重编码，等待进入重编码阶段后取消） ----------
            _edit.ClearSegments();
            var cancelSegs = new List<ClipSegment>
            {
                new() { SourcePath = videoPath, StartSeconds = 2, EndSeconds = 10, Index = 1 },
            };
            bool hasHevc = File.Exists(hevcPath);
            cancelSegs.Add(new ClipSegment
            {
                SourcePath = hasHevc ? hevcPath : fixB,
                StartSeconds = 0,
                EndSeconds = hasHevc ? Math.Min(4, sourceDuration) : 2,
                Index = 2,
            });
            _edit.AddPlannedSegments(cancelSegs);
            string cancelOut = Path.Combine(outDir, "canceled_merge.mp4");
            var exportTask = _edit.ExportToPathAsync(cancelOut);
            bool phaseSeen = await WaitUntilAsync(
                () => _vm.IsExporting && _vm.ExportProgressText.Contains("重编码合并"),
                20000, 20);
            _edit.CancelExport();
            var cancelRes = await exportTask;
            await Task.Delay(150);
            bool noOut = !File.Exists(cancelOut);
            bool noPart = !Directory.EnumerateFiles(outDir, "canceled_merge*").Any();
            bool cancelOk = phaseSeen && cancelRes == null && _vm.ExportStatusText == "已取消导出"
                            && !_vm.IsExporting && noOut && noPart;
            report.AddCheck("导出可取消：重编码阶段取消后清理输出与临时文件", cancelOk,
                $"进入重编码阶段={phaseSeen}，进度文案曾为「{_vm.ExportProgressText}」，结果为空={cancelRes == null}，状态=「{_vm.ExportStatusText}」，导出中={_vm.IsExporting}，输出不存在={noOut}，无 .part 残留={noPart}");

            // ---------- 11a. 剪辑规划导出前置校验：非关键帧裁剪点在启动 FFmpeg 前被拒绝 ----------
            var guardPlan = new EditPlan();
            guardPlan.Begin(videoPath, sourceDuration);
            guardPlan.SetKeyframes(_vm.Keyframes);
            guardPlan.AddPlannedSegment(new ClipSegment { SourcePath = videoPath, StartSeconds = 2.5, EndSeconds = 6.0, Index = 1 });
            string guardOut = Path.Combine(outDir, "illegal_cut.mp4");
            string guardErr = "";
            try { await guardPlan.ExportAsync(_tools.FfmpegPath, _tools.FfprobePath, guardOut); }
            catch (InvalidOperationException ex) { guardErr = ex.Message; }
            bool guardOk = guardErr.Contains("片段 1 裁剪点非法") && guardErr.Contains("不在关键帧上") && !File.Exists(guardOut);
            report.AddCheck("剪辑规划导出前置校验：非关键帧裁剪点在启动 FFmpeg 前被拒绝", guardOk,
                $"错误=「{guardErr}」，输出存在={File.Exists(guardOut)}");

            // 恢复两个正常片段（供后续真实外部播放器 / 退出测试观察状态）
            _edit.ClearSegments();
            _vm.EditStartText = "2.000";
            _vm.EditEndText = "6.000";
            _edit.AddSegmentFromFields();

            // ---------- 12. 真实外部播放器进程（剪辑台「系统播放器打开原片」按钮） ----------
            LastSystemPlayerProcess = null;
            bool sysButtonOk = OpenCurrentInSystemPlayer();
            var ext = LastSystemPlayerProcess;
            int extPid = 0;
            string extName = "", extExe = "", extTitle = "";
            bool extAlive = false, extCleanupKilled = false, extExited = false;
            if (ext != null)
            {
                try
                {
                    await Task.Delay(900);
                    ext.Refresh();
                    extPid = ext.Id;
                    extAlive = !ext.HasExited;
                    extName = ext.ProcessName;
                    try { extExe = ext.MainModule?.FileName ?? ""; } catch { /* 权限不足忽略 */ }
                    try { extTitle = ext.MainWindowTitle ?? ""; } catch { /* 忽略 */ }
                    if (!ext.HasExited && ext.Id != Environment.ProcessId)
                    {
                        ext.Kill(entireProcessTree: true);
                        extCleanupKilled = true;
                        await WaitUntilAsync(() =>
                        {
                            try { ext.Refresh(); return ext.HasExited; }
                            catch { return true; }
                        }, 4000);
                    }
                    ext.Refresh();
                    extExited = ext.HasExited;
                }
                catch (Exception ex)
                {
                    DiagLog.Write("m4 external player inspect failed: " + ex.Message);
                }
            }
            bool sysProcOk = sysButtonOk && ext != null && extPid > 0 && extName.Length > 0
                             && extCleanupKilled && extExited
                             && _vm.StatusText.Contains("系统默认播放器打开原片")
                             && _vm.EditMessage.Contains("系统默认播放器打开原片");
            report.Metrics["external_player_pid"] = extPid;
            report.Metrics["external_player_process"] = extName;
            report.Metrics["external_player_exe"] = extExe;
            report.Metrics["external_player_title"] = extTitle;
            report.Metrics["external_player_cleaned"] = extCleanupKilled && extExited;
            report.AddCheck("真实外部播放器进程（系统播放器打开原片按钮）", sysProcOk,
                $"按钮返回={sysButtonOk}，pid={extPid}，进程={extName}，可执行={extExe}，标题=「{extTitle}」，启动后存活={extAlive}，已清理退出={extExited}，状态栏=「{_vm.StatusText}」");

            // ---------- 13. 退出剪辑台恢复 ----------
            ExitEditMode();
            bool exitOk = !_edit.IsEditing && !_vm.IsEditing && !EditPanel.IsVisible && Timeline.Height == 40
                          && Timeline.ThumbnailStrip == null && Timeline.Segments == null
                          && _vm.Segments.Count == 0 && !_vm.HasSegments && _vm.EditButtonLabel == "剪辑"
                          && _vm.Keyframes.Count >= 6 && _vm.HasFile;
            report.AddCheck("退出剪辑台：面板隐藏、时间轴恢复、片段清空、关键帧保留", exitOk,
                $"编辑中={_edit.IsEditing}，Panel.Visible={EditPanel.IsVisible}，Timeline.Height={Timeline.Height}，缩略图条={(Timeline.ThumbnailStrip == null ? "清空" : "残留")}，片段数={_vm.Segments.Count}，按钮={_vm.EditButtonLabel}，关键帧数={_vm.Keyframes.Count}，播放器仍有文件={_vm.HasFile}");

            // ---------- 14. 应用内播放失败 → 系统默认播放器兜底 ----------
            string? launchedPath = null;
            SystemOpenLauncherOverride = p => launchedPath = p;
            _systemFallbackAttempted = false;
            OnFileLoadFailed("模拟应用内解码失败");
            string fbStatus = _vm.StatusText;
            bool autoFallbackOk = launchedPath != null && PathEquals(launchedPath!, videoPath)
                                  && fbStatus.Contains("应用内播放失败") && fbStatus.Contains("系统默认播放器打开");
            string? missingLaunch = null;
            bool missingOk = !TrySystemFallback("模拟缺失原片", p => missingLaunch = p,
                pathOverride: Path.Combine(tempDir, "missing-original.mp4"));
            string missingStatus = _vm.StatusText;
            bool fallbackOk = autoFallbackOk && missingOk && missingLaunch == null
                              && missingStatus.Contains("未找到原片");
            SystemOpenLauncherOverride = null;
            report.Metrics["system_fallback_launched"] = launchedPath ?? "";
            report.AddCheck("应用内播放失败自动用系统默认播放器兜底；缺失原片分支失败提示", fallbackOk,
                $"自动兜底启动={launchedPath}，状态=「{fbStatus}」；缺失原片返回={missingOk}，启动={(missingLaunch ?? "无")}，状态=「{missingStatus}」");
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("自测流程未中断", false, ex.Message);
            DiagLog.Write("selftest(m4) exception: " + ex);
        }
        finally
        {
            try { ExitEditMode(); } catch { /* 忽略 */ }
            try { if (!_closing) { /* 清理临时目录 */ } } catch { /* 忽略 */ }
            try
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
            catch (Exception ex)
            {
                DiagLog.Write("selftest(m4) cleanup failed: " + ex.Message);
            }
            total.Stop();
            report.TotalMs = total.ElapsedMilliseconds;
            if (_player != null)
            {
                try
                {
                    var allLogs = _player.GetRecentLogs(500);
                    var errors = allLogs
                        .Where(l => l.StartsWith("[fatal]", StringComparison.Ordinal) || l.StartsWith("[error]", StringComparison.Ordinal))
                        .ToList();
                    report.Metrics["mpv_error_log_count"] = errors.Count;
                    report.AddCheck("mpv 运行日志无 error/fatal", errors.Count == 0,
                        errors.Count == 0 ? "0 条错误日志" : string.Join(" | ", errors.Take(5)));
                    report.RelevantMpvLogs = allLogs
                        .Where(l => l.Contains("hardware", StringComparison.OrdinalIgnoreCase)
                                    || l.Contains("hwdec", StringComparison.OrdinalIgnoreCase)
                                    || l.StartsWith("[error]", StringComparison.Ordinal)
                                    || l.StartsWith("[fatal]", StringComparison.Ordinal))
                        .TakeLast(30)
                        .ToList();
                }
                catch
                {
                    // 忽略
                }
            }
            report.Passed = report.Errors.Count == 0 && report.Checks.Count > 0 && report.Checks.All(c => c.Passed);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
                var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                });
                File.WriteAllText(reportPath, json, new UTF8Encoding(false));
                Console.WriteLine($"[SELFTEST] report -> {reportPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[SELFTEST] failed to write report: " + ex.Message);
            }
            int passed = report.Checks.Count(c => c.Passed);
            Console.WriteLine($"[SELFTEST] RESULT {(report.Passed ? "PASS" : "FAIL")} checks={passed}/{report.Checks.Count} total={report.TotalMs} ms");
            Console.Out.Flush();
            exitCode = report.Passed ? 0 : 1;
        }

        Dispatcher.UIThread.Post(() => desktop?.Shutdown(exitCode));
    }

    private async Task RunFfmpegFixtureAsync(string[] args)
    {
        var res = await SystemMediaProcess.Instance.RunAsync(_tools.FfmpegPath, args);
        if (res.ExitCode != 0)
            throw new InvalidOperationException("ffmpeg 生成夹具失败：" + res.Stderr.Trim());
    }
}
