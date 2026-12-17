using System.Diagnostics;
using System.Globalization;
using System.Text;
using ClipVault.Media;

namespace ClipVault.Editing;

/// <summary>
/// 无损剪辑引擎（FFmpeg CLI）：
///  - 单段裁剪：-ss start -to end -i in -map 0 -c copy -avoid_negative_ts make_zero -movflags +faststart
///  - 多段合并：裁剪多段 → 探测片段参数 → 参数一致走 concat demuxer + -c copy（无损）；不一致降级 concat 滤镜重编码（x264/AAC）
///  - 所有 FFmpeg 调用带 -progress pipe:1 实时进度，可取消；先写临时文件成功后原子改名。
/// </summary>
public static class EditService
{
    private const double CutPhaseFraction = 0.85;

    /// <summary>统一导出入口：单段直接无损裁剪；多段先裁后合（参数一致无损拼接，不一致重编码合并）。</summary>
    public static async Task<MergeResult> ExportSegmentsAsync(
        string ffmpegPath,
        string ffprobePath,
        IReadOnlyList<ClipSegment> segments,
        string outputPath,
        IProgress<EditProgress>? progress = null,
        CancellationToken ct = default,
        IMediaProcess? process = null)
    {
        if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath))
            throw new InvalidOperationException("未找到 ffmpeg.exe，无法导出");
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath))
            throw new InvalidOperationException("未找到 ffprobe.exe，无法探测片段参数");
        if (segments == null || segments.Count == 0)
            throw new InvalidOperationException("没有可导出的片段，请先添加至少一个片段");
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new InvalidOperationException("未指定输出文件路径");

        var runner = process ?? SystemMediaProcess.Instance;
        var segs = segments.Select((s, i) => new ClipSegment
        {
            SourcePath = s.SourcePath,
            StartSeconds = s.StartSeconds,
            EndSeconds = s.EndSeconds,
            Index = i + 1,
        }).ToList();
        foreach (var s in segs)
        {
            if (string.IsNullOrWhiteSpace(s.SourcePath) || !File.Exists(s.SourcePath))
                throw new FileNotFoundException("片段原片不存在", s.SourcePath);
            if (s.StartSeconds < 0 || double.IsNaN(s.StartSeconds) || double.IsInfinity(s.StartSeconds))
                throw new InvalidOperationException($"片段 {s.Index} 起点无效");
            if (s.EndSeconds <= s.StartSeconds || double.IsNaN(s.EndSeconds) || double.IsInfinity(s.EndSeconds))
                throw new InvalidOperationException($"片段 {s.Index} 终点必须晚于起点");
        }

        outputPath = Path.GetFullPath(outputPath);
        string outDir = Path.GetDirectoryName(outputPath) ?? AppPaths.Root;
        Directory.CreateDirectory(outDir);

        string workDir = Path.Combine(Path.GetTempPath(), "clipvault-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        var totalSw = Stopwatch.StartNew();
        try
        {
            using var outputTemp = MediaTempFile.Beside(outputPath);
            if (segs.Count == 1)
            {
                var seg = segs[0];
                await CutToFileAsync(runner, ffmpegPath, seg.SourcePath, seg.StartSeconds, seg.EndSeconds,
                    outputTemp.TempPath, seg.DurationSeconds,
                    f => progress?.Report(new EditProgress
                    {
                        Fraction = Math.Clamp(f, 0, 1),
                        OutSeconds = seg.DurationSeconds * f,
                        Phase = "裁剪",
                        SegmentIndex = 1,
                        SegmentCount = 1,
                    }), ct).ConfigureAwait(false);

                outputTemp.Commit();
                var tech = await ClipProbe.ProbeAsync(ffprobePath, outputPath, ct, runner).ConfigureAwait(false);
                totalSw.Stop();
                progress?.Report(new EditProgress { Fraction = 1, OutSeconds = tech.DurationSeconds, Phase = "裁剪", SegmentIndex = 1, SegmentCount = 1 });

                var res = new MergeResult
                {
                    OutputPath = outputPath,
                    SegmentCount = 1,
                    Lossless = true,
                    Mode = "single-cut",
                    DurationSeconds = tech.DurationSeconds > 0 ? tech.DurationSeconds : seg.DurationSeconds,
                    SizeBytes = new FileInfo(outputPath).Length,
                    ElapsedMs = totalSw.ElapsedMilliseconds,
                    Message = $"无损裁剪（单段，-c copy）：{ClipSegment.FormatSeconds(seg.DurationSeconds)}",
                    Signatures = new List<string> { tech.Signature },
                };
                res.Segments.Add(new SegmentCutResult
                {
                    SourcePath = seg.SourcePath,
                    OutputPath = outputPath,
                    StartSeconds = seg.StartSeconds,
                    EndSeconds = seg.EndSeconds,
                    DurationSeconds = res.DurationSeconds,
                    SizeBytes = res.SizeBytes,
                    Signature = tech.Signature,
                    CutMs = totalSw.ElapsedMilliseconds,
                });
                return res;
            }

            // ---------- 多段：逐段裁剪到临时文件 ----------
            double totalDuration = segs.Sum(s => s.DurationSeconds);
            if (totalDuration <= 0) totalDuration = segs.Count;
            var cutPaths = new List<string>();
            double doneDuration = 0;
            long cutStartSw = totalSw.ElapsedMilliseconds;

            for (int i = 0; i < segs.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var seg = segs[i];
                string segOut = Path.Combine(workDir, $"seg_{i:000}.mp4");
                int idx = i;
                double baseDur = doneDuration;
                double segDur = seg.DurationSeconds;
                // 只有在裁剪阶段才把进度映射到 [0, 0.85]
                await CutToFileAsync(runner, ffmpegPath, seg.SourcePath, seg.StartSeconds, seg.EndSeconds,
                    segOut, segDur,
                    f => progress?.Report(new EditProgress
                    {
                        Fraction = Math.Clamp((baseDur + f * segDur) / totalDuration * CutPhaseFraction, 0, CutPhaseFraction),
                        OutSeconds = baseDur + f * segDur,
                        Phase = "裁剪",
                        SegmentIndex = idx + 1,
                        SegmentCount = segs.Count,
                    }), ct).ConfigureAwait(false);
                cutPaths.Add(segOut);
                doneDuration += segDur;
            }
            long cutElapsed = totalSw.ElapsedMilliseconds - cutStartSw;

            // ---------- 探测裁剪后的片段参数 ----------
            var techs = new List<ClipTechInfo>();
            foreach (var p in cutPaths)
                techs.Add(await ClipProbe.ProbeAsync(ffprobePath, p, ct, runner).ConfigureAwait(false));

            var first = techs[0];
            bool allSame = techs.Skip(1).All(t => string.Equals(t.Signature, first.Signature, StringComparison.Ordinal));
            string mode;
            bool lossless;
            string mismatch = "";
            if (allSame)
            {
                // ---------- 参数一致：concat demuxer + -c copy 无损拼接 ----------
                mode = "concat-copy";
                lossless = true;
                string listPath = Path.Combine(workDir, "concat.txt");
                var sb = new StringBuilder();
                foreach (var p in cutPaths)
                    sb.Append("file '").Append(EscapeConcatPath(p)).Append("'\n");
                await File.WriteAllTextAsync(listPath, sb.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);

                var args = new List<string>
                {
                    "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                    "-f", "concat", "-safe", "0", "-i", listPath,
                    "-map", "0", "-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart",
                    "-progress", "pipe:1", "-nostats", outputTemp.TempPath,
                };
                await RunFfmpegAsync(runner, ffmpegPath, args, totalDuration,
                    f => progress?.Report(new EditProgress
                    {
                        Fraction = CutPhaseFraction + Math.Clamp(f, 0, 1) * (1 - CutPhaseFraction),
                        OutSeconds = totalDuration * f,
                        Phase = "无损合并",
                        SegmentIndex = segs.Count,
                        SegmentCount = segs.Count,
                    }), ct).ConfigureAwait(false);
                if (!File.Exists(outputTemp.TempPath) || new FileInfo(outputTemp.TempPath).Length == 0)
                    throw new InvalidOperationException("无损合并未生成有效输出文件");
            }
            else
            {
                // ---------- 参数不一致：concat 滤镜统一重编码（x264/AAC） ----------
                mode = "reencode-concat";
                lossless = false;
                var diffs = new List<string>();
                for (int i = 1; i < techs.Count; i++)
                {
                    string d = ClipProbe.DescribeMismatch(first, techs[i]);
                    if (d != "参数一致") diffs.Add($"段{i + 1}：{d}");
                }
                mismatch = string.Join("；", diffs);
                await ReencodeConcatAsync(runner, ffmpegPath, cutPaths, techs, segs, outputTemp.TempPath, totalDuration,
                    f => progress?.Report(new EditProgress
                    {
                        Fraction = CutPhaseFraction + Math.Clamp(f, 0, 1) * (1 - CutPhaseFraction),
                        OutSeconds = totalDuration * f,
                        Phase = "重编码合并",
                        SegmentIndex = segs.Count,
                        SegmentCount = segs.Count,
                    }), ct).ConfigureAwait(false);
                if (!File.Exists(outputTemp.TempPath) || new FileInfo(outputTemp.TempPath).Length == 0)
                    throw new InvalidOperationException("重编码合并未生成有效输出文件");
            }

            outputTemp.Commit();
            var outTech = await ClipProbe.ProbeAsync(ffprobePath, outputPath, ct, runner).ConfigureAwait(false);
            totalSw.Stop();
            progress?.Report(new EditProgress
            {
                Fraction = 1,
                OutSeconds = outTech.DurationSeconds,
                Phase = lossless ? "无损合并" : "重编码合并",
                SegmentIndex = segs.Count,
                SegmentCount = segs.Count,
            });

            var result = new MergeResult
            {
                OutputPath = outputPath,
                SegmentCount = segs.Count,
                Lossless = lossless,
                Mode = mode,
                DurationSeconds = outTech.DurationSeconds > 0 ? outTech.DurationSeconds : totalDuration,
                SizeBytes = new FileInfo(outputPath).Length,
                ElapsedMs = totalSw.ElapsedMilliseconds,
                MismatchSummary = mismatch,
                Message = lossless
                    ? $"无损合并 {segs.Count} 段（concat demuxer + -c copy）"
                    : $"重编码合并 {segs.Count} 段（片段技术参数不一致：{mismatch}）",
                Signatures = techs.Select(t => t.Signature).ToList(),
            };
            for (int i = 0; i < segs.Count; i++)
            {
                result.Segments.Add(new SegmentCutResult
                {
                    SourcePath = segs[i].SourcePath,
                    OutputPath = cutPaths[i],
                    StartSeconds = segs[i].StartSeconds,
                    EndSeconds = segs[i].EndSeconds,
                    DurationSeconds = techs[i].DurationSeconds > 0 ? techs[i].DurationSeconds : segs[i].DurationSeconds,
                    SizeBytes = File.Exists(cutPaths[i]) ? new FileInfo(cutPaths[i]).Length : 0,
                    Signature = techs[i].Signature,
                    CutMs = cutElapsed,
                });
            }
            return result;
        }
        finally
        {
            MediaFiles.TryDeleteDirectory(workDir);
        }
    }

    /// <summary>单段裁剪到指定文件（无临时改名，调用方负责输出路径）。</summary>
    private static async Task CutToFileAsync(
        IMediaProcess process, string ffmpegPath, string source, double start, double end, string outputPath,
        double expectedDuration, Action<double> onFraction, CancellationToken ct)
    {
        MediaFiles.TryDelete(outputPath);
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-ss", FormatSeconds(start), "-to", FormatSeconds(end), "-i", source,
            "-map", "0", "-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart",
            "-progress", "pipe:1", "-nostats", outputPath,
        };
        try
        {
            await RunFfmpegAsync(process, ffmpegPath, args, expectedDuration, onFraction, ct).ConfigureAwait(false);
        }
        catch
        {
            MediaFiles.TryDelete(outputPath);
            throw;
        }
        if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
        {
            MediaFiles.TryDelete(outputPath);
            throw new InvalidOperationException($"裁剪未生成有效文件：{ClipSegment.FormatSeconds(start)} → {ClipSegment.FormatSeconds(end)}");
        }
    }

    /// <summary>重编码合并：scale/pad/fps/format 统一视频，aresample/aformat 统一音频（无音频片段补静音），concat 滤镜后 x264 + AAC。</summary>
    private static async Task ReencodeConcatAsync(
        IMediaProcess process, string ffmpegPath, IReadOnlyList<string> cutPaths, IReadOnlyList<ClipTechInfo> techs,
        IReadOnlyList<ClipSegment> segs, string outputPath, double totalDuration,
        Action<double> onFraction, CancellationToken ct)
    {
        var first = techs[0];
        int tw = first.Width > 0 ? first.Width & ~1 : 1280;
        int th = first.Height > 0 ? first.Height & ~1 : 720;
        if (tw < 2) tw = 1280;
        if (th < 2) th = 720;
        double fps = first.FpsValue;
        if (fps <= 0 || fps > 240 || double.IsNaN(fps)) fps = 30;
        string fpsStr = fps.ToString("0.###", CultureInfo.InvariantCulture);

        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
        foreach (var p in cutPaths)
        {
            args.Add("-i");
            args.Add(p);
        }

        var graph = new StringBuilder();
        int n = cutPaths.Count;
        for (int i = 0; i < n; i++)
        {
            graph.Append(FormattableString.Invariant(
                $"[{i}:v:0]scale={tw}:{th}:force_original_aspect_ratio=decrease,pad={tw}:{th}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fpsStr},format=yuv420p,setpts=PTS-STARTPTS[v{i}];"));
            if (techs[i].HasAudio)
                graph.Append(FormattableString.Invariant(
                    $"[{i}:a:0]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,asetpts=PTS-STARTPTS[a{i}];"));
            else
            {
                double dur = techs[i].DurationSeconds > 0 ? techs[i].DurationSeconds : segs[i].DurationSeconds;
                if (dur <= 0) dur = 0.1;
                graph.Append(FormattableString.Invariant(
                    $"anullsrc=r=48000:cl=stereo,atrim=duration={dur:0.####},asetpts=PTS-STARTPTS[a{i}];"));
            }
        }
        for (int i = 0; i < n; i++) graph.Append($"[v{i}][a{i}]");
        graph.Append(FormattableString.Invariant($"concat=n={n}:v=1:a=1[outv][outa]"));

        args.AddRange(new[]
        {
            "-filter_complex", graph.ToString(),
            "-map", "[outv]", "-map", "[outa]",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "192k",
            "-movflags", "+faststart",
            "-progress", "pipe:1", "-nostats", outputPath,
        });
        await RunFfmpegAsync(process, ffmpegPath, args, totalDuration, onFraction, ct).ConfigureAwait(false);
    }

    /// <summary>经媒体进程 module 运行 ffmpeg，把 0..0.999 的进度映射交给调用方并在成功后补 1。</summary>
    private static async Task RunFfmpegAsync(
        IMediaProcess process, string ffmpegPath, List<string> args, double expectedDurationSeconds,
        Action<double> onFraction, CancellationToken ct)
    {
        var res = await process.RunAsync(ffmpegPath, args, expectedDurationSeconds,
            p => onFraction(p.Fraction), ct).ConfigureAwait(false);
        res.EnsureSuccess();
        try { onFraction(1); } catch { /* 忽略 */ }
    }

    private static string FormatSeconds(double seconds)
        => seconds.ToString("0.######", CultureInfo.InvariantCulture);

    private static string EscapeConcatPath(string path)
    {
        // concat demuxer：单引号内路径，单引号用 '\'' 转义；改用正斜杠避免反斜杠转义歧义
        return path.Replace('\\', '/').Replace("'", "'\\''");
    }
}
