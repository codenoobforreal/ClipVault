using System.Diagnostics;
using System.Globalization;
using System.Text;
using ClipVault.Media;

namespace ClipVault.Editing;

/// <summary>无损剪辑引擎（FFmpeg CLI）：单段裁剪 -c copy；多段先裁后探测参数，一致走 concat demuxer + -c copy（无损），
/// 不一致拒绝合并并说明差异；所有调用带 -progress pipe:1 实时进度、可取消，先写临时文件成功后原子改名。</summary>
public static class EditService
{
    private const double CutPhaseFraction = 0.85;

    public static async Task<MergeResult> ExportSegmentsAsync(
        string ffmpegPath, string ffprobePath, IReadOnlyList<ClipSegment> segments, string outputPath,
        IProgress<EditProgress>? progress = null, IMediaProcess? process = null, ExportOptions? options = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath)) throw new InvalidOperationException("未找到 ffmpeg.exe，无法导出");
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath)) throw new InvalidOperationException("未找到 ffprobe.exe，无法探测片段参数");
        if (segments == null || segments.Count == 0) throw new InvalidOperationException("没有可导出的片段，请先添加至少一个片段");
        if (string.IsNullOrWhiteSpace(outputPath)) throw new InvalidOperationException("未指定输出文件路径");
        var opts = (options ?? new ExportOptions()).Clone().Normalize();

        var runner = process ?? SystemMediaProcess.Instance;
        var segs = segments.Select((s, i) => new ClipSegment
        {
            SourcePath = s.SourcePath,
            StartSeconds = s.StartSeconds,
            EndSeconds = s.EndSeconds,
            Index = i + 1
        }).ToList();
        foreach (var s in segs)
        {
            if (string.IsNullOrWhiteSpace(s.SourcePath) || !File.Exists(s.SourcePath)) throw new FileNotFoundException("片段原片不存在", s.SourcePath);
            if (s.StartSeconds < 0 || double.IsNaN(s.StartSeconds) || double.IsInfinity(s.StartSeconds))
                throw new InvalidOperationException($"片段 {s.Index} 起点无效");
            if (s.EndSeconds <= s.StartSeconds || double.IsNaN(s.EndSeconds) || double.IsInfinity(s.EndSeconds))
                throw new InvalidOperationException($"片段 {s.Index} 终点必须晚于起点");
        }

        outputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? Path.GetTempPath());
        string workDir = Path.Combine(Path.GetTempPath(), "clipvault-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        var totalSw = Stopwatch.StartNew();
        try
        {
            using var outputTemp = MediaTempFile.Beside(outputPath);
            if (segs.Count == 1)
            {
                var seg = segs[0];
                await CutToFileAsync(runner, ffmpegPath, seg.SourcePath, seg.StartSeconds, seg.EndSeconds, outputTemp.TempPath,
                    seg.DurationSeconds, opts, intermediate: false,
                    f => progress?.Report(Progress(Math.Clamp(f, 0, 1), seg.DurationSeconds * f, "裁剪", 1, 1)), ct).ConfigureAwait(false);
                outputTemp.Commit();
                var tech = await ClipProbe.ProbeAsync(ffprobePath, outputPath, runner, ct).ConfigureAwait(false);
                totalSw.Stop();
                progress?.Report(Progress(1, tech.DurationSeconds, "裁剪", 1, 1));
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

            double totalDuration = segs.Sum(s => s.DurationSeconds);
            if (totalDuration <= 0) totalDuration = segs.Count;
            var cutPaths = new List<string>();
            double doneDuration = 0;
            long cutStartSw = totalSw.ElapsedMilliseconds;
            for (int i = 0; i < segs.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var seg = segs[i];
                string segOut = Path.Combine(workDir, $"seg_{i:000}{opts.Extension}");
                int idx = i;
                double baseDur = doneDuration, segDur = seg.DurationSeconds;
                await CutToFileAsync(runner, ffmpegPath, seg.SourcePath, seg.StartSeconds, seg.EndSeconds, segOut, segDur, opts, intermediate: true,
                    f => progress?.Report(Progress(Math.Clamp((baseDur + f * segDur) / totalDuration * CutPhaseFraction, 0, CutPhaseFraction),
                        baseDur + f * segDur, "裁剪", idx + 1, segs.Count)), ct).ConfigureAwait(false);
                cutPaths.Add(segOut);
                doneDuration += segDur;
            }
            long cutElapsed = totalSw.ElapsedMilliseconds - cutStartSw;

            var techs = new List<ClipTechInfo>();
            foreach (var p in cutPaths) techs.Add(await ClipProbe.ProbeAsync(ffprobePath, p, runner, ct).ConfigureAwait(false));
            var first = techs[0];
            bool allSame = techs.Skip(1).All(t => string.Equals(t.Signature, first.Signature, StringComparison.Ordinal));
            if (!allSame)
            {
                var diffs = new List<string>();
                for (int i = 1; i < techs.Count; i++)
                {
                    string d = ClipProbe.DescribeMismatch(first, techs[i]);
                    if (d != "参数一致") diffs.Add($"段{i + 1}：{d}");
                }
                throw new InvalidOperationException(
                    $"片段技术参数不一致，无法合并：{string.Join("；", diffs)}。请先统一各片段的编码、分辨率、像素格式、帧率、时间基和音频参数后再导出。");
            }

            string listPath = Path.Combine(workDir, "concat.txt");
            var sb = new StringBuilder();
            foreach (var p in cutPaths) sb.Append("file '").Append(EscapeConcatPath(p)).Append("'\n");
            await File.WriteAllTextAsync(listPath, sb.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);
            var args = new List<string> {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "concat", "-safe", "0", "-i", listPath,
                "-map", "0", "-c", "copy", "-avoid_negative_ts", "make_zero",
            };
            AppendContainerArgs(args, opts, fastStart: true);
            args.AddRange(["-progress", "pipe:1", "-nostats", outputTemp.TempPath]);
            await RunFfmpegAsync(runner, ffmpegPath, args, totalDuration,
                f => progress?.Report(Progress(CutPhaseFraction + Math.Clamp(f, 0, 1) * (1 - CutPhaseFraction),
                    totalDuration * f, "无损合并", segs.Count, segs.Count)), ct).ConfigureAwait(false);
            if (!File.Exists(outputTemp.TempPath) || new FileInfo(outputTemp.TempPath).Length == 0)
                throw new InvalidOperationException("无损合并未生成有效输出文件");

            outputTemp.Commit();
            var outTech = await ClipProbe.ProbeAsync(ffprobePath, outputPath, runner, ct).ConfigureAwait(false);
            totalSw.Stop();
            progress?.Report(Progress(1, outTech.DurationSeconds, "无损合并", segs.Count, segs.Count));
            var result = new MergeResult
            {
                OutputPath = outputPath,
                SegmentCount = segs.Count,
                Lossless = true,
                Mode = "concat-copy",
                DurationSeconds = outTech.DurationSeconds > 0 ? outTech.DurationSeconds : totalDuration,
                SizeBytes = new FileInfo(outputPath).Length,
                ElapsedMs = totalSw.ElapsedMilliseconds,
                Message = $"无损合并 {segs.Count} 段（concat demuxer + -c copy）",
                Signatures = techs.Select(t => t.Signature).ToList(),
            };
            for (int i = 0; i < segs.Count; i++)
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
            return result;
        }
        finally
        {
            MediaFiles.TryDeleteDirectory(workDir);
        }
    }

    private static EditProgress Progress(double fraction, double outSeconds, string phase, int index, int count)
        => new() { Fraction = fraction, OutSeconds = outSeconds, Phase = phase, SegmentIndex = index, SegmentCount = count };

    private static async Task CutToFileAsync(IMediaProcess process, string ffmpegPath, string source, double start, double end, string outputPath,
        double expectedDuration, ExportOptions opts, bool intermediate, Action<double> onFraction, CancellationToken ct)
    {
        MediaFiles.TryDelete(outputPath);
        var args = new List<string> {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-ss", FormatSeconds(start), "-to", FormatSeconds(end), "-i", source,
            "-map", "0:v",
        };
        if (opts.KeepAudio)
            args.AddRange(["-map", "0:a?"]);
        if (opts.KeepSubtitles)
            args.AddRange(["-map", "0:s?"]);
        args.AddRange(["-c", "copy", "-avoid_negative_ts", "make_zero"]);
        AppendContainerArgs(args, opts, fastStart: !intermediate);
        args.AddRange(["-progress", "pipe:1", "-nostats", outputPath]);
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

    /// <summary>按导出选项追加容器/快速启动/元数据/章节参数；纯 stream copy，不加入任何编码参数。</summary>
    private static void AppendContainerArgs(List<string> args, ExportOptions opts, bool fastStart)
    {
        if (fastStart && opts.FastStart && opts.Container is "mp4" or "mov")
            args.AddRange(["-movflags", "+faststart"]);
        args.AddRange(opts.KeepMetadata ? ["-map_metadata", "0"] : ["-map_metadata", "-1"]);
        if (opts.Container is "mp4" or "mov" or "mkv")
            args.AddRange(opts.KeepChapters ? ["-map_chapters", "0"] : ["-map_chapters", "-1"]);
        args.AddRange(["-f", opts.MuxerName]);
    }

    private static async Task RunFfmpegAsync(IMediaProcess process, string ffmpegPath, List<string> args, double expectedDurationSeconds,
        Action<double> onFraction, CancellationToken ct)
    {
        var res = await process.RunAsync(ffmpegPath, args, expectedDurationSeconds, p => onFraction(p.Fraction), ct).ConfigureAwait(false);
        res.EnsureSuccess();
        try
        {
            onFraction(1);
        }
        catch
        {
            /* 忽略 */
        }
    }

    private static string FormatSeconds(double seconds) => seconds.ToString("0.######", CultureInfo.InvariantCulture);
    private static string EscapeConcatPath(string path)
        => path.Replace('\\', '/').Replace("'", "'\\''"); // concat demuxer：单引号内路径，改用正斜杠避免反斜杠转义歧义
}
