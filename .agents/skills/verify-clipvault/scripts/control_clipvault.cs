#!/usr/bin/env dotnet
// control-clipvault: launch, drive, inspect and clean up ClipVault for verification.
//
// Run from the repository root. Requires only the .NET SDK: process control, Win32 window
// access (EnumWindows/PrintWindow/GetDIBits/GetProcessMemoryInfo) and PNG encoding are done
// in-process. It never sends synthetic keyboard/mouse input: scripted behavior is driven
// through ClipVault's own `--selftest` harness, and GUI evidence is captured with PrintWindow
// (which does not steal focus or move the cursor).
//
// Commands:
//   doctor        Read-only health check of the selected target (dev or dist) and root.
//   selftest      Run `ClipVault.exe --selftest <video>` (+ optional proxy tier / failure scenario) and archive the report.
//   launch        Start the GUI (optionally with a startup video) and wait until ready.
//   screenshot    Capture the window of the launched instance to a PNG.
//   status        Show the launched instance state.
//   stop          Stop only the PID recorded by `launch`.
//   capture       One-shot: launch + settle + screenshot + stop.
//   pack          Rebuild dist/ClipVault via scripts/pack.cs and archive the log.
//   bench         Measure cold start (library ready / mpv initialized) and working set over N runs per mode; writes JSON evidence.
//   cleanup       Stop the launched instance and remove scratch state (keeps evidence).
//
// All app-launching commands accept `--root <dir>`: passed to the app as CLIPVAULT_ROOT so
// config/log/proxies go to that isolated root while runtime tools still resolve from the bundle.
//
// Usage (repository root; `--` separates options from the file-based app runner):
//   dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor
//   dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name h264

using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Ctx;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(UsageText);
    return args.Length == 0 ? 2 : 0;
}

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("FAIL: control-clipvault only supports Windows (ClipVault is a Windows desktop app)");
    return 2;
}
Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string command = args[0];
var argv = args.Skip(1).ToArray();
try
{
    return command switch
    {
        "doctor" => CmdDoctor(argv),
        "selftest" => CmdSelftest(argv),
        "launch" => CmdLaunch(argv),
        "screenshot" => CmdScreenshot(argv),
        "status" => CmdStatus(argv),
        "stop" => CmdStop(argv),
        "cleanup" => CmdCleanup(argv),
        "capture" => CmdCapture(argv),
        "pack" => CmdPack(argv),
        "bench" => CmdBench(argv),
        _ => UnknownCommand(command),
    };
}
catch (CliExit ex)
{
    Console.Error.WriteLine(ex.Message);
    return ex.Code;
}

// --------------------------------------------------------------------------- argument parsing

static int UnknownCommand(string command)
{
    Console.Error.WriteLine($"unknown command '{command}' (try --help)");
    return 2;
}

static Dictionary<string, string?> ParseOptions(string cmd, string[] argv, string[] valueFlags, string[] flagFlags)
{
    var opts = new Dictionary<string, string?>(StringComparer.Ordinal);
    for (int i = 0; i < argv.Length; i++)
    {
        string a = argv[i];
        if (a is "-h" or "--help")
        {
            Console.WriteLine($"usage: {cmd} — see --help at the command level for the full list");
            throw new CliExit("", 0);
        }
        if (valueFlags.Contains(a))
        {
            if (i + 1 >= argv.Length)
            {
                throw new CliExit($"FAIL: option {a} needs a value", 2);
            }
            opts[a] = argv[++i];
            continue;
        }
        if (flagFlags.Contains(a))
        {
            opts[a] = null;
            continue;
        }
        throw new CliExit($"FAIL: unknown option {a} (see --help)", 2);
    }
    return opts;
}

static string Opt(Dictionary<string, string?> opts, string name, string fallback) =>
    opts.TryGetValue(name, out var v) && v is not null ? v : fallback;

static int IntOpt(Dictionary<string, string?> opts, string name, int fallback) =>
    opts.TryGetValue(name, out var v) && v is not null
        ? int.Parse(v, System.Globalization.CultureInfo.InvariantCulture)
        : fallback;

static double DoubleOpt(Dictionary<string, string?> opts, string name, double fallback) =>
    opts.TryGetValue(name, out var v) && v is not null
        ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)
        : fallback;

static bool Flag(Dictionary<string, string?> opts, string name) => opts.ContainsKey(name);

static void RequireChoice(string value, string[] allowed, string option)
{
    if (!allowed.Contains(value))
    {
        throw new CliExit($"FAIL: {option} must be one of {string.Join('|', allowed)} (got '{value}')", 2);
    }
}

static Dictionary<string, string?> TargetOptions(string cmd, string[] argv, params string[] extraValueFlags)
{
    string[] valueFlags = ["--target", "--root", .. extraValueFlags];
    var opts = ParseOptions(cmd, argv, valueFlags, []);
    RequireChoice(Opt(opts, "--target", "dev"), ["dev", "dist"], "--target");
    return opts;
}

static Dictionary<string, string?> TargetOptionsWithFlags(string cmd, string[] argv, string[] extraValueFlags, string[] flagFlags)
{
    string[] valueFlags = ["--target", "--root", .. extraValueFlags];
    var opts = ParseOptions(cmd, argv, valueFlags, flagFlags);
    RequireChoice(Opt(opts, "--target", "dev"), ["dev", "dist"], "--target");
    return opts;
}

// --------------------------------------------------------------------------- commands

