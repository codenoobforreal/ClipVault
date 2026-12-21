#!/usr/bin/env dotnet
// Guard rails for mistakes this repo has already made twice. Each rule states the forbidden pattern, scope and fix (errors repeat the fix).
// "[both trees]" = also re-checked under `--ref <git-ref>` to prove it catches the real historical mistake; "[working tree]" = current checkout only (skipped for `--ref`). Rules without a tag scan HEAD only.
//   1. FFmpeg/FFprobe process plumbing only in Media/MediaProcess.cs; the only other allowed Process.Start is the shell association in Library/SystemPlayer.cs. [both trees]
//   5. Commit subjects are Chinese (Conventional prefixes stay untranslated); enforced by .githooks/commit-msg via `--commit-msg <file>`.
//   6. Color literals only in Theme/Tokens.xaml and App.xaml only merges resource dictionaries: no hex or named colors in views/C#, XAML brush tokens use {ThemeResource Key} (styles stay {StaticResource StyleKey}). [both trees]
//   8. runtime/ffmpeg/ shared runtime is replaced as a set: if avcodec-*.dll exists, ffmpeg.exe/ffprobe.exe must import exactly the av*/sw*/postproc DLL set present; no missing DLL, no stray DLL from another series. [working tree]
//   9. No #pragma warning disable in src/ (TreatWarningsAsErrors is on): migrate the API. [both trees]
//  11. Strict gate stays in Directory.Build.props: AnalysisMode=Recommended|All + TreatWarningsAsErrors=true; root keeps .editorconfig; no NoWarn CA/IDE/CS ids and no dotnet_diagnostic.<ID>.severity = none|silent|suggestion. [working tree]
//  13. Every script path mentioned in a live surface (README/AGENTS/GLOSSARY, scripts/, .agents/) exists; the error names the missing path. [working tree]
//  17. .git/config holds no credentials (http.*.extraheader, *-access-token, token prefixes, URL userinfo); transport uses the SSH deploy key, short-lived tokens via -c only. [working tree]
//  18. No private keys in the tracked tree (*.pem/*.key/*.pfx/*.p12); GitHub App key stays in ~/.ssh/. [working tree]
//  21. Each .agents/skills/verify-clipvault/features/*.md (except README.md) keeps H1 + exact H2 order: Sub-features, How to get to it (user POV), Driving it with control-clipvault, Gotchas. Contract lives here, not in features/README.md. [working tree]
//  27. Supported video extensions live only in VideoFormats.Extensions / IsVideoPath (src/ClipVault.Core/Media/VideoFormats.cs); SystemPlayer.Open rejects non-video. [both trees]
//  28. XAML conventions: every interactive control carries a non-empty AutomationProperties.AutomationId, and views use built-in text styles (Caption/Body/BodyStrong/SubtitleTextBlockStyle) instead of FontSize literals. [both trees]
//  30. Production WinUI code never calls synchronous LibraryWorkspace I/O on the UI thread (UseStore / RefreshFromStore / ApplyFilter / ResetFilter / LoadMore / SaveSelectedMetadata / DeleteSelectedCore / Reload*); use *Async or AttachStore. Sync methods stay for SelfTest/, Validation/ and windowless Verification. [both trees]
//  32. Every AppWindow.Resize call scales DIP dimensions by Win32.GetDpiForWindow(hwnd)/96. [both trees]
//  36. KeyframeSession may only be created in src/ClipVault.Win/EditSessionController.cs; open and playback paths must not parse keyframes; selftests guard both. [both trees]
//  37. Keyframe/cache tuning defaults and ranges live only in AppConfig (Default*/Min*/Max* constants): no numeric literals in media layer or settings dialog, no second Default* constant. [both trees]
//  38. Automated selftests never launch the OS shell association: Core.Verification and src/ClipVault.Win/SelfTest pass a launcher callback to SystemPlayer.Open (never null); M4-style button checks set SystemOpenLauncherOverride first; production's user-initiated shell open stays intact. [both trees]
//  41. Selftest evidence detail must be built from snapshot locals: the detail argument of report.AddCheck(name, passed, detail) in src/ClipVault.Win/SelfTest/MainWindow.SelfTest*.cs and src/ClipVault.Core/Verification/*.cs must not read mutable window/VM/timeline/player members or live LibraryWorkspace/LibraryViewModel variables; copy the message/range/index/selection/count into locals at assertion/action time, then build the detail string from those locals. [both trees]
//  44. SettingsDialog builds its result from a cloned base config, never `new AppConfig`: constructing from scratch silently drops fields not shown in the form; start from current.Clone() (and imported.Clone() after import). [both trees]
//
//   [已退役] 2/4/7/10/12/15/16/19/20/22/23/24/25/26/29/31/33/34/35/39/40/42/43：由编译器/访问修饰符、Directory.Build.props、.gitattributes、git hook、运行期断言或测试替代；编号不复用。
//
// Usage (repo root; needs only the .NET SDK):
//   dotnet run scripts/check-repeated-mistakes.cs                     # working tree
//   dotnet run scripts/check-repeated-mistakes.cs -- --ref <git-ref>  # historical tree (proof)
//   dotnet run scripts/check-repeated-mistakes.cs -- --commit-msg <file>  # one commit message (hook)
//   dotnet run scripts/check-repeated-mistakes.cs -- --fresh          # ignore the working-tree PASS stamp
//
// Working-tree PASS is recorded in .artifacts/guard-rails/stamp.json keyed by an input fingerprint (scanned files + git state + this script's own content).
// gate's rules step and .githooks/pre-commit share that one record, so the hook does not rescan a tree gate just proved; any input change invalidates it, FAIL never stores a record, and --fresh forces a real rescan.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

const string CoreSrc = "src/ClipVault.Core";
const string WinSrc = "src/ClipVault.Win";
const string Csproj = WinSrc + "/ClipVault.Win.csproj";
const string TokensFile = WinSrc + "/Theme/Tokens.xaml";
const string VideoFormatsFile = CoreSrc + "/Media/VideoFormats.cs";
const string AppXaml = WinSrc + "/App.xaml";
const string FfmpegRuntimeDir = "runtime/ffmpeg";
const int CommitCount = 20;
const string PassSummary = "media process boundary, commit-message, color-token, warning-pragma, strict-build, script-reference, ffmpeg-runtime, git-config-credential, private-key, feature-recipe-format, xaml-conventions, video-format-source, ui-async-store, dpi-scaled-window, keyframe-session-scope, keyframe-settings-source, selftest-shell-boundary, selftest-evidence-snapshot, and settings-dialog-config-clone rules intact";

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);
string? gitRef = null, commitMsgPath = null;
bool fresh = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-h" or "--help":
            Console.WriteLine("Repeated-mistake guard rails; the numbered rule list is the header comment of scripts/check-repeated-mistakes.cs.");
            Console.WriteLine("  --ref <git-ref>        scan that commit's tree instead of the working tree");
            Console.WriteLine("  --commit-msg <file>    check one commit message file (used by .githooks/commit-msg)");
            Console.WriteLine("  --fresh                ignore the working-tree PASS stamp and rescan");
            return 0;
        case "--fresh":
            fresh = true;
            break;
        case "--ref":
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("--ref needs a git ref (commit, tag or branch)");
                return 2;
            }
            gitRef = args[++i];
            break;
        case "--commit-msg":
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("--commit-msg needs the path git passed to the hook (e.g. .git/COMMIT_EDITMSG)");
                return 2;
            }
            commitMsgPath = args[++i];
            break;
        default:
            Console.Error.WriteLine($"unknown argument '{args[i]}' (try --help)");
            return 2;
    }
}

