#!/usr/bin/env dotnet
// Guard rails for mistakes this repo has already made twice. Each rule states the forbidden pattern, scope and fix (errors repeat the fix).
// 本脚本只负责“编译器/分析器看不到的东西”：XAML、文档、二进制运行时、仓库与 git 配置、提交信息。
// 代码语义规则（进程边界、UI 线程 I/O、视频扩展名、关键帧会话/默认值、自测 shell 边界与证据快照、设置对话框 clone、禁用 pragma）
// 已由 tools/ClipVault.Analyzers 的 CLV0001–CLV0010 在编译期强制，本文件不再重复扫描 .cs。
//
//   5. Commit subjects are Chinese (Conventional prefixes stay untranslated); enforced by .githooks/commit-msg via `--commit-msg <file>`.
//   6. Color literals only in Theme/Tokens.xaml and App.xaml only merges resource dictionaries: no hex or named colors in views/C#, XAML brush tokens use {ThemeResource Key} (styles stay {StaticResource StyleKey}). [both trees]
//   8. runtime/ffmpeg/ shared runtime is replaced as a set: if avcodec-*.dll exists, ffmpeg.exe/ffprobe.exe must import exactly the av*/sw*/postproc DLL set present; no missing DLL, no stray DLL from another series. [working tree]
//  11. Strict gate stays in build/ClipVault.Strict.props (imported by Core/Win/Tests; NOT a root Directory.Build.props, so file-based app scripts stay exempt): AnalysisMode=Recommended|All + TreatWarningsAsErrors=true; root keeps .editorconfig; no NoWarn CA/IDE/CS ids and no dotnet_diagnostic.<ID>.severity = none|silent|suggestion. [working tree]
//  13. Every script path mentioned in a live surface (README/AGENTS/GLOSSARY, scripts/, .agents/) exists; the error names the missing path. [working tree]
//  17. .git/config holds no credentials (http.*.extraheader, *-access-token, token prefixes, URL userinfo); transport uses the SSH deploy key, short-lived tokens via -c only. [working tree]
//  18. No private keys in the tracked tree (*.pem/*.key/*.pfx/*.p12); GitHub App key stays in ~/.ssh/. [working tree]
//  21. Each .agents/skills/verify-clipvault/features/*.md (except README.md) keeps H1 + exact H2 order: Sub-features, How to get to it (user POV), Driving it with control-clipvault, Gotchas. Contract lives here, not in features/README.md. [working tree]
//  28. XAML conventions: every interactive control carries a non-empty AutomationProperties.AutomationId, and views use built-in text styles (Caption/Body/BodyStrong/SubtitleTextBlockStyle) instead of FontSize literals. [both trees]
//
//   [已退役] 1/2/4/7/9/10/12/15/16/19/20/22/23/24/25/26/27/29/30/31/32/33/34/35/36/37/38/39/40/41/42/43/44：
//     1/9/27/30/32/36/37/38/41/44 → tools/ClipVault.Analyzers（编译期诊断）；2 → private set + ApplyPlaybackState；
//     4/12/31 → build/ClipVault.Strict.props；7/29 → 合并进规则 6/28；10/16/19 → .gitattributes + pre-commit hook；
//     22/24/26/35/40 → gate / pack-zip 运行期断言与测试；其余为一次性清理类规则。编号一律不复用。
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

const string CoreSrc = "src/ClipVault.Core";
const string WinSrc = "src/ClipVault.Win";
const string Csproj = WinSrc + "/ClipVault.Win.csproj";
const string TokensFile = WinSrc + "/Theme/Tokens.xaml";
const string AppXaml = WinSrc + "/App.xaml";
const string FfmpegRuntimeDir = "runtime/ffmpeg";
const int CommitCount = 20;
const string PassSummary = "commit-message, color-token, strict-build, script-reference, ffmpeg-runtime, git-config-credential, private-key, feature-recipe-format, and xaml-conventions rules intact (code semantics: tools/ClipVault.Analyzers CLV0001-CLV0010)";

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
        CheckColors(root, gitRef),
        CheckXamlAccessibility(root, gitRef),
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
    if (errors.Count > 300) Console.WriteLine($"  ... and {errors.Count - 300} more");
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
// --------------------------------------------------------------------------- XAML / 文档 / 二进制运行时 / 仓库配置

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
    string propsRel = "build/ClipVault.Strict.props";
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