static int CmdDoctor(string[] argv)
{
    var opts = TargetOptions("doctor", argv);
    var target = new Target(Opt(opts, "--target", "dev"), NullIfEmpty(Opt(opts, "--root", "")));
    Checks.Clear();

    Ok("runtime", $"{Environment.Version} on {RuntimeInformation.RuntimeIdentifier} (no Python needed)");

    // process state
    var state = ReadState();
    var live = LiveState();
    var pids = ClipVaultPids();
    if (live is not null)
    {
        var win = FindWindow(Pid(live));
        Ok("instance", $"harness-owned instance pid={Pid(live)} target={StateStr(live, "target")} window={win?.Title ?? "(none)"}");
        if (win is null)
        {
            Fail("window", $"pid {Pid(live)} has no visible top-level window");
        }
    }
    else if (pids.Count > 0)
    {
        Fail("instance", $"foreign ClipVault.exe running pid={string.Join(',', pids)}; close it before driving (refuse double-drive)");
    }
    else
    {
        Ok("instance", "no ClipVault.exe running");
        if (state is not null)
        {
            Warn("state", "stale state.json from a dead instance; run cleanup");
        }
    }

    // build / exe
    if (!File.Exists(target.Exe))
    {
        Fail("exe", $"missing {Rel(target.Exe)}" + (target.Name == "dev"
            ? "; run: dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug"
            : "; run: dotnet run scripts/pack.cs"));
    }
    else
    {
        var exeInfo = new FileInfo(target.Exe);
        string info = $"{Rel(target.Exe)} ({exeInfo.Length / 1024} KB, built {exeInfo.LastWriteTime:yyyy-MM-dd HH:mm:ss})";
        if (target.Name == "dev")
        {
            var newest = NewestSourceFile();
            if (newest is not null && newest.LastWriteTime > exeInfo.LastWriteTime.AddSeconds(1))
            {
                Fail("exe", info + $"; STALE: {Rel(newest.FullName)} is newer — rebuild before verifying");
            }
            else
            {
                Ok("exe", info + "; up to date with sources");
            }
        }
        else
        {
            Ok("exe", info + $"; bundle root={Rel(target.BundleRoot)}");
            string head = GitLine(Repo.Root, "rev-parse", "--short", "HEAD");
            if (head.Length > 0)
            {
                string dirty = GitLine(Repo.Root, "status", "--porcelain");
                Ok("git", $"HEAD {head}" + (dirty.Length > 0 ? " (dirty tree; dist may not match sources)" : " (clean)"));
            }
        }
        if (target.IsolatedRoot)
        {
            Ok("root override", $"CLIPVAULT_ROOT -> {Rel(target.Root)} (isolated from bundle root {Rel(target.BundleRoot)})");
        }
    }

    // runtime deps
    string? libmpv = target.LocateLibmpv();
    if (libmpv is not null)
    {
        Ok("libmpv", $"{libmpv} ({new FileInfo(libmpv).Length / (1024 * 1024)} MB)");
    }
    else
    {
        Fail("libmpv", $"not found for app root {Rel(target.Root)} (runtime/libmpv/win-x64/libmpv-2.dll or config.json)");
    }

    foreach (var (label, path, exeName) in new[]
             {
                 ("ffmpeg", target.Ffmpeg, "ffmpeg.exe"),
                 ("ffprobe", target.Ffprobe, "ffprobe.exe"),
             })
    {
        if (path is null)
        {
            Fail(label, $"{exeName} not found (runtime/ffmpeg, config.json or PATH)");
            continue;
        }
        var (exitCode, output) = RunCapture(path, ["-version"], 15_000);
        if (output.Length == 0 && exitCode != 0)
        {
            Fail(label, $"{path} failed to run");
            continue;
        }
        string first = output.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "(no output)";
        int copyright = first.IndexOf(" Copyright", StringComparison.Ordinal);
        if (copyright > 0)
        {
            first = first[..copyright].Trim();
        }
        Ok(label, $"{path} · {first[..Math.Min(70, first.Length)]}" + (exitCode == 0 ? "" : $" · exit {exitCode}"));
    }

    // config
    if (File.Exists(target.ConfigPath))
    {
        string quality = ConfigStr(target.Config, "defaultQuality") ?? "source";
        if (quality == "source")
        {
            Ok("config", $"{Rel(target.ConfigPath)} defaultQuality=source");
        }
        else
        {
            Fail("config", $"{Rel(target.ConfigPath)} defaultQuality='{quality}'; selftest requires 'source' (original-first default)");
        }
        if (ConfigStr(target.Config, "libmpvPath") is not null ||
            ConfigStr(target.Config, "ffmpegPath") is not null ||
            ConfigStr(target.Config, "ffprobePath") is not null)
        {
            Warn("config", "custom tool paths are set in config.json; tool resolution may not reflect the bundled runtime");
        }
    }
    else
    {
        Ok("config", $"{Rel(target.ConfigPath)} missing; app will create defaults (defaultQuality=source) on launch");
    }

    // app root writable dirs (app creates them on first launch)
    if (Directory.Exists(target.Root))
    {
        if (CanWriteDirectory(target.Root))
        {
            Ok("app root", $"{Rel(target.Root)} writable (log: {Rel(target.LogPath)}; proxies: {Rel(target.ProxiesDir)})");
        }
        else
        {
            Fail("app root", $"{Rel(target.Root)} is not writable");
        }
    }
    else if (CanCreateDirectory(target.Root))
    {
        Ok("app root", $"{Rel(target.Root)} will be created on launch (log: {Rel(target.LogPath)}; proxies: {Rel(target.ProxiesDir)})");
    }
    else
    {
        Fail("app root", $"{Rel(target.Root)} does not exist and cannot be created");
    }

    // test clips
    if (target.Ffprobe is { } ffprobe)
    {
        foreach (var clip in TestClips)
        {
            string path = Path.Combine(Repo.Root, clip.Path);
            if (!File.Exists(path))
            {
                Fail("test clip", $"missing {clip.Path}; regenerate with: dotnet run scripts/make-testdata.cs");
                continue;
            }
            var probe = ProbeJson(ffprobe, path);
            if (probe is null)
            {
                Fail("test clip", $"{clip.Path} exists but ffprobe cannot read it");
                continue;
            }
            JsonNode? video = probe["streams"]?.AsArray().FirstOrDefault(s => s?["codec_type"]?.GetValue<string>() == "video");
            if (video is null)
            {
                Fail("test clip", $"{clip.Path} has no video stream");
                continue;
            }
            int w = (int)NodeDouble(video["width"]);
            int h = (int)NodeDouble(video["height"]);
            string codec = video["codec_name"]?.GetValue<string>() ?? "";
            double duration = NodeDouble(probe["format"]?["duration"]);
            bool good = w == clip.Width && h == clip.Height && codec == clip.Codec &&
                        Math.Abs(duration - clip.Duration) <= 0.3;
            string detail = $"{clip.Path}: {codec} {w}x{h} {duration:0.00}s" +
                            (good ? "" : " — unexpected shape; regenerate testdata");
            if (good)
            {
                Ok("test clip", detail);
            }
            else
            {
                Fail("test clip", detail);
            }
        }
    }
    else
    {
        Warn("test clip", "skipped validation because ffprobe is unavailable");
    }

    // evidence dir
    try
    {
        Directory.CreateDirectory(Artifacts);
        string probe = Path.Combine(Artifacts, ".write-test");
        File.WriteAllText(probe, "ok");
        File.Delete(probe);
        Ok("evidence", $"{Rel(Artifacts)} writable");
    }
    catch (Exception ex)
    {
        Fail("evidence", $"cannot write {Artifacts}: {ex.Message}");
    }

    int failed = Checks.Count(c => c.Level == "FAIL");
    Console.WriteLine($"doctor: {(failed == 0 ? "PASS" : "FAIL")} ({Checks.Count - failed}/{Checks.Count} checks ok)");
    return failed == 0 ? 0 : 1;
}

