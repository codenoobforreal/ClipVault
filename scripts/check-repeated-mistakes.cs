#!/usr/bin/env dotnet
// Guard rails for mistakes this repo has already made twice.
//
// Checks (each error names the fix to use):
//   1. FFmpeg/FFprobe process plumbing lives only in Media/MediaProcess.cs. The only other
//      allowed Process.Start is the shell association in Library/SystemPlayer.cs.
//   2. Playback UI state has one owner: MainViewModel.ApplyPlaybackState. PlayPauseLabel is
//      computed, and no other file writes PlayPauseLabel / IsPaused / IsEnded directly.
//   3. No hardcoded target-framework literal (net<NN>.<M>, e.g. the TFM spelled out) outside
//      the csproj in live surfaces (README/AGENTS/GLOSSARY, scripts/, .agents/). A TFM bump
//      breaks every such path; derive from src/ClipVault.Win/ClipVault.Win.csproj instead.
//      Historical reports in docs/ are exempt.
//   4. No hardcoded Microsoft.Data.Sqlite / SQLitePCLRaw.bundle_e_sqlite3 version strings in
//      scripts/. scripts/pack.cs derives them from the csproj and obj/project.assets.json.
//   5. Commit subjects on the current branch are Chinese; Conventional Commits prefixes stay
//      untranslated. Scans the last 20 subjects of HEAD. `--commit-msg <file>` applies the same
//      check to one message file, so .githooks/commit-msg rejects a bad subject before it lands
//      instead of leaving it for the next scan.
//   6. Color literals live only in Theme/Tokens.xaml: views and C# code carry no hex colors or
//      named color values (Background="Black" evaded a hex-only check twice), and brush token
//      references in XAML use {ThemeResource Key} so theme changes re-evaluate them (styles
//      stay {StaticResource StyleKey}). C# custom-drawn controls load the merged
//      Theme/Tokens.xaml dictionary; no second palette in code.
//   7. App.xaml only merges resource dictionaries (no StaticResource lookups): tokens live in
//      Theme/Tokens.xaml and must resolve after the merged dictionaries load.
//   8. FFmpeg shared runtime in runtime/ffmpeg/ is replaced as a set. If any avcodec-*.dll
//      is present, ffmpeg.exe/ffprobe.exe must import exactly the av*/sw*/postproc DLL set
//      that exists in the directory — no missing DLL, no stray DLL from another library
//      series. A partially replaced directory (e.g. 6.x DLLs next to an 8.x exe) breaks the
//      dev build and scripts/pack.cs while git stays green, because these binaries are not
//      tracked.
//   9. No #pragma warning disable in src/: TreatWarningsAsErrors is on in ClipVault.Win.csproj,
//      so a suppressed warning is a missed migration. Migrate the obsolete API instead.
//  10. Helper scripts are C# file-based apps (`dotnet run <script>.cs`) and nothing else: the
//      repo's only guaranteed toolchain is the .NET SDK. A .py/.sh/.ps1 script silently adds a
//      Python / Git Bash / PowerShell prerequisite that a fresh machine usually does not have
//      (checked on the working tree; historical trees keep the scripts they shipped with).
//      .githooks/ is scanned too: the extensionless hook shim stays legal because it only
//      forwards to a .cs script, while a .sh/.ps1 "helper" next to it is flagged.
//  11. The strict build gate cannot be quietly weakened: ClipVault.Win.csproj must keep
//      AnalysisMode=Recommended|All and TreatWarningsAsErrors=true, the repo root must keep
//      .editorconfig, and neither may neutralise analyzer rules (NoWarn with CA/IDE ids, or
//      dotnet_diagnostic.<ID>.severity = none|silent|suggestion). Lowering the gate is a
//      deliberate review decision, never a side effect of fixing one warning.
//      (checked on the working tree)
//  12. Every other project in the repo (core library and MSTest project) builds under the same
//      rules as the WinUI app: the same base TargetFramework (the app TFM without its -windows*
//      suffix, or a matching -windows* TFM for UseWinUI projects), TreatWarningsAsErrors=true
//      and AnalysisMode=Recommended|All. The app csproj stays the single source of truth for the
//      TFM, so a TFM bump that forgets another project or the analyzer level is caught here.
//      (checked on the working tree)
//  13. Every script path mentioned in a live surface (README/AGENTS/.agents) exists. Scripts get
//      renamed and re-languaged; docs that still point at the old file teach the next agent a
//      command that cannot run. The error names the missing path, so the fix is mechanical.
//  14. No temporary/negative-test files left behind: `__*probe*` names and names with
//      identifier tokens temp/tmp/scratch/throwaway/negative/dummy (e.g. TrimProbeTemp.cs,
//      GateNegativeTemp.cs). Proving a rule catches a mistake must use `--ref <commit>` on
//      this script or put injected files under ignored .artifacts/ and delete them in the
//      same step; forgetting a scratch source file in src/tests turns a "proof" into a
//      committed broken checkout.
//  15. No hard-coded self-test check counts in live surfaces. The count lives in
//      control_clipvault.cs's EXPECTED_CHECKS and is asserted plus printed at run time
//      (`selftest: PASS checks=N/M`); a number copied into prose silently goes stale the first
//      time a scenario gains or loses a check, and nobody notices because nothing fails.
//      (rules 13-15 are checked on the working tree)
//  16. core.hooksPath points at .githooks. A fresh clone that never ran
//      `git config core.hooksPath .githooks` has no hooks at all, and git says nothing about it,
//      so "the rules run on every commit" quietly becomes false.
//  17. .git/config holds no credentials (http.*.extraheader, *-access-token, GitHub token
//      prefixes, or a URL with userinfo). A token parked in local config is a plaintext secret
//      that travels with every copy of the working directory and is invisible in review.
//      Transport goes over the SSH deploy key; short-lived tokens are passed per-invocation
//      via -c overrides, never persisted.
//  18. No private keys in the tracked tree (*.pem/*.key/*.pfx/*.p12). The GitHub App key stays
//      in ~/.ssh/; a committed key is a permanent leak that rewriting history does not undo.
//  19. Text files under src/, tests/, docs/releases/*.md, root docs (README/AGENTS/
//      THIRD-PARTY-NOTICES/editorconfig/global.json), scripts/**.cs, .agents/**.cs and
//      .githooks/** keep the .editorconfig line ending/encoding/final-newline rules:
//      CRLF and UTF-8 without BOM by default, LF for the script/hook paths.
//      dotnet format only covers C# projects; markdown, axaml, json and csproj silently drift
//      when edited with sed/redirects or written by tools that default to LF. The error names
//      file and line.
//  20. The main checkout stays on `main` and clean: no feature branch checked out there and no
//      uncommitted/untracked changes. All development happens in a linked worktree created by
//      `dotnet run scripts/worktree-add.cs -- <branch>` (it also links runtime/testdata assets),
//      so the main worktree can always run gate/pack from a clean main. Switching to a feature
//      branch inside the main worktree is rejected the same way as editing it. Checked on the
//      working tree only (skipped for --ref).
//  21. Every feature recipe under .agents/skills/verify-clipvault/features/*.md (except
//      README.md) keeps the entry contract: an H1 title followed by exactly these H2 sections
//      in order: Sub-features, How to get to it (user POV), Driving it with control-clipvault,
//      Gotchas. The error names the file and the expected headings; the contract lives here,
//      not as prose duplicated in features/README.md.
//      (rules 19-21 are checked on the working tree)
//  22. The user-facing zip package version comes only from the tag on HEAD, not from
//      auto-inferred signals (git describe, --dirty, commit short hash, or "latest tag"
//      via --sort) or from csproj <Version> (which drifts across tags). A package must be
//      cut by a release action (`git tag`), so the zip name matches the release tag exactly
//      and feedback can name a real version. The error names the forbidden signal and the
//      one supported source. Checked on both trees so `--ref` can prove it catches the
//      historical auto-inferring version.
//  23. Worktree creation has one supported path: `scripts/worktree-add.cs`, which links the
//      main worktree's runtime/ffmpeg, runtime/libmpv/win-x64 and testdata/*.mp4. Invoking
//      git's worktree add subcommand directly in live surfaces, docs or checker hints
//      produces a worktree without those ignored assets, so tests and selftests silently
//      skip/fail there. Only scripts/worktree-add.cs itself may spell the raw command.
//      Checked on both trees (working tree + --ref) so the historical hints can be used as proof.
//  24. Trim-analysis builds isolate the NuGet lock file: any scripts/**.cs invocation that
//      enables EnableTrimAnalyzer must also pass NuGetLockFilePath= pointing at an ignored
//      path (.artifacts/ or temp), copying packages.lock.json there first when needed; the
//      implicit ILLink.Tasks restore otherwise rewrites the tracked lock file. Checked on
//      both trees so `--ref` proves it catches the original gate invocation.
//  25. Real-window selftests justify literal fixed waits: a numeric Task.Delay(...) call in
//      src/ClipVault.Win/SelfTest/MainWindow.SelfTest*.cs must end with `// 固定等待：<reason>`.
//      State waits use WaitUntilAsync/polling; only observation windows or process settle
//      earn a fixed delay. Checked on both trees so `--ref` catches the historical waits.
//  26. Release notes under docs/releases/*.md must not commit or ship unfilled placeholders
//      (PLACEHOLDER/TODO/TBD/FIXME): fill the measured value or drop the number before
//      committing and tagging. A placeholder once reached a tagged release and forced a local
//      amend + re-tag (operators cannot push a tag whose release note contradicts it).
//      scripts/pack-zip.cs also refuses to cut a zip when the tag's release note is missing or
//      still has placeholders. Checked on both trees (working tree + --ref).
//  27. Supported video extensions have one source: VideoFormats.Extensions / IsVideoPath in
//      src/ClipVault.Core/Media/VideoFormats.cs. Pickers, drag/drop and SystemPlayer shell
//      open read that list; a second hand-copied array drifts (an unguarded dropped .bat/.exe
//      once flowed through mpv failure into SystemPlayer's UseShellExecute). SystemPlayer.Open
//      also rejects non-video paths at that choke point. Checked on both trees.
//  28. Every interactive control in src/ClipVault.Win/**/*.xaml (Button, TextBox, ComboBox,
//      ListBox, ListView, Expander, MenuFlyoutItem, etc.) carries a non-empty
//      AutomationProperties.AutomationId. The first WinUI port shipped 60+ controls with
//      none, so keyboard/screen-reader automation could not address them; new controls copy
//      the nearest example, so the check names the tag and the attribute to add.
//      Checked on both trees.
//  29. XAML views use the built-in text styles, not FontSize literals: a TextBlock picks
//      CaptionTextBlockStyle / BodyTextBlockStyle / BodyStrongTextBlockStyle /
//      SubtitleTextBlockStyle via Style="{StaticResource ...}". The first WinUI port carried
//      40+ raw FontSize values (11/12/14/15/16) across MainWindow, LibraryView and dialogs,
//      which cannot follow the Fluent type ramp or theme scaling. Checked on both trees.
//  30. Production WinUI code never calls the synchronous LibraryWorkspace I/O methods
//      (UseStore / RefreshFromStore / ApplyFilter / ResetFilter / LoadMore /
//      SaveSelectedMetadata / DeleteSelectedCore / Reload*) on the UI thread: the first WinUI
//      port did so at 8 sites and froze the window while RefreshFileStatuses scanned every
//      entry with File.Exists. Use the *Async counterparts (or AttachStore on startup);
//      synchronous methods stay for SelfTest/, Validation/ and windowless Verification only.
//      Checked on both trees.
//  31. The WinUI app references Microsoft.Windows.SDK.BuildTools.WinUIAnalyzer with
//      PrivateAssets=all: without it WUI0xxx-WUI4xxx (x:Bind modes, AutomationId, UWP
//      leftovers) build green — the first WinUI port had no analyzer and 6 OneTime x:Bind
//      warnings appeared only after it was added. Checked on both trees so `--ref` proves
//      the historical gap.
//  32. Every AppWindow.Resize call scales DIP dimensions by Win32.GetDpiForWindow(hwnd)/96:
//      AppWindow.Resize takes physical pixels, and three call sites in the first WinUI port
//      passed raw DIP numbers (MainWindow, DialogUtil, Phase1ValidationWindow), shrinking
//      windows and dialogs on high-DPI displays. Checked on both trees.
//  33. XML config files under tests/ (*.runsettings, *.csproj) must stay well-formed XML:
//      XML comments cannot contain "--". During the test-layering refactor an agent wrote
//      --filter / --full inside csproj and runsettings comments three times; MSBuild only
//      reports the csproj at build time and VSTest only reports the runsettings when the
//      suite starts. The error names file:line and the fix (remove "--" from comments).
//      Checked on the working tree.
//      (rules 22-33: 22-32 on both trees, 33 on the working tree)
//  34. Live surfaces only name existing test sources: every tests/ClipVault.Tests/... path
//      (glob * checks its parent directory) and every *Tests identifier mentioned in
//      README/AGENTS/.agents must match a real file or [TestClass] under tests/. Splitting
//      MediaModuleTests into Integration/Media/* left stale MediaModuleTests references in
//      README and the media-process feature recipe; rule 13 only covered scripts. The error
//      names file:line, the missing path/identifier and the fix. Working tree only.
//  35. Tests stay on one framework and every test declares its layer: ClipVault.Tests.csproj
//      references MSTest and no second framework (xunit/NUnit/TUnit), sets RunSettingsFilePath
//      to ClipVault.Tests.runsettings (default filter TestCategory!=EndToEnd), while
//      ClipVault.Tests.e2e.runsettings selects TestCategory=EndToEnd; every [TestClass] carries
//      [TestCategory("Unit"|"Integration"|"EndToEnd")] except the assembly-init TestEnvironment.
//      Choosing/keeping MSTest took several operator rounds; an untagged class slips into the
//      default fast suite and can silently reintroduce runtime/testdata dependencies or skips.
//      Working tree only.
//  36. Keyframe parsing is scoped to the edit desk: a KeyframeSession may only be created in
//      src/ClipVault.Win/MainWindow.Edit.cs (enter-edit orchestration; exit/dispose cancels its
//      background scan and window probes). Open/playback paths must not start keyframe parsing:
//      operators corrected this twice (playback-only viewing needs no parsing; the background
//      track must stop when leaving edit). Enforced by the selftest guards too: default scenario
//      asserts no session/keyframes in playback, M4 asserts the session exists in edit and is
//      gone after exit.
//  37. Keyframe/cache tuning defaults and ranges live only in AppConfig (Default*/Min*/Max*
//      constants): media-layer code and the settings dialog must reference those constants instead
//      of writing numeric literals, and the media layer must not declare a second `Default*`
//      numeric constant. Operators asked for time-bounded cache retention plus user-adjustable
//      window radius/threads/capacity; duplicated literals drift and silently ignore settings.
//  38. Automated selftests never launch the OS shell association: Core.Verification and
//      src/ClipVault.Win/SelfTest must pass a launcher callback to SystemPlayer.Open (never a
//      literal null), and an M4-style button check must set SystemOpenLauncherOverride before
//      calling OpenCurrentInSystemPlayer. The WinUI button itself must pass the override seam,
//      not null. A real .mp4 ShellExecute popped Windows Media Player's first-run dialog on a
//      clean machine, returned no Process, and failed the check on baseline too; production's
//      user-initiated shell open stays intact, so a lint is the enforcement point. Checked on
//      both trees.
//
// Usage (repository root; needs only the .NET SDK — no Python, bash or PowerShell):
//   dotnet run scripts/check-repeated-mistakes.cs                 # working tree
//   dotnet run scripts/check-repeated-mistakes.cs -- --ref <git-ref>  # historical tree (proof of regression)
//   dotnet run scripts/check-repeated-mistakes.cs -- --commit-msg <file>  # one commit message (git hook)

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

