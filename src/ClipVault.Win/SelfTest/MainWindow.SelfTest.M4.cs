using System.Diagnostics;
using System.Globalization;
using ClipVault.Config;
using ClipVault.Editing;
using ClipVault.Media;
using ClipVault.Verification;
using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace ClipVault.Win;

/// <summary>
/// M4 自测：剪辑台进入/退出、默认整片片段已选中、关键帧列表与 I/O 起止点吸附调整/非法拒绝、
/// 未选中 I/O 新建与重叠、Esc 取消选中/待定起点、删除与一级撤销、清空与时间轴区间、
/// 生成/排列序号分离、拖拽/按开始时间重排、光标处分割、渐进缩略图条、
/// 时间轴缩放与视口区间缩略图条重抽/恢复、监听音量（静音/步进/滑块/写回 mpv 与 config.json）、
/// 剪辑中 720p 代理预览切换、单段无损裁剪、参数一致多段无损合并、参数不一致拒绝合并并反馈差异、
/// 导出取消与清理、系统播放器按钮路径（测试注入，不触发 Shell 关联弹窗）与播放失败系统播放器兜底。
/// </summary>
public sealed partial class MainWindow
{
    private async Task RunM4SelfTestAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = NewSelfTestReport(videoPath, "m4");
        var total = Stopwatch.StartNew();
        int exitCode = 1;

        string tempDir = Path.Combine(AppPaths.DataDir, $"selftest-m4-{Guid.NewGuid():N}");
        string outDir = Path.Combine(tempDir, "out");
        string fixtureDir = Path.Combine(tempDir, "fixtures");
        string hevcPath = Path.Combine(Path.GetDirectoryName(videoPath)!, "clip_4k_hevc10.mp4");

        try
        {
            Directory.CreateDirectory(outDir);
            Directory.CreateDirectory(fixtureDir);
            _ = fixtureDir;
            if (_tools.FfmpegPath.Length == 0 || _tools.FfprobePath.Length == 0)
                throw new InvalidOperationException("未找到 ffmpeg/ffprobe，无法运行 M4 自测");

            ShowPlayerView();
            bool ready = await EnsureMpvAsync() && _player is { IsInitialized: true };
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
                await WaitUntilAsync(() => !player.IsPaused && player.Position > 0.05, 3000, 25);
            }
            report.Metrics["source_source.Duration_s"] = Math.Round(_source.Duration, 3);
            double m4LoadedDuration = _source.Duration;
            string m4MediaSummary = MediaProbe.BuildSummary(_mediaInfo);
            report.AddCheck("原片加载", loaded,
                $"加载耗时 {swOpen.ElapsedMilliseconds} ms；时长 {m4LoadedDuration:0.000}s；{m4MediaSummary}");
            if (!loaded) throw new InvalidOperationException("原片加载超时");
            player.SetPaused(true);
            ApplyPlaybackUi(true, false);
            int thumbLoadsBeforeEdit = _thumbLoadCount;
            bool stripBeforeEdit = Timeline.HasThumbnailStrip;

            async Task SeekToAsync(double seconds)
            {
                player.SetPaused(true);
                player.SeekExact(seconds);
                await WaitSeekSettledAsync(seconds, 0.25, 4000);
            }

            // 经与窗口快捷键相同的处理函数（RaiseWindowKey → RaiseWindowKey 的 I/O 分支）用播放头起止点添加片段
            async Task<bool> AddByKeysAsync(double startSeek, double endSeek)
            {
                _edit.ClearSelection();
                await SeekToAsync(startSeek);
                RaiseWindowKey(VirtualKey.I);
                if (_edit.PendingStart is not double) return false;
                await SeekToAsync(endSeek);
                int before = _vm.Segments.Count;
                RaiseWindowKey(VirtualKey.O);
                var added = _vm.Segments.Count == before + 1 ? _vm.Segments[before] : null;
                return _edit.PendingStart == null && added != null && _vm.SelectedSegment == null;
            }

            // ---------- 1. 进入剪辑台：默认整片片段并选中 ----------
            bool entered = await EnterEditModeAsync();
            // 进入剪辑台后关键帧才开始渐进解析：等后台补齐（短测试片为毫秒级）
            bool kfReady = entered && await WaitUntilAsync(() => _vm.KeyframesReady, 8000, 20);
            bool waveEntered = entered && await WaitUntilAsync(() => _waveReady || _waveFailed, 12000, 20);
            bool panelOk = entered && _edit.IsEditing && _vm.IsEditing && EditPanel.Visibility == Visibility.Visible && Timeline.Height == 96
                           && TimelineZoomBar.Visibility == Visibility.Visible
                           && _vm.EditButtonLabel == "退出剪辑" && kfReady && _keyframeSession is not null
                           && Timeline.ShowKeyframes && Timeline.ShowThumbnails && Timeline.ShowWaveform
                           && ThumbToggle.IsChecked == true && WaveToggle.IsChecked == true
                           && !EditUndoButton.IsEnabled && !EditRedoButton.IsEnabled
                           && _vm.EditKeyframeText.Contains("关键帧") && _vm.EditKeyframeText.Contains("声波图");
            var kfs = _vm.Keyframes;
            bool kfOk = kfs.Count >= 6 && kfs[0] <= 0.01 && kfs.Any(k => Math.Abs(k - 2.0) < 0.01)
                        && kfs.Any(k => Math.Abs(k - 10.0) < 0.01);
            var defaultSeg = _vm.Segments.Count == 1 ? _vm.Segments[0] : null;
            bool defaultsOk = defaultSeg != null
                              && Math.Abs(defaultSeg.StartSeconds - (kfs.Count > 0 ? kfs[0] : 0)) < 0.002
                              && Math.Abs(defaultSeg.EndSeconds - sourceDuration) < 0.002
                              && defaultSeg.Index == 1 && defaultSeg.GenerationIndex == 1
                              && ReferenceEquals(_vm.SelectedSegment, defaultSeg)
                              && ReferenceEquals(SegmentList.SelectedItem, defaultSeg)
                              && SegmentList.Items.Count == 1
                              && _vm.EditStartText == "0.000"
                              && _vm.EditEndText == sourceDuration.ToString("0.000", CultureInfo.InvariantCulture)
                              && _vm.EditModeText.Contains("已选中第 1 个片段（位置 1）")
                              && Timeline.Segments != null && Timeline.Segments!.Count == 1
                              && Timeline.Segments![0].IsSelected
                              && thumbLoadsBeforeEdit == 0 && !stripBeforeEdit && _thumbLoadCount == 1
                              && !_vm.CanUndo && !_vm.CanRedo;
            bool timelineDefaultSelected = Timeline.Segments is { Count: > 0 } tlDefault && tlDefault[0].IsSelected;
            bool entryWaveReady = _waveReady;
            bool entryWaveFailed = _waveFailed;
            bool entrySessionStarted = _keyframeSession is not null;
            int entryThumbLoadsAfter = _thumbLoadCount;
            bool entryPanelVisible = EditPanel.Visibility == Visibility.Visible;
            bool entryZoomBarVisible = TimelineZoomBar.Visibility == Visibility.Visible;
            double entryTimelineHeight = Timeline.Height;
            string entryButtonLabel = _vm.EditButtonLabel;
            string entryProgressText = _vm.EditKeyframeText;
            string entrySegmentsSummary = string.Join(" | ", _vm.Segments.Select(s => s.SummaryText));
            string entrySelectedSegment = _vm.SelectedSegment == null ? "无" : _vm.SelectedSegment.SummaryText;
            string entryModeText = _vm.EditModeText;
            string entryStartText = _vm.EditStartText;
            string entryEndText = _vm.EditEndText;
            string entrySourceText = _vm.EditSourceText;
            report.AddCheck("进入剪辑台：默认整片片段已选中、面板/关键帧列表/模式文案；打开阶段不启动缩略图/声波", panelOk && kfOk && defaultsOk,
                $"进入={entered}，关键帧就绪={kfReady}，声波就绪={waveEntered}（ready={entryWaveReady}，failed={entryWaveFailed}），会话已启动={entrySessionStarted}，打开阶段缩略图任务={thumbLoadsBeforeEdit}（进入后={entryThumbLoadsAfter}），EditPanel.Visible={entryPanelVisible}，ZoomBar.Visible={entryZoomBarVisible}，Timeline.Height={entryTimelineHeight}，按钮={entryButtonLabel}，进度文案=「{entryProgressText}」；关键帧 {kfs.Count} 个 [{string.Join(", ", kfs.Select(k => k.ToString("0.000", CultureInfo.InvariantCulture)))}]；片段=[{entrySegmentsSummary}]，选中={entrySelectedSegment}，文案=「{entryModeText}」，起止={entryStartText}/{entryEndText}，时间轴选中={timelineDefaultSelected}；{entrySourceText}");