static int CmdSelftest(string[] argv)
{
    var opts = TargetOptionsWithFlags("selftest", argv,
        ["--video", "--name", "--proxy-height", "--benchmark-count", "--scenario"], ["--fresh"]);
    if (!opts.TryGetValue("--video", out var videoArg) || videoArg is null)
    {
        throw new CliExit("FAIL: selftest needs --video <clip>", 2);
    }
    if (!opts.TryGetValue("--name", out var nameArg) || nameArg is null)
    {
        throw new CliExit("FAIL: selftest needs --name <label>", 2);
    }
    int proxyHeight = IntOpt(opts, "--proxy-height", 720);
    RequireChoice(proxyHeight.ToString(), ["480", "720", "1080"], "--proxy-height");
    string scenario = Opt(opts, "--scenario", "default");
    RequireChoice(scenario, ["default", "proxy-failure", "library", "m2", "m3", "m4", "m5", "media", "eof"], "--scenario");
    bool fresh = Flag(opts, "--fresh");

    var target = new Target(Opt(opts, "--target", "dev"), NullIfEmpty(Opt(opts, "--root", "")));
    RequireExclusive(null);

    string video = ResolveExistingPath(videoArg, $"video not found: {videoArg}");
    string outdir = Path.Combine(Artifacts, SafeName(nameArg));
    Directory.CreateDirectory(outdir);
    string report = Path.Combine(outdir, "report.json");
    string stampPath = Path.Combine(outdir, "stamp.json");

    long logOffset = LogSize(target);
    var selftestArgs = new List<string>();
    switch (scenario)
    {
        case "library":
            selftestArgs.AddRange(["--selftest-library", video, "--selftest-report", report]);
            break;
        case "m2":
            selftestArgs.AddRange(["--selftest-m2", video, "--selftest-report", report]);
            break;
        case "m3":
            selftestArgs.AddRange(["--selftest-m3", video, "--selftest-report", report]);
            break;
        case "m4":
            selftestArgs.AddRange(["--selftest-m4", video, "--selftest-report", report]);
            break;
        case "m5":
            selftestArgs.AddRange(["--selftest-m5", video, "--selftest-report", report]);
            if (opts.TryGetValue("--benchmark-count", out var countArg) && countArg is not null)
            {
                selftestArgs.AddRange(["--selftest-m5-count", countArg]);
            }
            break;
        case "media":
            selftestArgs.AddRange(["--selftest-media", video, "--selftest-report", report]);
            break;
        case "eof":
            selftestArgs.AddRange(["--selftest-eof", video, "--selftest-report", report]);
            break;
        default:
            selftestArgs.AddRange(["--selftest", video, "--selftest-report", report]);
            if (scenario == "proxy-failure")
            {
                selftestArgs.Add("--selftest-proxy-failure");
            }
            if (proxyHeight != 720)
            {
                selftestArgs.AddRange(["--selftest-proxy-height", proxyHeight.ToString()]);
            }
            break;
    }
    File.WriteAllText(Path.Combine(outdir, "command.txt"),
        target.Exe + " " + string.Join(' ', selftestArgs) + "\n", new UTF8Encoding(false));

    // 证据复用：exe / 测试片 / 工具与运行时 DLL / config / 场景参数都未变时沿用上次 PASS，
    // 不重复启动窗口。任何输入变化都会让指纹失效重跑；FAIL 不落记录；--fresh 强制重跑。
    string fingerprint = SelftestFingerprint(target, video, scenario, selftestArgs);
    if (!fresh && TryReuseSelftestReport(report, stampPath, fingerprint, scenario, out string reusedAt, out var reusedChecks, out int reusedBad))
    {
        foreach (var check in reusedChecks)
        {
            bool ok = check?["Passed"]?.GetValue<bool>() == true;
            Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {check?["Name"]?.GetValue<string>()} | {check?["Detail"]?.GetValue<string>()}");
        }
        Console.WriteLine(
            $"selftest: PASS checks={reusedChecks.Count - reusedBad}/{reusedChecks.Count} exit=0 wall=0.0s " +
            $"[REUSE 沿用 {reusedAt} 的 PASS] evidence={Rel(outdir)}/ (report.json, stdout.txt, stderr.txt, clipvault-log.txt, exitcode.txt)");
        return 0;
    }
    if (File.Exists(report))
    {
        File.Delete(report);
    }

    Console.WriteLine($"running selftest: {Rel(video)} -> {Rel(outdir)}"
        + (scenario != "default" || proxyHeight != 720 ? $" [scenario={scenario}, proxy={proxyHeight}p]" : "")
        + (target.IsolatedRoot ? $" [root={Rel(target.Root)}]" : ""));

    var stopwatch = Stopwatch.StartNew();
    var (rc, stdout, stderr) = RunApp(target, [target.Exe, .. selftestArgs], 300_000);
    stopwatch.Stop();

    File.WriteAllText(Path.Combine(outdir, "stdout.txt"), stdout, new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(outdir, "stderr.txt"), stderr, new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(outdir, "exitcode.txt"), rc + "\n", new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(outdir, "clipvault-log.txt"), ReadLogDelta(target, logOffset), new UTF8Encoding(false));

    bool passed = false;
    var checks = new List<JsonNode?>();
    if (File.Exists(report))
    {
        try
        {
            var data = JsonNode.Parse(File.ReadAllText(report));
            passed = data?["Passed"]?.GetValue<bool>() == true && rc == 0;
            if (data?["Checks"]?.AsArray() is { } reported)
            {
                checks.AddRange(reported);
            }
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(outdir, "parse-error.txt"), ex.Message, new UTF8Encoding(false));
        }
    }
    else
    {
        Console.WriteLine("FAIL: selftest did not write a report (see stdout.txt / stderr.txt)");
    }

    if (File.Exists(report) && ExpectedChecks.TryGetValue(scenario, out int expected) && checks.Count != expected)
    {
        Console.WriteLine($"selftest: FAIL expected {expected} checks for scenario '{scenario}', report has {checks.Count}; " +
                          "update ExpectedChecks in control_clipvault.cs if the scenario legitimately changed");
        Console.WriteLine($"selftest: FAIL evidence={Rel(outdir)}/");
        return 1;
    }

    int bad = 0;
    foreach (var check in checks)
    {
        bool ok = check?["Passed"]?.GetValue<bool>() == true;
        if (!ok)
        {
            bad++;
        }
        Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {check?["Name"]?.GetValue<string>()} | {check?["Detail"]?.GetValue<string>()}");
    }
    if (!File.Exists(report))
    {
        var tail = (stdout + stderr).Trim().Split('\n').TakeLast(8);
        foreach (var line in tail)
        {
            Console.WriteLine("  | " + line.TrimEnd());
        }
    }
    if (passed)
    {
        // 跑完后重算指纹：首次运行会在隔离 root 里创建默认 config.json，用跑完后的状态记录，
        // 下一次同输入运行时才能匹配复用。
        SaveSelftestStamp(stampPath, SelftestFingerprint(target, video, scenario, selftestArgs), scenario, checks.Count);
    }
    else if (File.Exists(stampPath))
    {
        File.Delete(stampPath);
    }
    Console.WriteLine(
        $"selftest: {(passed ? "PASS" : "FAIL")} checks={checks.Count - bad}/{checks.Count} " +
        $"exit={rc} wall={stopwatch.Elapsed.TotalSeconds:0.0}s evidence={Rel(outdir)}/ (report.json, stdout.txt, stderr.txt, clipvault-log.txt, exitcode.txt)");
    return passed ? 0 : 1;
}

static string SelftestFingerprint(Target target, string video, string scenario, List<string> selftestArgs)
{
    var parts = new List<string>
    {
        "scenario=" + scenario,
        "args=" + string.Join(' ', selftestArgs),
        "exe=" + FileHash(target.Exe),
        "video=" + FileHash(video),
        "config=" + (File.Exists(target.ConfigPath) ? FileHash(target.ConfigPath) : "missing"),
    };
    foreach (string? tool in new[] { target.LocateLibmpv(), target.Ffmpeg, target.Ffprobe })
    {
        parts.Add("tool=" + (tool is null ? "missing" : Path.GetFullPath(tool) + ":" + FileHash(tool)));
    }
    string ffmpegDir = Path.Combine(target.BundleRoot, "runtime", "ffmpeg");
    if (Directory.Exists(ffmpegDir))
    {
        foreach (var dll in Directory.EnumerateFiles(ffmpegDir, "*.dll").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            parts.Add("runtime=" + Path.GetFileName(dll) + ":" + FileHash(dll));
        }
    }
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))));
}

static string FileHash(string path)
{
    try
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    catch (Exception)
    {
        // 读不到的工具/文件给一次性盐值：本次指纹无法与旧记录匹配，不会基于不确定输入复用。
        return "unreadable-" + Guid.NewGuid().ToString("N");
    }
}

static bool TryReuseSelftestReport(string reportPath, string stampPath, string fingerprint, string scenario,
    out string completedAt, out List<JsonNode?> checks, out int bad)
{
    completedAt = "";
    checks = [];
    bad = 0;
    if (!File.Exists(stampPath) || !File.Exists(reportPath))
    {
        return false;
    }
    try
    {
        var stamp = JsonNode.Parse(File.ReadAllText(stampPath));
        if (stamp?["passed"]?.GetValue<bool>() != true ||
            stamp?["fingerprint"]?.GetValue<string>() != fingerprint)
        {
            return false;
        }
        completedAt = stamp?["completedAt"]?.GetValue<string>() ?? "";
        if (completedAt.Length == 0)
        {
            return false;
        }
        var data = JsonNode.Parse(File.ReadAllText(reportPath));
        if (data?["Passed"]?.GetValue<bool>() != true || data["Checks"]?.AsArray() is not { } reported)
        {
            return false;
        }
        checks.AddRange(reported);
        if (ExpectedChecks.TryGetValue(scenario, out int expected) && checks.Count != expected)
        {
            return false;
        }
        foreach (var check in checks)
        {
            if (check?["Passed"]?.GetValue<bool>() != true)
            {
                bad++;
            }
        }
        return bad == 0;
    }
    catch (Exception)
    {
        return false;
    }
}