// 提交信息校验不需要工作区，先于仓库根目录解析执行：hook 里越早失败越省时间。
if (commitMsgPath is not null)
{
    string subject = ReadCommitSubject(commitMsgPath);
    string? problem = CommitSubjectProblem(subject);
    if (problem is not null)
    {
        Console.WriteLine($"FAIL [commit-msg] {problem}");
        return 1;
    }
    Console.WriteLine($"PASS [commit-msg] 中文主题 + 未翻译的 Conventional 前缀：'{subject}'");
    return 0;
}

var errors = new List<string>();
string root;
try
{
    root = FindRepoRoot(Environment.CurrentDirectory);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"FAIL: {ex.Message}");
    return 2;
}
string stampPath = Path.Combine(root, ".artifacts", "guard-rails", "stamp.json");
string? fingerprint = null;
if (gitRef is null)
{
    fingerprint = WorkingTreeFingerprint(root);
    if (!fresh && TryReadStamp(stampPath, fingerprint) is { } stampFinishedAt)
    {
        Console.WriteLine($"PASS [working tree] {PassSummary}（REUSE 沿用 {stampFinishedAt} 的 PASS，记录 .artifacts/guard-rails/stamp.json）");
        return 0;
    }
}

try
{
    foreach (var list in new List<string>[]
    {
        CheckSource(root, gitRef),
        CheckVideoFormatSource(root, gitRef),
        CheckXamlAccessibility(root, gitRef),
        CheckUiAsyncStoreCalls(root, gitRef),
        CheckDpiScaledResize(root, gitRef),
        CheckColors(root, gitRef),
        CheckWarningPragmas(root, gitRef),
        CheckKeyframeSessionScope(root, gitRef),
        CheckKeyframeSettingsSource(root, gitRef),
        CheckSelftestShellBoundary(root, gitRef),
        CheckSelftestEvidenceSnapshot(root, gitRef),
        CheckSettingsDialogConfigSource(root, gitRef),
    })
    {
        errors.AddRange(list);
    }
    if (gitRef is null)
    {
        foreach (var list in new List<string>[]
        {
            CheckFfmpegRuntime(root),
            CheckStrictGate(root),
            CheckScriptReferences(root),
            CheckGitConfigCredentials(root),
            CheckPrivateKeys(root),
            CheckFeatureRecipeFormat(root),
        })
        {
            errors.AddRange(list);
        }
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"FAIL: checker error: {ex.Message}");
    return 2;
}

string where = gitRef is null ? "working tree" : $"ref {gitRef}";
if (errors.Count > 0)
{
    if (fingerprint is not null) DeleteStampFile(stampPath);
    Console.WriteLine($"FAIL [{where}] {errors.Count} repeated-mistake violation(s):");
    foreach (var err in errors.Take(300)) Console.WriteLine("  " + err);
    if (errors.Count > 60) Console.WriteLine($"  ... and {errors.Count - 300} more");
    return 1;
}
if (fingerprint is not null) SaveStampFile(stampPath, fingerprint);
Console.WriteLine($"PASS [{where}] {PassSummary}");
return 0;

// --------------------------------------------------------------------------- helpers

static List<string> Collect(Action<List<string>> body)
{
    var e = new List<string>();
    body(e);
    return e;
}

static IEnumerable<(int No, string Line)> Numbered(string text)
{
    var lines = SplitLines(text);
    for (int i = 0; i < lines.Length; i++)
        yield return (i + 1, lines[i]);
}

static void ForLines(
    IEnumerable<(string Rel, string Text)> files,
    Action<string, int, string> visit,
    Func<string, bool>? filter = null)
{
    foreach (var (rel, text) in files)
    {
        if (filter is not null && !filter(rel)) continue;
        foreach (var (no, line) in Numbered(text)) visit(rel, no, line);
    }
}

static bool InObjBinRel(string rel) => rel.Contains("/obj/") || rel.Contains("/bin/");

static IEnumerable<string> WalkFiles(string root, string[] skipped)
{
    var pending = new Stack<string>();
    pending.Push(root);
    while (pending.Count > 0)
    {
        string dir = pending.Pop();
        foreach (var sub in Directory.EnumerateDirectories(dir))
            if (!skipped.Contains(Path.GetFileName(sub)))
                pending.Push(sub);
        foreach (var file in Directory.EnumerateFiles(dir))
            yield return file;
    }
}

static string ReadTracked(string root, string? gitRef, string rel) =>
    gitRef is not null ? RunGit(root, ["show", $"{gitRef}:{rel}"], throwOnError: false)
    : (File.Exists(Path.Combine(root, rel)) ? File.ReadAllText(Path.Combine(root, rel)) : "");

static string? ReadTrackedOrNull(string root, string? gitRef, string rel)
{
    if (gitRef is not null)
    {
        string shown = RunGit(root, ["show", $"{gitRef}:{rel}"], throwOnError: false);
        return shown.Length == 0 ? null : shown;
    }
    string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
    return File.Exists(path) ? File.ReadAllText(path) : null;
}

// --------------------------------------------------------------------------- PASS stamp

static string WorkingTreeFingerprint(string root)
{
    string[] skippedDirs = [".git", "bin", "obj", ".artifacts", "dist", ".scratch"];
    string[] coarseDirs = ["runtime", "testdata", "data", "proxies", "thumbs", "backups", "licenses"];
    var files = WalkFiles(root, skippedDirs).ToList();
    files.Sort(StringComparer.Ordinal);
    var manifest = new StringBuilder();
    foreach (var path in files)
    {
        string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        manifest.Append(rel);
        bool isFfmpegExe = rel.StartsWith("runtime/ffmpeg/", StringComparison.Ordinal) &&
            (rel.EndsWith("/ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
             rel.EndsWith("/ffprobe.exe", StringComparison.OrdinalIgnoreCase));
        bool isCoarse = coarseDirs.Any(d => rel == d || rel.StartsWith(d + "/", StringComparison.Ordinal));
        if (isCoarse && !isFfmpegExe)
        {
            // 大二进制/运行时目录只记大小与修改时间（规则 8 只读 exe 的导入表，DLL 只看文件名）。
            var info = new FileInfo(path);
            manifest.Append('\0').Append(info.Length).Append('\0').Append(info.LastWriteTimeUtc.Ticks);
        }
        else
        {
            manifest.Append('\0').Append(FileContentHash(path));
        }
        manifest.Append('\n');
    }
    string[] gitTokens =
    [
        "head=" + RunGit(root, ["rev-parse", "HEAD"], throwOnError: false).Trim(),
        "branch=" + RunGit(root, ["rev-parse", "--abbrev-ref", "HEAD"], throwOnError: false).Trim(),
        "hooks=" + RunGit(root, ["config", "--get", "core.hooksPath"], throwOnError: false).Trim(),
        "subjects=" + RunGit(root, ["log", $"-{CommitCount}", "--format=%s"], throwOnError: false),
        "tracked=" + RunGit(root, ["ls-files"], throwOnError: false),
        "config=" + RunGit(root, ["config", "--local", "--list"], throwOnError: false),
        "status=" + NormalizedStatus(root),
    ];
    foreach (var token in gitTokens) manifest.Append("git:").Append(token.Replace("\r", "")).Append('\n');
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.ToString())));
}

static string NormalizedStatus(string root)
{
    var entries = new List<string>();
    foreach (var raw in SplitLines(RunGit(root, ["status", "--porcelain=v1", "--untracked-files=all"], throwOnError: false)))
    {
        if (raw.Length < 4) continue;
        // 去掉 XY 两列状态位：git add 前后（未暂存 <-> 已暂存）同一改动集保持同一指纹。
        entries.Add(raw[3..].Trim());
    }
    entries.Sort(StringComparer.Ordinal);
    return string.Join('|', entries);
}

