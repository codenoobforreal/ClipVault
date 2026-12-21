using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace ClipVault.Analyzers;

/// <summary>仓库级诊断：把原先 scripts/check-repeated-mistakes.cs 里靠文本扫描的代码语义规则
/// 变成编译期诊断（改坏就编译不过，IDE 当场提示）。文档/XAML/二进制/配置类规则仍留在脚本里。</summary>
internal static class Diagnostics
{
    private const string Category = "ClipVault";

    private static DiagnosticDescriptor Rule(string id, string title, string message) =>
        new(id, title, message, Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor ProcessBoundary = Rule(
        "CLV0001",
        "媒体进程边界",
        "FFmpeg/FFprobe 进程只允许出现在 Media/MediaProcess.cs；系统播放器关联只允许出现在 Library/SystemPlayer.cs（当前文件：{0}）");

    public static readonly DiagnosticDescriptor WarningPragma = Rule(
        "CLV0002",
        "禁止压制告警",
        "不要用 #pragma warning disable/restore 压制告警（TreatWarningsAsErrors 打开）：迁移到新 API 或修掉告警");

    public static readonly DiagnosticDescriptor VideoExtensionLiteral = Rule(
        "CLV0003",
        "视频扩展名单一来源",
        "视频扩展名白名单只能来自 VideoFormats.Extensions / IsVideoPath；不要在界面层另抄一份（{0}）");

    public static readonly DiagnosticDescriptor UiSyncIo = Rule(
        "CLV0004",
        "UI 线程禁止同步库 I/O",
        "UI 生产代码调用了同步 Workspace.{0}(...)：改用 *Async（UseStore→AttachStore 或 RefreshFromStoreAsync）；同步方法只留给 SelfTest/、Validation/ 与无窗口 Verification");

    public static readonly DiagnosticDescriptor DpiResize = Rule(
        "CLV0005",
        "AppWindow.Resize 必须按 DPI 缩放",
        "AppWindow.Resize 使用物理像素：先按 Win32.GetDpiForWindow(hwnd)/96 缩放 DIP 尺寸再 Resize，否则高 DPI 下窗口偏小");

    public static readonly DiagnosticDescriptor KeyframeSessionCreation = Rule(
        "CLV0006",
        "关键帧会话单一创建点",
        "KeyframeSession 只能在 EditSessionController.cs 中创建（进入剪辑台启动，退出/换片/关窗即释放）；打开/播放流程不得解析关键帧");

    public static readonly DiagnosticDescriptor KeyframeDefaults = Rule(
        "CLV0007",
        "关键帧/缓存默认值与范围单一来源",
        "关键帧/缓存默认值与范围只能来自 AppConfig（Default*/Min*/Max* 常量）：{0}");

    public static readonly DiagnosticDescriptor SelftestShellBoundary = Rule(
        "CLV0008",
        "自测不得启动系统 shell 关联",
        "自动化流程不得让 SystemPlayer.Open 走 ShellExecute（会弹 Windows 播放器首启框）：{0}");

    public static readonly DiagnosticDescriptor EvidenceSnapshot = Rule(
        "CLV0009",
        "自测证据必须读快照局部变量",
        "report.AddCheck 的 detail 读取了可变字段 {0}：先复制到局部变量再拼 detail，否则后续动作/重置会让证据打印陈旧状态");

    public static readonly DiagnosticDescriptor SettingsDialogClone = Rule(
        "CLV0010",
        "设置对话框必须从 clone 构造",
        "SettingsDialog 不能用 new AppConfig() 从零构造：会静默丢掉表单未显示的字段；从 current.Clone() 开始，只覆盖表单字段");
}

internal static class Paths
{
    public static string Normalize(string path) => path.Replace('\\', '/');

    public static bool InSrc(SyntaxTree tree) =>
        Normalize(tree.FilePath).Contains("/src/ClipVault.", StringComparison.Ordinal);

    public static bool InCore(SyntaxTree tree) =>
        Normalize(tree.FilePath).Contains("/src/ClipVault.Core/", StringComparison.Ordinal);

    public static bool InWin(SyntaxTree tree) =>
        Normalize(tree.FilePath).Contains("/src/ClipVault.Win/", StringComparison.Ordinal);

    public static bool EndsWith(SyntaxTree tree, string suffix) =>
        Normalize(tree.FilePath).EndsWith(suffix, StringComparison.Ordinal);