            // ---------- 1b. 剪辑台暂停时点击时间轴只 seek，不自动播放 ----------
            _player?.SetPaused(true);
            SimulateTimelineClick(3.5);
            bool seekLanded = await WaitUntilAsync(
                () => _player != null && Math.Abs(_player.Position - 3.5) < 0.25, 3000, 20);
            bool pausedSeekOk = seekLanded && _player != null && _player.IsPaused;
            bool? pausedSeekPlayerPaused = _player?.IsPaused;
            double? pausedSeekPlayerPosition = _player?.Position;
            report.AddCheck("剪辑台暂停时点击进度条只 seek 不恢复播放（播放页行为不变）", pausedSeekOk,
                $"暂停={pausedSeekPlayerPaused}，落点={pausedSeekPlayerPosition:0.000}s，期望=3.500s");

            // ---------- 2. 缩略图条预抽与缓存 + 声波图 ----------
            bool thumbLoaded = await WaitUntilAsync(() => Timeline.HasThumbnailStrip, 15000, 50);
            bool waveLoaded = await WaitUntilAsync(() => _waveReady, 15000, 30);
            string stripPath = ThumbnailService.StripPath(_source.Fingerprint);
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
            bool bmpOk = Timeline.StripPixelWidth == ThumbnailService.StripFrames * ThumbnailService.FrameWidth
                         && Timeline.StripPixelHeight == ThumbnailService.FrameHeight
                         && Math.Abs(Timeline.StripStart) < 0.001 && Math.Abs(Timeline.StripEnd - sourceDuration) < 0.001;
            string wavePath = WaveformService.WaveformPath(_source.Fingerprint);
            bool waveFileOk = File.Exists(wavePath) && new FileInfo(wavePath).Length > 21;
            bool waveOk = waveLoaded && _waveHasAudio && waveFileOk
                          && Timeline.Waveform is { HasPeaks: true }
                          && _vm.EditKeyframeText.Contains("声波图已生成");
            bool thumbOk = thumbLoaded && stripFileOk && bmpOk
                           && cachedPath == stripPath && mtime2 == mtime1 && waveOk;
            report.Metrics["thumbnail_strip_path"] = stripPath;
            report.Metrics["thumbnail_strip_size"] = stripFileOk ? new FileInfo(stripPath).Length : 0;
            report.Metrics["thumbnail_frames_shown"] = _thumbFramesShown;
            report.Metrics["waveform_path"] = wavePath;
            report.Metrics["waveform_peaks"] = Timeline.Waveform?.Peaks.Length ?? 0;
            int thumbFramesShownAtCheck = _thumbFramesShown;
            string stripBitmapDetail = bmpOk ? $"{Timeline.StripPixelWidth}×{Timeline.StripPixelHeight}" : "无";
            double stripStartAtCheck = Timeline.StripStart;
            double stripEndAtCheck = Timeline.StripEnd;
            int wavePeaksAtCheck = Timeline.Waveform?.Peaks.Length ?? 0;
            string thumbCheckProgress = _vm.EditKeyframeText;
            report.AddCheck("时间轴缩略图条与声波图：进入剪辑台后渐进抽帧/解码并缓存复用（整片覆盖）", thumbOk,
                $"缩略图加载={thumbLoaded}，渐进帧回调={thumbFramesShownAtCheck}，Bitmap={stripBitmapDetail}，覆盖={stripStartAtCheck:0.000}-{stripEndAtCheck:0.000}s，文件={stripPath}（{(stripFileOk ? new FileInfo(stripPath).Length : 0)} bytes），缓存命中={cachedPath == stripPath && mtime2 == mtime1}；声波就绪={waveLoaded}，峰值={wavePeaksAtCheck}，文件={wavePath}（{(File.Exists(wavePath) ? new FileInfo(wavePath).Length : 0)} bytes），提示={thumbCheckProgress}");

            // ---------- 2b. 剪辑台显示开关：缩略图/声波独立关闭不占带区，重开立即恢复并写回 config.json ----------
            SetEditDisplayFlags(false, false, persist: true);
            bool togglesOffOk = !Timeline.ShowThumbnails && !Timeline.ShowWaveform && Timeline.Height == 48
                                && !Timeline.HasThumbnailStrip && Timeline.Waveform == null
                                && ThumbToggle.IsChecked == false && WaveToggle.IsChecked == false
                                && _vm.EditKeyframeText.Contains("缩略图已关闭") && _vm.EditKeyframeText.Contains("声波图已关闭");
            var cfgOff = AppConfig.LoadOrCreate(AppPaths.ConfigPath);
            bool cfgOffOk = !cfgOff.ShowThumbnails && !cfgOff.ShowWaveform;
            string offDetail = $"关闭后：高度={Timeline.Height}，ShowThumbnails={Timeline.ShowThumbnails}，ShowWaveform={Timeline.ShowWaveform}，strip={Timeline.HasThumbnailStrip}，waveform={(Timeline.Waveform != null)}，文案=「{_vm.EditKeyframeText}」，配置={cfgOff.ShowThumbnails}/{cfgOff.ShowWaveform}";
            int thumbLoadsBeforeReopen = _thumbLoadCount;
            int waveLoadsBeforeReopen = _waveLoadCount;
            SetEditDisplayFlags(true, true, persist: true);
            bool reopened = await WaitUntilAsync(() => Timeline.HasThumbnailStrip && _waveReady, 15000, 40);
            bool togglesOnOk = Timeline.ShowThumbnails && Timeline.ShowWaveform && Timeline.Height == 96 && reopened
                               && ThumbToggle.IsChecked == true && WaveToggle.IsChecked == true
                               && _thumbLoadCount == thumbLoadsBeforeReopen + 1 && _waveLoadCount == waveLoadsBeforeReopen + 1
                               && _vm.EditKeyframeText.Contains("缩略图条") && _vm.EditKeyframeText.Contains("声波图已生成");
            var cfgOn = AppConfig.LoadOrCreate(AppPaths.ConfigPath);
            bool cfgOnOk = cfgOn.ShowThumbnails && cfgOn.ShowWaveform;
            double togglesReopenHeight = Timeline.Height;
            int thumbLoadsAfterReopen = _thumbLoadCount;
            int waveLoadsAfterReopen = _waveLoadCount;
            string togglesReopenProgress = _vm.EditKeyframeText;
            report.AddCheck("剪辑台显示开关：缩略图/声波可独立关闭（不占带区/不加载），重开立即恢复并持久化到 config.json",
                togglesOffOk && cfgOffOk && togglesOnOk && cfgOnOk,
                $"{offDetail}；重开后：恢复={reopened}，高度={togglesReopenHeight}，缩略图加载次数 {thumbLoadsBeforeReopen}→{thumbLoadsAfterReopen}，声波加载次数 {waveLoadsBeforeReopen}→{waveLoadsAfterReopen}，配置={cfgOn.ShowThumbnails}/{cfgOn.ShowWaveform}，提示={togglesReopenProgress}");

            // ---------- 3. 选中片段时 I/O 调整起止：吸附关键帧/片尾，非法改点拒绝并保留原值 ----------
            await SeekToAsync(2.5);
            RaiseWindowKey(VirtualKey.I);
            string adjStartMsg = _vm.EditMessage;
            string adjStartText = _vm.EditStartText;
            bool adjStartOk = defaultSeg != null && Math.Abs(defaultSeg.StartSeconds - 2.0) < 0.002
                              && Math.Abs(defaultSeg.EndSeconds - sourceDuration) < 0.002
                              && ReferenceEquals(_vm.SelectedSegment, defaultSeg)
                              && _vm.EditStartText == "2.000"
                              && adjStartMsg.Contains("吸附") && adjStartMsg.Contains("偏移")
                              && Timeline.Segments != null && Timeline.Segments![0].IsSelected;
            await SeekToAsync(5.6);
            RaiseWindowKey(VirtualKey.O);
            string adjEndMsg = _vm.EditMessage;
            string adjEndText = _vm.EditEndText;
            bool adjEndOk = defaultSeg != null && Math.Abs(defaultSeg.EndSeconds - 6.0) < 0.002
                            && ReferenceEquals(_vm.SelectedSegment, defaultSeg)
                            && _vm.EditEndText == "6.000" && adjEndMsg.Contains("吸附");

            // 起点不能晚于/等于终点：播放头在片段终点边界 6.0（I 仍调整选中片段）→ 拒绝并保留起点 2.0
            await SeekToAsync(6.0);
            RaiseWindowKey(VirtualKey.I);
            string badStartMsg = _vm.EditMessage;
            InfoBarSeverity badStartSeverity = EditInfoBar.Severity;
            bool badStartOk = defaultSeg != null && Math.Abs(defaultSeg.StartSeconds - 2.0) < 0.002
                              && ReferenceEquals(_vm.SelectedSegment, defaultSeg)
                              && badStartMsg.Contains("不能晚于或等于")
                              && _vm.EditMessageSeverity == EditFeedbackSeverity.Warning
                              && EditInfoBar.IsOpen && EditInfoBar.Severity == InfoBarSeverity.Warning;