static void SaveSelftestStamp(string stampPath, string fingerprint, string scenario, int checks)
{
    var stamp = new JsonObject
    {
        ["fingerprint"] = fingerprint,
        ["passed"] = true,
        ["completedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        ["scenario"] = scenario,
        ["checks"] = checks,
    };
    File.WriteAllText(stampPath, stamp.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
}

static int CmdLaunch(string[] argv)
{
    var opts = TargetOptions("launch", argv, "--video");
    var target = new Target(Opt(opts, "--target", "dev"), NullIfEmpty(Opt(opts, "--root", "")));
    var live = LiveState();
    if (live is not null)
    {
        Console.Error.WriteLine($"REFUSED: harness instance already running pid={Pid(live)} (run stop or cleanup first)");
        return 2;
    }
    if (ReadState() is not null)
    {
        ClearState();
    }
    RequireExclusive(null);
    string? video = ResolveOptionalVideo(Opt(opts, "--video", ""));
    var state = LaunchProcess(target, video, LogSize(target), startEdit: false);
    var (ready, info) = WaitReady(target, state);
    if (!ready)
    {
        StopState(state);
        Console.WriteLine($"launch: FAIL pid={Pid(state)} did not become ready: {info}");
        Console.WriteLine("next: inspect data/clipvault.log, or run doctor");
        return 1;
    }
    Console.WriteLine($"launch: READY pid={Pid(state)} hwnd=0x{Hwnd(state):X} title={StateStr(state, "title")}");
    Console.WriteLine($"  ready line: {info}");
    if (video is not null)
    {
        Console.WriteLine($"  startup video: {Rel(video)}");
    }
    Console.WriteLine($"  app root: {Rel(target.Root)}" + (target.IsolatedRoot ? " (CLIPVAULT_ROOT override)" : ""));
    return 0;
}

static int CmdStatus(string[] argv)
{
    ParseOptions("status", argv, [], []);
    var state = ReadState();
    if (state is null)
    {
        Console.WriteLine("status: no instance recorded by control-clipvault");
        return 1;
    }
    bool alive = PidAlive(Pid(state));
    var win = alive ? FindWindow(Pid(state)) : null;
    Console.WriteLine($"status: pid={Pid(state)} alive={alive} target={StateStr(state, "target")} started={StateStr(state, "started_at")}");
    Console.WriteLine(win is not null
        ? $"  window: hwnd=0x{win.Value.Hwnd:X} title={win.Value.Title}"
        : "  window: (none)");
    string? video = StateStr(state, "video");
    Console.WriteLine($"  video: {(string.IsNullOrEmpty(video) ? "(none)" : video)}");
    return alive && win is not null ? 0 : 1;
}

static int CmdScreenshot(string[] argv)
{
    var opts = ParseOptions("screenshot", argv, ["--out"], []);
    if (!opts.TryGetValue("--out", out var outArg) || outArg is null)
    {
        throw new CliExit("FAIL: screenshot needs --out <png>", 2);
    }
    var state = LiveState();
    if (state is null)
    {
        Console.Error.WriteLine("FAIL: no live instance; run launch first");
        return 2;
    }
    var win = FindWindow(Pid(state));
    if (win is null)
    {
        Console.Error.WriteLine($"FAIL: pid {Pid(state)} has no visible window; run doctor");
        return 1;
    }
    string outPath = ResolveOutPath(outArg);
    var (w, h) = CaptureWindowPng(win.Value.Hwnd, outPath);
    var target = new Target(StateStr(state, "target") ?? "dev", StateStr(state, "root"));
    string logSide = Path.ChangeExtension(outPath, ".log.txt");
    File.WriteAllText(logSide, ReadLogDelta(target, StateLong(state, "log_offset")), new UTF8Encoding(false));
    Console.WriteLine($"screenshot: {Rel(outPath)} ({w}x{h}) title={win.Value.Title}");
    Console.WriteLine($"  log excerpt: {Rel(logSide)}");
    return 0;
}

static int CmdStop(string[] argv)
{
    ParseOptions("stop", argv, [], []);
    var state = ReadState();
    if (state is null)
    {
        Console.WriteLine("stop: nothing to stop");
        return 0;
    }
    StopState(state);
    return 0;
}

static int CmdCleanup(string[] argv)
{
    ParseOptions("cleanup", argv, [], []);
    var state = ReadState();
    if (state is not null)
    {
        StopState(state);
    }
    else
    {
        Console.WriteLine("cleanup: no recorded instance");
    }
    // Scratch only: keep all evidence under .artifacts/verify-clipvault/.
    try
    {
        File.Delete(StateFile);
    }
    catch (FileNotFoundException)
    {
    }
    Console.WriteLine("cleanup: state removed; evidence kept in " + Rel(Artifacts));
    return 0;
}

static int CmdCapture(string[] argv)
{
    var opts = TargetOptionsWithFlags("capture", argv, ["--video", "--out", "--settle"], ["--edit"]);
    if (!opts.TryGetValue("--out", out var outArg) || outArg is null)
    {
        throw new CliExit("FAIL: capture needs --out <png>", 2);
    }
    var target = new Target(Opt(opts, "--target", "dev"), NullIfEmpty(Opt(opts, "--root", "")));
    if (LiveState() is not null)
    {
        Console.Error.WriteLine("REFUSED: a launched instance is already running; stop it first");
        return 2;
    }
    RequireExclusive(null);
    string? video = ResolveOptionalVideo(Opt(opts, "--video", ""));
    string outPath = ResolveOutPath(outArg);
    bool edit = Flag(opts, "--edit");
    if (edit && video is null)
    {
        Console.Error.WriteLine("capture: --edit requires --video");
        return 2;
    }
    double settle = DoubleOpt(opts, "--settle", 2.5);
    var state = LaunchProcess(target, video, LogSize(target), edit);
    try
    {
        var (ready, info) = WaitReady(target, state);
        if (!ready)
        {
            Console.WriteLine($"capture: FAIL pid={Pid(state)} did not become ready: {info}");
            return 1;
        }
        if (settle > 0)
        {
            Thread.Sleep(TimeSpan.FromSeconds(settle));
        }
        var win = FindWindow(Pid(state));
        if (win is null)
        {
            Console.WriteLine("capture: FAIL window not found after settling");
            return 1;
        }
        var (w, h) = CaptureWindowPng(win.Value.Hwnd, outPath);
        string logDelta = ReadLogDelta(target, StateLong(state, "log_offset"));
        File.WriteAllText(Path.ChangeExtension(outPath, ".log.txt"), logDelta, new UTF8Encoding(false));
        Console.WriteLine($"capture: {Rel(outPath)} ({w}x{h}) title={win.Value.Title}");
        Console.WriteLine($"  ready: {info}");
        Console.WriteLine($"  log excerpt: {Rel(Path.ChangeExtension(outPath, ".log.txt"))}");
        if (logDelta.Contains("probe failed:", StringComparison.Ordinal))
        {
            Console.WriteLine("  WARN: log contains 'probe failed' — startup video metadata probe did not succeed");
        }
        return 0;
    }
    finally
    {
        StopState(state);
    }
}

static int CmdPack(string[] argv)
{
    ParseOptions("pack", argv, [], []);
    if (LiveState() is not null)
    {
        Console.Error.WriteLine("REFUSED: a launched instance is running; stop it before rebuilding dist/");
        return 2;
    }
    string outdir = Path.Combine(Artifacts, "pack");
    Directory.CreateDirectory(outdir);
    string logPath = Path.Combine(outdir, "pack.log");
    var stopwatch = Stopwatch.StartNew();
    Console.WriteLine("pack: running scripts/pack.cs (rebuilds dist/ClipVault, may take a while)...");
    var (rc, stdout, stderr) = RunCaptureStreaming("dotnet",
        ["run", Path.Combine(Repo.Root, "scripts", "pack.cs")], Repo.Root, 900_000);
    stopwatch.Stop();
    File.WriteAllText(logPath, stdout + stderr, new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(outdir, "pack.exit.txt"), rc + "\n", new UTF8Encoding(false));
    foreach (var line in (stdout + stderr).Trim().Split('\n').TakeLast(6))
    {
        Console.WriteLine("  | " + line.TrimEnd());
    }
    string exe = Path.Combine(Repo.Root, "dist", "ClipVault", "ClipVault.exe");
    bool distOk = rc == 0 && File.Exists(exe);
    Console.WriteLine($"pack: {(distOk ? "PASS" : "FAIL")} exit={rc} wall={stopwatch.Elapsed.TotalSeconds:0.0}s " +
                      $"exe={(File.Exists(exe) ? "present" : "missing")} log={Rel(logPath)}");
    return distOk ? 0 : 1;
}

static int CmdBench(string[] argv)
{
    var opts = TargetOptions("bench", argv, "--runs", "--video", "--out");
    string targetName = Opt(opts, "--target", "dev");
    int runs = IntOpt(opts, "--runs", 3);
    string exe = new Target(targetName, null).Exe;
    if (!File.Exists(exe))
    {
        Console.Error.WriteLine($"FAIL: target exe missing: {Rel(exe)}");
        return 2;
    }
    RequireExclusive(null);
    string? video = ResolveOptionalVideo(Opt(opts, "--video", ""));

    var modes = new List<(string Mode, string? Clip)> { ("library", null) };
    if (video is not null)
    {
        modes.Add(("video", video));
    }

    var rows = new JsonArray();
    foreach (var (mode, clip) in modes)
    {
        for (int i = 1; i <= Math.Max(1, runs); i++)
        {
            // Fresh isolated root per run so each sample is a true cold start.
            string root = Path.Combine(Artifacts, "roots", $"bench-{targetName}-{mode}-{i}");
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
            Directory.CreateDirectory(root);
            var target = new Target(targetName, root);
            if (target.LocateLibmpv() is null)
            {
                Console.Error.WriteLine($"FAIL: libmpv-2.dll not found for {targetName}");
                return 2;
            }
            string marker = clip is not null ? "mpv initialized:" : "library ready:";
            var launchArgs = new List<string> { target.Exe };
            if (clip is not null)
            {
                launchArgs.Add(clip);
            }
            var started = Stopwatch.StartNew();
            int pid = LaunchDetached(launchArgs.ToArray(), target);
            double? readyMs = null;
            while (started.Elapsed.TotalSeconds < 30.0)
            {
                if (!PidAlive(pid))
                {
                    break;
                }
                string text;
                try
                {
                    text = File.Exists(target.LogPath) ? File.ReadAllText(target.LogPath) : "";
                }
                catch (IOException)
                {
                    text = "";
                }
                if (text.Contains(marker, StringComparison.Ordinal))
                {
                    readyMs = started.Elapsed.TotalMilliseconds;
                    break;
                }
                Thread.Sleep(10);
            }

            var row = new JsonObject { ["mode"] = mode, ["run"] = i, ["ok"] = readyMs is not null };
            if (readyMs is null)
            {
                bool alive = PidAlive(pid);
                row["error"] = alive ? "timeout waiting for marker" : "process exited early";
                if (alive)
                {
                    KillPid(pid);
                }
            }
            else
            {
                // Settle so startup video probe / first frame arrive before sampling (matches baseline).
                Thread.Sleep(TimeSpan.FromSeconds(clip is not null ? 2.5 : 1.5));
                var mem = ProcessMemory(pid);
                bool alive = PidAlive(pid);
                KillPid(pid);
                row["ready_ms"] = Math.Round(readyMs.Value);
                row["alive_after_settle"] = alive;
                if (mem is { } m)
                {
                    row["ws_mib"] = m.WsMib;
                    row["priv_mib"] = m.PrivMib;
                }
                if (!alive || mem is null)
                {
                    row["ok"] = false;
                    row["error"] = !alive ? "process exited during settle" : "memory sample failed";
                }
            }
            rows.Add((JsonNode)row);
            string detail = row["ok"]?.GetValue<bool>() == true
                ? $"ready_ms={row["ready_ms"]} ws_mib={row["ws_mib"]} priv_mib={row["priv_mib"]}"
                : $"FAILED: {row["error"]}";
            Console.WriteLine($"  bench {mode} run {i}: {detail}");
        }
    }

    string outPath = Opt(opts, "--out", "");
    outPath = outPath.Length > 0
        ? ResolveOutPath(outPath)
        : Path.Combine(Artifacts, "bench", $"bench-{targetName}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);

    var summary = new JsonObject();
    foreach (var (mode, _) in modes)
    {
        var good = rows.Where(r => r!["mode"]!.GetValue<string>() == mode && r["ok"]?.GetValue<bool>() == true)
            .ToList();
        if (good.Count == 0)
        {
            Console.WriteLine($"bench {mode}: no successful runs");
            continue;
        }
        var medians = new JsonObject
        {
            ["runs"] = good.Count,
            ["median_ready_ms"] = Math.Round(Median(good.Select(r => r!["ready_ms"]!.GetValue<double>()))),
            ["median_ws_mib"] = Median(good.Where(r => r!["ws_mib"] is not null).Select(r => r!["ws_mib"]!.GetValue<double>())),
            ["median_priv_mib"] = Median(good.Where(r => r!["priv_mib"] is not null).Select(r => r!["priv_mib"]!.GetValue<double>())),
        };
        summary[mode] = medians;
        Console.WriteLine($"bench {mode}: median_ready_ms={medians["median_ready_ms"]} " +
                          $"median_ws_mib={medians["median_ws_mib"]} median_priv_mib={medians["median_priv_mib"]} (n={good.Count})");
    }

    var evidence = new JsonObject
    {
        ["target"] = targetName,
        ["runs"] = runs,
        ["video"] = video,
        ["summary"] = summary,
        ["rows"] = rows.DeepClone(),
    };
    File.WriteAllText(outPath, evidence.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    bool passed = rows.All(r => r!["ok"]?.GetValue<bool>() == true) &&
                  rows.Count == modes.Count * Math.Max(1, runs);
    Console.WriteLine($"bench: {(passed ? "PASS" : "FAIL")} evidence={Rel(outPath)}");
    return passed ? 0 : 1;
}

// --------------------------------------------------------------------------- checks / output

static void EmitCheck(string level, string name, string detail)
{
    Checks.Add((level, name, detail));
    Console.WriteLine($"[{level}] {name}: {detail}");
}

static void Ok(string name, string detail) => EmitCheck("OK", name, detail);

static void Warn(string name, string detail) => EmitCheck("WARN", name, detail);

static void Fail(string name, string detail) => EmitCheck("FAIL", name, detail);

static string Rel(string path)
{
    try
    {
        return Path.GetRelativePath(Repo.Root, Path.GetFullPath(path)).Replace('\\', '/');
    }
    catch (Exception)
    {
        return path;
    }
}

static string SafeName(string name)
{
    string cleaned = Regex.Replace(name, "[^A-Za-z0-9._-]+", "_").Trim('.', '_');
    return cleaned.Length == 0 ? "run" : cleaned;
}

static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

static string ResolveExistingPath(string path, string error)
{
    string full = Path.IsPathFullyQualified(path) ? path : Path.Combine(Repo.Root, path);
    if (!File.Exists(full))
    {
        throw new CliExit("FAIL: " + error, 2);
    }
    return full;
}

static string? ResolveOptionalVideo(string video)
{
    if (video.Length == 0)
    {
        return null;
    }
    return ResolveExistingPath(video, $"video not found: {video}");
}

static string ResolveOutPath(string path)
{
    string full = Path.IsPathFullyQualified(path) ? path : Path.Combine(Repo.Root, path);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    return full;
}

static FileInfo? NewestSourceFile()
{
    string[] sourceRoots =
    [
        Path.Combine(Repo.Root, "src", "ClipVault.Win"),
        Path.Combine(Repo.Root, "src", "ClipVault.Core"),
    ];
    string[] suffixes = [".cs", ".xaml", ".csproj", ".manifest"];
    return sourceRoots.Where(Directory.Exists)
        .SelectMany(baseDir => Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories))
        .Where(p => suffixes.Contains(Path.GetExtension(p).ToLowerInvariant()))
        .Where(p => !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) &&
                    !p.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
        .Select(p => new FileInfo(p))
        .OrderByDescending(f => f.LastWriteTime)
        .FirstOrDefault();
}

static bool CanWriteDirectory(string path)
{
    try
    {
        string probe = Path.Combine(path, ".write-probe-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(probe, "ok");
        File.Delete(probe);
        return true;
    }
    catch (Exception)
    {
        return false;
    }
}

static bool CanCreateDirectory(string path)
{
    var dir = new DirectoryInfo(path);
    while (dir is not null && !dir.Exists)
    {
        dir = dir.Parent;
    }
    return dir is not null && CanWriteDirectory(dir.FullName);
}

static JsonObject? ProbeJson(string ffprobe, string path)
{
    var (rc, output) = RunCapture(ffprobe,
        ["-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", path], 30_000);
    if (rc != 0)
    {
        return null;
    }
    try
    {
        return JsonNode.Parse(output)?.AsObject();
    }
    catch (Exception)
    {
        return null;
    }
}

static double Median(IEnumerable<double> values)
{
    var list = values.OrderBy(v => v).ToList();
    if (list.Count == 0)
    {
        return 0;
    }
    int mid = list.Count / 2;
    return list.Count % 2 == 1 ? list[mid] : Math.Round((list[mid - 1] + list[mid]) / 2, 2);
}

// --------------------------------------------------------------------------- state

static JsonObject? ReadState()
{
    if (!File.Exists(StateFile))
    {
        return null;
    }
    try
    {
        return JsonNode.Parse(File.ReadAllText(StateFile))?.AsObject();
    }
    catch (Exception)
    {
        return null;
    }
}

static void WriteState(JsonObject state)
{
    Directory.CreateDirectory(Artifacts);
    File.WriteAllText(StateFile, state.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}

static void ClearState()
{
    try
    {
        File.Delete(StateFile);
    }
    catch (FileNotFoundException)
    {
    }
}

static JsonObject? LiveState()
{
    var state = ReadState();
    if (state is not null && state["pid"] is not null && PidAlive(Pid(state)))
    {
        return state;
    }
    return null;
}

static int Pid(JsonObject state) => state["pid"]!.GetValue<int>();

static long StateLong(JsonObject state, string key)
{
    var node = state[key];
    if (node is null)
    {
        return 0;
    }
    if (node.AsValue().TryGetValue<long>(out var asLong))
    {
        return asLong;
    }
    return (long)NodeDouble(node);
}

static double NodeDouble(JsonNode? node)
{
    if (node is null)
    {
        return 0;
    }
    switch (node.GetValueKind())
    {
        case JsonValueKind.Number:
            return node.GetValue<double>();
        case JsonValueKind.String:
            return double.TryParse(node.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                ? v
                : 0;
        default:
            return 0;
    }
}

static string? StateStr(JsonObject state, string key) => state[key]?.GetValue<string>();

static string? ConfigStr(JsonObject? config, string key) => config?[key]?.GetValue<string>();

static ulong Hwnd(JsonObject state) => (ulong)StateLong(state, "hwnd");

static void RequireExclusive(int? allowStatePid)
{
    var foreign = ClipVaultPids().Where(p => p != allowStatePid).ToList();
    if (foreign.Count > 0)
    {
        throw new CliExit("REFUSED: another ClipVault.exe instance is already running " +
                          $"(pid={string.Join(',', foreign)}). Close it or stop the harness instance with " +
                          "`dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- stop` before launching.", 2);
    }
}

// --------------------------------------------------------------------------- lifecycle

static List<int> ClipVaultPids()
{
    try
    {
        return Process.GetProcessesByName("ClipVault").Select(p => p.Id).Order().ToList();
    }
    catch (Exception)
    {
        return [];
    }
}

static bool PidAlive(int pid) => ClipVaultPids().Contains(pid);

static string PidImage(int pid)
{
    try
    {
        using var proc = Process.GetProcessById(pid);
        return proc.ProcessName + ".exe";
    }
    catch (Exception)
    {
        return "";
    }
}

static JsonObject LaunchProcess(Target target, string? video, long logOffset, bool startEdit)
{
    if (!File.Exists(target.Exe))
    {
        throw new CliExit($"target exe missing: {Rel(target.Exe)} (build first, see SKILL.md Launch)", 2);
    }
    if (target.LocateLibmpv() is null)
    {
        throw new CliExit("libmpv-2.dll not found for target root " + target.Root, 2);
    }
    var launchArgs = new List<string> { target.Exe };
    if (video is not null)
    {
        launchArgs.Add(video);
    }
    if (startEdit)
    {
        launchArgs.Add("--start-edit");
    }

    int pid = LaunchDetached(launchArgs.ToArray(), target);
    var state = new JsonObject
    {
        ["pid"] = pid,
        ["target"] = target.Name,
        ["exe"] = target.Exe,
        ["bundle_root"] = target.BundleRoot,
        ["root"] = target.Root,
        ["video"] = video,
        ["start_edit"] = startEdit,
        ["started_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
        ["log_offset"] = logOffset,
        ["hwnd"] = null,
        ["title"] = null,
    };
    WriteState(state);
    return state;
}

static int LaunchDetached(string[] argv, Target target)
{
    // The child inherits our environment, so CLIPVAULT_ROOT travels without rebuilding an env block.
    Environment.SetEnvironmentVariable("CLIPVAULT_ROOT", target.Root);
    string commandLine = string.Join(' ', argv.Select(QuoteArgument));
    var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
    if (!Native.CreateProcessW(argv[0], commandLine, IntPtr.Zero, IntPtr.Zero, false,
            Native.DetachedProcess | Native.CreateNewProcessGroup, IntPtr.Zero, Repo.Root, ref startup, out var info))
    {
        throw new CliExit($"launch failed: {Marshal.GetLastWin32Error()}", 2);
    }
    Native.CloseHandle(info.hThread);
    Native.CloseHandle(info.hProcess);
    return info.dwProcessId;
}

static string QuoteArgument(string value)
{
    if (value.Length > 0 && !value.Any(c => c is ' ' or '\t' or '"'))
    {
        return value;
    }
    return "\"" + value.Replace("\"", "\\\"") + "\"";
}

static (bool Ready, string Info) WaitReady(Target target, JsonObject state)
{
    int pid = Pid(state);
    long offset = StateLong(state, "log_offset");
    var deadline = Stopwatch.StartNew();
    const double timeout = 20.0;
    string reason = "timeout";
    while (deadline.Elapsed.TotalSeconds < timeout)
    {
        if (!PidAlive(pid))
        {
            reason = "process exited before becoming ready";
            break;
        }
        var win = FindWindow(pid);
        string delta = ReadLogDelta(target, offset);
        if (delta.Contains("mpv init failed", StringComparison.Ordinal))
        {
            reason = "log reports 'mpv init failed'";
            break;
        }
        if (state["start_edit"]?.GetValue<bool>() == true)
        {
            if (win is not null && delta.Contains("edit thumbnails ready:", StringComparison.Ordinal))
            {
                RecordWindow(state, win.Value);
                string readyLine = FirstLineContaining(delta, "edit thumbnails ready:")!;
                Thread.Sleep(600);
                if (!PidAlive(pid))
                {
                    reason = "process exited shortly after entering edit mode";
                    break;
                }
                return (true, readyLine);
            }
        }
        else if (win is not null &&
                 (delta.Contains("mpv initialized:", StringComparison.Ordinal) ||
                  delta.Contains("library ready:", StringComparison.Ordinal)))
        {
            RecordWindow(state, win.Value);
            string readyLine = FirstLineContaining(delta, "mpv initialized:") ??
                               FirstLineContaining(delta, "library ready:")!;
            // mpv initialized / library ready fires before the startup video finishes probing/loading.
            Thread.Sleep(TimeSpan.FromSeconds(state["video"]?.GetValue<string>() is null ? 0.5 : 2.5));
            if (!PidAlive(pid))
            {
                reason = "process exited shortly after mpv initialized";
                break;
            }
            return (true, readyLine);
        }
        Thread.Sleep(150);
    }
    return (false, reason);
}

static void RecordWindow(JsonObject state, (ulong Hwnd, string Title) win)
{
    state["hwnd"] = (long)win.Hwnd;
    state["title"] = win.Title;
    WriteState(state);
}

static string? FirstLineContaining(string text, string needle) =>
    text.Split('\n').FirstOrDefault(l => l.Contains(needle, StringComparison.Ordinal));

static void StopState(JsonObject? state)
{
    if (state is null)
    {
        ClearState();
        return;
    }
    if (state["pid"] is not null && PidAlive(Pid(state)))
    {
        KillPid(Pid(state));
        Console.WriteLine($"stopped pid={Pid(state)}");
    }
    ClearState();
}

static void KillPid(int pid)
{
    string image = PidImage(pid);
    if (image.Length > 0 && !image.Equals("ClipVault.exe", StringComparison.OrdinalIgnoreCase))
    {
        throw new CliExit($"REFUSED: pid {pid} is {image}, not ClipVault.exe", 2);
    }
    try
    {
        using var proc = Process.GetProcessById(pid);
        proc.Kill(entireProcessTree: true);
    }
    catch (Exception)
    {
        // already gone
    }
    for (int i = 0; i < 30; i++)
    {
        if (!PidAlive(pid))
        {
            break;
        }
        Thread.Sleep(100);
    }
}

static long LogSize(Target target)
{
    try
    {
        return new FileInfo(target.LogPath).Length;
    }
    catch (Exception)
    {
        return 0;
    }
}

static string ReadLogDelta(Target target, long offset)
{
    try
    {
        using var stream = new FileStream(target.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (offset > stream.Length)
        {
            offset = 0;
        }
        stream.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }
    catch (Exception)
    {
        return "";
    }
}

// --------------------------------------------------------------------------- native window / png

static (ulong Hwnd, string Title)? FindWindow(int pid)
{
    var found = new List<(ulong, string)>();
    Native.EnumWindows((hwnd, _) =>
    {
        Native.GetWindowThreadProcessId(hwnd, out uint owner);
        if (owner == (uint)pid && Native.IsWindowVisible(hwnd))
        {
            var buffer = new StringBuilder(512);
            Native.GetWindowTextW(hwnd, buffer, buffer.Capacity);
            if (buffer.Length > 0)
            {
                found.Add(((ulong)hwnd, buffer.ToString()));
            }
        }
        return true;
    }, IntPtr.Zero);
    return found.Count > 0 ? found[0] : null;
}

static (int Width, int Height) CaptureWindowPng(ulong hwnd, string outPath)
{
    if (!Native.GetWindowRect((IntPtr)(long)hwnd, out var rect))
    {
        throw new CliExit("GetWindowRect failed", 2);
    }
    int width = rect.Right - rect.Left;
    int height = rect.Bottom - rect.Top;
    if (width <= 0 || height <= 0)
    {
        throw new CliExit("window has empty rect", 2);
    }
    IntPtr windowDc = Native.GetWindowDC((IntPtr)(long)hwnd);
    IntPtr memoryDc = Native.CreateCompatibleDC(windowDc);
    IntPtr bitmap = Native.CreateCompatibleBitmap(windowDc, width, height);
    IntPtr previous = Native.SelectObject(memoryDc, bitmap);
    byte[] pixels = new byte[width * height * 4];
    try
    {
        if (!Native.PrintWindow((IntPtr)(long)hwnd, memoryDc, 2))
        {
            throw new CliExit("PrintWindow failed", 2);
        }
        var header = new BitmapInfoHeader
        {
            biSize = 40,
            biWidth = width,
            biHeight = -height, // top-down
            biPlanes = 1,
            biBitCount = 32,
        };
        if (Native.GetDIBits(memoryDc, bitmap, 0, (uint)height, pixels, ref header, 0) == 0)
        {
            throw new CliExit("GetDIBits failed", 2);
        }
    }
    finally
    {
        Native.SelectObject(memoryDc, previous);
        Native.DeleteObject(bitmap);
        Native.DeleteDC(memoryDc);
        Native.ReleaseDC((IntPtr)(long)hwnd, windowDc);
    }

    Png.WriteRgb32(outPath, width, height, pixels);
    return (width, height);
}

static (double WsMib, double PrivMib)? ProcessMemory(int pid)
{
    IntPtr handle = Native.OpenProcess(0x0410 /* QUERY_INFORMATION | VM_READ */, false, pid);
    if (handle == IntPtr.Zero)
    {
        return null;
    }
    try
    {
        var counters = new ProcessMemoryCounters { cb = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        if (!Native.GetProcessMemoryInfo(handle, ref counters, counters.cb))
        {
            return null;
        }
        return (Math.Round(counters.WorkingSetSize / 1048576.0, 1), Math.Round(counters.PagefileUsage / 1048576.0, 1));
    }
    finally
    {
        Native.CloseHandle(handle);
    }
}

// --------------------------------------------------------------------------- process helpers

static (int ExitCode, string Output) RunCapture(string exe, string[] exeArgs, int timeoutMs)
{
    try
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in exeArgs)
        {
            psi.ArgumentList.Add(a);
        }
        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return (1, "");
        }
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try
            {
                proc.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }
        }
        string stdout = stdoutTask.GetAwaiter().GetResult().Replace("\r\n", "\n");
        string stderr = stderrTask.GetAwaiter().GetResult().Replace("\r\n", "\n");
        return (proc.HasExited ? proc.ExitCode : 124, stdout + stderr);
    }
    catch (Exception)
    {
        return (1, "");
    }
}

static (int ExitCode, string Stdout, string Stderr) RunCaptureStreaming(string exe, string[] exeArgs, string workdir, int timeoutMs)
{
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = workdir,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in exeArgs)
    {
        psi.ArgumentList.Add(a);
    }
    using var proc = Process.Start(psi) ?? throw new CliExit($"cannot start {exe}", 2);
    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
    var stderrTask = proc.StandardError.ReadToEndAsync();
    if (!proc.WaitForExit(timeoutMs))
    {
        try
        {
            proc.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
        }
        return (124, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult() + "\nTIMEOUT after " + timeoutMs / 1000 + "s\n");
    }
    return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
}

static (int ExitCode, string Stdout, string Stderr) RunApp(Target target, string[] argv, int timeoutMs)
{
    var psi = new ProcessStartInfo(argv[0])
    {
        WorkingDirectory = Repo.Root,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in argv.Skip(1))
    {
        psi.ArgumentList.Add(a);
    }
    psi.Environment["CLIPVAULT_ROOT"] = target.Root;
    using var proc = Process.Start(psi) ?? throw new CliExit($"cannot start {argv[0]}", 2);
    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
    var stderrTask = proc.StandardError.ReadToEndAsync();
    if (!proc.WaitForExit(timeoutMs))
    {
        try
        {
            proc.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
        }
        return (124, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult() + "\nTIMEOUT after " + timeoutMs / 1000 + "s");
    }
    return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
}

static string GitLine(string workdir, params string[] gitArgs)
{
    try
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workdir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in gitArgs)
        {
            psi.ArgumentList.Add(a);
        }
        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return "";
        }
        string output = proc.StandardOutput.ReadToEnd().Trim();
        proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return proc.ExitCode == 0 ? output : "";
    }
    catch (Exception)
    {
        return "";
    }
}

// --------------------------------------------------------------------------- shared state

static class Ctx
{
    public static readonly string Artifacts = Path.Combine(Repo.Root, ".artifacts", "verify-clipvault");
    public static readonly string StateFile = Path.Combine(Artifacts, "state.json");
    public static readonly List<(string Level, string Name, string Detail)> Checks = [];

    public static readonly (string Path, int Width, int Height, string Codec, double Duration)[] TestClips =
    [
        ("testdata/clip_4k_h264.mp4", 3840, 2160, "h264", 12.0),
        ("testdata/clip_4k_hevc10.mp4", 3840, 2160, "hevc", 8.0),
    ];

    // Expected check count per scenario (measured 2026-12-16, all scenarios PASS). The helper fails
    // a run whose report count differs, so docs never have to restate these numbers — a truncated
    // or silently-extended scenario cannot pass unnoticed.
    public static readonly Dictionary<string, int> ExpectedChecks = new()
    {
        ["default"] = 23,
        ["proxy-failure"] = 6,
        ["library"] = 23,
        ["m2"] = 22,
        ["m3"] = 11,
        ["m4"] = 27,
        ["m5"] = 11,
        ["media"] = 3,
        ["eof"] = 6,
    };

    public const string UsageText = """
control-clipvault: launch, drive, inspect and clean up ClipVault for verification.

usage: dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- <command> [options]

  doctor    [--target dev|dist] [--root <dir>]
  selftest  --video <clip> --name <label> [--scenario default|proxy-failure|library|m2|m3|m4|m5|media|eof]
            [--proxy-height 480|720|1080] [--benchmark-count N] [--target dev|dist] [--root <dir>] [--fresh]
  launch    [--video <clip>] [--target dev|dist] [--root <dir>]
  screenshot --out <png>
  status
  stop
  cleanup
  capture   [--video <clip>] --out <png> [--settle <s>] [--edit] [--target dev|dist] [--root <dir>]
  pack
  bench     [--target dev|dist] [--runs N] [--video <clip>] [--out <json>]
""";
}

// --------------------------------------------------------------------------- types

sealed class CliExit(string message, int code) : Exception(message)
{
    public int Code { get; } = code;
}

static class Repo
{
    public static readonly string Root = Discover();

    static string Discover()
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) &&
                File.Exists(Path.Combine(dir.FullName, "src", "ClipVault.Win", "ClipVault.Win.csproj")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new CliExit("not inside the ClipVault repository (run from the repo root)", 2);
    }
}

