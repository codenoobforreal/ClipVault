using ClipVault.Media;

namespace ClipVault.Verification;

/// <summary>假媒体进程调用记录：可断言 exe、参数与预计时长。</summary>
internal sealed class FakeMediaCall
    {
        public string ExePath { get; init; } = "";
        public List<string> Args { get; init; } = new();
        public double ExpectedDurationSeconds { get; init; }
        public string LastArg => Args.Count > 0 ? Args[^1] : "";
    }

internal sealed class FakeMediaProcess : IMediaProcess
    {
        public List<FakeMediaCall> Calls { get; } = new();
        public Func<FakeMediaCall, Action<MediaProgress>?, CancellationToken, Task<MediaProcessResult>> Handler { get; set; }
            = (_, _, _) => Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });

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
    }

