using System.Diagnostics;
using System.Globalization;
using ClipVault.Media;
using ClipVault.Playback;
using ClipVault.Verification;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ClipVault.Win;

/// <summary>播放器相关窗口壳自测：M0 默认、代理失败回退、片尾与重播（与 Avalonia 版同名检查项一一对应）。</summary>
public sealed partial class MainWindow
{
    private async Task RunSelfTestAsync(string videoPath, string reportPath)
    {
        var report = NewSelfTestReport(videoPath, "playback");
        int proxyHeight = _selfTestProxyHeight is 480 or 720 or 1080 ? _selfTestProxyHeight : 720;
        report.Metrics["requested_proxy_height"] = proxyHeight;
        var total = Stopwatch.StartNew();
        int exitCode = 1;
        try
        {
            var player = await InitSelfTestPlayerAsync(report, "初始化失败，详见 data/clipvault.log 与状态栏");
            MediaInfo? preInfo = null;
            if (_tools.FfprobePath.Length > 0)
            {
                try
                {
                    preInfo = await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath);
                }
                catch
                {
                    /* 探测失败留给后续步骤报告 */
                }
            }
            string preFp = Fingerprint.ComputeQuick(videoPath);
            int preHeight = Math.Min(proxyHeight, preInfo?.Video?.Height ?? proxyHeight);
            if ((preHeight & 1) != 0) preHeight -= 1;
            string staleProxy = ProxyService.ProxyPath(preFp, preHeight);
            try
            {
                if (File.Exists(staleProxy)) File.Delete(staleProxy);
            }
            catch (Exception ex)
            {
                DiagLog.Write("selftest: failed to delete stale proxy: " + ex.Message);
            }

            long seqBeforeOpen = _source.FileLoadedSeq;
            var swOpen = Stopwatch.StartNew();
            await _videoOpener.OpenFileAsync(videoPath);
            bool loaded = await WaitForFileLoadedAsync(seqBeforeOpen, 15000);
            var (loadedDuration, loadedMediaSummary) = (_source.Duration, MediaProbe.BuildSummary(_mediaInfo));
            report.AddCheck(
                "原片加载",
                loaded,
                $"加载耗时 {swOpen.ElapsedMilliseconds} ms；时长 {loadedDuration:0.000}s；{loadedMediaSummary}");
            if (!loaded) throw new InvalidOperationException("原片加载超时");
            await WaitUntilAsync(() => player.HwdecCurrent.Length > 0 && player.VideoWidth > 0, 3000);
            await WaitUntilAsync(() => !player.IsPaused && player.Position > 0.05, 3000, 25);

            var focusedAfterOpen = Root.XamlRoot is null ? null : FocusManager.GetFocusedElement(Root.XamlRoot);
            string focusAfterOpenName = focusedAfterOpen is Microsoft.UI.Xaml.FrameworkElement fe
                ? fe.Name
                : focusedAfterOpen?.GetType().Name ?? "(none)";
            bool timelineFocused = ReferenceEquals(focusedAfterOpen, Timeline);
            bool openButtonPassive = LibraryView.OpenVideoButtonPassive;
            SetMetrics(report, ("focus_after_open", focusAfterOpenName), ("open_button_allow_focus_on_interaction", !openButtonPassive));
            report.AddCheck(
                "打开后焦点落在时间轴而非媒体库「打开视频」按钮",
                timelineFocused && openButtonPassive,
                $"打开后焦点={focusAfterOpenName}（期望 Timeline）；" +
                $"LibraryView.OpenVideoButton.AllowFocusOnInteraction={!openButtonPassive}（期望 False，点击不抢焦点）");

            var (playbackKeyframeSession, playbackKeyframeCount, playbackKeyframesReady) = (
                _keyframeSession is not null,
                _vm.Keyframes.Count,
                _vm.KeyframesReady);
            bool noKeyframesInPlayback = !playbackKeyframeSession && playbackKeyframeCount == 0 && !playbackKeyframesReady;
            report.AddCheck(
                "播放态不解析关键帧（仅剪辑台解析）",
                noKeyframesInPlayback,
                $"keyframeSession={(playbackKeyframeSession ? "存在" : "无")}，Keyframes={playbackKeyframeCount}，" +
                $"KeyframesReady={playbackKeyframesReady}（期望均无/0/False）");

            double p1 = player.Position;
            await Task.Delay(1000); // 固定等待：测 1s 内播放位置推进量
            double p2 = player.Position;
            bool advancePaused = player.IsPaused;
            report.Metrics["source_advance_1s"] = Math.Round(p2 - p1, 3);
            report.AddCheck("原片播放推进", p2 > p1 + 0.35 && !advancePaused, $"1s 内 {p1:0.00}s → {p2:0.00}s，pause={advancePaused}");

            int rw = (int)player.VideoWidth;
            int rh = (int)player.VideoHeight;
            string hw = player.HwdecCurrent;
            bool hwOk = IsHardwareHwdec(hw);
            string hwLog = player.GetRecentLogs(500).FirstOrDefault(l => l.Contains("hardware decoding", StringComparison.OrdinalIgnoreCase)) ?? "";
            SetMetrics(report, ("source_hwdec_current", hw), ("source_video_codec", player.VideoCodec), ("source_render_size", $"{rw}x{rh}"),
                ("source_pixel_format", _mediaInfo?.Video?.PixelFormat ?? ""),
                ("source_fps", _mediaInfo?.Video != null ? Math.Round(_mediaInfo.Video.Fps, 3) : 0),
                ("source_bitrate_bps", _mediaInfo?.BitRate ?? 0), ("source_size_bytes", _mediaInfo?.Size ?? 0),
                ("source_drop_frames", player.GetPropertyString("drop-frame-count") ?? player.GetPropertyString("vo-drop-frame-count")
                    ?? player.GetPropertyString("decoder-frame-drop-count") ?? "n/a"));
            int containerWidth = _mediaInfo?.Video?.Width ?? 0;
            int containerHeight = _mediaInfo?.Video?.Height ?? 0;
            string containerCodec = _mediaInfo?.Video?.CodecDisplay ?? "";
            report.AddCheck("4K 原片渲染尺寸", rw >= 3840 && rh >= 2160, $"mpv 渲染 {rw}×{rh}（容器 {containerWidth}×{containerHeight}，{containerCodec}）");
            report.AddCheck("4K 硬件解码", hwOk, $"hwdec-current={hw}；{hwLog}");

            bool noAutoProxy = !_source.HasActiveProxyJob && !File.Exists(staleProxy) && !_source.IsCurrentProxy
                && _vm.SelectedQuality?.Key == "source";
            SetMetrics(report, ("default_quality_key", _vm.SelectedQuality?.Key ?? ""), ("auto_proxy_started", _source.HasActiveProxyJob));
            var (defaultQualityLabel, defaultSourceLabel, defaultProxyJobActive) = (
                _vm.SelectedQuality?.Label,
                _source.CurrentSourceLabel,
                _source.HasActiveProxyJob);
            report.AddCheck(
                "默认原片播放，不自动生成代理",
                noAutoProxy,
                $"档位={defaultQualityLabel}，播放源={defaultSourceLabel}，代理任务={(defaultProxyJobActive ? "存在" : "无")}，" +
                $"{proxyHeight}p 代理文件={(File.Exists(staleProxy) ? "已存在" : "未生成")}");

            var swToggle = Stopwatch.StartNew();
            string labelBeforeSpace = _vm.PlayPauseLabel;
            bool labelPlayingOk = !player.IsPaused && !_vm.IsPaused && labelBeforeSpace == "暂停";
            QualityBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            await WaitUntilAsync(() => Root.XamlRoot is not null && ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), QualityBox), 1000);
            bool comboFocused = Root.XamlRoot is not null && ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), QualityBox);
            string focusName = comboFocused ? "QualityBox" : "(none)";
            RaiseWindowKey(VirtualKey.Space);
            bool spacePausedOk = await WaitUntilAsync(() => player.IsPaused && _vm.IsPaused && _vm.PlayPauseLabel == "播放", 2500);
            long spacePauseMs = swToggle.ElapsedMilliseconds;
            double pausedPos = player.Position;
            await Task.Delay(250); // 固定等待：暂停后 250ms 内位置不得推进
            bool stayedPaused = Math.Abs(player.Position - pausedPos) <= 0.2;
            SetMetrics(report, ("play_pause_label_before_space", labelBeforeSpace), ("keyboard_test_focus", focusName), ("space_pause_ms", spacePauseMs));
            var (spacePausedPlayer, spacePausedVm, spacePauseText) = (player.IsPaused, _vm.IsPaused, _vm.PlayPauseLabel);
            report.AddCheck(
                "空格暂停与按钮文案同步（焦点在画质下拉时仍生效）",
                labelPlayingOk && spacePausedOk && stayedPaused,
                $"播放中文案={labelBeforeSpace}（期望 暂停），焦点={focusName}（期望 QualityBox，即画质下拉持有焦点）；" +
                $"按空格后 pause={spacePausedPlayer}，vm.IsPaused={spacePausedVm}，文案={spacePauseText}（期望 播放），" +
                $"位置 {pausedPos:0.00}s 保持不推进={stayedPaused}，耗时 {spacePauseMs} ms，焦点确为下拉={comboFocused}");
            if (!spacePausedOk)
            {
                player.SetPaused(true);
                await WaitUntilAsync(() => player.IsPaused, 2000);
            }

            double seekBase = player.Position;
            double rightTarget = Math.Min(seekBase + 5.0, _source.Duration - 0.05);
            RaiseWindowKey(VirtualKey.Right);
            bool rightKeyOk = await WaitSeekSettledAsync(rightTarget, 0.45, 3000);
            var (rightLanded, pausedAfterRight) = (player.Position, player.IsPaused);
            RaiseWindowKey(VirtualKey.Left);
            bool leftKeyOk = await WaitSeekSettledAsync(seekBase, 0.45, 3000);
            var (leftLanded, pausedAfterLeft) = (player.Position, player.IsPaused);
            SetMetrics(report, ("keyboard_seek_base_s", Math.Round(seekBase, 3)), ("keyboard_seek_right_target_s", Math.Round(rightTarget, 3)),
                ("keyboard_seek_right_landed_s", Math.Round(rightLanded, 3)), ("keyboard_seek_left_landed_s", Math.Round(leftLanded, 3)));
            report.AddCheck(
                "←/→ 快捷键相对 seek ±5s",
                rightKeyOk && leftKeyOk && pausedAfterRight && player.IsPaused,
                $"暂停于 {seekBase:0.000}s；→ 目标 {rightTarget:0.000}s 落点 {rightLanded:0.000}s（暂停={pausedAfterRight}）；" +
                $"← 目标 {seekBase:0.000}s 落点 {leftLanded:0.000}s（暂停={pausedAfterLeft}）");

            var swResume = Stopwatch.StartNew();
            RaiseWindowKey(VirtualKey.Space);
            bool spaceResumeOk = await WaitUntilAsync(
                () => !player.IsPaused && !_vm.IsPaused && _vm.PlayPauseLabel == "暂停" && player.Position > leftLanded + 0.15,
                3500);
            long spaceResumeMs = swResume.ElapsedMilliseconds;
            report.Metrics["space_resume_ms"] = spaceResumeMs;
            var (resumedPlayerPaused, resumedVmPaused, resumedPlayPauseLabel, resumedPosition) = (
                player.IsPaused,
                _vm.IsPaused,
                _vm.PlayPauseLabel,
                player.Position);
            report.AddCheck(
                "空格恢复播放与按钮文案同步",
                spaceResumeOk,
                $"按空格后 pause={resumedPlayerPaused}，vm.IsPaused={resumedVmPaused}，文案={resumedPlayPauseLabel}（期望 暂停），" +
                $"位置 {leftLanded:0.000}s → {resumedPosition:0.000}s，耗时 {spaceResumeMs} ms");

            bool volumeUiInitial = Math.Abs(VolumeSlider.Value - 100) < 0.01 && VolumeTextBlock.Text == "100%" && MuteButton.IsChecked != true
                && !_vm.IsMuted && Math.Abs(_vm.VolumePercent - 100) < 0.01;
            RaiseWindowKey(VirtualKey.Down);
            double stepVolume = _vm.VolumePercent;
            double stepSlider = VolumeSlider.Value;
            string stepVolumeText = VolumeTextBlock.Text;
            string mpvVol = player.GetPropertyString("volume") ?? "";
            bool volStepOk = Math.Abs(_vm.VolumePercent - 95) < 0.01 && VolumeTextBlock.Text == "95%" && Math.Abs(VolumeSlider.Value - 95) < 0.01
                             && double.TryParse(mpvVol, NumberStyles.Float, CultureInfo.InvariantCulture, out double volNum) && Math.Abs(volNum - 95) < 0.05;
            RaiseWindowKey(VirtualKey.M);
            string muteOn = player.GetPropertyString("mute") ?? "";
            bool volMuteOk = _vm.IsMuted && MuteButton.IsChecked == true && (muteOn is "yes" or "true" or "1");
            RaiseWindowKey(VirtualKey.M);
            RaiseWindowKey(VirtualKey.Up);
            await Task.Delay(700); // 固定等待：音量防抖 400ms 后写盘落定
            var cfgVol = new ClipVault.Config.SettingsModule(AppServices.Layout.ConfigPath).Current;
            string cfgVolJson = File.Exists(AppServices.Layout.ConfigPath) ? File.ReadAllText(AppServices.Layout.ConfigPath) : "";
            bool volRestoredOk = !_vm.IsMuted && Math.Abs(_vm.VolumePercent - 100) < 0.01 && MuteButton.IsChecked != true && VolumeTextBlock.Text == "100%"
                && (player.GetPropertyString("mute") ?? "") is "no" or "false" or "0" && cfgVol.VolumePercent == 100 && !cfgVol.Muted
                && cfgVolJson.Contains("\"volumePercent\": 100") && cfgVolJson.Contains("\"muted\": false");
            report.AddCheck(
                "监听音量（播放态）：↑/↓ 步进并写回 mpv、M 静音/取消、保存到 config.json",
                volumeUiInitial && volStepOk && volMuteOk && volRestoredOk,
                $"初始={volumeUiInitial}；↓→{stepVolume:0}%（滑块 {stepSlider:0}，mpv volume=「{mpvVol}」，文字 {stepVolumeText}）={volStepOk}；" +
                $"M→mpv mute=「{muteOn}」={volMuteOk}；恢复 100/未静音并写盘={volRestoredOk}");

            player.SetPaused(true);
            bool pausedOk = await WaitUntilAsync(() => player.IsPaused, 2000);
            const double seekTarget = 5.0;
            var swSeek = Stopwatch.StartNew();
            player.SeekExact(seekTarget);
            bool seekOk = await WaitSeekSettledAsync(seekTarget, 0.35, 6000);
            long seekMs = swSeek.ElapsedMilliseconds;
            var (seekPos, exactSeekPaused) = (player.Position, player.IsPaused);
            SetMetrics(report, ("exact_seek_ms", seekMs), ("exact_seek_landed_s", Math.Round(seekPos, 3)));
            report.AddCheck(
                "暂停态精确 seek",
                pausedOk && seekOk && exactSeekPaused,
                $"目标 {seekTarget:0.000}s，落点 {seekPos:0.000}s，延迟 {seekMs} ms，暂停={exactSeekPaused}");

            player.SeekExact(1.0);
            await WaitSeekSettledAsync(1.0, 0.3, 5000);
            await WaitUntilAsync(() => player.IsPaused, 1000);
            const double clickTarget = 2.5;
            var swClick = Stopwatch.StartNew();
            SimulateTimelineClick(clickTarget);
            bool clickOk = await WaitUntilAsync(() => !player.IsPaused && player.Position > clickTarget + 0.15, 5000);
            long clickMs = swClick.ElapsedMilliseconds;
            var (clickPos, clickPaused) = (player.Position, player.IsPaused);
            report.Metrics["click_to_play_ms"] = clickMs;
            report.AddCheck("单击时间轴：精确 seek 并开始播放", clickOk, $"暂停状态单击 {clickTarget:0.0}s → pause={clickPaused}，位置 {clickPos:0.000}s，开始播放耗时 {clickMs} ms");

            var kfs = await KeyframeService.GetKeyframesAsync(_tools.FfprobePath, videoPath);
            double dur = _source.Duration;
            double kfBack = kfs.Count >= 4 ? kfs[2] : Math.Max(0, dur * 0.35);
            double kfForward = kfs.Count >= 4 ? kfs[3] : Math.Max(kfBack + 1, dur * 0.55);
            double scrubStart = Math.Min(kfBack + 1.0, dur - 0.5);
            double scrubBackTarget = Math.Min(kfBack + 1.0, dur - 0.3);
            double scrubForwardTarget = Math.Min(kfForward + 1.0, dur - 0.2);
            double scrubRelease = Math.Min(kfForward + 0.5, dur - 0.1);
            _playerController.HandleScrubStarted(scrubStart);
            await WaitSeekSettledAsync(scrubStart, 0.45, 2500);
            var swPrev1 = Stopwatch.StartNew();
            _playerController.HandleScrubPreview(scrubForwardTarget);
            bool preview1Ok = await WaitUntilAsync(() => player.Position >= kfForward - 0.15 && player.Position <= kfForward + 1.2, 700, 20);
            double previewPos1 = player.Position;
            long preview1Ms = swPrev1.ElapsedMilliseconds;
            _playerController.HandleScrubPreview(scrubBackTarget);
            bool preview2Ok = await WaitUntilAsync(() => player.Position >= kfBack - 0.05 && player.Position <= kfBack + 0.9, 1000, 20);
            double previewPos2 = player.Position;
            var swScrub = Stopwatch.StartNew();
            _playerController.HandleScrubCompleted(scrubRelease);
            bool scrubOk = await WaitSeekSettledAsync(scrubRelease, 0.45, 6000);
            long scrubMs = swScrub.ElapsedMilliseconds;
            double scrubLanded = player.Position;
            SetMetrics(report, ("scrub_keyframes", string.Join(",", kfs.Take(8).Select(k => k.ToString("0.###", CultureInfo.InvariantCulture)))),
                ("scrub_start_s", Math.Round(scrubStart, 3)), ("scrub_preview_forward_target_s", Math.Round(scrubForwardTarget, 3)),
                ("scrub_preview_forward_landed_s", Math.Round(previewPos1, 3)), ("scrub_preview_forward_ms", preview1Ms),
                ("scrub_preview_back_target_s", Math.Round(scrubBackTarget, 3)), ("scrub_preview_back_landed_s", Math.Round(previewPos2, 3)),
                ("scrub_release_target_s", Math.Round(scrubRelease, 3)), ("scrub_release_to_exact_ms", scrubMs));
            report.AddCheck(
                "拖拽 scrub：关键帧预览 seek 生效",
                preview1Ok && preview2Ok,
                $"预览 {scrubForwardTarget:0.0}s → 落点 {previewPos1:0.000}s（最近关键帧 {kfForward:0.0}s，{preview1Ms} ms）；" +
                $"回退预览 {scrubBackTarget:0.0}s → 落点 {previewPos2:0.000}s（最近关键帧 {kfBack:0.0}s）");
            report.AddCheck("拖拽 scrub：松手精确 seek", scrubOk, $"松手目标 {scrubRelease:0.000}s，落点 {scrubLanded:0.000}s，精确落点耗时 {scrubMs} ms");

            player.SetPaused(true);
            await WaitUntilAsync(() => player.IsPaused, 1500);
            player.SeekExact(3.0);
            await WaitSeekSettledAsync(3.0, 0.35, 5000);
            await WaitUntilAsync(() => player.IsPaused, 1000);
            _playerController.ApplyPlaybackUi(true, _player?.EofReached ?? false);
            double beforeProxyPos = player.Position;
            int eh = _source.EffectiveProxyHeight(proxyHeight);
            string expectedProxy = _source.ProxyPathFor(eh);
            long seqBeforeProxy = _source.FileLoadedSeq;
            _ = SelectQualityInCombo($"{proxyHeight}p");
            var swProxyWait = Stopwatch.StartNew();
            bool proxyLoaded = false, proxyFailed = false;
            while (swProxyWait.ElapsedMilliseconds < 240000 && !_closing)
            {
                if (_source.FileLoadedSeq > seqBeforeProxy && PathEquals(_source.LastLoadedPath, expectedProxy))
                {
                    proxyLoaded = true;
                    break;
                }
                if (_vm.SelectedQuality?.Key == "source")
                {
                    proxyFailed = true;
                    break;
                }
                await Task.Delay(50); // 固定等待：轮询代理就绪的间隔
            }
            long proxyWaitMs = swProxyWait.ElapsedMilliseconds;
            SetMetrics(report, ("proxy_switch_wait_ms", proxyWaitMs), ("proxy_gen_ms", _source.LastProxyGenMs));
            string proxyCheckName = $"切到 {proxyHeight}p 代理：按需生成并保持播放位置与暂停状态";
            if (proxyLoaded)
            {
                bool settled = await WaitSeekSettledAsync(beforeProxyPos, 0.5, 5000);
                bool pauseRestored = await WaitUntilAsync(() => player.IsPaused, 1500);
                var (afterPos, proxySwitchPaused, proxyGenElapsedMs) = (player.Position, player.IsPaused, _source.LastProxyGenMs);
                SetMetrics(report, ("proxy_switch_pos_before_s", Math.Round(beforeProxyPos, 3)), ("proxy_switch_pos_after_s", Math.Round(afterPos, 3)));
                report.AddCheck(
                    proxyCheckName,
                    settled && pauseRestored && Math.Abs(afterPos - beforeProxyPos) <= 0.5,
                    $"选择 {proxyHeight}p（经 ComboBox）→ 生成并切换总耗时 {proxyWaitMs} ms（代理生成 {(proxyGenElapsedMs >= 0 ? proxyGenElapsedMs + " ms" : "缓存")}）；" +
                    $"切换前 {beforeProxyPos:0.000}s（暂停）→ 切换后 {afterPos:0.000}s（pause={proxySwitchPaused}）");
            }
            else
            {
                string proxyFailureStatus = _vm.StatusText;
                report.AddCheck(proxyCheckName, false, proxyFailed ? $"代理生成失败并回退原片：{proxyFailureStatus}" : "等待代理切换超时");
            }

            MediaInfo? proxyInfo = null;
            long proxySize = 0;
            if (File.Exists(expectedProxy))
            {
                proxySize = new FileInfo(expectedProxy).Length;
                try
                {
                    proxyInfo = await MediaProbe.ProbeAsync(_tools.FfprobePath, expectedProxy);
                }
                catch (Exception ex)
                {
                    report.Errors.Add("代理探测失败：" + ex.Message);
                }
            }
            SetMetrics(report, ("effective_proxy_height", eh), ("proxy_path", expectedProxy), ("proxy_size_bytes", proxySize),
                ("proxy_height", proxyInfo?.Video?.Height ?? 0), ("proxy_width", proxyInfo?.Video?.Width ?? 0), ("proxy_codec", proxyInfo?.Video?.Codec ?? ""),
                ("proxy_source.Duration_s", proxyInfo != null ? Math.Round(proxyInfo.Duration, 3) : 0),
                ("proxy_hwdec_current", player.HwdecCurrent), ("proxy_video_codec", player.VideoCodec));
            bool proxyFileOk = proxyInfo?.Video is { } pv && pv.Height == eh && pv.Codec == "h264";
            long proxyFileGenMs = _source.LastProxyGenMs;
            double? sourceMediaDuration = _mediaInfo?.Duration;
            double proxyDurationDelta = proxyInfo != null && _mediaInfo != null ? Math.Abs(proxyInfo.Duration - _mediaInfo.Duration) : -1;
            report.AddCheck(
                $"{proxyHeight}p 代理文件（H.264 High {eh}）",
                proxyFileOk,
                $"高度 {proxyInfo?.Video?.Height}，编码 {proxyInfo?.Video?.Codec}，大小 {MediaProbe.FormatSize(proxySize)}，" +
                $"生成耗时 {(proxyFileGenMs >= 0 ? proxyFileGenMs + " ms" : "缓存命中")}");
            report.AddCheck(
                "代理与原片时长对齐",
                proxyInfo != null && _mediaInfo != null && Math.Abs(proxyInfo.Duration - _mediaInfo.Duration) <= 0.35,
                $"原片 {sourceMediaDuration:0.000}s，代理 {proxyInfo?.Duration:0.000}s，差值 {proxyDurationDelta:0.000}s");

            if (proxyLoaded)
            {
                player.SetPaused(false);
                await WaitUntilAsync(() => !player.IsPaused, 1500);
                await Task.Delay(350); // 固定等待：恢复播放后等位置开始推进再取起点
                double q1 = player.Position;
                await Task.Delay(900); // 固定等待：测 0.9s 内代理播放位置推进量
                double q2 = player.Position;
                var (proxyPlaybackHwdec, proxyRenderWidth, proxyRenderHeight, proxyPlaybackCodec) = (
                    player.HwdecCurrent,
                    player.VideoWidth,
                    player.VideoHeight,
                    player.VideoCodec);
                report.AddCheck(
                    "代理播放推进",
                    q2 > q1 + 0.3,
                    $"1s 内 {q1:0.00}s → {q2:0.00}s，hwdec-current={proxyPlaybackHwdec}，" +
                    $"渲染 {proxyRenderWidth}×{proxyRenderHeight}，codec={proxyPlaybackCodec}");
            }

            double beforeBack = player.Position;
            bool wasPaused = player.IsPaused;
            long seqBeforeBack = _source.FileLoadedSeq;
            _ = SelectQualityInCombo("source");
            bool backLoaded = await WaitForFileLoadedAsync(seqBeforeBack, 10000, _source.OriginalPath);
            if (backLoaded)
            {
                await WaitUntilAsync(() => Math.Abs(player.Position - beforeBack) <= 1.2, 3000);
                var (posBack, pausedBack) = (player.Position, player.IsPaused);
                double r1 = player.Position;
                bool backAdvancing = await WaitUntilAsync(() => player.Position > r1 + 0.2, 3000, 25);
                double r2 = player.Position;
                await WaitUntilAsync(() => player.HwdecCurrent.Length > 0 && player.VideoWidth > 0, 1500);
                string hwBack = player.HwdecCurrent;
                SetMetrics(report, ("back_pos_before_s", Math.Round(beforeBack, 3)), ("back_pos_after_s", Math.Round(posBack, 3)),
                    ("back_hwdec_current", hwBack), ("back_video_codec", player.VideoCodec), ("back_render_size", $"{player.VideoWidth}x{player.VideoHeight}"));
                report.AddCheck(
                    "播放中切回原片：保持位置与播放状态",
                    !wasPaused && !pausedBack && Math.Abs(posBack - beforeBack) <= 1.2 && backAdvancing,
                    $"切换前 {beforeBack:0.000}s（播放中）→ 切换后 {posBack:0.000}s（pause={pausedBack}），" +
                    $"随后推进 {r1:0.00}s → {r2:0.00}s");
                bool hwBackOk = IsHardwareHwdec(hwBack);
                var (backRenderWidth, backRenderHeight, backCodec) = (player.VideoWidth, player.VideoHeight, player.VideoCodec);
                report.AddCheck("切回原片后恢复硬解", hwBackOk, $"hwdec-current={hwBack}，渲染 {backRenderWidth}×{backRenderHeight}，codec={backCodec}");
            }
            else
            {
                report.AddCheck("播放中切回原片：保持位置与播放状态", false, "切回原片加载超时");
            }
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("自测流程未中断", false, ex.Message);
            DiagLog.Write("selftest exception: " + ex);
        }
        finally
        {
            FinishSelfTestReport(report, reportPath, total);
            exitCode = report.Passed ? 0 : 1;
        }
        ShutdownSelfTest(exitCode == 0);
    }

    private async Task RunProxyFailureSelfTestAsync(string videoPath, string reportPath)
    {
        var report = NewSelfTestReport(videoPath, "proxy-failure");
        int proxyHeight = _selfTestProxyHeight is 480 or 720 or 1080 ? _selfTestProxyHeight : 720;
        report.Metrics["requested_proxy_height"] = proxyHeight;
        var total = Stopwatch.StartNew();
        int exitCode = 1;
        try
        {
            var player = await InitSelfTestPlayerAsync(report, "初始化失败，详见 data/clipvault.log 与状态栏");
            MediaInfo? preInfo = null;
            if (_tools.FfprobePath.Length > 0)
            {
                try
                {
                    preInfo = await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath);
                }
                catch
                {
                    /* 探测失败留给后续步骤报告 */
                }
            }
            int eh = Math.Min(proxyHeight, preInfo?.Video?.Height ?? proxyHeight);
            if ((eh & 1) != 0) eh -= 1;
            string expectedProxy = ProxyService.ProxyPath(Fingerprint.ComputeQuick(videoPath), eh);
            try
            {
                if (File.Exists(expectedProxy)) File.Delete(expectedProxy);
            }
            catch (Exception ex)
            {
                DiagLog.Write("selftest(proxy-failure): failed to delete stale proxy: " + ex.Message);
            }
            SetMetrics(report, ("effective_proxy_height", eh), ("expected_proxy_path", expectedProxy));
            long seqBeforeOpen = _source.FileLoadedSeq;
            var swOpen = Stopwatch.StartNew();
            await _videoOpener.OpenFileAsync(videoPath);
            bool loaded = await WaitForFileLoadedAsync(seqBeforeOpen, 15000);
            var (loadedDuration, mediaSummary) = (_source.Duration, MediaProbe.BuildSummary(_mediaInfo));
            report.AddCheck(
                "原片加载",
                loaded,
                $"加载耗时 {swOpen.ElapsedMilliseconds} ms；时长 {loadedDuration:0.000}s；{mediaSummary}");
            if (!loaded) throw new InvalidOperationException("原片加载超时");
            await WaitUntilAsync(() => player.HwdecCurrent.Length > 0 && player.VideoWidth > 0, 3000);
            double p1 = player.Position;
            bool playingBefore = await WaitUntilAsync(() => !player.IsPaused && player.Position > p1 + 0.2, 3000, 25);
            var (p2, beforeSwitchPaused, beforeSwitchLabel) = (player.Position, player.IsPaused, _vm.PlayPauseLabel);
            report.AddCheck("切换前原片正常播放", playingBefore, $"{p1:0.00}s → {p2:0.00}s，pause={beforeSwitchPaused}，label={beforeSwitchLabel}");

            _proxyService = new ProxyService(Path.Combine(Path.GetTempPath(), $"clipvault-missing-ffmpeg-{Guid.NewGuid():N}.exe"));
            long seqBeforeSelect = _source.FileLoadedSeq;
            double posBeforeSelect = player.Position;
            var swFallback = Stopwatch.StartNew();
            _ = SelectQualityInCombo($"{proxyHeight}p");
            bool fellBack = await WaitUntilAsync(
                () => _vm.SelectedQuality?.Key == "source" && _vm.ProxyStatusText.Contains("回退原片", StringComparison.Ordinal)
                    && SelectedQualityComboKey() == "source",
                20000,
                30);
            long fallbackMs = swFallback.ElapsedMilliseconds;
            await Task.Delay(150); // 固定等待：回退后的状态栏文本落定再取样
            bool statusProxyOk = _vm.ProxyStatusText == "代理生成失败，已回退原片";
            bool statusTextOk = _vm.StatusText.StartsWith("代理生成失败：", StringComparison.Ordinal);
            bool stillOriginal = !_source.IsCurrentProxy && _source.CurrentSourceLabel == "原片" && _source.FileLoadedSeq == seqBeforeSelect
                && PathEquals(_source.LastLoadedPath, Path.GetFullPath(videoPath));
            bool proxyAbsent = !ProxyService.IsUsableFile(expectedProxy) && !File.Exists(expectedProxy);
            SetMetrics(report, ("fallback_ms", fallbackMs), ("fallback_proxy_status", _vm.ProxyStatusText), ("fallback_status_text", _vm.StatusText),
                ("fallback_proxy_exists", File.Exists(expectedProxy)));
            var (fallbackQualityLabel, fallbackComboKey, fallbackProxyStatus, fallbackStatus, fallbackSourceLabel, fallbackSourceSeqUnchanged,
                fallbackProxyFileState) = (
                _vm.SelectedQuality?.Label,
                SelectedQualityComboKey(),
                _vm.ProxyStatusText,
                _vm.StatusText,
                _source.CurrentSourceLabel,
                _source.FileLoadedSeq == seqBeforeSelect,
                File.Exists(expectedProxy) ? "存在" : "未生成");
            report.AddCheck(
                "代理生成失败自动回退原片",
                fellBack && statusProxyOk && statusTextOk && stillOriginal && proxyAbsent,
                $"选择 {proxyHeight}p（经 ComboBox，ffmpeg 指向不存在的路径）→ {fallbackMs} ms 后回退；" +
                $"档位={fallbackQualityLabel}，下拉选中={fallbackComboKey}，代理状态=\"{fallbackProxyStatus}\"，状态栏=\"{fallbackStatus}\"，" +
                $"播放源={fallbackSourceLabel}，播放源文件未变={fallbackSourceSeqUnchanged}，代理文件={fallbackProxyFileState}");

            double r1 = player.Position;
            bool stillPlaying = await WaitUntilAsync(() => !player.IsPaused && player.Position > r1 + 0.2, 3000, 25);
            var (r2, hw, fallbackPaused, fallbackRenderWidth, fallbackRenderHeight, fallbackLabel) = (
                player.Position,
                player.HwdecCurrent,
                player.IsPaused,
                player.VideoWidth,
                player.VideoHeight,
                _vm.PlayPauseLabel);
            SetMetrics(report, ("fallback_pos_before_s", Math.Round(posBeforeSelect, 3)), ("fallback_pos_after_s", Math.Round(r2, 3)),
                ("fallback_hwdec_current", hw));
            report.AddCheck(
                "回退后原片继续播放且保持硬解",
                stillPlaying && IsHardwareHwdec(hw) && player.VideoWidth >= 3840 && player.VideoHeight >= 2160,
                $"位置 {r1:0.00}s → {r2:0.00}s，pause={fallbackPaused}，渲染 {fallbackRenderWidth}×{fallbackRenderHeight}，" +
                $"hwdec-current={hw}，label={fallbackLabel}");
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("回退自测流程未中断", false, ex.Message);
            DiagLog.Write("selftest(proxy-failure) exception: " + ex);
        }
        finally
        {
            FinishSelfTestReport(report, reportPath, total);
            exitCode = report.Passed ? 0 : 1;
        }
        ShutdownSelfTest(exitCode == 0);
    }

    private async Task RunEofSelfTestAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = NewSelfTestReport(videoPath, "eof-replay");
        var total = Stopwatch.StartNew();
        int exitCode = 1;
        try
        {
            var player = await InitSelfTestPlayerAsync(report, "初始化失败");
            long seqBeforeOpen = _source.FileLoadedSeq;
            var swOpen = Stopwatch.StartNew();
            await _videoOpener.OpenFileAsync(videoPath);
            bool loaded = await WaitForFileLoadedAsync(seqBeforeOpen, 15000, videoPath);
            if (loaded) await WaitUntilAsync(() => player.HwdecCurrent.Length > 0 && player.VideoWidth > 0, 4000);
            var (loadedDuration, mediaSummary) = (_source.Duration, MediaProbe.BuildSummary(_mediaInfo));
            report.AddCheck(
                "原片加载",
                loaded,
                $"加载耗时 {swOpen.ElapsedMilliseconds} ms；时长 {loadedDuration:0.000}s；{mediaSummary}");
            if (!loaded) throw new InvalidOperationException("原片加载超时");
            double dur = _source.Duration;
            if (dur <= 1.0) throw new InvalidOperationException($"视频过短（{dur:0.000}s），无法测试片尾重播");

            player.SetPaused(false);
            _playerController.ApplyPlaybackUi(false, false);
            double seekAt = Math.Max(0, dur - 0.65);
            var swEof = Stopwatch.StartNew();
            player.SeekExact(seekAt);
            bool endedUiOk = await WaitUntilAsync(
                () => player.EofReached && player.IsPaused && _vm.IsEnded && _vm.PlayPauseLabel == "重播"
                    && Math.Abs(_vm.PositionSeconds - dur) <= 0.03 && _vm.PlaybackBadge.Contains("已播放完毕"),
                6000,
                25);
            long eofMs = swEof.ElapsedMilliseconds;
            var (labelAtEof, badgeAtEof, posAtEof) = (_vm.PlayPauseLabel, _vm.PlaybackBadge, _vm.PositionSeconds);
            var (playerEofAtEnd, playerPausedAtEnd, vmEndedAtEnd) = (player.EofReached, player.IsPaused, _vm.IsEnded);
            SetMetrics(report, ("eof_reached_ms", eofMs), ("eof_label", labelAtEof), ("eof_badge", badgeAtEof),
                ("eof_display_position_s", Math.Round(posAtEof, 3)));
            report.AddCheck(
                "播放到片尾：停在末帧并显示「重播 / 已播放完毕」",
                endedUiOk,
                $"seek {seekAt:0.000}s 后 {eofMs} ms 到片尾；eof={playerEofAtEnd}，mpv pause={playerPausedAtEnd}，vm.IsEnded={vmEndedAtEnd}，" +
                $"按钮={labelAtEof}，进度={posAtEof:0.000}/{dur:0.000}s，徽标=「{badgeAtEof}」");

            RaiseWindowKey(VirtualKey.Space);
            bool replaySpaceOk = await WaitUntilAsync(
                () => !player.IsPaused && !player.EofReached && !_vm.IsEnded && _vm.PlayPauseLabel == "暂停"
                    && player.Position > 0.02 && player.Position < Math.Max(1.5, dur * 0.35),
                5000,
                25);
            double p1 = player.Position;
            bool advancing = await WaitUntilAsync(() => player.Position > p1 + 0.12, 3000, 25);
            var (p2, replayPlayerPaused, replayPlayerEof, replayVmEnded, replayLabel) = (
                player.Position,
                player.IsPaused,
                player.EofReached,
                _vm.IsEnded,
                _vm.PlayPauseLabel);
            report.Metrics["eof_replay_space_position_s"] = Math.Round(p2, 3);
            report.AddCheck(
                "片尾按空格重播：回到开头并恢复播放",
                replaySpaceOk && advancing,
                $"按空格后 pause={replayPlayerPaused}，eof={replayPlayerEof}，IsEnded={replayVmEnded}，按钮={replayLabel}，" +
                $"位置 {p1:0.000}s → {p2:0.000}s（推进={advancing}）");

            player.SetPaused(false);
            _playerController.ApplyPlaybackUi(false, false);
            player.SeekExact(Math.Max(0, dur - 0.45));
            bool endedAgain = await WaitUntilAsync(
                () => player.EofReached && player.IsPaused && _vm.IsEnded && _vm.PlayPauseLabel == "重播",
                6000,
                25);
            string labelAgain = _vm.PlayPauseLabel;
            _playerController.TogglePlayPause();
            bool replayClickOk = await WaitUntilAsync(
                () => !player.IsPaused && !player.EofReached && !_vm.IsEnded && _vm.PlayPauseLabel == "暂停"
                    && player.Position >= 0 && player.Position < Math.Max(1.5, dur * 0.35),
                5000,
                25);
            double c1 = player.Position;
            bool clickAdvancing = await WaitUntilAsync(() => player.Position > c1 + 0.08, 3000, 25);
            var (c2, clickPlayerPaused, clickPlayerEof, clickVmEnded, clickLabel) = (
                player.Position,
                player.IsPaused,
                player.EofReached,
                _vm.IsEnded,
                _vm.PlayPauseLabel);
            report.Metrics["eof_replay_click_position_s"] = Math.Round(c2, 3);
            report.AddCheck(
                "片尾点击播放按钮重播：回到开头并恢复播放",
                endedAgain && replayClickOk && clickAdvancing && c2 > c1 + 0.08,
                $"二次到片尾={endedAgain}（按钮={labelAgain}），点击后 pause={clickPlayerPaused}，eof={clickPlayerEof}，IsEnded={clickVmEnded}，" +
                $"按钮={clickLabel}，位置 {c1:0.000}s → {c2:0.000}s，耗时 {swEof.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("自测流程未中断", false, ex.Message);
            DiagLog.Write("selftest(eof) exception: " + ex);
        }
        finally
        {
            FinishSelfTestReport(report, reportPath, total);
            exitCode = report.Passed ? 0 : 1;
        }
        ShutdownSelfTest(exitCode == 0);
    }
}