sealed class Target
{
    public string Name { get; }
    public string Exe { get; }
    public string BundleRoot { get; }
    public string Root { get; }
    public JsonObject? Config { get; }

    public string ConfigPath => Path.Combine(Root, "config.json");
    public string LogPath => Path.Combine(Root, "data", "clipvault.log");
    public string ProxiesDir => Path.Combine(Root, "proxies");
    public bool IsolatedRoot => !string.Equals(Path.GetFullPath(Root), Path.GetFullPath(BundleRoot), StringComparison.OrdinalIgnoreCase);

    public Target(string name, string? rootOverride)
    {
        Name = name;
        Exe = name switch
        {
            "dev" => Path.Combine(Repo.Root, "src", "ClipVault.Win", "bin", "Debug", CsprojTfm(), CsprojRid(), "ClipVault.exe"),
            "dist" => Path.Combine(Repo.Root, "dist", "ClipVault", "ClipVault.exe"),
            _ => throw new CliExit($"unknown target: {name}", 2),
        };
        BundleRoot = ResolveBundleRoot();
        Root = rootOverride is null ? BundleRoot : Path.GetFullPath(rootOverride);
        Config = LoadConfig();
    }

    public string? Ffmpeg => LocateExeTool("ffmpegPath", "ffmpeg.exe");

