using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>集成测试共用：假媒体进程、结果工厂、异常消息捕获与媒体 JSON 夹具。</summary>
internal static class TestFakes
{
    public static MediaProcessResult Ok(string stdout = "", string tool = "ffprobe") => new() { ToolName = tool, ExitCode = 0, Stdout = stdout };
    public static MediaProcessResult Fail(int exitCode, string stderr = "", string tool = "ffprobe") => new() { ToolName = tool, ExitCode = exitCode, Stderr = stderr };

    public static MediaProcessResult Write(FakeMediaCall call, byte[] bytes, int exitCode = 0, string stderr = "", double outSeconds = 0, double speed = 0, string tool = "ffmpeg")
    {
        File.WriteAllBytes(call.LastArg, bytes);
        return new MediaProcessResult { ToolName = tool, ExitCode = exitCode, Stderr = stderr, OutSeconds = outSeconds, Speed = speed };
    }

    public static FakeMediaProcess Run(MediaProcessResult result) => new() { Handler = (_, _, _) => Task.FromResult(result) };
    public static FakeMediaProcess Run(Func<FakeMediaCall, Action<MediaProgress>?, MediaProcessResult> handler) =>
        new() { Handler = (call, progress, _) => Task.FromResult(handler(call, progress)) };
    public static FakeMediaProcess Stream(Func<FakeMediaCall, Action<string>, MediaProcessResult> handler) =>
        new() { StreamHandler = (call, onLine, _) => Task.FromResult(handler(call, onLine)) };

    public static FakeMediaProcess Both(Func<FakeMediaCall, Action<string>, Task<MediaProcessResult>> stream,
        Func<FakeMediaCall, Action<MediaProgress>?, MediaProcessResult>? run = null) =>
        new()
        {
            StreamHandler = (call, onLine, _) => stream(call, onLine),
            Handler = (call, progress, _) => Task.FromResult(run is null ? Ok() : run(call, progress)),
        };

    public static async Task<string> CaptureInvalidOperationAsync(Func<Task> action)
    {
        try
        {
            await action();
            return "";
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }
}

internal static class TestMediaJson
{
    public const string Clip = """{"format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"4.147"},"streams":[{"codec_type":"video","codec_name":"h264","profile":"High","width":1920,"height":1080,"pix_fmt":"yuv420p","r_frame_rate":"24/1","avg_frame_rate":"24000/1001","time_base":"1/12288","sample_aspect_ratio":"1:1"},{"codec_type":"audio","codec_name":"aac","profile":"LC","sample_rate":"48000","channels":2,"channel_layout":"stereo"}]}""";
}