            // 终点必须晚于起点：播放头吸附到 0.0 早于起点 2.0 → 拒绝并保留终点 6.0
            await SeekToAsync(1.0);
            RaiseWindowKey(VirtualKey.O);
            string badEndMsg = _vm.EditMessage;
            bool badEndOk = defaultSeg != null && Math.Abs(defaultSeg.EndSeconds - 6.0) < 0.002
                            && badEndMsg.Contains("必须晚于起点");

            // 终点近片尾吸附片尾
            await SeekToAsync(sourceDuration - 0.3);
            RaiseWindowKey(VirtualKey.O);
            string eofMsg = _vm.EditMessage;
            string eofEndText = _vm.EditEndText;
            bool eofOk = defaultSeg != null && Math.Abs(defaultSeg.EndSeconds - sourceDuration) < 0.002
                         && _vm.EditEndText == sourceDuration.ToString("0.000", CultureInfo.InvariantCulture)
                         && eofMsg.Contains("片尾") && _vm.Segments.Count == 1 && ReferenceEquals(_vm.SelectedSegment, defaultSeg);
            report.AddCheck("选中片段时 I/O 调整起止：吸附关键帧与片尾，起≥终/终≤起被拒绝并保留原值",
                adjStartOk && adjEndOk && badStartOk && badEndOk && eofOk,
                $"起点：2.5s→{adjStartText}（{adjStartMsg}）；终点：5.6s→{adjEndText}（{adjEndMsg}）；起点=6.0s→拒绝={badStartOk}（{badStartMsg}，InfoBar={badStartSeverity}）；终点=0.0s→拒绝={badEndOk}（{badEndMsg}）；近片尾→{eofEndText}（{eofMsg}）");

            // ---------- 4. Esc 取消选中 + 未选中 I/O 新建（允许重叠）与非法顺序拒绝 ----------
            RaiseWindowKey(VirtualKey.Escape);
            bool escSelectedOk = _vm.SelectedSegment == null && SegmentList.SelectedItem == null
                                 && _vm.EditModeText.Contains("未选中")
                                 && Timeline.Segments != null && Timeline.Segments!.Count == 1 && !Timeline.Segments![0].IsSelected
                                 && _vm.EditMessage.Contains("取消选中");

            await SeekToAsync(10.0);
            RaiseWindowKey(VirtualKey.O);
            string orphanEndMsg = _vm.EditMessage;
            bool orphanEndOk = _vm.Segments.Count == 1 && _edit.PendingStart == null
                               && orphanEndMsg.Contains("先按 I")
                               && _vm.EditMessageSeverity == EditFeedbackSeverity.Warning;

            await SeekToAsync(2.5);
            RaiseWindowKey(VirtualKey.I);
            string pendingMsg = _vm.EditMessage;
            bool pendingOk = _edit.PendingStart is double ps0 && Math.Abs(ps0 - 2.0) < 0.002
                             && _vm.Segments.Count == 1 && _vm.SelectedSegment == null
                             && _vm.EditStartText == "2.000" && _vm.EditEndText == "待定"
                             && _vm.EditModeText.Contains("待定起点")
                             && !double.IsNaN(Timeline.DraftStart) && Math.Abs(Timeline.DraftStart - 2.0) < 0.002
                             && pendingMsg.Contains("按 O 设终点");

            await SeekToAsync(9.4);
            RaiseWindowKey(VirtualKey.O);
            string commitMsg = _vm.EditMessage;
            string commitSegmentsSummary = string.Join(" | ", _vm.Segments.Select(s => s.SummaryText));
            var overlapSeg = _vm.Segments.Count == 2 ? _vm.Segments[1] : null;
            bool commitOk = overlapSeg != null
                            && Math.Abs(overlapSeg.StartSeconds - 2.0) < 0.002 && Math.Abs(overlapSeg.EndSeconds - 10.0) < 0.002
                            && overlapSeg.Index == 2 && overlapSeg.GenerationIndex == 2 && overlapSeg.ColorSlot == 2
                            && _edit.PendingStart == null && _vm.SelectedSegment == null
                            && double.IsNaN(Timeline.DraftStart)
                            && _vm.Segments.Count == 2 && Timeline.Segments != null && Timeline.Segments!.Count == 2
                            && Timeline.Segments![0].ColorSlot == 1 && Timeline.Segments![1].ColorSlot == 2
                            && Timeline.Segments![1].GenerationIndex == 2
                            && _vm.Segments[0].EndSeconds > overlapSeg.StartSeconds
                            && _vm.Segments[0].StartSeconds < overlapSeg.EndSeconds
                            && commitMsg.Contains("已添加第 2 个片段（位置 2）")
                            && commitMsg.Contains("当前未选中")
                            && _vm.EditMessageSeverity == EditFeedbackSeverity.Success
                            && EditInfoBar.IsOpen && EditInfoBar.Severity == InfoBarSeverity.Success;

            // ---------- 4b. 选中片段时片段外按 I 仍只调整该片段（越界拒绝），Esc 取消后才能新建待定起点 ----------
            bool outsideIOk = false, draftOk = false;
            int outsideSegCount = 0;
            double? outsidePendingStart = null;
            if (overlapSeg != null)
            {
                _edit.SelectSegment(overlapSeg);
                await SeekToAsync(11.0);
                RaiseWindowKey(VirtualKey.I);
                string outsideMsg = _vm.EditMessage;
                outsideSegCount = _vm.Segments.Count;
                outsidePendingStart = _edit.PendingStart;
                outsideIOk = Math.Abs(overlapSeg.StartSeconds - 2.0) < 0.002 && Math.Abs(overlapSeg.EndSeconds - 10.0) < 0.002
                             && ReferenceEquals(_vm.SelectedSegment, overlapSeg)
                             && _edit.PendingStart == null && _vm.Segments.Count == 2
                             && outsideMsg.Contains("不能晚于或等于");
                RaiseWindowKey(VirtualKey.Escape);
                await SeekToAsync(0.5);
                RaiseWindowKey(VirtualKey.I);
                draftOk = _edit.PendingStart is double dp0 && Math.Abs(dp0 - 0.0) < 0.002
                          && _vm.SelectedSegment == null && !double.IsNaN(Timeline.DraftStart)
                          && _vm.EditMessage.Contains("新片段起点已设为");
                RaiseWindowKey(VirtualKey.Escape);
            }
            report.AddCheck("选中片段时片段外按 I 仍只调整该片段并拒绝非法起点；Esc 取消选中后才能新建待定起点",
                outsideIOk && draftOk,
                $"选中片段后终点外按 I 仅调整旧片段={outsideIOk}（片段数={outsideSegCount}，待定={outsidePendingStart}）；Esc 后按 I 进入待定={draftOk}");

            // 待定起点后终点更早：拒绝并保留待定起点
            await SeekToAsync(6.0);
            RaiseWindowKey(VirtualKey.I);
            await SeekToAsync(4.0);
            RaiseWindowKey(VirtualKey.O);
            string earlyEndMsg = _vm.EditMessage;
            bool earlyEndOk = _edit.PendingStart is double ps1 && Math.Abs(ps1 - 6.0) < 0.002
                              && _vm.Segments.Count == 2 && earlyEndMsg.Contains("必须晚于起点")
                              && !double.IsNaN(Timeline.DraftStart) && Math.Abs(Timeline.DraftStart - 6.0) < 0.002;
            await SeekToAsync(8.0);
            RaiseWindowKey(VirtualKey.O);
            bool thirdOk = _vm.Segments.Count == 3 && _edit.PendingStart == null && _vm.SelectedSegment == null
                           && Math.Abs(_vm.Segments[2].StartSeconds - 6.0) < 0.002 && Math.Abs(_vm.Segments[2].EndSeconds - 8.0) < 0.002;

            // 连续两次 I：重设待定起点；Esc 取消待定起点
            await SeekToAsync(4.0);
            RaiseWindowKey(VirtualKey.I);
            await SeekToAsync(10.0);
            RaiseWindowKey(VirtualKey.I);
            bool redoPendingOk = _edit.PendingStart is double ps2 && Math.Abs(ps2 - 10.0) < 0.002 && _vm.Segments.Count == 3;
            RaiseWindowKey(VirtualKey.Escape);
            bool cancelDraftOk = _edit.PendingStart == null && _vm.SelectedSegment == null && _vm.Segments.Count == 3
                                 && double.IsNaN(Timeline.DraftStart) && _vm.EditMessage.Contains("取消待定起点");
            report.AddCheck("Esc 取消选中后 I/O 新建片段：O 无起点被拒、待定起点/终点更早被拒、重叠允许、提交后回到未选中",
                escSelectedOk && orphanEndOk && pendingOk && commitOk && earlyEndOk && thirdOk && redoPendingOk && cancelDraftOk,
                $"Esc 取消选中={escSelectedOk}；无起点按 O→拒绝={orphanEndOk}「{orphanEndMsg}」；I 待定={pendingOk}（{pendingMsg}）；O 提交重叠片段 2={commitOk}（{commitMsg}，片段=[{commitSegmentsSummary}]）；终点早于起点→拒绝={earlyEndOk}「{earlyEndMsg}」；第三段={thirdOk}；重设待定={redoPendingOk}；Esc 取消待定={cancelDraftOk}");