    public string? Ffprobe => LocateExeTool("ffprobePath", "ffprobe.exe");

    public string? LocateLibmpv()
    {
        string? over = Config?["libmpvPath"]?.GetValue<string>();
        if (!string.IsNullOrEmpty(over) && File.Exists(over))
        {
            return over;
        }
        foreach (var candidate in new[]
                 {
                     Path.Combine(Root, "runtime", "libmpv", "win-x64", "libmpv-2.dll"),
                     Path.Combine(Root, "runtime", "libmpv", "libmpv-2.dll"),
                     Path.Combine(BundleRoot, "runtime", "libmpv", "win-x64", "libmpv-2.dll"),
                     Path.Combine(BundleRoot, "runtime", "libmpv", "libmpv-2.dll"),
                     Path.Combine(Path.GetDirectoryName(Exe)!, "libmpv-2.dll"),
                 })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    static string CsprojTfm()
    {
        string csproj = Path.Combine(Repo.Root, "src", "ClipVault.Win", "ClipVault.Win.csproj");
        var match = Regex.Match(File.ReadAllText(csproj), "<TargetFramework>([^<]+)</TargetFramework>");
        if (!match.Success)
        {
            throw new CliExit($"cannot read <TargetFramework> from {csproj}", 2);
        }
        return match.Groups[1].Value.Trim();
    }

    static string CsprojRid()
    {
        string csproj = Path.Combine(Repo.Root, "src", "ClipVault.Win", "ClipVault.Win.csproj");
        var match = Regex.Match(File.ReadAllText(csproj), "<RuntimeIdentifier>([^<]+)</RuntimeIdentifier>");
        return match.Success ? match.Groups[1].Value.Trim() : "win-x64";
    }

    string ResolveBundleRoot()
    {
        // Mirrors AppPaths.ResolveBundleRoot: first ancestor of the exe directory that has runtime/libmpv.
        var dir = new DirectoryInfo(Path.GetDirectoryName(Exe)!);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "runtime", "libmpv")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return Path.GetDirectoryName(Exe)!;
    }

