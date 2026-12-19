namespace ClipVault.Editing;

/// <summary>无损导出的目标路径解析结果：Directory 为最终落盘目录，NeedsOverwriteConfirm 仅供 UI 决定是否弹覆盖确认。</summary>
public sealed record ExportTargetResolution(string Directory, string Path, bool NeedsOverwriteConfirm);

/// <summary>导出目标解析唯一实现：输出目录留空=源视频所在目录，显式指定时才用指定目录；冲突按覆盖策略（询问/直接覆盖/自动改名 _1…_9999）。</summary>
public static class ExportTarget
{
    public const int MaxRenameAttempts = 9999;

    public static ExportTargetResolution Resolve(string sourcePath, ExportOptions options, int effectiveSegmentCount,
        DateTime now, Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var opts = options.Clone().Normalize();
        string source = sourcePath ?? "";
        string directory = string.IsNullOrWhiteSpace(opts.OutputDirectory)
            ? Path.GetDirectoryName(source) ?? ""
            : opts.OutputDirectory;
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("无法确定导出目录：源视频路径为空且未指定输出目录");
        var exists = fileExists ?? File.Exists;
        string baseName = ExportNaming.SuggestBaseName(opts.FileNameTemplate, source, opts.CutMode, effectiveSegmentCount, now);
        string path = Path.Combine(directory, baseName + opts.Extension);
        if (!exists(path))
            return new ExportTargetResolution(directory, path, false);
        if (opts.Overwrite == "overwrite")
            return new ExportTargetResolution(directory, path, false);
        if (opts.Overwrite == "rename")
        {
            for (int attempt = 1; attempt <= MaxRenameAttempts; attempt++)
            {
                string candidate = Path.Combine(directory, $"{baseName}_{attempt}{opts.Extension}");
                if (!exists(candidate))
                    return new ExportTargetResolution(directory, candidate, false);
            }
            throw new InvalidOperationException($"同名文件过多，自动改名已达上限 {MaxRenameAttempts}；请清理输出目录或关闭「自动改名」策略");
        }
        return new ExportTargetResolution(directory, path, true);
    }
}