static string FileContentHash(string path)
{
    try
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    catch (Exception)
    {
        // 读不到的文件给一次性盐值：本次指纹无法与旧记录匹配，不会基于不确定输入复用。
        return "unreadable-" + Guid.NewGuid().ToString("N");
    }
}

static string? TryReadStamp(string stampPath, string fingerprint)
{
    if (!File.Exists(stampPath)) return null;
    try
    {
        var node = JsonNode.Parse(File.ReadAllText(stampPath));
        if (node?["passed"]?.GetValue<bool>() == true &&
            node?["fingerprint"]?.GetValue<string>() == fingerprint &&
            node?["finishedAt"]?.GetValue<string>() is { Length: > 0 } finishedAt)
        {
            return finishedAt;
        }
    }
    catch (Exception)
    {
        // 记录损坏按无记录处理，重新扫描并覆盖
    }
    return null;
}

static void SaveStampFile(string stampPath, string fingerprint)
{
    Directory.CreateDirectory(Path.GetDirectoryName(stampPath)!);
    var node = new JsonObject
    {
        ["fingerprint"] = fingerprint,
        ["passed"] = true,
        ["finishedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
    };
    File.WriteAllText(stampPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
}

static void DeleteStampFile(string stampPath)
{
    try
    {
        if (File.Exists(stampPath)) File.Delete(stampPath);
    }
    catch (IOException)
    {
        // 旧记录删除失败不影响本次结论
    }
}


static string CodeOnly(string line) => new Regex(@"\$?""(?:[^""\\]|\\.)*""").Replace(line, "\"\"");

static List<string> CheckSource(string root, string? gitRef) => Collect(e =>
{
    var processRe = new Regex(@"\bnew\s+ProcessStartInfo\b|\bProcess\.Start\s*\(");
    string[] processAllowed = [$"{CoreSrc}/Media/MediaProcess.cs", $"{CoreSrc}/Library/SystemPlayer.cs"];
    foreach (var (rel, text) in SourceFiles(root, gitRef))
        foreach (var (lineno, line) in Numbered(text))
        {
            var code = CodeOnly(line);
            if (processRe.IsMatch(code) && !processAllowed.Contains(rel))
                e.Add($"{rel}:{lineno}: FFmpeg/FFprobe process plumbing here; use Media/MediaProcess.cs (shell association belongs in Library/SystemPlayer.cs)");
        }
});




// 规则 5 的唯一判定器：历史扫描（CheckCommits）与 .githooks/commit-msg 共用，避免 hook 和门禁各写一份正则后慢慢漂移。
static string? CommitSubjectProblem(string subject)
{
    var conventionalPrefixRe = new Regex("^(?:merge: )?[a-z]+(?:\\([a-z0-9._-]+\\))?: ");
    var cjkRe = new Regex(@"[\u4e00-\u9fff]");
    if (subject.Length == 0) return "提交信息为空；写 <type>(<scope>): <中文主题>（前缀与 scope 不翻译）";
    if (cjkRe.IsMatch(conventionalPrefixRe.Replace(subject, ""))) return null;
    return $"提交主题不是中文：'{subject}'；保留 Conventional Commits 前缀与 scope 原文，只把前缀之后的主题写成中文，例如 `fix(playback): 片尾状态不再卡在重播`";
}

// git 把提交信息写在 .git/COMMIT_EDITMSG：首行是主题，'#' 开头是注释。
static string ReadCommitSubject(string path)
{
    if (!File.Exists(path)) return "";
    foreach (var line in File.ReadAllLines(path))
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
        return trimmed;
    }
    return "";
}


static List<string> CheckColors(string root, string? gitRef) => Collect(e =>
{
    var hexRe = new Regex("#[0-9A-Fa-f]{6}\\b");
    var namedColorRe = new Regex(@"\b(Background|Foreground|BorderBrush|Fill|Stroke|Color)=""\s*([A-Za-z]+)\s*""");
    var staticTokenRe = new Regex(@"\{StaticResource\s+([A-Za-z0-9_.]+)\}");
    string tokensText = ReadTracked(root, gitRef, TokensFile);
    var tokenKeys = new HashSet<string>(
        Regex.Matches(tokensText, "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value),
        StringComparer.Ordinal);
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.xaml", "*.cs"]))
    {
        if (rel == TokensFile) continue;
        bool isXaml = rel.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
        foreach (var (lineno, line) in Numbered(text))
        {
            var m = hexRe.Match(line);
            if (m.Success)
            {
                e.Add($"{rel}:{lineno}: hardcoded color literal '{m.Value}'; add an alias token in {TokensFile} and reference it with {{ThemeResource Key}} (XAML) or the merged Theme/Tokens.xaml ResourceDictionary (C#)");
                continue;
            }
            if (!isXaml) continue;
            var named = namedColorRe.Match(line);
            if (named.Success)
                e.Add($"{rel}:{lineno}: 视图直接写了颜色值 {named.Value}；在 {TokensFile} 加别名 token（如 Bg.Video），" +
                      "XAML 用 {ThemeResource Key} 引用，不要写 Black/White 等颜色名");
            foreach (Match sm in staticTokenRe.Matches(line))
            {
                string key = sm.Groups[1].Value;
                if (!tokenKeys.Contains(key)) continue; // 文本样式等非颜色资源允许 StaticResource
                e.Add($"{rel}:{lineno}: 颜色/刷子 token '{key}' 用了 {{StaticResource}}；改 {{ThemeResource {key}}}，" +
                      "主题变化时才会重新求值（TextBlockStyle 等样式仍用 StaticResource）");
            }
        }
    }
    var appStaticResRe = new Regex(@"\{StaticResource\s");
    string appText = ReadTracked(root, gitRef, AppXaml);
    foreach (var (lineno, line) in Numbered(appText))
        if (appStaticResRe.IsMatch(line))
            e.Add($"{AppXaml}:{lineno}: StaticResource in App.xaml; App.xaml 只合并资源字典，token 放 Theme/Tokens.xaml（视图里的 StaticResource 不受此限制）");
});



static List<string> CheckWarningPragmas(string root, string? gitRef) => Collect(e =>
{
    var pragmaRe = new Regex(@"#pragma\s+warning\s+(?:disable|restore)\b");
    ForLines(SourceFiles(root, gitRef), (rel, lineno, line) =>
    {
        var m = pragmaRe.Match(line);
        if (m.Success)
            e.Add($"{rel}:{lineno}: '{m.Value}' suppresses a warning; TreatWarningsAsErrors is on in {Csproj} — migrate the obsolete API instead (e.g. e.Data->e.DataTransfer, Watermark->PlaceholderText), never #pragma warning disable");
    });
});


static List<string> CheckFfmpegRuntime(string root) => Collect(e =>
{
    var ffmpegDllRe = new Regex(@"^(avcodec|avdevice|avfilter|avformat|avutil|postproc|swresample|swscale)-\d+\.dll$");
    var runtime = Path.Combine(root, FfmpegRuntimeDir);
    if (!Directory.Exists(runtime)) return;
    var dlls = Directory.EnumerateFiles(runtime)
        .Select(p => Path.GetFileName(p).ToLowerInvariant())
        .Where(n => ffmpegDllRe.IsMatch(n))
        .ToHashSet();
    string[] exes = ["ffmpeg.exe", "ffprobe.exe"];
    if (dlls.Count == 0 && !exes.Any(e => File.Exists(Path.Combine(runtime, e)))) return; // static-build layout or empty dir
    foreach (var exeName in exes)
    {
        var exePath = Path.Combine(runtime, exeName);
        if (!File.Exists(exePath))
        {
            e.Add($"{FfmpegRuntimeDir}/{exeName}: missing while shared runtime DLLs are present; replace the FFmpeg shared runtime as a whole set (exe + all av*/sw*/postproc DLLs), not file by file");
            continue;
        }
        var needed = PeDllImports(exePath).Where(n => ffmpegDllRe.IsMatch(n)).ToHashSet();
        foreach (var missing in needed.Except(dlls).Order(StringComparer.Ordinal))
            e.Add($"{FfmpegRuntimeDir}/{exeName}: imports {missing} which are absent from {FfmpegRuntimeDir}/; the shared runtime was partially replaced — copy the whole set (exe + all av*/sw*/postproc DLLs) from one build, then run doctor");
        foreach (var extra in dlls.Except(needed).Order(StringComparer.Ordinal))
            e.Add($"{FfmpegRuntimeDir}: stray DLL(s) {extra} not imported by {exeName}; delete the leftovers from the previous build so the runtime stays one consistent set");
    }
});



static List<string> CheckStrictGate(string root) => Collect(e =>
{
    string propsRel = "Directory.Build.props";
    string propsPath = Path.Combine(root, propsRel);
    if (!File.Exists(propsPath))
    {
        e.Add($"{propsRel}: missing; the strict build gate (AnalysisMode + TreatWarningsAsErrors) lives there and is inherited by every project");
        return;
    }
    string props = File.ReadAllText(propsPath);
    var analysisMode = new Regex(@"<AnalysisMode>\s*([A-Za-z]+)\s*</AnalysisMode>").Match(props);
    if (!analysisMode.Success)
        e.Add($"{propsRel}: missing <AnalysisMode>; keep it at Recommended — the strict build gate is what makes analyzer checks fail the build");
    else if (analysisMode.Groups[1].Value is not ("Recommended" or "All"))
        e.Add($"{propsRel}: <AnalysisMode>{analysisMode.Groups[1].Value}</AnalysisMode> weakens the gate; keep Recommended or All (lowering it is a review decision, not a fix)");
    if (!new Regex(@"<TreatWarningsAsErrors>\s*true\s*</TreatWarningsAsErrors>").IsMatch(props))
        e.Add($"{propsRel}: <TreatWarningsAsErrors>true</TreatWarningsAsErrors> is required; without it analyzer warnings never fail the build and the gate is decorative");
    var noWarnRe = new Regex(@"<NoWarn>\s*([^<]*)</NoWarn>");
    var analyzerIdRe = new Regex(@"(CA|IDE|CS)\d{3,4}");
    string[] projectFiles = [propsRel, Csproj, CoreSrc + "/ClipVault.Core.csproj", "tests/ClipVault.Tests/ClipVault.Tests.csproj"];
    foreach (string rel in projectFiles)
    {
        string path = Path.Combine(root, rel);
        if (!File.Exists(path)) continue;
        var noWarn = noWarnRe.Match(File.ReadAllText(path));
        if (noWarn.Success && analyzerIdRe.IsMatch(noWarn.Groups[1].Value))
            e.Add($"{rel}: <NoWarn>{noWarn.Groups[1].Value.Trim()}</NoWarn> switches analyzer rules off; fix the diagnostic instead of muting ids");
    }
    var editorconfigPath = Path.Combine(root, ".editorconfig");
    if (!File.Exists(editorconfigPath))
        e.Add(".editorconfig: missing at repo root; the format/style baseline lives there (see scripts/gate.cs --full, which verifies it via dotnet format --verify-no-changes)");
    else
    {
        var mute = new Regex(@"dotnet_diagnostic\.([A-Za-z]+\d+)\.severity\s*=\s*(none|silent|suggestion)", RegexOptions.IgnoreCase);
        var editorLines = SplitLines(File.ReadAllText(editorconfigPath));
        for (int i = 0; i < editorLines.Length; i++)
        {
            var m = mute.Match(editorLines[i]);
            if (m.Success)
                e.Add($".editorconfig:{i + 1}: {m.Groups[1].Value} is set to '{m.Groups[2].Value}'; neutralised rules are not a gate — fix the diagnostic");
        }
    }
});




static List<string> CheckScriptReferences(string root) => Collect(e =>
{
    var referenceRe = new Regex(@"((?:\.agents/skills/verify-clipvault/)?scripts/[A-Za-z0-9_.-]+\.(?:cs|py|sh|ps1))");
    foreach (var (rel, text) in LiveSurfaceFiles(root, null))
        foreach (var (lineno, line) in Numbered(text))
            foreach (Match match in referenceRe.Matches(line))
            {
                string referenced = match.Groups[1].Value;
                if (File.Exists(Path.Combine(root, referenced))) continue;
                e.Add($"{rel}:{lineno}: 引用了不存在的脚本 {referenced}；脚本已全部是 C# file-based app，改成真实文件名（或删掉这条过时引用），文档与脚本必须同名同语言");
            }
});




static List<string> PeDllImports(string path)
{
    var names = new List<string>();
    var data = File.ReadAllBytes(path);
    if (data.Length < 0x40) return names;
    int eLfanew = BitConverter.ToInt32(data, 0x3C);
    if (eLfanew < 0 || eLfanew + 24 > data.Length || !data.AsSpan(eLfanew, 4).SequenceEqual("PE\0\0"u8)) return names;
    int nSections = BitConverter.ToUInt16(data, eLfanew + 6);
    int optSize = BitConverter.ToUInt16(data, eLfanew + 20);
    int opt = eLfanew + 24;
    ushort magic = BitConverter.ToUInt16(data, opt);
    int ddOff = opt + (magic == 0x20B ? 112 : 96);
    if (ddOff + 16 > data.Length) return names;
    uint importRva = BitConverter.ToUInt32(data, ddOff + 8);
    int secOff = opt + optSize;
    var sections = new List<(uint VSize, uint VAddr, uint RawSize, uint RawPtr)>();
    for (int i = 0; i < nSections; i++)
    {
        int at = secOff + i * 40;
        if (at + 24 > data.Length) return names;
        sections.Add((
            BitConverter.ToUInt32(data, at + 8),
            BitConverter.ToUInt32(data, at + 12),
            BitConverter.ToUInt32(data, at + 16),
            BitConverter.ToUInt32(data, at + 20)));
    }
    long RvaToOff(uint rva)
    {
        foreach (var s in sections)
            if (s.VAddr <= rva && rva < s.VAddr + Math.Max(s.VSize, s.RawSize))
                return s.RawPtr + (rva - s.VAddr);
        return -1;
    }
    long off = RvaToOff(importRva);
    if (off < 0) return names;
    while (off + 20 <= data.Length)
    {
        uint nameRva = BitConverter.ToUInt32(data, (int)off + 12);
        if (nameRva == 0) break;
        long nameOff = RvaToOff(nameRva);
        if (nameOff < 0 || nameOff >= data.Length) break;
        int end = Array.IndexOf(data, (byte)0, (int)nameOff);
        if (end < 0) break;
        names.Add(Encoding.ASCII.GetString(data, (int)nameOff, end - (int)nameOff).ToLowerInvariant());
        off += 20;
    }
    return names;
}


static List<string> CheckFeatureRecipeFormat(string root) => Collect(e =>
{
    string dir = Path.Combine(root, ".agents", "skills", "verify-clipvault", "features");
    if (!Directory.Exists(dir)) return;
    string[] required = ["Sub-features", "How to get to it (user POV)", "Driving it with control-clipvault", "Gotchas"];
    foreach (var path in Directory.EnumerateFiles(dir, "*.md").Order(StringComparer.Ordinal))
    {
        if (string.Equals(Path.GetFileName(path), "README.md", StringComparison.OrdinalIgnoreCase)) continue;
        string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        string[] lines = File.ReadAllLines(path);
        if (lines.Length == 0 || !lines[0].StartsWith("# ", StringComparison.Ordinal))
            e.Add($"{rel}: 首行必须是 H1 标题（`# <feature>`）；特性文档入口契约见 scripts/check-repeated-mistakes.cs 规则 21");
        var headings = lines.Where(l => l.StartsWith("## ", StringComparison.Ordinal)).Select(l => l[3..].Trim()).ToList();
        if (!headings.SequenceEqual(required))
            e.Add($"{rel}: H2 标题顺序必须是 [{string.Join(" | ", required)}]（当前：[{string.Join(" | ", headings)}]）；按入口契约调整标题，不要改检查脚本迁就文档");
    }
});





static List<string> CheckVideoFormatSource(string root, string? gitRef) => Collect(e =>
{
    // 拼接触发串，避免检查器自身源码被这条规则命中。
    string marker = "\"" + ".m2ts" + "\"";
    ForLines(SourceFiles(root, gitRef), (rel, lineno, line) =>
    {
        if (!line.Contains(marker, StringComparison.Ordinal)) return;
        e.Add($"{rel}:{lineno}: 视频扩展名白名单重复了一份；唯一来源是 {VideoFormatsFile} 的 VideoFormats.Extensions / VideoFormats.IsVideoPath，拖放、文件选择器与系统播放器兜底都从这里取，不要在界面层另抄扩展名数组（两份名单会漂移并放过非视频文件）");
    }, rel => rel != VideoFormatsFile);
});


static List<string> CheckXamlAccessibility(string root, string? gitRef) => Collect(e =>
{
    var controlRe = new Regex(
        @"<(Button|HyperlinkButton|RepeatButton|ToggleButton|TextBox|RichEditBox|PasswordBox|NumberBox|" +
        @"AutoSuggestBox|ComboBox|CheckBox|RadioButton|RadioButtons|ToggleSwitch|Slider|ListBox|ListView|" +
        @"GridView|Expander|MenuFlyoutItem|AppBarButton|NavigationViewItem|TabViewItem)(?=[\s/>])[^<>]*>",
        RegexOptions.Singleline);
    var idRe = new Regex(@"AutomationProperties\.AutomationId=""[^""]+""");
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.xaml"]))
        foreach (Match m in controlRe.Matches(text))
        {
            if (idRe.IsMatch(m.Value)) continue;
            int line = LineNumberAt(text, m.Index);
            string tag = m.Groups[1].Value;
            e.Add($"{rel}:{line}: <{tag}> 缺少非空 AutomationProperties.AutomationId；给交互控件补 AutomationProperties.AutomationId=\"<稳定英文标识>\"（键盘、读屏与 UI 自动化都靠它定位）");
        }
    var fontSizeRe = new Regex(@"\bFontSize=""[^""]+""");
    ForLines(SourceFiles(root, gitRef, ["*.xaml"]), (rel, lineno, line) =>
    {
        var m = fontSizeRe.Match(line);
        if (!m.Success) return;
        e.Add($"{rel}:{lineno}: 视图写了 {m.Value} 字面量；改用内置文本样式 " +
              "Style=\"{StaticResource CaptionTextBlockStyle}\" / BodyTextBlockStyle / BodyStrongTextBlockStyle / SubtitleTextBlockStyle");
    });
});



static List<string> CheckUiAsyncStoreCalls(string root, string? gitRef) => Collect(e =>
{
    var syncCallRe = new Regex(
        @"\bWorkspace\.(UseStore|RefreshFromStore|ApplyFilter|ResetFilter|LoadMore|SaveSelectedMetadata|" +
        @"DeleteSelectedCore|Reload|ReloadSelecting|ReloadAll)\s*\(");
    ForLines(SourceFiles(root, gitRef), (rel, lineno, line) =>
    {
        var m = syncCallRe.Match(line);
        if (!m.Success) return;
        string method = m.Groups[1].Value;
        string replacement = method switch
        {
            "UseStore" => "AttachStore（启动只挂接）或 RefreshFromStoreAsync",
            "RefreshFromStore" => "RefreshFromStoreAsync",
            "ApplyFilter" => "ApplyFilterAsync",
            "ResetFilter" => "ResetFilterAsync",
            "LoadMore" => "LoadMoreAsync",
            "SaveSelectedMetadata" => "SaveSelectedMetadataAsync",
            "DeleteSelectedCore" => "DeleteSelectedCoreAsync",
            _ => "ReloadAsync / ReloadAllAsync",
        };
        e.Add($"{rel}:{lineno}: UI 生产代码调用了同步 Workspace.{method}(...)（界面线程会做全库 File.Exists/查询/写入而卡死）；改用 {replacement}；同步方法只留给 SelfTest/、Validation/ 与无窗口 Verification");
    }, rel => rel.StartsWith(WinSrc + "/", StringComparison.Ordinal) &&
               !rel.Contains("/SelfTest/", StringComparison.Ordinal) &&
               !rel.Contains("/Validation/", StringComparison.Ordinal));
});



static List<string> CheckDpiScaledResize(string root, string? gitRef) => Collect(e =>
{
    const string call = "AppWindow.Resize(";
    foreach (var (rel, text) in SourceFiles(root, gitRef))
    {
        if (!rel.StartsWith(WinSrc + "/", StringComparison.Ordinal)) continue;
        int idx = 0;
        while ((idx = text.IndexOf(call, idx, StringComparison.Ordinal)) >= 0)
        {
            int from = Math.Max(0, idx - 1500);
            int to = Math.Min(text.Length, idx + 600);
            if (!text[from..to].Contains("GetDpiForWindow", StringComparison.Ordinal))
                e.Add($"{rel}:{LineNumberAt(text, idx)}: AppWindow.Resize 使用物理像素且未按 DPI 缩放；先按 Win32.GetDpiForWindow(hwnd)/96 缩放 DIP 尺寸再 Resize（参考 DialogUtil.PositionOverOwner / MainWindow 构造），否则高 DPI 下窗口与对话框偏小");
            idx += call.Length;
        }
    }
});

// --------------------------------------------------------------------------- inputs

static IEnumerable<(string Rel, string Text)> SourceFiles(string root, string? gitRef, string[]? patterns = null)
{
    patterns ??= ["*.cs"];
    // 核心层（src/ClipVault.Core）与 WinUI 壳（src/ClipVault.Win）都属应用源码，规则 1/2/6/9/25 必须一起扫描。
    string[] sourceRoots = [CoreSrc, WinSrc];
    if (gitRef is not null)
    {
        foreach (var sourceRoot in sourceRoots)
            foreach (var rel in GitTree(root, gitRef, sourceRoot))
            {
                bool wanted = patterns.Any(p =>
                    p.StartsWith("*.", StringComparison.Ordinal) &&
                    rel.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase));
                if (!wanted || InObjBinRel(rel)) continue;
                yield return (rel, RunGit(root, ["show", $"{gitRef}:{rel}"]));
            }
        yield break;
    }
    var files = new List<string>();
    foreach (var sourceRoot in sourceRoots)
    {
        var baseDir = Path.Combine(root, sourceRoot);
        if (!Directory.Exists(baseDir)) continue;
        foreach (var pattern in patterns)
            files.AddRange(Directory.EnumerateFiles(baseDir, pattern, SearchOption.AllDirectories));
    }
    foreach (var path in files.Distinct().Order(StringComparer.Ordinal))
    {
        var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        if (InObjBinRel(rel)) continue;
        yield return (rel, File.ReadAllText(path));
    }
}

static IEnumerable<(string Rel, string Text)> LiveSurfaceFiles(string root, string? gitRef)
{
    string[] surfaceDirs = ["scripts", ".agents"];
    string[] surfaceFiles = ["README.md", "AGENTS.md", "GLOSSARY.md"];
    string[] suffixes = [".cs", ".py", ".sh", ".md"];
    bool Wanted(string rel)
    {
        var parts = rel.Split('/');
        if (parts[0] == "docs") return false; // historical reports keep the versions they shipped with
        return surfaceFiles.Contains(rel) || (parts.Length > 1 && surfaceDirs.Contains(parts[0]));
    }
    if (gitRef is not null)
    {
        foreach (var rel in GitTree(root, gitRef, null))
        {
            if (!suffixes.Contains(Path.GetExtension(rel).ToLowerInvariant()) || !Wanted(rel)) continue;
            yield return (rel, RunGit(root, ["show", $"{gitRef}:{rel}"]));
        }
        yield break;
    }
    var candidates = new List<string>();
    foreach (var f in surfaceFiles)
    {
        var p = Path.Combine(root, f);
        if (File.Exists(p)) candidates.Add(p);
    }
    foreach (var d in surfaceDirs)
    {
        var baseDir = Path.Combine(root, d);
        if (Directory.Exists(baseDir))
            candidates.AddRange(Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories));
    }
    foreach (var path in candidates.Order(StringComparer.Ordinal))
    {
        var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        if (!suffixes.Contains(Path.GetExtension(rel).ToLowerInvariant()) || !Wanted(rel) || InObjBinRel(rel)) continue;
        yield return (rel, File.ReadAllText(path));
    }
}