    JsonObject? LoadConfig()
    {
        if (!File.Exists(ConfigPath))
        {
            return null;
        }
        try
        {
            return JsonNode.Parse(File.ReadAllText(ConfigPath))?.AsObject();
        }
        catch (Exception)
        {
            return null;
        }
    }

    string? LocateExeTool(string overrideKey, string exeName)
    {
        string? over = Config?[overrideKey]?.GetValue<string>();
        if (!string.IsNullOrEmpty(over) && File.Exists(over))
        {
            return over;
        }
        string bundled = Path.Combine(BundleRoot, "runtime", "ffmpeg", exeName);
        if (File.Exists(bundled))
        {
            return bundled;
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string candidate = Path.Combine(dir.Trim().Trim('"'), exeName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }
}

static class Png
{
    static readonly uint[] CrcTable = BuildCrcTable();

    public static void WriteRgb32(string path, int width, int height, byte[] bgra)
    {
        int stride = width * 4;
        var raw = new byte[height * (1 + width * 3)];
        int at = 0;
        for (int y = 0; y < height; y++)
        {
            raw[at++] = 0; // filter type 0
            int rowStart = y * stride;
            for (int x = 0; x < width; x++)
            {
                int p = rowStart + x * 4;
                raw[at++] = bgra[p + 2]; // B -> R
                raw[at++] = bgra[p + 1]; // G
                raw[at++] = bgra[p];     // R -> B
            }
        }

        byte[] compressed;
        using (var buffer = new MemoryStream())
        {
            using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw, 0, raw.Length);
            }
            compressed = buffer.ToArray();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = File.Create(path);
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        WriteBigEndian(ihdr, 0, (uint)width);
        WriteBigEndian(ihdr, 4, (uint)height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // color type: truecolor
        WriteChunk(file, "IHDR", ihdr);
        WriteChunk(file, "IDAT", compressed);
        WriteChunk(file, "IEND", []);
    }

    static void WriteChunk(Stream target, string tag, byte[] data)
    {
        var length = new byte[4];
        WriteBigEndian(length, 0, (uint)data.Length);
        target.Write(length);
        byte[] tagBytes = Encoding.ASCII.GetBytes(tag);
        target.Write(tagBytes);
        target.Write(data);
        uint crc = Crc32(tagBytes, 0, tagBytes.Length, 0xFFFFFFFFu);
        crc = Crc32(data, 0, data.Length, crc);
        var crcBytes = new byte[4];
        WriteBigEndian(crcBytes, 0, crc ^ 0xFFFFFFFFu);
        target.Write(crcBytes);
    }

    static uint Crc32(byte[] data, int offset, int count, uint seed)
    {
        uint crc = seed;
        for (int i = 0; i < count; i++)
        {
            crc = CrcTable[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }

    static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }

    static void WriteBigEndian(byte[] target, int offset, uint value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }
}

static class Native
{
    public const uint DetachedProcess = 0x00000008;
    public const uint CreateNewProcessGroup = 0x00000200;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetWindowDC(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines,
        byte[] bits, ref BitmapInfoHeader header, uint usage);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("psapi.dll", SetLastError = true)]
    public static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCounters counters, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateProcessW(string applicationName, string commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags,
        IntPtr environment, string currentDirectory, ref StartupInfo startupInfo, out ProcessInformation processInformation);
}

[StructLayout(LayoutKind.Sequential)]
struct StartupInfo
{
    public int cb;
    public string? lpReserved;
    public string? lpDesktop;
    public string? lpTitle;
    public int dwX;
    public int dwY;
    public int dwXSize;
    public int dwYSize;
    public int dwXCountChars;
    public int dwYCountChars;
    public int dwFillAttribute;
    public int dwFlags;
    public short wShowWindow;
    public short cbReserved2;
    public IntPtr lpReserved2;
    public IntPtr hStdInput;
    public IntPtr hStdOutput;
    public IntPtr hStdError;
}

[StructLayout(LayoutKind.Sequential)]
struct ProcessInformation
{
    public IntPtr hProcess;
    public IntPtr hThread;
    public int dwProcessId;
    public int dwThreadId;
}

[StructLayout(LayoutKind.Sequential)]
struct ProcessMemoryCounters
{
    public uint cb;
    public uint PageFaultCount;
    public nuint PeakWorkingSetSize;
    public nuint WorkingSetSize;
    public nuint QuotaPeakPagedPoolUsage;
    public nuint QuotaPagedPoolUsage;
    public nuint QuotaPeakNonPagedPoolUsage;
    public nuint QuotaNonPagedPoolUsage;
    public nuint PagefileUsage;
    public nuint PeakPagefileUsage;
}

[StructLayout(LayoutKind.Sequential)]
struct BitmapInfoHeader
{
    public int biSize;
    public int biWidth;
    public int biHeight;
    public short biPlanes;
    public short biBitCount;
    public int biCompression;
    public int biSizeImage;
    public int biXPelsPerMeter;
    public int biYPelsPerMeter;
    public int biClrUsed;
    public int biClrImportant;
}