const string CoreSrc = "src/ClipVault.Core";
const string WinSrc = "src/ClipVault.Win";
const string Csproj = WinSrc + "/ClipVault.Win.csproj";
const string StateOwner = CoreSrc + "/ViewModels/MainViewModel.cs";
const string TokensFile = WinSrc + "/Theme/Tokens.xaml";
const string VideoFormatsFile = CoreSrc + "/Media/VideoFormats.cs";
const string AppXaml = WinSrc + "/App.xaml";
const string FfmpegRuntimeDir = "runtime/ffmpeg";

const int CommitCount = 20;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string? gitRef = null;
string? commitMsgPath = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] is "-h" or "--help")
    {
        Console.WriteLine("Repeated-mistake guard rails; the numbered rule list is the header comment of scripts/check-repeated-mistakes.cs.");
        Console.WriteLine("  --ref <git-ref>        scan that commit's tree instead of the working tree");
        Console.WriteLine("  --commit-msg <file>    check one commit message file (used by .githooks/commit-msg)");
        return 0;
    }
    if (args[i] == "--ref")
    {
        if (i + 1 >= args.Length)
        {
            Console.Error.WriteLine("--ref needs a git ref (commit, tag or branch)");
            return 2;
        }
        gitRef = args[++i];
        continue;
    }
    if (args[i] == "--commit-msg")
    {
        if (i + 1 >= args.Length)
        {
            Console.Error.WriteLine("--commit-msg needs the path git passed to the hook (e.g. .git/COMMIT_EDITMSG)");
            return 2;
        }
        commitMsgPath = args[++i];
        continue;
    }
    Console.Error.WriteLine($"unknown argument '{args[i]}' (try --help)");
    return 2;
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

try
{
    errors.AddRange(CheckSource(root, gitRef));
    errors.AddRange(CheckVersions(root, gitRef));
    errors.AddRange(CheckZipVersionSource(root, gitRef));
    errors.AddRange(CheckWorktreeSingleWay(root, gitRef));
    errors.AddRange(CheckTrimLockIsolation(root, gitRef));
    errors.AddRange(CheckSelfTestFixedWaits(root, gitRef));
    errors.AddRange(CheckVideoFormatSource(root, gitRef));
    errors.AddRange(CheckXamlAccessibility(root, gitRef));
    errors.AddRange(CheckXamlTypography(root, gitRef));
    errors.AddRange(CheckUiAsyncStoreCalls(root, gitRef));
    errors.AddRange(CheckWinUiAnalyzer(root, gitRef));
    errors.AddRange(CheckDpiScaledResize(root, gitRef));
    errors.AddRange(CheckCommits(root));
    errors.AddRange(CheckReleaseNotes(root, gitRef));
    errors.AddRange(CheckColors(root, gitRef));
    errors.AddRange(CheckAppResources(root, gitRef));
    errors.AddRange(CheckWarningPragmas(root, gitRef));
    errors.AddRange(CheckKeyframeSessionScope(root, gitRef));
    errors.AddRange(CheckKeyframeSettingsSource(root, gitRef));
    errors.AddRange(CheckSelftestShellBoundary(root, gitRef));
    if (gitRef is null)
    {
        errors.AddRange(CheckFfmpegRuntime(root));
        errors.AddRange(CheckScriptLanguage(root));
        errors.AddRange(CheckStrictGate(root));
        errors.AddRange(CheckProjectConsistency(root));
        errors.AddRange(CheckScriptReferences(root));
        errors.AddRange(CheckProbeLeftovers(root));
        errors.AddRange(CheckCheckCounts(root));
        errors.AddRange(CheckHooksPath(root));
        errors.AddRange(CheckGitConfigCredentials(root));
        errors.AddRange(CheckPrivateKeys(root));
        errors.AddRange(CheckEditorConfigFormat(root));
        errors.AddRange(CheckMainWorktreeClean(root));
        errors.AddRange(CheckFeatureRecipeFormat(root));
        errors.AddRange(CheckTestXmlConfigs(root));
        errors.AddRange(CheckTestReferences(root));
        errors.AddRange(CheckTestLayering(root));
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
    Console.WriteLine($"FAIL [{where}] {errors.Count} repeated-mistake violation(s):");
    foreach (var err in errors.Take(300))
    {
        Console.WriteLine("  " + err);
    }
    if (errors.Count > 60)
    {
        Console.WriteLine($"  ... and {errors.Count - 300} more");
    }
    return 1;
}
Console.WriteLine($"PASS [{where}] playback state owner, media process boundary, version-source, zip-version-source, video-format-source, xaml-accessibility, xaml-typography, ui-async-store, winui-analyzer, dpi-scaled-window, worktree-single-way, trim-lock-isolation, selftest-wait-reason, selftest-shell-boundary, release-note-placeholder, color-token, app-resource, warning-suppression, script-language, strict-build, project-consistency, script-reference, probe-leftover, stale-count, ffmpeg-runtime, hook-path, git-config-credential, private-key, editorconfig-format, main-worktree-clean, feature-recipe-format, test-xml-config, test-reference, test-layering, keyframe-session-scope, and keyframe-settings-source rules intact");
return 0;

// --------------------------------------------------------------------------- rules 1+2

static string CodeOnly(string line) => new Regex(@"\$?""(?:[^""\\]|\\.)*""").Replace(line, "\"\"");

static List<string> CheckSource(string root, string? gitRef)
{
    var errors = new List<string>();
    var processRe = new Regex(@"\bnew\s+ProcessStartInfo\b|\bProcess\.Start\s*\(");
    var stateWriteRe = new Regex(@"\.(PlayPauseLabel|IsPaused|IsEnded)\s*=(?!=)");
    string[] processAllowed = [$"{CoreSrc}/Media/MediaProcess.cs", $"{CoreSrc}/Library/SystemPlayer.cs"];
    bool ownerSeen = false;

    foreach (var (rel, text) in SourceFiles(root, gitRef))
    {
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            var code = CodeOnly(line);
            if (processRe.IsMatch(code) && !processAllowed.Contains(rel))
            {
                errors.Add($"{rel}:{lineno}: FFmpeg/FFprobe process plumbing here; " +
                           "use Media/MediaProcess.cs (shell association belongs in Library/SystemPlayer.cs)");
            }
            if (code.Contains("SyncPausedUi(", StringComparison.Ordinal))
            {
                errors.Add($"{rel}:{lineno}: SyncPausedUi is gone; call ApplyPlaybackUi(paused, ended) " +
                           "so MainViewModel.ApplyPlaybackState owns the transition");
            }
            var stateMatch = stateWriteRe.Match(code);
            if (rel != StateOwner && stateMatch.Success)
            {
                errors.Add($"{rel}:{lineno}: direct write to {stateMatch.Groups[1].Value}; " +
                           "call MainViewModel.ApplyPlaybackState via MainWindow.ApplyPlaybackUi");
            }
        }
        if (rel == StateOwner)
        {
            ownerSeen = true;
            if (text.Contains("_playPauseLabel", StringComparison.Ordinal))
            {
                errors.Add($"{rel}: PlayPauseLabel is still a stored field; make it computed from " +
                           "IsPaused/IsEnded so it cannot drift");
            }
            if (!text.Contains("ApplyPlaybackState", StringComparison.Ordinal))
            {
                errors.Add($"{rel}: missing ApplyPlaybackState; playback state needs a single owner");
            }
        }
    }
    if (!ownerSeen)
    {
        errors.Add($"missing {StateOwner}");
    }
    return errors;
}