static IEnumerable<string> GitTree(string root, string gitRef, string? path)
{
    var args = path is null
        ? new[] { "ls-tree", "-r", "--name-only", gitRef }
        : ["ls-tree", "-r", "--name-only", gitRef, "--", path];
    foreach (var line in SplitLines(RunGit(root, args)))
        if (line.Length > 0)
            yield return line;
}

// --------------------------------------------------------------------------- plumbing

static string[] SplitLines(string text) => text.Replace("\r\n", "\n").Split('\n');

static int LineNumberAt(string text, int index)
{
    int line = 1;
    int end = Math.Min(index, text.Length);
    for (int i = 0; i < end; i++)
        if (text[i] == '\n')
            line++;
    return line;
}

static string FindRepoRoot(string start)
{
    var dir = new DirectoryInfo(Path.GetFullPath(start));
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) &&
            File.Exists(Path.Combine(dir.FullName, Csproj)))
            return dir.FullName;
        dir = dir.Parent;
    }
    throw new InvalidOperationException($"not inside the ClipVault repository (no AGENTS.md + {Csproj} above {start}); run from the repo root");
}

static string RunGit(string root, string[] gitArgs, bool throwOnError = true)
{
    var psi = new ProcessStartInfo("git")
    {
        WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in gitArgs) psi.ArgumentList.Add(a);
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException("git could not be started");
    var stdout = proc.StandardOutput.ReadToEnd();
    var stderr = proc.StandardError.ReadToEnd();
    proc.WaitForExit();
    if (proc.ExitCode != 0 && throwOnError)
        throw new InvalidOperationException($"git {string.Join(' ', gitArgs)} failed ({proc.ExitCode}): {stderr.Trim()}");
    return stdout;
}



