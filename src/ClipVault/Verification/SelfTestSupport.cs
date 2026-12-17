using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ClipVault.Media;
using Microsoft.Data.Sqlite;

namespace ClipVault.Verification;

/// <summary>流程自测共用工具：等待条件、路径比较、夹具生成与报告落盘。不依赖窗口与界面。</summary>
internal static class SelfTestSupport
{
    public static bool PathEquals(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 40)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (condition()) return true;
            }
            catch
            {
                // 忽略瞬时异常
            }
            await Task.Delay(pollMs);
        }
        try
        {
            return condition();
        }
        catch
        {
            return false;
        }
    }

    public static byte[] MakeBytes(int length, int seed)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
            bytes[i] = (byte)((i * 31 + seed * 17 + (i >> 3)) % 251);
        return bytes;
    }

    public static MediaInfo FakeMediaInfo(double duration, int width, int height,
        string videoCodec, string videoProfile, string pixFmt,
        string audioCodec, int sampleRate, int channels, long bitRate)
    {
        return new MediaInfo
        {
            FormatName = "mov,mp4,m4a,3gp,3g2,mj2",
            Duration = duration,
            Size = 0,
            BitRate = bitRate,
            Video = new VideoStreamInfo
            {
                Codec = videoCodec,
                Profile = videoProfile,
                Width = width,
                Height = height,
                Fps = 30,
                PixelFormat = pixFmt,
                BitRate = bitRate,
            },
            Audio = audioCodec.Length == 0 ? null : new AudioStreamInfo
            {
                Codec = audioCodec,
                SampleRate = sampleRate,
                Channels = channels,
                BitRate = 128000,
            },
        };
    }

    public static long Scalar(string dbPath, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public static async Task RunFfmpegFixtureAsync(string ffmpegPath, string[] args)
    {
        var res = await SystemMediaProcess.Instance.RunAsync(ffmpegPath, args);
        if (res.ExitCode != 0)
            throw new InvalidOperationException("ffmpeg 生成夹具失败：" + res.Stderr.Trim());
    }

    /// <summary>完成报告：计算通过状态、落盘 JSON 并打印 RESULT 行，返回进程退出码。</summary>
    public static int FinalizeAndWrite(SelfTestReport report, string reportPath)
    {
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
        return report.Passed ? 0 : 1;
    }
}