// --------------------------------------------------------------------------- rules 3+4

static List<string> CheckVersions(string root, string? gitRef)
{
    var errors = new List<string>();
    var tfmRe = new Regex(@"\bnet\d+\.\d+\b");
    var pkgVerRe = new Regex(@"\b(Microsoft\.Data\.Sqlite|SQLitePCLRaw\.bundle_e_sqlite3)\s+\d+\.\d+\.\d+");

    foreach (var (rel, text) in LiveSurfaceFiles(root, gitRef))
    {
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            var tfm = tfmRe.Match(line);
            if (tfm.Success)
            {
                errors.Add($"{rel}:{lineno}: hardcoded target-framework literal '{tfm.Value}'; " +
                           $"derive from {Csproj} (single source of truth) or write " +
                           "bin/Debug/<TargetFramework> -- it breaks on every TFM bump");
            }
            var pkg = pkgVerRe.Match(line);
            if (pkg.Success)
            {
                errors.Add($"{rel}:{lineno}: hardcoded package version '{pkg.Value}'; " +
                           "derive from " + Csproj + " / obj/project.assets.json like scripts/pack.cs does");
            }
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 22

static List<string> CheckZipVersionSource(string root, string? gitRef)
{
    var errors = new List<string>();
    foreach (var (rel, text) in LiveSurfaceFiles(root, gitRef))
    {
        if (rel != "scripts/pack-zip.cs")
        {
            continue;
        }
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            string code = comment >= 0 ? line[..comment] : line;
            if (code.Contains("\"describe\"", StringComparison.Ordinal))
            {
                errors.Add($"{rel}:{lineno}: package version inferred from 'git describe'; " +
                           "read the tag on HEAD with `git tag --points-at HEAD` instead — describe " +
                           "degenerates to a bare hash after history rewrites, so feedback cannot name a real version");
            }
            if (code.Contains("\"--short\"", StringComparison.Ordinal))
            {
                errors.Add($"{rel}:{lineno}: commit short hash folded into the package version; " +
                           "the zip name must equal the release tag exactly, drop the -g<hash> suffix");
            }
            if (code.Contains("\"-dirty\"", StringComparison.Ordinal))
            {
                errors.Add($"{rel}:{lineno}: dirty state folded into the package version; " +
                           "a package is cut by a release action (git tag), not by auto-detected worktree state");
            }
            if (code.Contains("<Version>", StringComparison.Ordinal))
            {
                errors.Add($"{rel}:{lineno}: version read from csproj <Version>; it drifts across tags " +
                           "(several releases shipped with the same <Version>), so the zip name would not " +
                           "match the release tag — read the tag on HEAD with `git tag --points-at HEAD`");
            }
        }
        string allCode = string.Join("\n", SplitLines(text).Select(line =>
        {
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            return comment >= 0 ? line[..comment] : line;
        }));
        if (!allCode.Contains("\"--points-at\"", StringComparison.Ordinal))
        {
            errors.Add($"{rel}: package version is not read from the tag on HEAD; " +
                       "use `git tag --points-at HEAD` so the zip name matches the release tag exactly");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 5

static List<string> CheckCommits(string root)
{
    var errors = new List<string>();
    // PR 上 actions/checkout 检出的是 refs/pull/<n>/merge，HEAD 是 GitHub 生成的合成合并提交
    // （主题形如 "Merge <sha> into <sha>"，英文且不可改写）。它不是人写的提交，跳过。
    var syntheticMergeRe = new Regex("^Merge [0-9a-f]{40} into [0-9a-f]{40}$");
    var subjects = RunGit(root, ["log", $"-{CommitCount}", "--format=%s"]);
    foreach (var subject in SplitLines(subjects))
    {
        if (subject.Length == 0 || syntheticMergeRe.IsMatch(subject))
        {
            continue;
        }
        if (CommitSubjectProblem(subject) is not null)
        {
            errors.Add($"commit subject is not Chinese: '{subject}'; rewrite with " +
                       "git commit --amend / rebase keeping the Conventional Commits prefix, and " +
                       "export a bundle backup before rewriting history");
        }
    }
    return errors;
}

// 规则 5 的唯一判定器：历史扫描（CheckCommits）与 .githooks/commit-msg 共用，
// 避免 hook 和门禁各写一份正则后慢慢漂移。
static string? CommitSubjectProblem(string subject)
{
    var conventionalPrefixRe = new Regex("^(?:merge: )?[a-z]+(?:\\([a-z0-9._-]+\\))?: ");
    var cjkRe = new Regex(@"[\u4e00-\u9fff]");
    if (subject.Length == 0)
    {
        return "提交信息为空；写 <type>(<scope>): <中文主题>（前缀与 scope 不翻译）";
    }
    if (cjkRe.IsMatch(conventionalPrefixRe.Replace(subject, "")))
    {
        return null;
    }
    return $"提交主题不是中文：'{subject}'；保留 Conventional Commits 前缀与 scope 原文，只把前缀之后的主题写成中文，" +
           "例如 `fix(playback): 片尾状态不再卡在重播`";
}

// git 把提交信息写在 .git/COMMIT_EDITMSG：首行是主题，'#' 开头是注释。
static string ReadCommitSubject(string path)
{
    if (!File.Exists(path))
    {
        return "";
    }
    foreach (var line in File.ReadAllLines(path))
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#'))
        {
            continue;
        }
        return trimmed;
    }
    return "";
}

// --------------------------------------------------------------------------- rule 6

static List<string> CheckColors(string root, string? gitRef)
{
    var errors = new List<string>();
    var hexRe = new Regex("#[0-9A-Fa-f]{6}\\b");
    var namedColorRe = new Regex(@"\b(Background|Foreground|BorderBrush|Fill|Stroke|Color)=""\s*([A-Za-z]+)\s*""");
    var staticTokenRe = new Regex(@"\{StaticResource\s+([A-Za-z0-9_.]+)\}");
    string tokensText = gitRef is not null
        ? RunGit(root, ["show", $"{gitRef}:{TokensFile}"], throwOnError: false)
        : (File.Exists(Path.Combine(root, TokensFile)) ? File.ReadAllText(Path.Combine(root, TokensFile)) : "");
    var tokenKeys = new HashSet<string>(
        Regex.Matches(tokensText, "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value),
        StringComparer.Ordinal);
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.xaml", "*.cs"]))
    {
        if (rel == TokensFile)
        {
            continue;
        }
        bool isXaml = rel.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            var m = hexRe.Match(line);
            if (m.Success)
            {
                errors.Add($"{rel}:{lineno}: hardcoded color literal '{m.Value}'; " +
                           $"add an alias token in {TokensFile} and reference it with " +
                           "{{ThemeResource Key}} (XAML) or the merged Theme/Tokens.xaml ResourceDictionary (C#)");
                continue;
            }
            if (!isXaml)
            {
                continue;
            }
            var named = namedColorRe.Match(line);
            if (named.Success)
            {
                errors.Add($"{rel}:{lineno}: 视图直接写了颜色值 {named.Value}；在 {TokensFile} 加别名 token（如 Bg.Video），" +
                           "XAML 用 {ThemeResource Key} 引用，不要写 Black/White 等颜色名");
            }
            foreach (Match sm in staticTokenRe.Matches(line))
            {
                string key = sm.Groups[1].Value;
                if (!tokenKeys.Contains(key))
                {
                    continue; // 文本样式等非颜色资源允许 StaticResource
                }
                errors.Add($"{rel}:{lineno}: 颜色/刷子 token '{key}' 用了 {{StaticResource}}；改 {{ThemeResource {key}}}，" +
                           "主题变化时才会重新求值（TextBlockStyle 等样式仍用 StaticResource）");
            }
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 7

static List<string> CheckAppResources(string root, string? gitRef)
{
    var errors = new List<string>();
    var appStaticResRe = new Regex(@"\{StaticResource\s");
    string text;
    if (gitRef is not null)
    {
        text = RunGit(root, ["show", $"{gitRef}:{AppXaml}"], throwOnError: false);
    }
    else
    {
        var path = Path.Combine(root, AppXaml);
        if (!File.Exists(path))
        {
            return errors;
        }
        text = File.ReadAllText(path);
    }
    int lineno = 0;
    foreach (var line in SplitLines(text))
    {
        lineno++;
        if (appStaticResRe.IsMatch(line))
        {
            errors.Add($"{AppXaml}:{lineno}: StaticResource in App.xaml; " +
                       "App.xaml only merges resource dictionaries — tokens live in Theme/Tokens.xaml " +
                       "(views may keep StaticResource — only App.xaml is checked)");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 9

static List<string> CheckWarningPragmas(string root, string? gitRef)
{
    var errors = new List<string>();
    var pragmaRe = new Regex(@"#pragma\s+warning\s+(?:disable|restore)\b");
    foreach (var (rel, text) in SourceFiles(root, gitRef))
    {
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            var m = pragmaRe.Match(line);
            if (m.Success)
            {
                errors.Add($"{rel}:{lineno}: '{m.Value}' suppresses a warning; " +
                           $"TreatWarningsAsErrors is on in {Csproj} — migrate the obsolete API instead " +
                           "(e.g. e.Data->e.DataTransfer, Watermark->PlaceholderText), " +
                           "never #pragma warning disable");
            }
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 8

static List<string> CheckFfmpegRuntime(string root)
{
    var errors = new List<string>();
    var ffmpegDllRe = new Regex(@"^(avcodec|avdevice|avfilter|avformat|avutil|postproc|swresample|swscale)-\d+\.dll$");
    var runtime = Path.Combine(root, FfmpegRuntimeDir);
    if (!Directory.Exists(runtime))
    {
        return errors;
    }
    var dlls = Directory.EnumerateFiles(runtime)
        .Select(p => Path.GetFileName(p).ToLowerInvariant())
        .Where(n => ffmpegDllRe.IsMatch(n))
        .ToHashSet();
    string[] exes = ["ffmpeg.exe", "ffprobe.exe"];
    if (dlls.Count == 0 && !exes.Any(e => File.Exists(Path.Combine(runtime, e))))
    {
        return errors; // static-build layout or empty dir: nothing to cross-check
    }
    foreach (var exeName in exes)
    {
        var exePath = Path.Combine(runtime, exeName);
        if (!File.Exists(exePath))
        {
            errors.Add($"{FfmpegRuntimeDir}/{exeName}: missing while shared runtime DLLs are present; " +
                       "replace the FFmpeg shared runtime as a whole set (exe + all av*/sw*/postproc DLLs), " +
                       "not file by file");
            continue;
        }
        var needed = PeDllImports(exePath).Where(n => ffmpegDllRe.IsMatch(n)).ToHashSet();
        foreach (var missing in needed.Except(dlls).Order(StringComparer.Ordinal))
        {
            errors.Add($"{FfmpegRuntimeDir}/{exeName}: imports {missing} which are absent from " +
                       $"{FfmpegRuntimeDir}/; the shared runtime was partially replaced — copy the whole " +
                       "set (exe + all av*/sw*/postproc DLLs) from one build, then run doctor");
        }
        foreach (var extra in dlls.Except(needed).Order(StringComparer.Ordinal))
        {
            errors.Add($"{FfmpegRuntimeDir}: stray DLL(s) {extra} not imported by {exeName}; " +
                       "delete the leftovers from the previous build so the runtime stays one consistent set");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 10

static List<string> CheckScriptLanguage(string root)
{
    var errors = new List<string>();
    string[] foreign = [".py", ".sh", ".ps1", ".bat", ".cmd"];
    foreach (var dir in new[] { "scripts", ".agents", ".githooks" })
    {
        var baseDir = Path.Combine(root, dir);
        if (!Directory.Exists(baseDir))
        {
            continue;
        }
        foreach (var path in Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (!foreign.Contains(Path.GetExtension(path).ToLowerInvariant()))
            {
                continue;
            }
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.Contains("/obj/") || rel.Contains("/bin/"))
            {
                continue;
            }
            errors.Add($"{rel}: helper scripts are C# file-based apps; port it to .cs and run it with " +
                       "`dotnet run <script>.cs -- <args>` — the .NET SDK is the only toolchain a fresh " +
                       "machine is guaranteed to have (no Python / Git Bash / PowerShell prerequisite)");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 11

static List<string> CheckStrictGate(string root)
{
    var errors = new List<string>();
    var csprojPath = Path.Combine(root, Csproj);
    string csproj = File.Exists(csprojPath) ? File.ReadAllText(csprojPath) : "";

    var analysisMode = new Regex(@"<AnalysisMode>\s*([A-Za-z]+)\s*</AnalysisMode>").Match(csproj);
    if (!analysisMode.Success)
    {
        errors.Add($"{Csproj}: missing <AnalysisMode>; keep it at Recommended (all recommended rules " +
                   "as warnings) — the strict build gate is what makes clippy-equivalent checks fail the build");
    }
    else if (analysisMode.Groups[1].Value is not ("Recommended" or "All"))
    {
        errors.Add($"{Csproj}: <AnalysisMode>{analysisMode.Groups[1].Value}</AnalysisMode> weakens the gate; " +
                   "keep Recommended or All (lowering it is a review decision, not a fix)");
    }

    if (!new Regex(@"<TreatWarningsAsErrors>\s*true\s*</TreatWarningsAsErrors>").IsMatch(csproj))
    {
        errors.Add($"{Csproj}: <TreatWarningsAsErrors>true</TreatWarningsAsErrors> is required; without it " +
                   "analyzer warnings never fail the build and the gate is decorative");
    }

    var noWarn = new Regex(@"<NoWarn>\s*([^<]*)</NoWarn>").Match(csproj);
    if (noWarn.Success && new Regex(@"(CA|IDE|CS)\d{3,4}").IsMatch(noWarn.Groups[1].Value))
    {
        errors.Add($"{Csproj}: <NoWarn>{noWarn.Groups[1].Value.Trim()}</NoWarn> switches analyzer rules off; " +
                   "fix the diagnostic (or open a review decision to change AnalysisMode) instead of muting ids");
    }

    var editorconfigPath = Path.Combine(root, ".editorconfig");
    if (!File.Exists(editorconfigPath))
    {
        errors.Add(".editorconfig: missing at repo root; the format/style baseline lives there " +
                   "(see scripts/gate.cs --full, which verifies it via dotnet format --verify-no-changes)");
    }
    else
    {
        var mute = new Regex(@"dotnet_diagnostic\.([A-Za-z]+\d+)\.severity\s*=\s*(none|silent|suggestion)", RegexOptions.IgnoreCase);
        var lines = SplitLines(File.ReadAllText(editorconfigPath));
        for (int i = 0; i < lines.Length; i++)
        {
            var m = mute.Match(lines[i]);
            if (m.Success)
            {
                errors.Add($".editorconfig:{i + 1}: {m.Groups[1].Value} is set to '{m.Groups[2].Value}'; " +
                           "neutralised rules are not a gate — fix the diagnostic, or change AnalysisMode in a review");
            }
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 12

static List<string> CheckProjectConsistency(string root)
{
    var errors = new List<string>();
    var appPath = Path.Combine(root, Csproj);
    if (!File.Exists(appPath))
    {
        return errors;
    }
    var appTfmMatch = new Regex(@"<TargetFramework>\s*([^<]+?)\s*</TargetFramework>").Match(File.ReadAllText(appPath));
    if (!appTfmMatch.Success)
    {
        return errors;
    }
    string appTfm = appTfmMatch.Groups[1].Value;
    string baseTfm = appTfm;
    int winSuffix = appTfm.IndexOf("-windows", StringComparison.OrdinalIgnoreCase);
    if (winSuffix > 0)
    {
        baseTfm = appTfm[..winSuffix];
    }

    foreach (var path in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
            path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
        {
            continue;
        }
        var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        if (rel == Csproj || rel.StartsWith(".artifacts/", StringComparison.Ordinal))
        {
            continue; // 忽略目录里的归档/实验工程（如 .artifacts/archive 下的 spike 源码）不参与正式严格档校验
        }
        string text = File.ReadAllText(path);
        bool winUi = new Regex(@"<UseWinUI>\s*true\s*</UseWinUI>", RegexOptions.IgnoreCase).IsMatch(text);
        var tfm = new Regex(@"<TargetFramework>\s*([^<]+?)\s*</TargetFramework>").Match(text);
        if (!tfm.Success)
        {
            errors.Add($"{rel}: missing <TargetFramework>; keep it identical to {Csproj} ({appTfm})");
        }
        else if (tfm.Groups[1].Value != baseTfm &&
                 !(winUi && tfm.Groups[1].Value.StartsWith(baseTfm + "-windows", StringComparison.Ordinal)))
        {
            errors.Add($"{rel}: <TargetFramework>{tfm.Groups[1].Value}</TargetFramework> differs from " +
                       $"{Csproj} ({appTfm}); non-WinUI projects must use {baseTfm}, " +
                       $"only UseWinUI projects may use {baseTfm}-windows<版本>，其余工程以主工程为唯一来源，一起改");
        }
        if (!new Regex(@"<TreatWarningsAsErrors>\s*true\s*</TreatWarningsAsErrors>").IsMatch(text))
        {
            errors.Add($"{rel}: missing <TreatWarningsAsErrors>true</TreatWarningsAsErrors>; " +
                       "every project builds under the same strict gate (scripts/gate.cs)");
        }
        var mode = new Regex(@"<AnalysisMode>\s*([A-Za-z]+)\s*</AnalysisMode>").Match(text);
        if (!mode.Success || mode.Groups[1].Value is not ("Recommended" or "All"))
        {
            errors.Add($"{rel}: AnalysisMode must be Recommended or All, same as {Csproj}");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 33

static List<string> CheckTestXmlConfigs(string root)
{
    var errors = new List<string>();
    string testsDir = Path.Combine(root, "tests");
    if (!Directory.Exists(testsDir))
    {
        return errors;
    }
    var candidates = Directory.EnumerateFiles(testsDir, "*", SearchOption.AllDirectories)
        .Where(p => (p.EndsWith(".runsettings", StringComparison.OrdinalIgnoreCase) ||
                     p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) &&
                    !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                    !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
        .Order(StringComparer.Ordinal);
    foreach (var path in candidates)
    {
        string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        try
        {
            XDocument.Parse(File.ReadAllText(path), LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            int line = ex.LineNumber;
            errors.Add($"{rel}:{line}: XML 解析失败（{ex.Message}）；测试配置必须保持良构：XML 注释内不能写连续的 \"--\"" +
                       "（例如 --filter、--full 要改写成 filter/full 或在注释外写），特殊字符转义为 &amp;/&lt;；" +
                       "改完运行 dotnet test --no-build 验证，不要用 sed 直接改写 XML");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 34

static List<string> CheckTestReferences(string root)
{
    var errors = new List<string>();
    var knownNames = new HashSet<string>(StringComparer.Ordinal);
    string testsDir = Path.Combine(root, "tests", "ClipVault.Tests");
    if (Directory.Exists(testsDir))
    {
        var nameRe = new Regex(@"\bclass\s+([A-Za-z_][A-Za-z0-9_]*)");
        foreach (var file in Directory.EnumerateFiles(testsDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            {
                continue;
            }
            knownNames.Add(Path.GetFileNameWithoutExtension(file));
            foreach (Match match in nameRe.Matches(File.ReadAllText(file)))
            {
                knownNames.Add(match.Groups[1].Value);
            }
        }
    }
    var pathRe = new Regex(@"tests/ClipVault\.Tests/[A-Za-z0-9_./*-]+");
    // 只检查文档里用反引号标出的测试类名（如 FooTests），避免把脚本函数名 RunTests 误报。
    var nameTokenRe = new Regex("`([A-Z][A-Za-z0-9_]*Tests)`");
    foreach (var (rel, text) in LiveSurfaceFiles(root, null))
    {
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            foreach (Match match in pathRe.Matches(line))
            {
                string referenced = match.Value.TrimEnd('.');
                bool ok;
                if (referenced.EndsWith("/*", StringComparison.Ordinal))
                {
                    string dir = Path.Combine(root, referenced[..^2]);
                    ok = Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any();
                }
                else
                {
                    string full = Path.Combine(root, referenced.TrimEnd('/'));
                    ok = File.Exists(full) || Directory.Exists(full);
                }
                if (!ok)
                {
                    errors.Add($"{rel}:{lineno}: 引用了不存在的测试路径 {referenced}；测试移动/改名后同步更新这条说明，" +
                               "只写真实存在的 tests/ClipVault.Tests/... 路径（分层见 docs/test-architecture.md）");
                }
            }
            foreach (Match match in nameTokenRe.Matches(line))
            {
                string token = match.Groups[1].Value;
                if (knownNames.Contains(token))
                {
                    continue;
                }
                errors.Add($"{rel}:{lineno}: 引用了不存在的测试类/文件标识 {token}；测试拆分/改名后同步更新文档" +
                           "（如 MediaModuleTests 已拆到 Integration/Media/* 与 Integration/Playback/*），未知名字会被维护者当成可复制的真实现");
            }
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 35

static List<string> CheckTestLayering(string root)
{
    var errors = new List<string>();
    string testsDir = Path.Combine(root, "tests", "ClipVault.Tests");
    string csprojRel = "tests/ClipVault.Tests/ClipVault.Tests.csproj";
    string csprojPath = Path.Combine(root, csprojRel);
    if (!File.Exists(csprojPath))
    {
        errors.Add($"{csprojRel}: 缺少测试工程文件；测试分层约定见 docs/test-architecture.md");
        return errors;
    }
    string csproj = File.ReadAllText(csprojPath);
    var packages = Regex.Matches(csproj, @"<PackageReference\s+Include=""([^""]+)""")
        .Select(m => m.Groups[1].Value).ToList();
    if (!packages.Any(p => p.Equals("MSTest", StringComparison.OrdinalIgnoreCase) ||
                           p.StartsWith("MSTest.", StringComparison.OrdinalIgnoreCase)))
    {
        errors.Add($"{csprojRel}: 缺少 MSTest 包引用；本仓库测试单框架为 MSTest 4.5.2（见 docs/test-architecture.md），" +
                   "框架变更需操作者明确决定并同步文档与锁文件");
    }
    string[] competing = ["xunit", "nunit", "tunit", "fixie"];
    foreach (string pkg in packages)
    {
        string lower = pkg.ToLowerInvariant();
        if (competing.Any(c => lower == c || lower.StartsWith(c + ".", StringComparison.Ordinal) ||
                               lower.StartsWith(c + "2", StringComparison.Ordinal) ||
                               lower.StartsWith(c + "3", StringComparison.Ordinal)))
        {
            errors.Add($"{csprojRel}: 不要引入第二套测试框架 {pkg}；测试工程保持 MSTest 4.5.2 单框架" +
                       "（默认快速套件 Unit + Integration，真实工具走 EndToEnd；见 docs/test-architecture.md），" +
                       "混用两套发现器/断言会拖慢启动与报告并带来维护分叉");
        }
    }

    string fastRel = "tests/ClipVault.Tests/ClipVault.Tests.runsettings";
    string e2eRel = "tests/ClipVault.Tests/ClipVault.Tests.e2e.runsettings";
    if (!Regex.IsMatch(csproj, @"<RunSettingsFilePath>[^<]*ClipVault\.Tests\.runsettings</RunSettingsFilePath>"))
    {
        errors.Add($"{csprojRel}: 缺少指向 ClipVault.Tests.runsettings 的 RunSettingsFilePath；" +
                   "默认 dotnet test 必须只跑快速套件（TestCategory!=EndToEnd），真实媒体集成显式用 e2e settings");
    }
    string fastSettings = Path.Combine(root, fastRel);
    string e2eSettings = Path.Combine(root, e2eRel);
    if (!File.Exists(fastSettings) || !File.ReadAllText(fastSettings).Contains("TestCategory!=EndToEnd", StringComparison.Ordinal))
    {
        errors.Add($"{fastRel}: 缺少默认快速套件过滤 TestCategory!=EndToEnd；默认套件必须零外部依赖、零跳过");
    }
    if (!File.Exists(e2eSettings) || !File.ReadAllText(e2eSettings).Contains("TestCategory=EndToEnd", StringComparison.Ordinal))
    {
        errors.Add($"{e2eRel}: 缺少真实媒体集成过滤 TestCategory=EndToEnd；EndToEnd 只能显式开启");
    }

    if (!Directory.Exists(testsDir))
    {
        return errors;
    }
    string[] allowedCategories = ["Unit", "Integration", "EndToEnd"];
    foreach (var file in Directory.EnumerateFiles(testsDir, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
            file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
        {
            continue;
        }
        string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
        string text = File.ReadAllText(file);
        bool assemblyInit = text.Contains("[AssemblyInitialize]", StringComparison.Ordinal) ||
                            text.Contains("[AssemblyCleanup]", StringComparison.Ordinal);
        foreach (Match match in Regex.Matches(text, @"\bclass\s+([A-Za-z_][A-Za-z0-9_]*)"))
        {
            int start = Math.Max(0, match.Index - 600);
            string prefix = text[start..match.Index];
            if (!prefix.Contains("[TestClass]", StringComparison.Ordinal))
            {
                continue;
            }
            string className = match.Groups[1].Value;
            Match category = Regex.Match(prefix, @"\[TestCategory\(""([^""]+)""\)\]");
            if (!category.Success)
            {
                if (assemblyInit)
                {
                    continue;
                }
                errors.Add($"{rel}: TestClass {className} 未标注 TestCategory；按 docs/test-architecture.md 补 " +
                           "[TestCategory(\"Unit\")]（纯逻辑）、\"Integration\"（本地库/文件/假 adapter）或 \"EndToEnd\"（真实工具），" +
                           "未标注会混进默认快速套件并可能重新引入外部依赖或跳过");
                continue;
            }
            string value = category.Groups[1].Value;
            if (!allowedCategories.Contains(value, StringComparer.Ordinal))
            {
                errors.Add($"{rel}: TestClass {className} 的 TestCategory(\"{value}\") 不在允许集合 Unit/Integration/EndToEnd 中；" +
                           "分层与运行方式见 docs/test-architecture.md");
            }
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 13

static List<string> CheckScriptReferences(string root)
{
    var errors = new List<string>();
    var referenceRe = new Regex(@"((?:\.agents/skills/verify-clipvault/)?scripts/[A-Za-z0-9_.-]+\.(?:cs|py|sh|ps1))");
    foreach (var (rel, text) in LiveSurfaceFiles(root, null))
    {
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            foreach (Match match in referenceRe.Matches(line))
            {
                string referenced = match.Groups[1].Value;
                if (File.Exists(Path.Combine(root, referenced)))
                {
                    continue;
                }
                errors.Add($"{rel}:{lineno}: 引用了不存在的脚本 {referenced}；脚本已全部是 C# file-based app，" +
                           "改成真实文件名（或删掉这条过时引用），文档与脚本必须同名同语言");
            }
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 14

static List<string> CheckProbeLeftovers(string root)
{
    var errors = new List<string>();
    var probeRe = new Regex(@"^__.*probe.*$", RegexOptions.IgnoreCase);
    // 临时/负向验证文件常被随手起名 TrimProbeTemp.cs / GateNegativeTemp.cs，旧正则只认 __*probe*
    // 会放行；按标识符词元识别临时名，不碰业务里合法的 ClipProbe/MediaProbe。
    string[] tempTokens = ["temp", "tmp", "scratch", "throwaway", "negative", "dummy"];
    string[] skipped = [".git", "obj", "bin", ".artifacts", "dist", ".scratch"];
    var pending = new Stack<string>();
    pending.Push(root);
    while (pending.Count > 0)
    {
        string dir = pending.Pop();
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            if (!skipped.Contains(Path.GetFileName(sub)))
            {
                pending.Push(sub);
            }
        }
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(file);
            bool probeName = probeRe.IsMatch(name);
            bool tempName = IdentifierTokens(Path.GetFileNameWithoutExtension(name))
                .Any(t => tempTokens.Contains(t));
            if (!probeName && !tempName)
            {
                continue;
            }
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            errors.Add($"{rel}: 临时/探针文件残留（{(tempName ? "临时命名词元" : "__*probe* 命名")}）；" +
                       "证明某条规则能拦住错误请用 `--ref <提交>`，需要注入临时文件时放进忽略目录 " +
                       ".artifacts/ 并在同一步删除，别留在受检目录里随提交进入编译");
        }
    }
    return errors;
}

static IEnumerable<string> IdentifierTokens(string stem)
{
    foreach (var chunk in Regex.Split(stem, @"[^A-Za-z0-9]+"))
    {
        if (chunk.Length == 0)
        {
            continue;
        }
        foreach (var part in Regex.Split(chunk, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])"))
        {
            if (part.Length > 0)
            {
                yield return part.ToLowerInvariant();
            }
        }
    }
}

// --------------------------------------------------------------------------- rule 15

static List<string> CheckCheckCounts(string root)
{
    var errors = new List<string>();
    var countRe = new Regex(@"\d+\s*项检查");
    foreach (var (rel, text) in LiveSurfaceFiles(root, null))
    {
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            if (!countRe.IsMatch(line))
            {
                continue;
            }
            errors.Add($"{rel}:{lineno}: 硬编码了自测检查项数量（场景一变就漂移）；数量由 " +
                       ".agents/skills/verify-clipvault/scripts/control_clipvault.cs 的 EXPECTED_CHECKS " +
                       "在运行时断言并打印（selftest: PASS checks=N/M），改成引用这条运行时输出");
        }
    }
    return errors;
}

static List<string> PeDllImports(string path)
{
    var names = new List<string>();
    var data = File.ReadAllBytes(path);
    if (data.Length < 0x40)
    {
        return names;
    }
    int eLfanew = BitConverter.ToInt32(data, 0x3C);
    if (eLfanew < 0 || eLfanew + 24 > data.Length || !data.AsSpan(eLfanew, 4).SequenceEqual("PE\0\0"u8))
    {
        return names;
    }
    int nSections = BitConverter.ToUInt16(data, eLfanew + 6);
    int optSize = BitConverter.ToUInt16(data, eLfanew + 20);
    int opt = eLfanew + 24;
    ushort magic = BitConverter.ToUInt16(data, opt);
    int ddOff = opt + (magic == 0x20B ? 112 : 96);
    if (ddOff + 16 > data.Length)
    {
        return names;
    }
    uint importRva = BitConverter.ToUInt32(data, ddOff + 8);
    int secOff = opt + optSize;
    var sections = new List<(uint VSize, uint VAddr, uint RawSize, uint RawPtr)>();
    for (int i = 0; i < nSections; i++)
    {
        int at = secOff + i * 40;
        if (at + 24 > data.Length)
        {
            return names;
        }
        sections.Add((BitConverter.ToUInt32(data, at + 8), BitConverter.ToUInt32(data, at + 12),
                      BitConverter.ToUInt32(data, at + 16), BitConverter.ToUInt32(data, at + 20)));
    }
    long RvaToOff(uint rva)
    {
        foreach (var s in sections)
        {
            if (s.VAddr <= rva && rva < s.VAddr + Math.Max(s.VSize, s.RawSize))
            {
                return s.RawPtr + (rva - s.VAddr);
            }
        }
        return -1;
    }
    long off = RvaToOff(importRva);
    if (off < 0)
    {
        return names;
    }
    while (off + 20 <= data.Length)
    {
        uint nameRva = BitConverter.ToUInt32(data, (int)off + 12);
        if (nameRva == 0)
        {
            break;
        }
        long nameOff = RvaToOff(nameRva);
        if (nameOff < 0 || nameOff >= data.Length)
        {
            break;
        }
        int end = Array.IndexOf(data, (byte)0, (int)nameOff);
        if (end < 0)
        {
            break;
        }
        names.Add(Encoding.ASCII.GetString(data, (int)nameOff, end - (int)nameOff).ToLowerInvariant());
        off += 20;
    }
    return names;
}

// --------------------------------------------------------------------------- rule 19

static List<string> CheckEditorConfigFormat(string root)
{
    var errors = new List<string>();
    var files = new SortedSet<string>(StringComparer.Ordinal);
    foreach (var dir in new[] { "src", "tests", "scripts", ".agents", ".githooks" })
    {
        string baseDir = Path.Combine(root, dir);
        if (!Directory.Exists(baseDir))
        {
            continue;
        }
        foreach (var path in Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.Contains("/obj/", StringComparison.Ordinal) || rel.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }
            bool wanted = dir switch
            {
                "src" or "tests" => true,
                "scripts" => rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase),
                ".agents" => rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase),
                ".githooks" => true,
                _ => false,
            };
            if (wanted)
            {
                files.Add(rel);
            }
        }
    }
    string releasesDir = Path.Combine(root, "docs", "releases");
    if (Directory.Exists(releasesDir))
    {
        foreach (var path in Directory.EnumerateFiles(releasesDir, "*.md", SearchOption.TopDirectoryOnly))
        {
            files.Add(Path.GetRelativePath(root, path).Replace('\\', '/'));
        }
    }
    foreach (var rel in new[] { "README.md", "AGENTS.md", "THIRD-PARTY-NOTICES.md", ".editorconfig", "global.json" })
    {
        if (File.Exists(Path.Combine(root, rel)))
        {
            files.Add(rel);
        }
    }
    foreach (var rel in files)
    {
        if (rel.EndsWith("/packages.lock.json", StringComparison.OrdinalIgnoreCase))
        {
            continue; // NuGet 生成的锁文件不带末尾换行，重写会被 restore 反复覆盖
        }
        string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        byte[] bytes = File.ReadAllBytes(path);
        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            continue; // binary file, not covered by .editorconfig text rules
        }
        bool expectsLf = ExpectsLf(rel);
        string? problem = FormatProblem(bytes, expectsLf, out int badLine);
        if (problem is null)
        {
            continue;
        }
        string fix = expectsLf
            ? "另存为 UTF-8 无 BOM + LF（.editorconfig 的 scripts/**.cs、.agents/**.cs、.githooks/** 规则）"
            : "另存为 UTF-8 无 BOM + CRLF（.editorconfig 默认规则），不要在 CRLF 文件上用 sed -i/perl -pi/重定向改写（会改坏内容）";
        errors.Add($"{rel}:{badLine}: {problem}；{fix}；C# 工程可先运行 dotnet format <csproj> whitespace 修复");
    }
    return errors;
}

static bool ExpectsLf(string rel) =>
    (rel.StartsWith("scripts/", StringComparison.Ordinal) && rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) ||
    (rel.StartsWith(".agents/", StringComparison.Ordinal) && rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) ||
    rel.StartsWith(".githooks/", StringComparison.Ordinal);

static string? FormatProblem(byte[] bytes, bool expectsLf, out int badLine)
{
    badLine = 1;
    if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
    {
        return "文件带 UTF-8 BOM";
    }
    string text = Encoding.UTF8.GetString(bytes);
    int line = 1;
    for (int i = 0; i < text.Length; i++)
    {
        char c = text[i];
        if (c == '\r')
        {
            if (i + 1 < text.Length && text[i + 1] == '\n')
            {
                if (expectsLf)
                {
                    badLine = line;
                    return "使用了 CRLF 行尾，但该路径按 .editorconfig 应为 LF";
                }
                i++;
                line++;
                continue;
            }
            badLine = line;
            return "出现孤立的 CR 字符";
        }
        if (c == '\n')
        {
            if (!expectsLf)
            {
                badLine = line;
                return "使用了 LF 行尾，但该路径按 .editorconfig 应为 CRLF";
            }
            line++;
        }
    }
    if (text.Length > 0 && !text.EndsWith('\n'))
    {
        badLine = line;
        return "文件末尾缺少换行（insert_final_newline=true）";
    }
    return null;
}

// --------------------------------------------------------------------------- rule 20

static List<string> CheckMainWorktreeClean(string root)
{
    var errors = new List<string>();
    static string ResolveDir(string root, string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            return "";
        }
        return Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(root, trimmed))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
    string gitDir = ResolveDir(root, RunGit(root, ["rev-parse", "--git-dir"], throwOnError: false));
    string commonDir = ResolveDir(root, RunGit(root, ["rev-parse", "--git-common-dir"], throwOnError: false));
    bool linkedWorktree = gitDir.Length > 0 && commonDir.Length > 0 &&
        !string.Equals(gitDir, commonDir, StringComparison.OrdinalIgnoreCase);
    if (linkedWorktree)
    {
        return errors;
    }

    string branch = RunGit(root, ["branch", "--show-current"], throwOnError: false).Trim();
    if (branch.Length > 0 && branch != "main")
    {
        errors.Add($"主工作树必须在 main（当前检出 {branch}）；所有开发在 linked worktree 进行：" +
                   $"运行 git switch main 切回主分支，再运行 dotnet run scripts/worktree-add.cs -- {branch} " +
                   "（已存在分支会直接检出，不存在则新建，并自动链接 runtime/testdata 资产）");
    }
    var dirty = SplitLines(RunGit(root, ["status", "--porcelain", "--untracked-files=normal"], throwOnError: false))
        .Where(l => l.Trim().Length > 0)
        .ToList();
    if (dirty.Count == 0)
    {
        return errors;
    }
    string sample = string.Join("、", dirty.Take(3).Select(l => l.Trim()));
    errors.Add($"主工作树有 {dirty.Count} 项未提交改动（{sample}{(dirty.Count > 3 ? "…" : "")}）；" +
               "主工作树必须保持在 main 且干净：先运行 dotnet run scripts/worktree-add.cs -- <分支名> 开工作树，" +
               "把改动搬过去提交后再合并回 main（已有的未提交改动先 git stash 搬过去或还原）");
    return errors;
}

// --------------------------------------------------------------------------- rule 23

static List<string> CheckWorktreeSingleWay(string root, string? gitRef)
{
    var errors = new List<string>();
    var rawAddRe = new Regex(@"\bgit\s+worktree\s+add\b");
    foreach (var (rel, text) in LiveSurfaceFiles(root, gitRef))
    {
        if (rel == "scripts/worktree-add.cs")
        {
            continue; // 唯一实现者：内部才允许直接执行 git 的 worktree add 子命令
        }
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            if (!rawAddRe.IsMatch(line))
            {
                continue;
            }
            errors.Add($"{rel}:{lineno}: 直接执行 git 的 worktree add 子命令；统一用 " +
                       "`dotnet run scripts/worktree-add.cs -- <分支名>`（自动链接主工作树的 runtime 与 testdata，" +
                       "裸命令建出的工作树缺这些忽略资产，测试与自测会静默跳过）");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 21

static List<string> CheckFeatureRecipeFormat(string root)
{
    var errors = new List<string>();
    string dir = Path.Combine(root, ".agents", "skills", "verify-clipvault", "features");
    if (!Directory.Exists(dir))
    {
        return errors;
    }
    string[] required = ["Sub-features", "How to get to it (user POV)", "Driving it with control-clipvault", "Gotchas"];
    foreach (var path in Directory.EnumerateFiles(dir, "*.md").Order(StringComparer.Ordinal))
    {
        if (string.Equals(Path.GetFileName(path), "README.md", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }
        string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        string[] lines = File.ReadAllLines(path);
        if (lines.Length == 0 || !lines[0].StartsWith("# ", StringComparison.Ordinal))
        {
            errors.Add($"{rel}: 首行必须是 H1 标题（`# <feature>`）；特性文档入口契约见 scripts/check-repeated-mistakes.cs 规则 21");
        }
        var headings = lines
            .Where(l => l.StartsWith("## ", StringComparison.Ordinal))
            .Select(l => l[3..].Trim())
            .ToList();
        if (!headings.SequenceEqual(required))
        {
            errors.Add($"{rel}: H2 标题顺序必须是 [{string.Join(" | ", required)}]（当前：[{string.Join(" | ", headings)}]）；" +
                       "按入口契约调整标题，不要改检查脚本迁就文档");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 24

static List<string> CheckTrimLockIsolation(string root, string? gitRef)
{
    var errors = new List<string>();
    // 拼接触发串，避免检查器自身源码被这条规则命中。
    string marker = "EnableTrimAnalyzer" + "=true";
    foreach (var (rel, text) in LiveSurfaceFiles(root, gitRef))
    {
        if (!rel.StartsWith("scripts/", StringComparison.Ordinal) || !rel.EndsWith(".cs", StringComparison.Ordinal))
        {
            continue;
        }
        string[] lines = SplitLines(text);
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains(marker, StringComparison.Ordinal))
            {
                continue;
            }
            bool isolated = false;
            for (int j = Math.Max(0, i - 2); j <= Math.Min(lines.Length - 1, i + 4); j++)
            {
                if (lines[j].Contains("NuGetLockFilePath=", StringComparison.Ordinal))
                {
                    isolated = true;
                    break;
                }
            }
            if (isolated)
            {
                continue;
            }
            errors.Add($"{rel}:{i + 1}: 开启裁剪分析的构建未隔离锁文件；同一条命令补 `-p:NuGetLockFilePath=` " +
                       "指向忽略目录（如 .artifacts/gate/ClipVault.trim.lock.json）并先复制原锁文件，" +
                       "否则隐式 ILLink.Tasks 还原会改写已入库的 packages.lock.json");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 25

static List<string> CheckSelfTestFixedWaits(string root, string? gitRef)
{
    var errors = new List<string>();
    var delayRe = new Regex(@"Task\.Delay\(\s*\d+\s*\)");
    const string marker = "固定等待：";
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.cs"]))
    {
        if (!rel.StartsWith("src/ClipVault.Win/SelfTest/MainWindow.SelfTest", StringComparison.Ordinal) ||
            !rel.EndsWith(".cs", StringComparison.Ordinal))
        {
            continue;
        }
        string[] lines = SplitLines(text);
        for (int i = 0; i < lines.Length; i++)
        {
            if (!delayRe.IsMatch(lines[i]))
            {
                continue;
            }
            int commentAt = lines[i].IndexOf("//", StringComparison.Ordinal);
            string comment = commentAt >= 0 ? lines[i][commentAt..] : "";
            int markerAt = comment.IndexOf(marker, StringComparison.Ordinal);
            if (markerAt >= 0 && comment[(markerAt + marker.Length)..].Trim().Length > 0)
            {
                continue;
            }
            errors.Add($"{rel}:{i + 1}: 字面量 Task.Delay 没有理由；能轮询状态就改用 WaitUntilAsync 或状态循环，" +
                       "确实需要固定观察窗口/等外部进程时在行尾注明 `// 固定等待：<理由>`");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 26

static List<string> CheckReleaseNotes(string root, string? gitRef)
{
    var errors = new List<string>();
    var placeholderRe = new Regex(@"(?<![A-Za-z0-9])(PLACEHOLDER|TODO|TBD|FIXME)(?![A-Za-z0-9])", RegexOptions.IgnoreCase);
    IEnumerable<(string Rel, string Text)> notes;
    if (gitRef is not null)
    {
        notes = GitTree(root, gitRef, "docs/releases")
            .Where(rel => rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(rel => rel, StringComparer.Ordinal)
            .Select(rel => (rel, RunGit(root, ["show", $"{gitRef}:{rel}"])));
    }
    else
    {
        string dir = Path.Combine(root, "docs", "releases");
        if (!Directory.Exists(dir))
        {
            return errors;
        }
        notes = Directory.EnumerateFiles(dir, "*.md", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(path => (Path.GetRelativePath(root, path).Replace('\\', '/'), File.ReadAllText(path)));
    }
    foreach (var (rel, text) in notes)
    {
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            var m = placeholderRe.Match(line);
            if (!m.Success)
            {
                continue;
            }
            errors.Add($"{rel}:{lineno}: 发布说明含未填写占位符 '{m.Value}'；" +
                       "先填入实测值（或删掉该数字）再提交与打 tag——占位符曾随 v0.2.0 tag 进入提交，事后只能改写历史重打标签；" +
                       "scripts/pack-zip.cs 同样会拒绝缺发布说明或含占位符的 tag");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 27

static List<string> CheckVideoFormatSource(string root, string? gitRef)
{
    var errors = new List<string>();
    // 拼接触发串，避免检查器自身源码被这条规则命中。
    string marker = "\"" + ".m2ts" + "\"";
    foreach (var (rel, text) in SourceFiles(root, gitRef))
    {
        if (rel == VideoFormatsFile)
        {
            continue;
        }
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            if (!line.Contains(marker, StringComparison.Ordinal))
            {
                continue;
            }
            errors.Add($"{rel}:{lineno}: 视频扩展名白名单重复了一份；唯一来源是 {VideoFormatsFile} 的 " +
                       "VideoFormats.Extensions / VideoFormats.IsVideoPath，拖放、文件选择器与系统播放器兜底都从这里取，" +
                       "不要在界面层另抄扩展名数组（两份名单会漂移并放过非视频文件）");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 28

static List<string> CheckXamlAccessibility(string root, string? gitRef)
{
    var errors = new List<string>();
    var controlRe = new Regex(
        @"<(Button|HyperlinkButton|RepeatButton|ToggleButton|TextBox|RichEditBox|PasswordBox|NumberBox|AutoSuggestBox|ComboBox|CheckBox|RadioButton|RadioButtons|ToggleSwitch|Slider|ListBox|ListView|GridView|Expander|MenuFlyoutItem|AppBarButton|NavigationViewItem|TabViewItem)(?=[\s/>])[^<>]*>",
        RegexOptions.Singleline);
    var idRe = new Regex(@"AutomationProperties\.AutomationId=""[^""]+""");
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.xaml"]))
    {
        foreach (Match m in controlRe.Matches(text))
        {
            if (idRe.IsMatch(m.Value))
            {
                continue;
            }
            int line = LineNumberAt(text, m.Index);
            string tag = m.Groups[1].Value;
            errors.Add($"{rel}:{line}: <{tag}> 缺少非空 AutomationProperties.AutomationId；" +
                       $"给交互控件补 AutomationProperties.AutomationId=\"<稳定英文标识>\"（键盘、读屏与 UI 自动化都靠它定位）");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 29

static List<string> CheckXamlTypography(string root, string? gitRef)
{
    var errors = new List<string>();
    var fontSizeRe = new Regex(@"\bFontSize=""[^""]+""");
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.xaml"]))
    {
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            var m = fontSizeRe.Match(line);
            if (!m.Success)
            {
                continue;
            }
            errors.Add($"{rel}:{lineno}: 视图写了 {m.Value} 字面量；改用内置文本样式 " +
                       "Style=\"{StaticResource CaptionTextBlockStyle}\" / BodyTextBlockStyle / BodyStrongTextBlockStyle / SubtitleTextBlockStyle");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 30

static List<string> CheckUiAsyncStoreCalls(string root, string? gitRef)
{
    var errors = new List<string>();
    var syncCallRe = new Regex(@"\bWorkspace\.(UseStore|RefreshFromStore|ApplyFilter|ResetFilter|LoadMore|SaveSelectedMetadata|DeleteSelectedCore|Reload|ReloadSelecting|ReloadAll)\s*\(");
    foreach (var (rel, text) in SourceFiles(root, gitRef))
    {
        if (!rel.StartsWith(WinSrc + "/", StringComparison.Ordinal) ||
            rel.Contains("/SelfTest/", StringComparison.Ordinal) ||
            rel.Contains("/Validation/", StringComparison.Ordinal))
        {
            continue;
        }
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            var m = syncCallRe.Match(line);
            if (!m.Success)
            {
                continue;
            }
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
            errors.Add($"{rel}:{lineno}: UI 生产代码调用了同步 Workspace.{method}(...)（界面线程会做全库 File.Exists/查询/写入而卡死）；" +
                       $"改用 {replacement}；同步方法只留给 SelfTest/、Validation/ 与无窗口 Verification");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 31

static List<string> CheckWinUiAnalyzer(string root, string? gitRef)
{
    var errors = new List<string>();
    string csproj = gitRef is not null
        ? RunGit(root, ["show", $"{gitRef}:{Csproj}"], throwOnError: false)
        : (File.Exists(Path.Combine(root, Csproj)) ? File.ReadAllText(Path.Combine(root, Csproj)) : "");
    if (string.IsNullOrWhiteSpace(csproj))
    {
        return errors;
    }
    string package = "Microsoft.Windows.SDK.BuildTools." + "WinUIAnalyzer";
    var reference = Regex.Match(csproj,
        $@"<PackageReference\s+Include=""{Regex.Escape(package)}""[\s\S]*?(?:/>|</PackageReference>)");
    if (!reference.Success)
    {
        errors.Add($"{Csproj}: 缺少 {package} 引用；没有它 WUI0xxx-WUI4xxx（x:Bind 模式、AutomationId 等）构建全绿却运行时踩坑。" +
                   $"执行 `dotnet add {Csproj} package {package}` 并保留 PrivateAssets=all");
    }
    else if (!Regex.IsMatch(reference.Value, @"(?:<PrivateAssets>\s*all\s*</PrivateAssets>|PrivateAssets=""all"")"))
    {
        errors.Add($"{Csproj}: {package} 必须保留 PrivateAssets=all（分析器只随本工程构建运行，不传递到 Core/测试工程）");
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 32

static List<string> CheckDpiScaledResize(string root, string? gitRef)
{
    var errors = new List<string>();
    const string call = "AppWindow.Resize(";
    foreach (var (rel, text) in SourceFiles(root, gitRef))
    {
        if (!rel.StartsWith(WinSrc + "/", StringComparison.Ordinal))
        {
            continue;
        }
        int idx = 0;
        while ((idx = text.IndexOf(call, idx, StringComparison.Ordinal)) >= 0)
        {
            int from = Math.Max(0, idx - 1500);
            int to = Math.Min(text.Length, idx + 600);
            if (!text[from..to].Contains("GetDpiForWindow", StringComparison.Ordinal))
            {
                errors.Add($"{rel}:{LineNumberAt(text, idx)}: AppWindow.Resize 使用物理像素且未按 DPI 缩放；" +
                           "先按 Win32.GetDpiForWindow(hwnd)/96 缩放 DIP 尺寸再 Resize（参考 DialogUtil.PositionOverOwner / MainWindow 构造），" +
                           "否则高 DPI 下窗口与对话框偏小");
            }
            idx += call.Length;
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- inputs

static IEnumerable<(string Rel, string Text)> SourceFiles(string root, string? gitRef, string[]? patterns = null)
{
    patterns ??= ["*.cs"];
    // 核心层（src/ClipVault.Core）与 WinUI 壳（src/ClipVault.Win）都属应用源码，规则 1/2/6/9/25 必须一起扫描。
    string[] sourceRoots = [CoreSrc, WinSrc];
    if (gitRef is not null)
    {
        foreach (var sourceRoot in sourceRoots)
        {
            foreach (var rel in GitTree(root, gitRef, sourceRoot))
            {
                bool wanted = patterns.Any(p => p.StartsWith("*.", StringComparison.Ordinal) &&
                    rel.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase));
                if (!wanted || rel.Contains("/obj/") || rel.Contains("/bin/"))
                {
                    continue;
                }
                yield return (rel, RunGit(root, ["show", $"{gitRef}:{rel}"]));
            }
        }
        yield break;
    }
    var files = new List<string>();
    foreach (var sourceRoot in sourceRoots)
    {
        var baseDir = Path.Combine(root, sourceRoot);
        if (!Directory.Exists(baseDir))
        {
            continue;
        }
        foreach (var pattern in patterns)
        {
            files.AddRange(Directory.EnumerateFiles(baseDir, pattern, SearchOption.AllDirectories));
        }
    }
    foreach (var path in files.Distinct().Order(StringComparer.Ordinal))
    {
        var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        if (rel.Contains("/obj/") || rel.Contains("/bin/"))
        {
            continue;
        }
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
        if (parts[0] == "docs")
        {
            return false; // historical reports keep the versions they shipped with
        }
        return surfaceFiles.Contains(rel) || (parts.Length > 1 && surfaceDirs.Contains(parts[0]));
    }

    if (gitRef is not null)
    {
        foreach (var rel in GitTree(root, gitRef, null))
        {
            if (!suffixes.Contains(Path.GetExtension(rel).ToLowerInvariant()) || !Wanted(rel))
            {
                continue;
            }
            yield return (rel, RunGit(root, ["show", $"{gitRef}:{rel}"]));
        }
        yield break;
    }
    var candidates = new List<string>();
    foreach (var f in surfaceFiles)
    {
        var p = Path.Combine(root, f);
        if (File.Exists(p))
        {
            candidates.Add(p);
        }
    }
    foreach (var d in surfaceDirs)
    {
        var baseDir = Path.Combine(root, d);
        if (Directory.Exists(baseDir))
        {
            candidates.AddRange(Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories));
        }
    }
    foreach (var path in candidates.Order(StringComparer.Ordinal))
    {
        var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        if (!suffixes.Contains(Path.GetExtension(rel).ToLowerInvariant()) || !Wanted(rel))
        {
            continue;
        }
        if (rel.Contains("/obj/") || rel.Contains("/bin/"))
        {
            continue;
        }
        yield return (rel, File.ReadAllText(path));
    }
}

static IEnumerable<string> GitTree(string root, string gitRef, string? path)
{
    var args = path is null
        ? new[] { "ls-tree", "-r", "--name-only", gitRef }
        : ["ls-tree", "-r", "--name-only", gitRef, "--", path];
    foreach (var line in SplitLines(RunGit(root, args)))
    {
        if (line.Length > 0)
        {
            yield return line;
        }
    }
}

// --------------------------------------------------------------------------- plumbing

static string[] SplitLines(string text) => text.Replace("\r\n", "\n").Split('\n');

static int LineNumberAt(string text, int index)
{
    int line = 1;
    int end = Math.Min(index, text.Length);
    for (int i = 0; i < end; i++)
    {
        if (text[i] == '\n')
        {
            line++;
        }
    }
    return line;
}

static string FindRepoRoot(string start)
{
    var dir = new DirectoryInfo(Path.GetFullPath(start));
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) &&
            File.Exists(Path.Combine(dir.FullName, Csproj)))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }
    throw new InvalidOperationException($"not inside the ClipVault repository (no AGENTS.md + {Csproj} above {start}); run from the repo root");
}

static string RunGit(string root, string[] gitArgs, bool throwOnError = true)
{
    var psi = new ProcessStartInfo("git")
    {
        WorkingDirectory = root,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in gitArgs)
    {
        psi.ArgumentList.Add(a);
    }
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException("git could not be started");
    var stdout = proc.StandardOutput.ReadToEnd();
    var stderr = proc.StandardError.ReadToEnd();
    proc.WaitForExit();
    if (proc.ExitCode != 0 && throwOnError)
    {
        throw new InvalidOperationException($"git {string.Join(' ', gitArgs)} failed ({proc.ExitCode}): {stderr.Trim()}");
    }
    return stdout;
}

// --------------------------------------------------------------------------- rule 16

static List<string> CheckHooksPath(string root)
{
    var errors = new List<string>();
    if (!Directory.Exists(Path.Combine(root, ".githooks")))
    {
        return errors;
    }
    string configured = RunGit(root, ["config", "--get", "core.hooksPath"], throwOnError: false).Trim();
    if (configured.Replace('\\', '/').TrimEnd('/') == ".githooks")
    {
        return errors;
    }
    errors.Add($"core.hooksPath 未指向 .githooks（当前：{(configured.Length == 0 ? "未设置" : $"'{configured}'")}）；" +
               "运行 git config core.hooksPath .githooks —— 否则 hook 静默不生效，" +
               "提交前的规则检查与中文提交主题校验等于不存在");
    return errors;
}

// --------------------------------------------------------------------------- rule 17

static List<string> CheckGitConfigCredentials(string root)
{
    var errors = new List<string>();
    string[] tokenPrefixes = ["x-access-token", "github_pat_", "ghp_", "gho_", "ghu_", "ghs_", "ghr_"];
    var userInfoRe = new Regex(@"[a-z][a-z0-9+.-]*://[^/\s@]+:[^/\s@]+@");
    // 只报键名，不回显值：一旦把值打出来，凭据就跟着进了终端日志与会话记录。
    foreach (var line in SplitLines(RunGit(root, ["config", "--local", "--list"], throwOnError: false)))
    {
        int eq = line.IndexOf('=', StringComparison.Ordinal);
        string key = eq < 0 ? line : line[..eq];
        string value = eq < 0 ? "" : line[(eq + 1)..];
        bool carriesSecret =
            (key.StartsWith("http.", StringComparison.OrdinalIgnoreCase) &&
             key.EndsWith(".extraheader", StringComparison.OrdinalIgnoreCase)) ||
            tokenPrefixes.Any(p => value.Contains(p, StringComparison.OrdinalIgnoreCase)) ||
            userInfoRe.IsMatch(value);
        if (carriesSecret)
        {
            errors.Add($"{key}: .git/config 里不许放凭据（明文 token 会随工作区被复制，且审查时看不见）；" +
                       "推送走 SSH deploy key，临时凭据用 git -c 在单次命令里传入、不落盘");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 18

static List<string> CheckPrivateKeys(string root)
{
    var errors = new List<string>();
    string[] keyExtensions = [".pem", ".key", ".pfx", ".p12"];
    // 只看被跟踪的文件：未跟踪的私钥不会进仓库，也就不会泄露。
    foreach (var rel in SplitLines(RunGit(root, ["ls-files"], throwOnError: false)))
    {
        if (rel.Length == 0 || !keyExtensions.Contains(Path.GetExtension(rel).ToLowerInvariant()))
        {
            continue;
        }
        errors.Add($"{rel}: 私钥/证书文件不入库；私钥只放在仓库外（如 ~/.ssh/）。" +
                   "已提交的密钥会被永久留在历史里，改写历史也清不干净");
    }
    return errors;
}


// --------------------------------------------------------------------------- rule 36

static List<string> CheckKeyframeSessionScope(string root, string? gitRef)
{
    var errors = new List<string>();
    const string editOwner = WinSrc + "/MainWindow.Edit.cs";
    string marker = "new " + "KeyframeSession(";
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.cs"]))
    {
        if (!rel.StartsWith(WinSrc + "/", StringComparison.Ordinal) || rel == editOwner)
        {
            continue;
        }
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            if (!line.Contains(marker, StringComparison.Ordinal))
            {
                continue;
            }
            errors.Add($"{rel}:{lineno}: 关键帧会话只能在剪辑台编排文件 {editOwner} 中创建（进入剪辑台启动，退出/换片/关窗即释放并取消后台扫描与窗口探针）；" +
                       "打开/播放流程不得启动关键帧解析——播放态不解析，退出剪辑必须停下后台轨");
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 37

static List<string> CheckKeyframeSettingsSource(string root, string? gitRef)
{
    var errors = new List<string>();
    string[] targets =
    [
        CoreSrc + "/Media/KeyframeSession.cs",
        CoreSrc + "/Media/KeyframeCache.cs",
        CoreSrc + "/Media/KeyframeService.cs",
        WinSrc + "/Views/SettingsDialog.xaml.cs",
    ];
    string[] defaultOwners =
    [
        CoreSrc + "/Media/KeyframeSession.cs",
        CoreSrc + "/Media/KeyframeCache.cs",
        CoreSrc + "/Media/KeyframeService.cs",
    ];
    var clampLiteralRe = new Regex(@"Math\.Clamp\([^)]*(?<![A-Za-z0-9_])\d+(?![A-Za-z0-9_])");
    var duplicateDefaultRe = new Regex(@"public\s+const\s+(?:int|double)\s+\w*Default\w*\s*=\s*\d");
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.cs"]))
    {
        if (!targets.Contains(rel))
        {
            continue;
        }
        int lineno = 0;
        foreach (var line in SplitLines(text))
        {
            lineno++;
            string code = CodeOnly(line);
            if (defaultOwners.Contains(rel) && duplicateDefaultRe.IsMatch(code))
            {
                errors.Add($"{rel}:{lineno}: 关键帧/缓存默认值只能在 AppConfig（Default* 常量），媒体层不要另立默认常量；" +
                           "改引用 AppConfig.Default*，否则默认值与用户设置各说各话");
            }
            if (clampLiteralRe.IsMatch(code))
            {
                errors.Add($"{rel}:{lineno}: 设置参数范围写死了数字字面量；引用 AppConfig.Min*/Max* 常量（唯一来源），" +
                           "设置窗口、媒体层与范围提示共用同一套上下限");
            }
        }
    }
    return errors;
}

// --------------------------------------------------------------------------- rule 38

static List<string> CheckSelftestShellBoundary(string root, string? gitRef)
{
    var errors = new List<string>();
    const string editOwner = WinSrc + "/MainWindow.Edit.cs";
    const string openMarker = "SystemPlayer.Open(";
    const string overrideMarker = "SystemOpenLauncherOverride";
    const string buttonMarker = "OpenCurrentInSystemPlayer()";
    var nullLauncherRe = new Regex(@"SystemPlayer\.Open\([^,]+,\s*null\b");
    foreach (var (rel, text) in SourceFiles(root, gitRef, ["*.cs"]))
    {
        bool isAutomated = rel.StartsWith(WinSrc + "/SelfTest/", StringComparison.Ordinal)
                           || rel.StartsWith(CoreSrc + "/Verification/", StringComparison.Ordinal);
        bool isEditOwner = rel == editOwner;
        if (!isAutomated && !isEditOwner)
        {
            continue;
        }
        string[] lines = SplitLines(text);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Contains(openMarker, StringComparison.Ordinal))
            {
                if (isAutomated && nullLauncherRe.IsMatch(line))
                {
                    errors.Add($"{rel}:{i + 1}: 自动化流程向 SystemPlayer.Open 传了 null launcher，会触发 ShellExecute 与外部播放器首次运行弹窗；" +
                               "传入 launcher 回调（Core.Verification）或先设置 SystemOpenLauncherOverride 再调用 OpenCurrentInSystemPlayer（窗口自测）");
                }
                if (isEditOwner && !line.Contains(overrideMarker, StringComparison.Ordinal))
                {
                    errors.Add($"{rel}:{i + 1}: 剪辑台「系统播放器打开原片」必须把 SystemOpenLauncherOverride 作为 launcher 参数传给 SystemPlayer.Open，" +
                               "不能写 null；生产环境 override 为空时仍走 ShellExecute，自测可注入而不污染桌面");
                }
            }
            if (isAutomated && line.Contains(buttonMarker, StringComparison.Ordinal))
            {
                bool injected = false;
                for (int j = i - 1; j >= Math.Max(0, i - 8); j--)
                {
                    string previous = lines[j];
                    if (previous.Contains(overrideMarker + " = null", StringComparison.Ordinal))
                    {
                        break;
                    }
                    if (previous.Contains(overrideMarker + " =", StringComparison.Ordinal))
                    {
                        injected = true;
                        break;
                    }
                }
                if (!injected)
                {
                    errors.Add($"{rel}:{i + 1}: 自测调用 OpenCurrentInSystemPlayer() 前必须先设置 SystemOpenLauncherOverride（最多 8 行内）；" +
                               "否则会 ShellExecute 打开 .mp4，触发 Windows Media Player 首次运行弹窗且拿不到 Process");
                }
            }
        }
    }
    return errors;
}
