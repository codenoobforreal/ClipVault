using ClipVault.Media;

namespace ClipVault.Verification;

/// <summary>假媒体进程调用记录：可断言 exe、参数、优先级与预计时长。</summary>
internal sealed class FakeMediaCall
{
    public string ExePath { get; init; } = "";
    public List<string> Args { get; init; } = new();
    public double ExpectedDurationSeconds { get; init; }
    public MediaProcessPriority Priority { get; init; }
    public string LastArg => Args.Count > 0 ? Args[^1] : "";
}

internal sealed class FakeMediaProcess : IMediaProcess, IMediaStreamProcess
{
    public List<FakeMediaCall> Calls { get; } = new();
    public List<FakeMediaCall> StreamCalls { get; } = new();
    public Func<FakeMediaCall, Action<MediaProgress>?, CancellationToken, Task<MediaProcessResult>> Handler { get; set; }
        = (_, _, _) => Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
    public Func<FakeMediaCall, Action<string>, CancellationToken, Task<MediaProcessResult>> StreamHandler { get; set; }
        = (_, _, _) => Task.FromResult(new MediaProcessResult { ToolName = "ffprobe", ExitCode = 0 });

    public Task<MediaProcessResult> RunAsync(
        string exePath,
        IReadOnlyList<string> args,
        double expectedDurationSeconds = 0,
        Action<MediaProgress>? onProgress = null,
        CancellationToken ct = default)
    {
        var call = new FakeMediaCall
        {
            ExePath = exePath,
            Args = args.ToList(),
            ExpectedDurationSeconds = expectedDurationSeconds,
        };
        Calls.Add(call);
        return Handler(call, onProgress, ct);
    }

    public Task<MediaProcessResult> RunStreamAsync(
        string exePath,
        IReadOnlyList<string> args,
        Action<string> onStdoutLine,
        MediaProcessPriority priority = MediaProcessPriority.Normal,
        CancellationToken ct = default)
    {
        var call = new FakeMediaCall
        {
            ExePath = exePath,
            Args = args.ToList(),
            Priority = priority,
        };
        StreamCalls.Add(call);
        return StreamHandler(call, onStdoutLine, ct);
    }
}