            // ---------- 4c. 多步撤销/重做：新增与调整片段均可 Ctrl+Z / Ctrl+Y ----------
            RaiseWindowKey(VirtualKey.Z); // 撤销新增第三段
            string undoAddMsg = _vm.EditMessage;
            bool undoAddOk = _vm.Segments.Count == 2 && undoAddMsg.Contains("已撤销：新增第 3 个片段") && _vm.CanRedo;
            RaiseWindowKey(VirtualKey.Y);
            string redoAddMsg = _vm.EditMessage;
            bool redoAddOk = _vm.Segments.Count == 3 && redoAddMsg.Contains("已重做：新增第 3 个片段")
                             && Math.Abs(_vm.Segments[2].StartSeconds - 6.0) < 0.002 && _vm.Segments[2].GenerationIndex == 3;
            var adjustTarget = _vm.Segments.Count >= 2 ? _vm.Segments[1] : null;
            await SeekToAsync(0.5);
            if (adjustTarget != null) _edit.SelectSegment(adjustTarget);
            RaiseWindowKey(VirtualKey.I);
            bool adjustedBack = adjustTarget != null && Math.Abs(adjustTarget.StartSeconds - 0.0) < 0.002
                                && _vm.EditStartText == "0.000" && _vm.UndoLabel.Contains("调整第 2 个片段起点");
            RaiseWindowKey(VirtualKey.Z);
            string undoAdjMsg = _vm.EditMessage;
            var afterUndoAdj = _vm.Segments.Count >= 2 ? _vm.Segments[1] : null;
            bool undoAdjOk = afterUndoAdj != null && Math.Abs(afterUndoAdj.StartSeconds - 2.0) < 0.002
                             && undoAdjMsg.Contains("已撤销：调整第 2 个片段起点") && _vm.CanRedo
                             && ReferenceEquals(_vm.SelectedSegment, afterUndoAdj);
            RaiseWindowKey(VirtualKey.Y);
            var afterRedoAdj = _vm.Segments.Count >= 2 ? _vm.Segments[1] : null;
            bool redoAdjOk = afterRedoAdj != null && Math.Abs(afterRedoAdj.StartSeconds - 0.0) < 0.002
                             && _vm.EditMessage.Contains("已重做：调整第 2 个片段起点");
            RaiseWindowKey(VirtualKey.Z); // 回到 [2,10]，清掉多余重做状态不影响后续
            string afterUndoRedoSegments = string.Join(" | ", _vm.Segments.Select(s => s.SummaryText));
            report.AddCheck("多步撤销/重做：新增与调整片段均可 Ctrl+Z 撤销、Ctrl+Y 重做（恢复选择态与生成序号）",
                undoAddOk && redoAddOk && adjustedBack && undoAdjOk && redoAdjOk,
                $"撤销新增={undoAddOk}（{undoAddMsg}），重做新增={redoAddOk}（{redoAddMsg}）；调整起点={adjustedBack}，撤销调整={undoAdjOk}（{undoAdjMsg}），重做调整={redoAdjOk}；当前片段=[{afterUndoRedoSegments}]");

            // ---------- 5. 删除选中片段（Delete 键）与一级撤销（恢复原序号与选中态） ----------
            var toDelete = _vm.Segments.Count >= 2 ? _vm.Segments[1] : null;
            if (toDelete != null) _edit.SelectSegment(toDelete);
            bool selectOk = toDelete != null && ReferenceEquals(_vm.SelectedSegment, toDelete)
                            && ReferenceEquals(SegmentList.SelectedItem, toDelete)
                            && _vm.EditModeText.Contains("已选中第 2 个片段（位置 2）")
                            && Timeline.Segments != null && Timeline.Segments!.Count == 3 && Timeline.Segments![1].IsSelected;
            RaiseWindowKey(VirtualKey.Delete);
            string delMsg = _vm.EditMessage;
            string deletedSegmentsSummary = string.Join(" | ", _vm.Segments.Select(s => s.SummaryText));
            bool delOk = _vm.Segments.Count == 2 && _vm.SelectedSegment == null
                         && _vm.Segments[0].Index == 1 && _vm.Segments[1].Index == 2
                         && _vm.Segments[0].GenerationIndex == 1 && _vm.Segments[1].GenerationIndex == 3
                         && _vm.SegmentCountText.Contains("片段 2 个")
                         && _vm.CanUndo && EditUndoButton.IsEnabled && _vm.UndoLabel.Contains("删除第 2 个片段")
                         && EditInfoBar.IsOpen && EditInfoBar.Severity == InfoBarSeverity.Success
                         && delMsg.Contains("已删除第 2 个片段") && delMsg.Contains("可撤销 (Ctrl+Z)")
                         && Timeline.Segments != null && Timeline.Segments!.Count == 2;
            RaiseWindowKey(VirtualKey.Z); // Ctrl+Z 走同一撤销入口
            string undoDelMsg = _vm.EditMessage;
            bool undoCheck = _vm.Segments.Count == 3
                             && _vm.Segments[0].Index == 1 && _vm.Segments[1].Index == 2 && _vm.Segments[2].Index == 3
                             && _vm.Segments[0].GenerationIndex == 1 && _vm.Segments[1].GenerationIndex == 2 && _vm.Segments[2].GenerationIndex == 3
                             && Math.Abs(_vm.Segments[1].StartSeconds - 2.0) < 0.002 && Math.Abs(_vm.Segments[1].EndSeconds - 10.0) < 0.002
                             && ReferenceEquals(_vm.SelectedSegment, _vm.Segments[1])
                             && ReferenceEquals(SegmentList.SelectedItem, _vm.Segments[1])
                             && _vm.EditModeText.Contains("已选中第 2 个片段（位置 2）")
                             && _vm.CanRedo && EditRedoButton.IsEnabled && _vm.RedoLabel.Contains("删除第 2 个片段")
                             && undoDelMsg.Contains("已撤销：删除第 2 个片段");
            RaiseWindowKey(VirtualKey.Y); // Ctrl+Y 重做删除
            bool redoDelOk = _vm.Segments.Count == 2 && _vm.SelectedSegment == null
                             && _vm.EditMessage.Contains("已重做：删除第 2 个片段");
            RaiseWindowKey(VirtualKey.Z); // 再撤销恢复 3 段，供后续检查
            bool undoAgainOk = _vm.Segments.Count == 3 && ReferenceEquals(_vm.SelectedSegment, _vm.Segments[1]) && _vm.CanRedo;
            // 未选中时 Delete 不删除并提示
            RaiseWindowKey(VirtualKey.Escape);
            RaiseWindowKey(VirtualKey.Delete);
            bool delUnselectedOk = _vm.Segments.Count == 3 && _vm.EditMessage.Contains("请先选中");
            string delUnselectedMsg = _vm.EditMessage;
            report.AddCheck("删除选中片段（Delete）进入多步撤销栈：Ctrl+Z 恢复原序号/选中态、Ctrl+Y 重做；未选中删除被提示",
                selectOk && delOk && undoCheck && redoDelOk && undoAgainOk && delUnselectedOk,
                $"选中={selectOk}，删除后={delOk}（{delMsg}，片段=[{deletedSegmentsSummary}]），撤销={undoCheck}（{undoDelMsg}），重做删除={redoDelOk}，再撤销={undoAgainOk}，未选中删除={delUnselectedOk}「{delUnselectedMsg}」");