static List<string> CheckGitConfigCredentials(string root) => Collect(e =>
{
    string[] tokenPrefixes = ["x-access-token", "github_pat_", "ghp_", "gho_", "ghu_", "ghs_", "ghr_"];
    var userInfoRe = new Regex(@"[a-z][a-z0-9+.-]*://[^/\s@]+:[^/\s@]+@");
    // 只报键名，不回显值：一旦把值打出来，凭据就跟着进了终端日志与会话记录。
    foreach (var line in SplitLines(RunGit(root, ["config", "--local", "--list"], throwOnError: false)))
    {
        int eq = line.IndexOf('=', StringComparison.Ordinal);
        string key = eq < 0 ? line : line[..eq];
        string value = eq < 0 ? "" : line[(eq + 1)..];
        bool carriesSecret =
            (key.StartsWith("http.", StringComparison.OrdinalIgnoreCase) && key.EndsWith(".extraheader", StringComparison.OrdinalIgnoreCase)) ||
            tokenPrefixes.Any(p => value.Contains(p, StringComparison.OrdinalIgnoreCase)) ||
            userInfoRe.IsMatch(value);
        if (carriesSecret)
            e.Add($"{key}: .git/config 里不许放凭据（明文 token 会随工作区被复制，且审查时看不见）；推送走 SSH deploy key，临时凭据用 git -c 在单次命令里传入、不落盘");
    }
});