    public static bool InSelfTestOrValidation(SyntaxTree tree)
    {
        string p = Normalize(tree.FilePath);
        return p.Contains("/SelfTest/", StringComparison.Ordinal) || p.Contains("/Validation/", StringComparison.Ordinal);
    }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProcessBoundaryAnalyzer : DiagnosticAnalyzer
{
    private static readonly string[] Allowed =
    [
        "/src/ClipVault.Core/Media/MediaProcess.cs",
        "/src/ClipVault.Core/Library/SystemPlayer.cs",
    ];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.ProcessBoundary];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeCreation, SyntaxKind.ObjectCreationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
    }

    private static void AnalyzeCreation(SyntaxNodeAnalysisContext context)
    {
        if (!Paths.InSrc(context.Node.SyntaxTree) || IsAllowed(context.Node.SyntaxTree)) return;
        if (context.SemanticModel.GetTypeInfo(context.Node, context.CancellationToken).Type is not INamedTypeSymbol type) return;
        if (type.Name != "ProcessStartInfo" || type.ContainingNamespace?.ToDisplayString() != "System.Diagnostics") return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ProcessBoundary, context.Node.GetLocation(), Paths.Normalize(context.Node.SyntaxTree.FilePath)));
    }

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
    {
        if (!Paths.InSrc(context.Node.SyntaxTree) || IsAllowed(context.Node.SyntaxTree)) return;
        if (context.SemanticModel.GetSymbolInfo(context.Node, context.CancellationToken).Symbol is not IMethodSymbol method) return;
        if (method.Name != "Start" || method.ContainingType?.ToDisplayString() != "System.Diagnostics.Process") return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ProcessBoundary, context.Node.GetLocation(), Paths.Normalize(context.Node.SyntaxTree.FilePath)));
    }

    private static bool IsAllowed(SyntaxTree tree) => Allowed.Any(a => Paths.Normalize(tree.FilePath).EndsWith(a, StringComparison.Ordinal));
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WarningPragmaAnalyzer : DiagnosticAnalyzer
{
    private static readonly Regex PragmaRe = new(@"#pragma\s+warning\s+(?:disable|restore)\b", RegexOptions.CultureInvariant);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.WarningPragma];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxTreeAction(AnalyzeTree);
    }

    private static void AnalyzeTree(SyntaxTreeAnalysisContext context)
    {
        if (!Paths.InSrc(context.Tree)) return;
        SourceText text = context.Tree.GetText(context.CancellationToken);
        foreach (TextLine line in text.Lines)
        {
            if (!PragmaRe.IsMatch(line.ToString())) continue;
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.WarningPragma,
                Location.Create(context.Tree, line.Span)));
        }
    }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class VideoExtensionAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // 只用作“白名单被另抄一份”的哨兵：VideoFormats 是唯一来源，其它文件出现这个字面量即说明又抄了一份。
        ".m2ts",
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.VideoExtensionLiteral];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.StringLiteralExpression);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        if (!Paths.InSrc(context.Node.SyntaxTree)) return;
        if (Paths.EndsWith(context.Node.SyntaxTree, "/Media/VideoFormats.cs")) return;
        var literal = (LiteralExpressionSyntax)context.Node;
        string value = literal.Token.ValueText;
        if (!Extensions.Contains(value)) return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.VideoExtensionLiteral, literal.GetLocation(), value));
    }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UiSyncIoAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> SyncCalls = new(StringComparer.Ordinal)
    {
        "UseStore", "RefreshFromStore", "ApplyFilter", "ResetFilter", "LoadMore",
        "SaveSelectedMetadata", "DeleteSelectedCore", "Reload", "ReloadSelecting", "ReloadAll",
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.UiSyncIo];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.InvocationExpression);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        if (!Paths.InWin(context.Node.SyntaxTree) || Paths.InSelfTestOrValidation(context.Node.SyntaxTree)) return;
        if (context.SemanticModel.GetSymbolInfo(context.Node, context.CancellationToken).Symbol is not IMethodSymbol method) return;
        if (!SyncCalls.Contains(method.Name)) return;
        if (method.ContainingType?.Name != "LibraryWorkspace") return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.UiSyncIo, context.Node.GetLocation(), method.Name));
    }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DpiResizeAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.DpiResize];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.InvocationExpression);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        if (!Paths.InWin(context.Node.SyntaxTree)) return;
        if (context.SemanticModel.GetSymbolInfo(context.Node, context.CancellationToken).Symbol is not IMethodSymbol method) return;
        if (method.Name != "Resize" || method.ContainingType?.Name != "AppWindow") return;
        var member = context.Node.Ancestors().FirstOrDefault(a => a is MemberDeclarationSyntax or LocalFunctionStatementSyntax);
        if (member is not null && member.ToString().Contains("GetDpiForWindow", StringComparison.Ordinal)) return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.DpiResize, context.Node.GetLocation()));
    }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class KeyframeSessionCreationAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.KeyframeSessionCreation];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.ObjectCreationExpression);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        if (!Paths.InSrc(context.Node.SyntaxTree)) return;
        if (Paths.EndsWith(context.Node.SyntaxTree, "/EditSessionController.cs")) return;
        if (context.SemanticModel.GetTypeInfo(context.Node, context.CancellationToken).Type is not INamedTypeSymbol type) return;
        if (type.Name != "KeyframeSession") return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.KeyframeSessionCreation, context.Node.GetLocation()));
    }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class KeyframeDefaultsAnalyzer : DiagnosticAnalyzer
{
    private static readonly string[] MediaDefaults =
    [
        "/src/ClipVault.Core/Media/KeyframeSession.cs",
        "/src/ClipVault.Core/Media/KeyframeCache.cs",
        "/src/ClipVault.Core/Media/KeyframeService.cs",
    ];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.KeyframeDefaults];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeClamp, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeConst, SyntaxKind.FieldDeclaration);
    }

    private static bool InScope(SyntaxTree tree) =>
        Paths.EndsWith(tree, "/src/ClipVault.Core/Media/KeyframeSession.cs") ||
        Paths.EndsWith(tree, "/src/ClipVault.Core/Media/KeyframeCache.cs") ||
        Paths.EndsWith(tree, "/src/ClipVault.Core/Media/KeyframeService.cs") ||
        Paths.EndsWith(tree, "/src/ClipVault.Win/Views/SettingsDialog.xaml.cs");

    private static void AnalyzeClamp(SyntaxNodeAnalysisContext context)
    {
        if (!InScope(context.Node.SyntaxTree)) return;
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method) return;
        if (method.Name != "Clamp" || method.ContainingType?.ToDisplayString() != "System.Math") return;
        bool hasLiteral = invocation.ArgumentList.Arguments
            .Any(a => a.Expression.DescendantNodesAndSelf().Any(n => n is LiteralExpressionSyntax l && l.IsKind(SyntaxKind.NumericLiteralExpression)));
        if (!hasLiteral) return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.KeyframeDefaults, invocation.GetLocation(), "设置参数范围写死了数字字面量"));
    }

    private static void AnalyzeConst(SyntaxNodeAnalysisContext context)
    {
        if (!MediaDefaults.Any(a => Paths.Normalize(context.Node.SyntaxTree.FilePath).EndsWith(a, StringComparison.Ordinal))) return;
        var field = (FieldDeclarationSyntax)context.Node;
        if (!field.Modifiers.Any(SyntaxKind.PublicKeyword) || !field.Modifiers.Any(SyntaxKind.ConstKeyword)) return;
        foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
            if (variable.Identifier.ValueText.Contains("Default", StringComparison.Ordinal))
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.KeyframeDefaults, variable.GetLocation(), "媒体层另立了 Default* 默认值常量"));
    }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SelftestShellBoundaryAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.SelftestShellBoundary];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeOpen, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeButton, SyntaxKind.InvocationExpression);
    }

    private static void AnalyzeOpen(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method) return;
        if (method.Name != "Open" || method.ContainingType?.Name != "SystemPlayer") return;
        if (invocation.ArgumentList.Arguments.Count < 2) return;
        string second = invocation.ArgumentList.Arguments[1].Expression.ToString();
        bool automated = Paths.InSelfTestOrValidation(context.Node.SyntaxTree)
            || Paths.Normalize(context.Node.SyntaxTree.FilePath).Contains("/src/ClipVault.Core/Verification/", StringComparison.Ordinal);
        if (automated && second == "null")
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.SelftestShellBoundary, invocation.GetLocation(),
                "自动化流程给 SystemPlayer.Open 传了 null launcher；传 launcher 回调，或先设置 SystemOpenLauncherOverride"));
            return;
        }
        if (Paths.EndsWith(context.Node.SyntaxTree, "/MainWindow.Edit.cs") && !second.Contains("SystemOpenLauncherOverride", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.SelftestShellBoundary, invocation.GetLocation(),
                "剪辑台「系统播放器打开原片」必须把 SystemOpenLauncherOverride 作为 launcher 参数传给 SystemPlayer.Open"));
        }
    }

    private static void AnalyzeButton(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method) return;
        if (method.Name != "OpenCurrentInSystemPlayer") return;
        if (!Paths.Normalize(context.Node.SyntaxTree.FilePath).Contains("/src/ClipVault.Win/SelfTest/", StringComparison.Ordinal)) return;
        var block = invocation.Ancestors().OfType<BlockSyntax>().FirstOrDefault();
        if (block is null) return;
        int index = block.Statements.IndexOf(invocation.Ancestors().OfType<StatementSyntax>().First());
        bool injected = false;
        for (int i = index - 1; i >= 0 && i >= index - 8; i--)
        {
            string text = block.Statements[i].ToString();
            if (text.Contains("SystemOpenLauncherOverride = null", StringComparison.Ordinal)) break;
            if (text.Contains("SystemOpenLauncherOverride =", StringComparison.Ordinal)) { injected = true; break; }
        }
        if (!injected)
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.SelftestShellBoundary, invocation.GetLocation(),
                "自测调用 OpenCurrentInSystemPlayer() 前必须先设置 SystemOpenLauncherOverride（最多 8 条语句内）"));
    }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EvidenceSnapshotAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> MutableMembers = new(StringComparer.Ordinal)
    {
        "_vm", "_player", "_source", "_edit", "_mediaInfo", "_keyframeSession", "_waveReady", "_waveFailed",
        "_thumbLoadCount", "_waveLoadCount", "_thumbFramesShown", "_editAwaitingVideo",
        "Timeline", "EditPanel", "EditInfoBar", "SegmentList", "EditUndoButton", "EditRedoButton",
        "ThumbToggle", "WaveToggle", "TimelineZoomBar", "TimelineZoomTextBlock", "TimelineZoomSlider",
        "TimelineScrollBar", "TimelineFitButton", "EditOpenVideoButton", "SplitSegmentButton",
        "player", "vm", "flowVm", "PlayerRoot", "LibraryRoot", "OpenButton", "QualityBox",
        "VolumeSlider", "VolumeTextBlock", "MuteButton", "ConfirmDialog", "Root", "LibraryView",
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.EvidenceSnapshot];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.InvocationExpression);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method) return;
        if (method.Name != "AddCheck" || method.ContainingType?.Name != "SelfTestReport") return;
        // 与原先脚本检查的范围一致：只有窗口自测与无窗口验证的自测报告证据受此约束，
        // Validation/Phase1 的探针读取的是即时表达式，不存在“先动作后拼证据”的陈旧问题。
        string file = Paths.Normalize(context.Node.SyntaxTree.FilePath);
        if (!file.Contains("/src/ClipVault.Win/SelfTest/", StringComparison.Ordinal) &&
            !file.Contains("/src/ClipVault.Core/Verification/", StringComparison.Ordinal)) return;
        if (invocation.ArgumentList.Arguments.Count < 3) return;
        ExpressionSyntax detail = invocation.ArgumentList.Arguments[2].Expression;
        foreach (IdentifierNameSyntax name in detail.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (!MutableMembers.Contains(name.Identifier.ValueText)) continue;
            ISymbol? symbol = context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol;
            if (symbol is IFieldSymbol or IPropertySymbol)
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.EvidenceSnapshot, name.GetLocation(), name.Identifier.ValueText));
                break;
            }
        }
    }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SettingsDialogCloneAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.SettingsDialogClone];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.ObjectCreationExpression);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        if (!Paths.EndsWith(context.Node.SyntaxTree, "/Views/SettingsDialog.xaml.cs")) return;
        if (context.SemanticModel.GetTypeInfo(context.Node, context.CancellationToken).Type is not INamedTypeSymbol type) return;
        if (type.Name != "AppConfig") return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.SettingsDialogClone, context.Node.GetLocation()));
    }
}