            // ---------- 6. 清空 / 无片段导出拒绝 / 用 I/O 重新建立两段 ----------
            _edit.ClearSegments();
            bool clearOk = _vm.Segments.Count == 0 && _vm.SelectedSegment == null && !_vm.HasSegments
                           && _vm.CanUndo && _vm.UndoLabel.Contains("清空全部 3 个片段") && EditUndoButton.IsEnabled
                           && _vm.SegmentCountText == "片段 0 个"
                           && _vm.EditModeText.Contains("未选中")
                           && Timeline.Segments != null && Timeline.Segments!.Count == 0
                           && _vm.EditMessage.Contains("已清空");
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
            string emptyExportMsg = _vm.EditMessage;
            bool add1 = await AddByKeysAsync(2.0, 6.0);
            bool add2 = await AddByKeysAsync(8.0, sourceDuration - 0.3);
            bool reAddOk = add1 && add2 && _vm.Segments.Count == 2 && _vm.SelectedSegment == null
                           && _vm.Segments[0].Index == 1 && Math.Abs(_vm.Segments[0].StartSeconds - 2.0) < 0.002
                           && Math.Abs(_vm.Segments[0].EndSeconds - 6.0) < 0.002
                           && _vm.Segments[1].Index == 2 && Math.Abs(_vm.Segments[1].StartSeconds - 8.0) < 0.002
                           && Math.Abs(_vm.Segments[1].EndSeconds - sourceDuration) < 0.002
                           && Timeline.Segments != null && Timeline.Segments!.Count == 2
                           && SegmentList.Items.Count == 2
                           && _vm.SegmentCountText.Contains("片段 2 个") && _vm.SegmentCountText.Contains("8.00s");
            string reAddedSegmentsSummary = string.Join(" | ", _vm.Segments.Select(s => s.SummaryText));
            int? reAddedTimelineCount = Timeline.Segments?.Count;
            int reAddedListCount = SegmentList.Items.Count;
            string reAddedCountText = _vm.SegmentCountText;
            report.AddCheck("清空片段与无片段导出被拒；未选中用 I/O 新建两段（含终点吸附片尾）同步列表与时间轴",
                clearOk && emptyOk && reAddOk,
                $"清空={clearOk}，无片段导出={emptyExport == null}，未弹选择器={!pickerCalledOnEmpty}（{emptyExportMsg}），I/O 新建={add1}/{add2}，片段=[{reAddedSegmentsSummary}]，时间轴={reAddedTimelineCount}，列表项={reAddedListCount}，计数={reAddedCountText}");

            // ---------- 7. 时间轴缩放：倍率/视口/工具行与视口区间缩略图条重抽、缓存与恢复整片条 ----------
            bool zoomInitialOk = Math.Abs(Timeline.Zoom - 1.0) < 1e-6 && !Timeline.IsZoomed
                                 && TimelineZoomTextBlock.Text == "1.0×"
                                 && !TimelineFitButton.IsEnabled && !TimelineScrollBar.IsEnabled
                                 && TimelineZoomBar.Visibility == Visibility.Visible
                                 && TimelineZoomSlider.IsEnabled == (Timeline.MaxZoom > 1.0001);
            double maxZoom = Timeline.MaxZoom;
            double anchor = sourceDuration * 0.5;
            Timeline.SetZoom(maxZoom, anchor);
            double expectedSpan = sourceDuration / maxZoom;
            double expectedStart = anchor - expectedSpan * 0.5;
            double expectedEnd = expectedStart + expectedSpan;
            bool zoomUiOk = Math.Abs(Timeline.Zoom - maxZoom) < 1e-6 && Timeline.IsZoomed
                            && Math.Abs(Timeline.ViewStart - expectedStart) < 0.01
                            && Math.Abs(Timeline.ViewEnd - expectedEnd) < 0.01
                            && Math.Abs(Timeline.MinVisibleSpan - expectedSpan) < 0.01
                            && TimelineZoomTextBlock.Text == $"{maxZoom:0.0}×"
                            && Math.Abs(TimelineZoomSlider.Value - 100) < 1.0
                            && TimelineFitButton.IsEnabled && TimelineScrollBar.IsEnabled
                            && Math.Abs(TimelineScrollBar.ViewportSize - expectedSpan / sourceDuration) < 0.01;
            double zoomedViewStart = Timeline.ViewStart;
            double zoomedViewEnd = Timeline.ViewEnd;
            string zoomedText = TimelineZoomTextBlock.Text;
            double zoomedSliderValue = TimelineZoomSlider.Value;
            bool rangeStripLoaded = await WaitUntilAsync(
                () => Timeline.HasThumbnailStrip
                      && Timeline.StripPath != stripPath
                      && Math.Abs(Timeline.StripStart - expectedStart) < 0.06
                      && Math.Abs(Timeline.StripEnd - expectedEnd) < 0.06,
                20000, 50);
            string rangeStripPath = Timeline.StripPath;
            double rangeStripStart = Timeline.StripStart;
            double rangeStripEnd = Timeline.StripEnd;
            int rangeStripPixelWidth = Timeline.StripPixelWidth;
            int rangeStripPixelHeight = Timeline.StripPixelHeight;
            bool rangeFileOk = rangeStripLoaded && ThumbnailService.IsUsableFile(rangeStripPath)
                               && ThumbnailService.RangeStripPath(_source.Fingerprint, expectedStart, expectedEnd) == rangeStripPath
                               && Timeline.StripPixelWidth == ThumbnailService.StripFrames * ThumbnailService.FrameWidth
                               && Timeline.StripPixelHeight == ThumbnailService.FrameHeight;
            bool rangeCacheOk = false;
            if (rangeFileOk)
            {
                DateTime rm1 = File.GetLastWriteTimeUtc(rangeStripPath);
                string cachedRange = await ThumbnailService.EnsureRangeStripAsync(
                    _tools.FfmpegPath, videoPath, _source.Fingerprint, sourceDuration, expectedStart, expectedEnd);
                DateTime rm2 = File.GetLastWriteTimeUtc(rangeStripPath);
                rangeCacheOk = cachedRange == rangeStripPath && rm2 == rm1;
            }
            Timeline.ResetZoom();
            bool zoomResetUiOk = Math.Abs(Timeline.Zoom - 1.0) < 1e-6 && !Timeline.IsZoomed
                                 && Math.Abs(Timeline.ViewStart) < 1e-6 && TimelineZoomTextBlock.Text == "1.0×"
                                 && !TimelineFitButton.IsEnabled && !TimelineScrollBar.IsEnabled;
            bool baseStripBack = await WaitUntilAsync(
                () => Timeline.HasThumbnailStrip && Timeline.StripPath == stripPath
                      && Math.Abs(Timeline.StripStart) < 0.001 && Math.Abs(Timeline.StripEnd - sourceDuration) < 0.001,
                8000, 50);
            report.Metrics["timeline_max_zoom"] = Math.Round(maxZoom, 3);
            report.Metrics["timeline_range_strip"] = rangeStripPath;
            report.Metrics["timeline_range_span_s"] = Math.Round(expectedSpan, 3);
            report.AddCheck("时间轴缩放：1× 适配 → 最大倍率锚点放大（工具行/视口条同步）→ 区间缩略图条重抽缓存 → 恢复整片条",
                zoomInitialOk && zoomUiOk && rangeFileOk && rangeCacheOk && zoomResetUiOk && baseStripBack,
                $"初始={zoomInitialOk}；MaxZoom={maxZoom:0.00}（可视跨度 {expectedSpan:0.00}s），视口 [{zoomedViewStart:0.000},{zoomedViewEnd:0.000}]s，倍率文字={zoomedText}，滑块={zoomedSliderValue:0.0}，工具行/视口条={zoomUiOk}；区间条={rangeStripLoaded}（{rangeStripPath}，{rangeStripStart:0.000}-{rangeStripEnd:0.000}s，Bitmap={rangeStripPixelWidth}×{rangeStripPixelHeight}，缓存复用={rangeCacheOk}）；重置={zoomResetUiOk}，整片条恢复={baseStripBack}");

            // ---------- 8. 剪辑中切换 720p 代理预览并切回原片 ----------
            player.SetPaused(true);
            long seqBeforeProxy = _source.FileLoadedSeq;
            var swProxy = Stopwatch.StartNew();
            _ = SelectQualityInCombo("720p");
            bool proxyReady = await WaitUntilAsync(
                () => _source.IsCurrentProxy && _vm.ProxyStatusText.Contains("已就绪")
                      && _source.FileLoadedSeq > seqBeforeProxy
                      && _player != null && _player.CurrentPath.Contains("720p"),
                90000, 100);
            long proxyMs = swProxy.ElapsedMilliseconds;
            if (proxyReady) await Task.Delay(300); // 固定等待：代理切换后的编辑态与时间轴重绘落定再取样
            bool editKept = _edit.IsEditing && _vm.IsEditing && EditPanel.Visibility == Visibility.Visible && Timeline.Height == 96
                            && TimelineZoomBar.Visibility == Visibility.Visible
                            && Timeline.HasThumbnailStrip && _vm.Segments.Count == 2;
            string proxyBadge = _vm.PlaybackBadge;
            string proxySourceLabel = _source.CurrentSourceLabel;
            bool proxyBadgeOk = proxyReady && _source.CurrentSourceLabel.Contains("720p 代理")
                                && (proxyBadge.Contains("720p 代理") || proxyBadge.Contains("代理"));
            bool proxySnapOk = false;
            string proxySnapMsg = "";
            if (proxyReady)
            {
                _edit.SelectSegment(_vm.Segments[0]);
                await SeekToAsync(4.4);
                double? ps = _edit.SetStartFromPlayhead();
                proxySnapMsg = _vm.EditMessage;
                proxySnapOk = ps is double pv && Math.Abs(pv - 4.0) < 0.002 && _vm.EditStartText == "4.000"
                              && Math.Abs(_vm.Segments[0].StartSeconds - 4.0) < 0.002;
            }