static List<string> CheckPrivateKeys(string root) => Collect(e =>
{
    string[] keyExtensions = [".pem", ".key", ".pfx", ".p12"];
    // 只看被跟踪的文件：未跟踪的私钥不会进仓库，也就不会泄露。
    foreach (var rel in SplitLines(RunGit(root, ["ls-files"], throwOnError: false)))
    {
        if (rel.Length == 0 || !keyExtensions.Contains(Path.GetExtension(rel).ToLowerInvariant())) continue;
        e.Add($"{rel}: 私钥/证书文件不入库；私钥只放在仓库外（如 ~/.ssh/）。已提交的密钥会被永久留在历史里，改写历史也清不干净");
    }
});


static List<string> CheckKeyframeSessionScope(string root, string? gitRef) => Collect(e =>
{
    const string editOwner = WinSrc + "/EditSessionController.cs";
    string marker = "new " + "KeyframeSession(";
    ForLines(SourceFiles(root, gitRef, ["*.cs"]), (rel, lineno, line) =>
    {
        if (!line.Contains(marker, StringComparison.Ordinal)) return;
        e.Add($"{rel}:{lineno}: 关键帧会话只能在剪辑台编排文件 {editOwner} 中创建（进入剪辑台启动，退出/换片/关窗即释放并取消后台扫描与窗口探针）；打开/播放流程不得启动关键帧解析——播放态不解析，退出剪辑必须停下后台轨");
    }, rel => rel.StartsWith(WinSrc + "/", StringComparison.Ordinal) && rel != editOwner);
});


static List<string> CheckKeyframeSettingsSource(string root, string? gitRef) => Collect(e =>
{
    string[] targets =
    [
        CoreSrc + "/Media/KeyframeSession.cs",
        CoreSrc + "/Media/KeyframeCache.cs",
        CoreSrc + "/Media/KeyframeService.cs",
        WinSrc + "/Views/SettingsDialog.xaml.cs",
    ];
    string[] defaultOwners = [CoreSrc + "/Media/KeyframeSession.cs", CoreSrc + "/Media/KeyframeCache.cs", CoreSrc + "/Media/KeyframeService.cs"];
    var clampLiteralRe = new Regex(@"Math\.Clamp\([^)]*(?<![A-Za-z0-9_])\d+(?![A-Za-z0-9_])");
    var duplicateDefaultRe = new Regex(@"public\s+const\s+(?:int|double)\s+\w*Default\w*\s*=\s*\d");
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.cs"]))
    {
        if (!targets.Contains(rel)) continue;
        foreach (var (lineno, line) in Numbered(text))
        {
            string code = CodeOnly(line);
            if (defaultOwners.Contains(rel) && duplicateDefaultRe.IsMatch(code))
                e.Add($"{rel}:{lineno}: 关键帧/缓存默认值只能在 AppConfig（Default* 常量），媒体层不要另立默认常量；改引用 AppConfig.Default*，否则默认值与用户设置各说各话");
            if (clampLiteralRe.IsMatch(code))
                e.Add($"{rel}:{lineno}: 设置参数范围写死了数字字面量；引用 AppConfig.Min*/Max* 常量（唯一来源），设置窗口、媒体层与范围提示共用同一套上下限");
        }
    }
});


static List<string> CheckSelftestShellBoundary(string root, string? gitRef) => Collect(e =>
{
    const string editOwner = WinSrc + "/MainWindow.Edit.cs";
    const string openMarker = "SystemPlayer.Open(";
    const string overrideMarker = "SystemOpenLauncherOverride";
    const string buttonMarker = "OpenCurrentInSystemPlayer()";
    var nullLauncherRe = new Regex(@"SystemPlayer\.Open\([^,]+,\s*null\b");
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.cs"]))
    {
        bool isAutomated = rel.StartsWith(WinSrc + "/SelfTest/", StringComparison.Ordinal) ||
            rel.StartsWith(CoreSrc + "/Verification/", StringComparison.Ordinal);
        bool isEditOwner = rel == editOwner;
        if (!isAutomated && !isEditOwner) continue;
        string[] lines = SplitLines(text);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Contains(openMarker, StringComparison.Ordinal))
            {
                if (isAutomated && nullLauncherRe.IsMatch(line))
                    e.Add($"{rel}:{i + 1}: 自动化流程向 SystemPlayer.Open 传了 null launcher，会触发 ShellExecute 与外部播放器首次运行弹窗；传入 launcher 回调（Core.Verification）或先设置 SystemOpenLauncherOverride 再调用 OpenCurrentInSystemPlayer（窗口自测）");
                if (isEditOwner && !line.Contains(overrideMarker, StringComparison.Ordinal))
                    e.Add($"{rel}:{i + 1}: 剪辑台「系统播放器打开原片」必须把 SystemOpenLauncherOverride 作为 launcher 参数传给 SystemPlayer.Open，不能写 null；生产环境 override 为空时仍走 ShellExecute，自测可注入而不污染桌面");
            }
            if (isAutomated && line.Contains(buttonMarker, StringComparison.Ordinal))
            {
                bool injected = false;
                for (int j = i - 1; j >= Math.Max(0, i - 8); j--)
                {
                    string previous = lines[j];
                    if (previous.Contains(overrideMarker + " = null", StringComparison.Ordinal)) break;
                    if (previous.Contains(overrideMarker + " =", StringComparison.Ordinal))
                    {
                        injected = true;
                        break;
                    }
                }
                if (!injected)
                    e.Add($"{rel}:{i + 1}: 自测调用 OpenCurrentInSystemPlayer() 前必须先设置 SystemOpenLauncherOverride（最多 8 行内）；否则会 ShellExecute 打开 .mp4，触发 Windows Media Player 首次运行弹窗且拿不到 Process");
            }
        }
    }
});


static List<string> CheckSelftestEvidenceSnapshot(string root, string? gitRef) => Collect(e =>
{
    const string winSelftestPrefix = WinSrc + "/SelfTest/MainWindow.SelfTest";
    const string verificationPrefix = CoreSrc + "/Verification/";
    // 可变窗口/VM/时间轴/播放器成员：detail 只能读取事先快照好的局部变量，不能直接读这些活状态。
    var mutableRe = new Regex(
        @"\b(?:_vm|_player|_source|_edit|_mediaInfo|_keyframeSession|_waveReady|_waveFailed|_thumbLoadCount|" +
        @"_waveLoadCount|_thumbFramesShown|_editAwaitingVideo|Timeline|EditPanel|EditInfoBar|SegmentList|" +
        @"EditUndoButton|EditRedoButton|ThumbToggle|WaveToggle|TimelineZoomBar|TimelineZoomTextBlock|" +
        @"TimelineZoomSlider|TimelineScrollBar|TimelineFitButton|EditOpenVideoButton|SplitSegmentButton|" +
        @"player|vm|flowVm|PlayerRoot|LibraryRoot|OpenButton|QualityBox|VolumeSlider|VolumeTextBlock|" +
        @"MuteButton|ConfirmDialog|Root|LibraryView)\b");
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.cs"]))
    {
        if (!rel.EndsWith(".cs", StringComparison.Ordinal)) continue;
        bool winSelftest = rel.StartsWith(winSelftestPrefix, StringComparison.Ordinal);
        bool coreVerification = rel.StartsWith(verificationPrefix, StringComparison.Ordinal);
        if (!winSelftest && !coreVerification) continue;
        Regex? mutableModuleRe = winSelftest ? mutableRe : BuildVerificationMutableRe(text);
        if (mutableModuleRe is null) continue;
        foreach (var (callIndex, openParen) in FindAddCheckCalls(text))
        {
            var args = SplitTopLevelArguments(text, openParen);
            if (args.Count < 3) continue;
            string detail = text[args[2].Start..args[2].End];
            string code = MaskLiteralsAndComments(detail);
            var hits = mutableModuleRe.Matches(code).Select(m => m.Value).Distinct(StringComparer.Ordinal).ToList();
            if (hits.Count == 0) continue;
            int line = LineNumberAt(text, callIndex);
            string snapshotHint = winSelftest
                ? "在断言/动作发生的当下先把消息、区间、序号或选中态快照到局部变量，再用这些快照局部变量拼 detail"
                : "在断言/动作发生的当下先把状态栏、条数、计数或详情快照到局部变量，再用这些快照局部变量拼 detail";
            e.Add($"{rel}:{line}: report.AddCheck 的 detail 直接读取了可变成员 {string.Join("、", hits)}；" +
                  snapshotHint + "（后续动作或重置会让直接读取的 detail 打印过期状态）；只改 detail 取值，不改断言");
        }
    }
});

// Core.Verification 的 detail 不能直接读取活的 LibraryWorkspace / LibraryViewModel 变量（vm、lvm、ws…）：
// 按变量声明（new LibraryWorkspace / 取 .ViewModel）找出这些可变对象名，再匹配成员访问。
static Regex? BuildVerificationMutableRe(string text)
{
    var names = new HashSet<string>(StringComparer.Ordinal);
    foreach (Match m in Regex.Matches(text, @"\b(?:var|LibraryWorkspace)\s+(\w+)\s*=\s*new\s+LibraryWorkspace\b"))
        names.Add(m.Groups[1].Value);
    foreach (Match m in Regex.Matches(text, @"\b(?:var|LibraryViewModel)\s+(\w+)\s*=\s*[^;\n]*\.ViewModel\b"))
        names.Add(m.Groups[1].Value);
    if (names.Count == 0) return null;
    return new Regex(@"\b(?:" + string.Join("|", names.Select(Regex.Escape)) + @")\s*\.\s*\w+");
}

static List<(int Index, int OpenParen)> FindAddCheckCalls(string text)
{
    var calls = new List<(int Index, int OpenParen)>();
    for (int i = 0; i < text.Length;)
    {
        int skipped = SkipLiteralOrComment(text, i, text.Length);
        if (skipped > i)
        {
            i = skipped;
            continue;
        }
        if (text[i] == 'A' && string.CompareOrdinal(text, i, "AddCheck", 0, 8) == 0 &&
            (i == 0 || !IsCodeIdentChar(text[i - 1])) &&
            (i + 8 == text.Length || !IsCodeIdentChar(text[i + 8])))
        {
            int p = i + 8;
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            if (p < text.Length && text[p] == '(')
            {
                calls.Add((i, p));
                i = p + 1;
                continue;
            }
        }
        i++;
    }
    return calls;
}

static bool IsCodeIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';

// 跳过从 i 开始的注释、字符字面量或字符串字面量（含插值洞与嵌套字符串）；不是字面量时返回 i。
static int SkipLiteralOrComment(string s, int i, int end)
{
    if (i >= end) return i;
    char c = s[i];
    if (c == '/' && i + 1 < end)
    {
        if (s[i + 1] == '/')
        {
            int j = i + 2;
            while (j < end && s[j] != '\n') j++;
            return j;
        }
        if (s[i + 1] == '*')
        {
            int j = i + 2;
            while (j + 1 < end && !(s[j] == '*' && s[j + 1] == '/')) j++;
            return Math.Min(end, j + 2);
        }
    }
    if (c == '\'')
    {
        int j = i + 1;
        while (j < end)
        {
            if (s[j] == '\\')
            {
                j += 2;
                continue;
            }
            if (s[j] == '\'') return j + 1;
            j++;
        }
        return end;
    }
    return TryStringStart(s, i, end, out int quoteIndex, out bool verbatim, out bool interpolated)
        ? SkipQuotedString(s, quoteIndex, end, verbatim, interpolated)
        : i;
}