            long seqBeforeSource = _source.FileLoadedSeq;
            _ = SelectQualityInCombo("source");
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
            bool sourceKept = sourceBack && _edit.IsEditing && EditPanel.Visibility == Visibility.Visible && Timeline.Height == 96
                              && Timeline.HasThumbnailStrip && _vm.Segments.Count == 2
                              && _player != null && _player.VideoWidth >= 3840;
            string finalSourceLabel = _source.CurrentSourceLabel;
            long? finalVideoWidth = _player?.VideoWidth;
            long? finalVideoHeight = _player?.VideoHeight;
            string? finalHwdec = _player?.HwdecCurrent;
            report.AddCheck("剪辑中切换 720p 代理预览（生成/保持剪辑状态/坐标一致）并切回原片",
                proxyReady && proxyBadgeOk && editKept && proxySnapOk && sourceKept,
                $"代理就绪={proxyReady}（{proxyMs} ms），播放源={proxySourceLabel}，徽标=「{proxyBadge}」，剪辑状态保留={editKept}，代理下选中片段 I 吸附={proxySnapMsg}，切回原片={sourceKept}，最终播放源={finalSourceLabel}，渲染={finalVideoWidth}×{finalVideoHeight}，hwdec={finalHwdec}");

            // 源参数（用于比对无损输出）
            var sourceTech = await ClipProbe.ProbeAsync(_tools.FfprobePath, videoPath);
            report.Metrics["source_signature"] = sourceTech.Signature;

            // ---------- 9. 单段无损裁剪（经导出选择器按钮路径） ----------
            _edit.ClearSegments();
            await AddByKeysAsync(2.0, 6.0);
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
            string cutStatusText = _vm.ExportStatusText;
            report.AddCheck("单段无损裁剪导出（-ss/-to -c copy，参数不变）", cutOk,
                cutRes == null
                    ? $"导出失败：{cutStatusText}"
                    : $"模式={cutRes.Mode}，无损={cutRes.Lossless}，时长={cutRes.DurationSeconds:0.000}s，大小={MediaProbe.FormatSize(cutRes.SizeBytes)}，耗时={cutRes.ElapsedMs} ms；输出={cutTech?.Summary}；参数签名一致={cutTech?.Signature == sourceTech.Signature}；关键帧 {cutKfs.Count} 个 [首 {cutKfs.FirstOrDefault():0.000}s]；路径={cutOut}");

            // ---------- 10. 参数一致多段无损合并 ----------
            _edit.ClearSegments();
            await AddByKeysAsync(2.0, 6.0);
            await AddByKeysAsync(8.0, sourceDuration - 0.3);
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
            string mergeStatusText = _vm.ExportStatusText;
            report.AddCheck("多段参数一致无损合并（I/O 新建两段 → 裁剪多段 → concat demuxer -c copy）", mergeOk,
                mergeRes == null
                    ? $"导出失败：{mergeStatusText}"
                    : $"模式={mergeRes.Mode}，无损={mergeRes.Lossless}，段数={mergeRes.SegmentCount}，时长={mergeRes.DurationSeconds:0.000}s，大小={MediaProbe.FormatSize(mergeRes.SizeBytes)}，耗时={mergeRes.ElapsedMs} ms；输出={mergeTech?.Summary}；参数签名一致={mergeTech?.Signature == sourceTech.Signature}；消息={mergeRes.Message}");

            // ---------- 11. 参数不一致拒绝合并并反馈差异 ----------
            _edit.ClearSegments();
            _edit.AddPlannedSegments(new[]
            {
                new ClipSegment { SourcePath = videoPath, StartSeconds = 2, EndSeconds = 10, Index = 1 },
                new ClipSegment { SourcePath = hevcPath, StartSeconds = 0, EndSeconds = Math.Min(4, sourceDuration), Index = 2 },
            });
            string mismatchOut = Path.Combine(outDir, "mismatch_rejected.mp4");
            bool mismatchPickerCalled = false;
            EditExportPathOverride = () =>
            {
                mismatchPickerCalled = true;
                return Task.FromResult<string?>(mismatchOut);
            };
            var mismatchRes = await _edit.ExportWithPickerAsync();
            EditExportPathOverride = null;
            string mismatchStatus = _vm.ExportStatusText;
            string mismatchState = _vm.StatusText;
            bool mismatchNoPart = !Directory.EnumerateFiles(outDir, "mismatch_rejected*").Any();
            bool mismatchRejected = mismatchPickerCalled && mismatchRes == null && !File.Exists(mismatchOut)
                && mismatchNoPart && !_vm.IsExporting
                && mismatchStatus.Contains("导出失败") && mismatchStatus.Contains("片段技术参数不一致")
                && mismatchStatus.Contains("无法合并") && mismatchStatus.Contains("视频编码")
                && mismatchStatus.Contains("音频流有无不一致")
                && mismatchState.Contains("导出失败");
            report.Metrics["mismatch_rejected_status"] = mismatchStatus;
            bool mismatchExportingAtCheck = _vm.IsExporting;
            report.AddCheck("参数不一致拒绝合并并反馈差异（不生成输出）", mismatchRejected,
                $"选择器被调用={mismatchPickerCalled}，结果为空={mismatchRes == null}，导出反馈=「{mismatchStatus}」，状态栏=「{mismatchState}」，输出不存在={!File.Exists(mismatchOut)}，无 .part 残留={mismatchNoPart}，导出中={mismatchExportingAtCheck}");

            // ---------- 12. 导出取消（fake 媒体进程阻塞，取消后清理） ----------
            _edit.ClearSegments();
            await AddByKeysAsync(2.0, 6.0);
            await AddByKeysAsync(8.0, sourceDuration - 0.3);
            var slowProcess = new FakeMediaProcess
            {
                Handler = async (_, onProgress, ct) =>
                {
                    onProgress?.Invoke(new MediaProgress { Fraction = 0.1, OutSeconds = 0.2 });
                    await Task.Delay(Timeout.Infinite, ct);
                    return new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 };
                },
            };
            string cancelOut = Path.Combine(outDir, "canceled_merge.mp4");
            var exportTask = _edit.ExportToPathAsync(cancelOut, slowProcess);
            bool phaseSeen = await WaitUntilAsync(
                () => _vm.IsExporting && _vm.ExportProgressText.Contains("裁剪"),
                10000, 20);
            string cancelPhaseProgress = _vm.ExportProgressText;
            _edit.CancelExport();
            var cancelRes = await exportTask;
            await WaitUntilAsync(() => !File.Exists(cancelOut) && !Directory.EnumerateFiles(outDir, "canceled_merge*").Any(), 1500, 20);
            bool noOut = !File.Exists(cancelOut);
            bool noPart = !Directory.EnumerateFiles(outDir, "canceled_merge*").Any();
            bool cancelOk = phaseSeen && cancelRes == null && _vm.ExportStatusText == "已取消导出"
                            && !_vm.IsExporting && noOut && noPart;
            string cancelStatusText = _vm.ExportStatusText;
            bool cancelStillExporting = _vm.IsExporting;
            report.AddCheck("导出可取消：裁剪阶段取消后清理输出与临时文件", cancelOk,
                $"进入裁剪阶段={phaseSeen}，进度文案曾为「{cancelPhaseProgress}」，结果为空={cancelRes == null}，状态=「{cancelStatusText}」，导出中={cancelStillExporting}，输出不存在={noOut}，无 .part 残留={noPart}");

            // ---------- 12a. 剪辑规划导出前置校验：非关键帧裁剪点在启动 FFmpeg 前被拒绝 ----------
            var guardPlan = new EditPlan();
            guardPlan.Begin(videoPath, sourceDuration);
            guardPlan.SetKeyframes(_vm.Keyframes);
            guardPlan.TryAddPlannedSegment(new ClipSegment { SourcePath = videoPath, StartSeconds = 2.5, EndSeconds = 6.0 }, out _);
            string guardOut = Path.Combine(outDir, "illegal_cut.mp4");
            string guardErr = "";
            try { await guardPlan.ExportAsync(_tools.FfmpegPath, _tools.FfprobePath, guardOut); }
            catch (InvalidOperationException ex) { guardErr = ex.Message; }
            bool guardOk = guardErr.Contains("片段 1 裁剪点非法") && guardErr.Contains("不在关键帧上") && !File.Exists(guardOut);
            report.AddCheck("剪辑规划导出前置校验：非关键帧裁剪点在启动 FFmpeg 前被拒绝", guardOk,
                $"错误=「{guardErr}」，输出存在={File.Exists(guardOut)}");

            // ---------- 12b. 生成序号与排列序号分离：拖拽重排/按开始时间重排 ----------
            // 此时片段为 [2,6] 与 [8,12]（清空后新建）；记录各自生成序号，验证重排不改变生成序号
            var reorderFirst = _vm.Segments[0];
            var reorderSecond = _vm.Segments[1];
            int genFirst = reorderFirst.GenerationIndex;
            int genSecond = reorderSecond.GenerationIndex;
            _edit.SelectSegment(reorderFirst);
            bool moveOk = _edit.MoveSegmentAt(0, 1)
                          && _vm.Segments.Count == 2
                          && ReferenceEquals(_vm.Segments[0], reorderSecond) && ReferenceEquals(_vm.Segments[1], reorderFirst)
                          && _vm.Segments[0].Index == 1 && _vm.Segments[0].GenerationIndex == genSecond
                          && _vm.Segments[1].Index == 2 && _vm.Segments[1].GenerationIndex == genFirst
                          && ReferenceEquals(_vm.SelectedSegment, reorderFirst) && reorderFirst.Index == 2
                          && Timeline.Segments != null && Timeline.Segments!.Count == 2
                          && Timeline.Segments![0].Index == 1 && Timeline.Segments![1].Index == 2
                          && _vm.EditMessage.Contains($"已将第 {genFirst} 个片段拖到位置 2")
                          && EditInfoBar.IsOpen && EditInfoBar.Severity == InfoBarSeverity.Success;
            string moveMsg = _vm.EditMessage;
            bool sortOk = _edit.SortSegmentsByStartTime()
                          && ReferenceEquals(_vm.Segments[0], reorderFirst) && ReferenceEquals(_vm.Segments[1], reorderSecond)
                          && _vm.Segments[0].Index == 1 && _vm.Segments[1].Index == 2
                          && _vm.Segments[0].GenerationIndex == genFirst && _vm.Segments[1].GenerationIndex == genSecond
                          && ReferenceEquals(_vm.SelectedSegment, reorderFirst) && reorderFirst.Index == 1
                          && _vm.EditMessage.Contains("已按开始时间重排：共 2 个片段")
                          && _vm.SegmentCountText.Contains("片段 2 个");
            string sortedSegmentsSummary = string.Join(" | ", _vm.Segments.Select(s => $"g{s.GenerationIndex}@{s.Index}:{s.TimeRangeText}"));
            string sortMsg = _vm.EditMessage;
            report.AddCheck("片段序号分离：拖拽重排与按开始时间重排只改排列序号，生成序号与选中态按身份保留",
                moveOk && sortOk,
                $"初始 位置/生成=[{genFirst}@{1},{genSecond}@{2}]；拖拽后顺序按生成序号=[{genSecond},{genFirst}]，拖拽消息=「{moveMsg}」；排序后=[{sortedSegmentsSummary}]，排序消息=「{sortMsg}」，重排={moveOk}，按开始时间={sortOk}");

            // ---------- 12c. 在光标处分割片段（S 键）：前半保留生成序号、后半新生成序号紧随其后、后续排列顺延 ----------
            _edit.SelectSegment(reorderFirst);
            await SeekToAsync(3.6); // [2,6] 内吸附关键帧 4.0
            int beforeSplitCount = _vm.Segments.Count;
            RaiseWindowKey(VirtualKey.S);
            string splitMsg = _vm.EditMessage;
            int expectedRightGen = genSecond + 1;
            var splitLeft = _vm.Segments.Count == 3 ? _vm.Segments[0] : null;
            var splitRight = _vm.Segments.Count == 3 ? _vm.Segments[1] : null;
            var shifted = _vm.Segments.Count == 3 ? _vm.Segments[2] : null;
            bool splitOk = beforeSplitCount == 2 && _vm.Segments.Count == 3
                           && splitLeft != null && ReferenceEquals(splitLeft, reorderFirst)
                           && splitRight != null && shifted != null && ReferenceEquals(shifted, reorderSecond)
                           && splitLeft.GenerationIndex == genFirst && splitLeft.Index == 1
                           && Math.Abs(splitLeft.StartSeconds - 2.0) < 0.002 && Math.Abs(splitLeft.EndSeconds - 4.0) < 0.002
                           && splitRight.GenerationIndex == expectedRightGen && splitRight.Index == 2
                           && Math.Abs(splitRight.StartSeconds - 4.0) < 0.002 && Math.Abs(splitRight.EndSeconds - 6.0) < 0.002
                           && shifted.GenerationIndex == genSecond && shifted.Index == 3
                           && Math.Abs(shifted.StartSeconds - 8.0) < 0.002
                           && ReferenceEquals(_vm.SelectedSegment, splitLeft)
                           && ReferenceEquals(SegmentList.SelectedItem, splitLeft)
                           && Timeline.Segments != null && Timeline.Segments!.Count == 3
                           && Timeline.Segments!.Select(s => s.Index).SequenceEqual(Enumerable.Range(1, 3))
                           && splitMsg.Contains($"分割为第 {genFirst} 个片段（位置 1）与第 {expectedRightGen} 个片段（位置 2）")
                           && splitMsg.Contains("吸附")
                           && _vm.EditMessageSeverity == EditFeedbackSeverity.Success
                           && _vm.CanUndo && _vm.UndoLabel.Contains("分割第")
                           && !_vm.CanRedo;
            string splitSegmentsSummary = string.Join(" | ", _vm.Segments.Select(s => s.SummaryText));
            int? splitTimelineSegmentCount = Timeline.Segments?.Count;
            // 边界处按 S 被拒绝且不改变片段
            await SeekToAsync(4.0);
            RaiseWindowKey(VirtualKey.S);
            string splitRejectMsg = _vm.EditMessage;
            bool splitRejectOk = _vm.Segments.Count == 3 && splitRejectMsg.Contains("边界重合")
                                 && _vm.EditMessageSeverity == EditFeedbackSeverity.Warning
                                 && SplitSegmentButton.IsEnabled;
            report.AddCheck("光标处分割片段（S）：前半保留原生成序号与选中态，后半取新生成序号紧随其后，后续排列序号顺延；边界拒绝",
                splitOk && splitRejectOk,
                $"分割前 {beforeSplitCount} 段；分割消息=「{splitMsg}」；片段=[{splitSegmentsSummary}]；边界拒绝=「{splitRejectMsg}」；分割={splitOk}，边界拒绝={splitRejectOk}，时间轴={splitTimelineSegmentCount} 段");

            // 恢复一个正常片段（供后续音量 / 外部播放器 / 退出测试观察状态）
            _edit.ClearSegments();
            await AddByKeysAsync(2.0, 6.0);

            // ---------- 13. 监听音量（剪辑台内同一播放条）：M 静音、↑/↓ 步进、滑块、写回 mpv 与 config.json ----------
            double savedVolumeBefore = _vm.VolumePercent;
            bool volumeUiInitial = Math.Abs(VolumeSlider.Value - 100) < 0.01 && VolumeTextBlock.Text == "100%"
                                   && MuteButton.IsChecked != true && !_vm.IsMuted && Math.Abs(savedVolumeBefore - 100) < 0.01;
            RaiseWindowKey(VirtualKey.Down);
            RaiseWindowKey(VirtualKey.Down);
            double stepPercent = _vm.VolumePercent;
            double stepSliderValue = VolumeSlider.Value;
            string stepText = VolumeTextBlock.Text;
            bool TryReadMpvDouble(string prop, out double value)
            {
                value = double.NaN;
                string? text = player.GetPropertyString(prop);
                return !string.IsNullOrEmpty(text)
                       && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            }
            double mv1 = double.NaN;
            double mv2 = double.NaN;
            bool stepOk = Math.Abs(_vm.VolumePercent - 90) < 0.01 && VolumeTextBlock.Text == "90%"
                          && Math.Abs(VolumeSlider.Value - 90) < 0.01
                          && TryReadMpvDouble("volume", out mv1) && Math.Abs(mv1 - 90) < 0.05;
            RaiseWindowKey(VirtualKey.M);
            string muteOn = player.GetPropertyString("mute") ?? "";
            bool muteOk = _vm.IsMuted && MuteButton.IsChecked == true && _vm.IsEffectivelyMuted
                          && (muteOn is "yes" or "true" or "1")
                          && _vm.MuteTooltip.Contains("取消静音");
            string muteOnTooltip = _vm.MuteTooltip;
            // 模拟拖动滑块到 40%（静音保持）
            VolumeSlider.Value = 40;
            bool sliderOk = Math.Abs(_vm.VolumePercent - 40) < 0.01 && VolumeTextBlock.Text == "40%"
                            && MuteButton.IsChecked == true
                            && TryReadMpvDouble("volume", out mv2) && Math.Abs(mv2 - 40) < 0.05
                            && (player.GetPropertyString("mute") ?? "") is "yes" or "true" or "1";
            RaiseWindowKey(VirtualKey.M);
            string muteOff = player.GetPropertyString("mute") ?? "";
            bool unmuteOk = !_vm.IsMuted && MuteButton.IsChecked != true && Math.Abs(_vm.VolumePercent - 40) < 0.01
                            && (muteOff is "no" or "false" or "0");
            await Task.Delay(700); // 固定等待：音量防抖 400ms 后写盘落定
            var cfgSaved = AppConfig.LoadOrCreate(AppPaths.ConfigPath);
            string cfgJson = File.Exists(AppPaths.ConfigPath) ? File.ReadAllText(AppPaths.ConfigPath) : "";
            bool savedOk = cfgSaved.VolumePercent == 40 && !cfgSaved.Muted
                           && cfgJson.Contains("\"volumePercent\": 40") && cfgJson.Contains("\"muted\": false");
            // 恢复默认音量与未静音并等写盘落定，避免污染同根后续运行
            VolumeSlider.Value = 100;
            await Task.Delay(700); // 固定等待：恢复音量后的防抖写盘落定
            var cfgRestored = AppConfig.LoadOrCreate(AppPaths.ConfigPath);
            bool restoredOk = Math.Abs(_vm.VolumePercent - 100) < 0.01 && !_vm.IsMuted
                              && cfgRestored.VolumePercent == 100 && !cfgRestored.Muted && VolumeTextBlock.Text == "100%";
            report.Metrics["volume_step_mpv"] = mv1;
            report.Metrics["volume_slider_mpv"] = mv2;
            report.AddCheck("监听音量（剪辑台播放条）：↑/↓ 步进 5、M 静音/取消静音、滑块拖动均写回 mpv 并保存到 config.json",
                volumeUiInitial && stepOk && muteOk && sliderOk && unmuteOk && savedOk && restoredOk,
                $"初始={volumeUiInitial}；↓×2→{stepPercent:0}%（滑块 {stepSliderValue:0}，mpv volume={mv1:0.##}，文字 {stepText}）={stepOk}；M 静音 mpv mute={muteOn}（提示「{muteOnTooltip}」）={muteOk}；滑块 40%→mpv volume={mv2:0.##} 静音保持={sliderOk}；M 取消静音 mpv mute={muteOff}={unmuteOk}；写盘 volumePercent=40/muted=false={savedOk}；恢复 100/未静音={restoredOk}");

            // ---------- 14. 系统播放器打开原片按钮（测试注入路径，避免触发 Windows 首次运行弹窗） ----------
            // 真实 .mp4 关联由用户手动验证；自动化注入 launcher 后 SystemPlayer.Open 不再调用 ShellExecute。
            string? launchedByButton = null;
            SystemOpenLauncherOverride = p => launchedByButton = p;
            bool sysButtonOk = OpenCurrentInSystemPlayer();
            SystemOpenLauncherOverride = null;
            bool sysPathOk = sysButtonOk && launchedByButton != null && PathEquals(launchedByButton!, videoPath)
                             && _vm.StatusText.Contains("系统默认播放器打开原片")
                             && _vm.EditMessage.Contains("系统默认播放器打开原片");
            report.Metrics["external_player_launched"] = launchedByButton ?? "";
            string sysStatusText = _vm.StatusText;
            string sysEditMessage = _vm.EditMessage;
            report.AddCheck("系统播放器打开原片按钮：路径与反馈（测试注入，不触发 Shell 首次运行弹窗）", sysPathOk,
                $"按钮返回={sysButtonOk}，注入回调收到路径=「{launchedByButton ?? "空"}」，期望=「{videoPath}」，状态栏=「{sysStatusText}」，剪辑台反馈=「{sysEditMessage}」；真实 Shell 关联未由自动化触发");

            // ---------- 15. 退出剪辑台恢复 ----------
            ExitEditMode();
            bool exitOk = !_edit.IsEditing && !_vm.IsEditing && EditPanel.Visibility != Visibility.Visible && Timeline.Height == 40
                          && TimelineZoomBar.Visibility != Visibility.Visible
                          && Math.Abs(Timeline.Zoom - 1.0) < 1e-6 && !Timeline.IsZoomed
                          && !Timeline.HasThumbnailStrip && Timeline.Segments == null
                          && _vm.Segments.Count == 0 && !_vm.HasSegments && _vm.EditButtonLabel == "剪辑"
                          && _vm.Keyframes.Count >= 6 && _vm.HasFile
                          && _keyframeSession is null && !_vm.KeyframesReady && !Timeline.ShowKeyframes
                          && Timeline.Waveform == null && !_waveReady && !_vm.CanUndo && !_vm.CanRedo && _edit.UndoDepth == 0;
            bool exitEditing = _edit.IsEditing;
            bool exitPanelVisible = EditPanel.Visibility == Visibility.Visible;
            bool exitZoomBarVisible = TimelineZoomBar.Visibility == Visibility.Visible;
            double exitTimelineHeight = Timeline.Height;
            double exitZoom = Timeline.Zoom;
            string exitStripState = !Timeline.HasThumbnailStrip ? "清空" : "残留";
            string exitWaveState = Timeline.Waveform == null ? "清空" : "残留";
            int exitSegmentCount = _vm.Segments.Count;
            int exitUndoDepth = _edit.UndoDepth;
            string exitButtonLabel = _vm.EditButtonLabel;
            int exitKeyframeCount = _vm.Keyframes.Count;
            bool exitHasFile = _vm.HasFile;
            bool exitSessionStopped = _keyframeSession is null;
            report.AddCheck("退出剪辑台：面板与缩放行隐藏、时间轴恢复 1×/无片段、片段清空/撤销历史清空、关键帧保留", exitOk,
                $"编辑中={exitEditing}，Panel.Visible={exitPanelVisible}，ZoomBar.Visible={exitZoomBarVisible}，Timeline.Height={exitTimelineHeight}，Zoom={exitZoom:0.0}，缩略图条={exitStripState}，声波={exitWaveState}，片段数={exitSegmentCount}，撤销栈={exitUndoDepth}，按钮={exitButtonLabel}，关键帧数={exitKeyframeCount}，播放器仍有文件={exitHasFile}，关键帧会话已停={exitSessionStopped}");

            // ---------- 16. 应用内播放失败 → 系统默认播放器兜底 ----------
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

            // ---------- 17. 无视频也可进入剪辑台，剪辑内提供打开视频入口 ----------
            bool hadFile = _vm.HasFile;
            _vm.HasFile = false;
            bool emptyEnter = await EnterEditModeAsync();
            bool emptyShellOk = emptyEnter && _editAwaitingVideo && EditPanel.Visibility == Visibility.Visible
                                && EditOpenVideoButton.Visibility == Visibility.Visible && !_edit.IsEditing
                                && _vm.EditSourceText.Contains("尚未打开视频");
            bool waitingForVideo = _editAwaitingVideo;
            bool panelVisible = EditPanel.Visibility == Visibility.Visible;
            bool openButtonVisible = EditOpenVideoButton.Visibility == Visibility.Visible;
            bool sessionNotStarted = !_edit.IsEditing;
            // 空剪辑态拖入视频：修复前 HasFile 在 OpenFileAsync 返回时仍为 false，不会自动进入会话，需退出重进才显示缩略图/关键帧
            await HandleDroppedPathsAsync(new[] { videoPath });
            bool dropSession = await WaitUntilAsync(() => _edit.IsEditing && _vm.IsEditing && _vm.HasFile && !_editAwaitingVideo, 16000, 40);
            bool dropKf = dropSession && await WaitUntilAsync(() => _vm.KeyframesReady, 8000, 20);
            bool dropThumb = dropSession && await WaitUntilAsync(() => Timeline.HasThumbnailStrip, 15000, 50);
            bool dropWave = dropSession && await WaitUntilAsync(() => _waveReady, 15000, 30);
            string dropProgress = _vm.EditKeyframeText;
            var dropDefault = _vm.Segments.Count == 1 ? _vm.Segments[0] : null;
            int dropSegCount = _vm.Segments.Count;
            double dropHeight = Timeline.Height;
            bool dropOk = dropSession && dropKf && dropThumb && dropWave
                          && dropDefault != null && dropDefault.GenerationIndex == 1 && dropDefault.Index == 1
                          && ReferenceEquals(_vm.SelectedSegment, dropDefault)
                          && dropProgress.Contains("关键帧") && dropProgress.Contains("缩略图条") && dropProgress.Contains("声波图")
                          && dropHeight == 96 && EditPanel.Visibility == Visibility.Visible;
            ExitEditMode();
            _vm.HasFile = hadFile;
            report.AddCheck("无视频可直接进入剪辑台并提供「打开视频…」入口；空剪辑态拖入视频后自动进入会话，关键帧/缩略图/声波与进度立即显示",
                emptyShellOk && dropOk,
                $"进入={emptyEnter}，等待视频={waitingForVideo}，面板可见={panelVisible}，入口可见={openButtonVisible}，会话未启动={sessionNotStarted}；拖入后：会话={dropSession}，关键帧就绪={dropKf}，缩略图={dropThumb}，声波={dropWave}，进度=「{dropProgress}」，片段数={dropSegCount}，高度={dropHeight}，默认片段={dropOk}");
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
            AddMpvErrorCheck(report);
            report.Passed = report.Errors.Count == 0 && report.Checks.Count > 0 && report.Checks.All(c => c.Passed);
            WriteSelfTestReport(report, reportPath);
            exitCode = report.Passed ? 0 : 1;
        }

        ShutdownSelfTest(exitCode == 0);
    }
}