static bool TryStringStart(string s, int i, int end, out int quoteIndex, out bool verbatim, out bool interpolated)
{
    quoteIndex = -1;
    verbatim = false;
    int j = i, dollars = 0;
    while (j < end && s[j] == '$')
    {
        dollars++;
        j++;
    }
    if (j < end && s[j] == '@')
    {
        verbatim = true;
        j++;
        while (j < end && s[j] == '$')
        {
            dollars++;
            j++;
        }
    }
    interpolated = dollars > 0;
    if (j < end && s[j] == '"')
    {
        quoteIndex = j;
        return true;
    }
    return false;
}

static int SkipQuotedString(string s, int quoteIndex, int end, bool verbatim, bool interpolated)
{
    int quotes = 0;
    while (quoteIndex + quotes < end && s[quoteIndex + quotes] == '"') quotes++;
    if (quotes >= 3)
    {
        // 原始字符串字面量：按相同数量的连续引号收尾。
        int j = quoteIndex + quotes;
        while (j < end)
        {
            if (s[j] == '"')
            {
                int run = 0;
                while (j + run < end && s[j + run] == '"') run++;
                if (run >= quotes) return j + run;
                j += run;
                continue;
            }
            j++;
        }
        return end;
    }
    int k = quoteIndex + 1;
    while (k < end)
    {
        char ch = s[k];
        if (!verbatim && ch == '\\')
        {
            k += 2;
            continue;
        }
        if (ch == '"')
        {
            if (verbatim && k + 1 < end && s[k + 1] == '"')
            {
                k += 2;
                continue;
            }
            return k + 1;
        }
        if (interpolated && ch == '{')
        {
            if (k + 1 < end && s[k + 1] == '{')
            {
                k += 2;
                continue;
            }
            k = SkipInterpolationHole(s, k + 1, end);
            continue;
        }
        if (interpolated && ch == '}' && k + 1 < end && s[k + 1] == '}')
        {
            k += 2;
            continue;
        }
        k++;
    }
    return end;
}

static int SkipInterpolationHole(string s, int i, int end)
{
    int depth = 0;
    while (i < end)
    {
        int skipped = SkipLiteralOrComment(s, i, end);
        if (skipped > i)
        {
            i = skipped;
            continue;
        }
        char ch = s[i];
        if (ch == '{') depth++;
        else if (ch == '}')
        {
            if (depth == 0) return i + 1;
            depth--;
        }
        i++;
    }
    return end;
}

static List<(int Start, int End)> SplitTopLevelArguments(string text, int openParen)
{
    var args = new List<(int Start, int End)>();
    int depth = 0;
    int start = openParen + 1;
    int i = start;
    while (i < text.Length)
    {
        int skipped = SkipLiteralOrComment(text, i, text.Length);
        if (skipped > i)
        {
            i = skipped;
            continue;
        }
        char ch = text[i];
        if (ch == '(' || ch == '[' || ch == '{') depth++;
        else if (ch == ')')
        {
            if (depth == 0)
            {
                args.Add(TrimRange(text, start, i));
                return args;
            }
            depth--;
        }
        else if ((ch == ']' || ch == '}') && depth > 0) depth--;
        else if (ch == ',' && depth == 0)
        {
            args.Add(TrimRange(text, start, i));
            start = i + 1;
        }
        i++;
    }
    args.Add(TrimRange(text, start, text.Length));
    return args;
}

static (int Start, int End) TrimRange(string text, int start, int end)
{
    while (start < end && char.IsWhiteSpace(text[start])) start++;
    while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
    return (start, end);
}

// 把 detail 表达式里的字符串字面量文本/字符字面量/注释抹成空格，保留插值洞里的代码。
static string MaskLiteralsAndComments(string code)
{
    var sb = new StringBuilder(code.Length);
    AppendMaskedCode(code, 0, code.Length, sb);
    return sb.ToString();
}

static void AppendMaskedCode(string s, int start, int end, StringBuilder sb)
{
    int i = start;
    while (i < end)
    {
        char c = s[i];
        if (c == '/' && i + 1 < end && s[i + 1] == '/')
        {
            while (i < end && s[i] != '\n')
            {
                sb.Append(' ');
                i++;
            }
            continue;
        }
        if (c == '/' && i + 1 < end && s[i + 1] == '*')
        {
            int j = SkipLiteralOrComment(s, i, end);
            for (; i < j; i++)
                sb.Append(' ');
            continue;
        }
        if (c == '\'')
        {
            int j = SkipLiteralOrComment(s, i, end);
            for (; i < j; i++)
                sb.Append(' ');
            continue;
        }
        if (TryStringStart(s, i, end, out int quoteIndex, out bool verbatim, out bool interpolated))
        {
            i = AppendMaskedString(s, i, quoteIndex, end, verbatim, interpolated, sb);
            continue;
        }
        sb.Append(c);
        i++;
    }
}

static int AppendMaskedString(
    string s,
    int tokenStart,
    int quoteIndex,
    int end,
    bool verbatim,
    bool interpolated,
    StringBuilder sb)
{
    int quotes = 0;
    while (quoteIndex + quotes < end && s[quoteIndex + quotes] == '"') quotes++;
    int after = SkipQuotedString(s, quoteIndex, end, verbatim, interpolated);
    for (int i = tokenStart; i < after && i < end; i++) sb.Append(' ');
    if (quotes >= 3 || !interpolated) return after;
    int k = quoteIndex + 1;
    while (k < end)
    {
        char ch = s[k];
        if (!verbatim && ch == '\\')
        {
            k += 2;
            continue;
        }
        if (ch == '"')
        {
            if (verbatim && k + 1 < end && s[k + 1] == '"')
            {
                k += 2;
                continue;
            }
            break;
        }
        if (ch == '{')
        {
            if (k + 1 < end && s[k + 1] == '{')
            {
                k += 2;
                continue;
            }
            int holeEnd = SkipInterpolationHole(s, k + 1, end);
            if (holeEnd > k + 1)
            {
                sb.Append(' ');
                AppendMaskedCode(s, k + 1, holeEnd - 1, sb);
                sb.Append(' ');
            }
            k = holeEnd;
            continue;
        }
        k++;
    }
    return after;
}


static List<string> CheckSettingsDialogConfigSource(string root, string? gitRef) => Collect(e =>
{
    const string rel = WinSrc + "/Views/SettingsDialog.xaml.cs";
    string? text = ReadTrackedOrNull(root, gitRef, rel);
    if (string.IsNullOrEmpty(text)) return;
    var newConfigRe = new Regex(@"\bnew\s+AppConfig\b");
    foreach (var (lineno, line) in Numbered(text))
    {
        string code = CodeOnly(line);
        int comment = code.IndexOf("//", StringComparison.Ordinal);
        if (comment >= 0) code = code[..comment];
        if (newConfigRe.IsMatch(code))
            e.Add($"{rel}:{lineno}: 设置对话框不能用 new AppConfig 从零构造结果，会静默丢失表单未展示的字段（Volume/Muted、Export* 默认值及后续新增字段）；对话框保存 _base = current.Clone()（导入后 imported.Clone()），提交时用 _base.Clone() 只覆盖表单字段");
    }
});
