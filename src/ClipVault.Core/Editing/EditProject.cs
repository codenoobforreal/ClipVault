using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClipVault.Config;

namespace ClipVault.Editing;

/// <summary>剪辑项目侧车文件（.cvproj.json）：只保存源视频指纹、片段顺序/起止/生成序号与序号高水位；每个视频仅一份、覆盖保存、不留历史版本。</summary>
public sealed class EditProject
{
    public int SchemaVersion { get; set; } = EditProjectStore.CurrentSchemaVersion;
    public string SourcePath { get; set; } = "";
    public long SourceSize { get; set; }
    public long SourceLastWriteUtcTicks { get; set; }
    public int GenerationHighWater { get; set; }
    public List<EditProjectSegment> Segments { get; set; } = new();
}

public sealed class EditProjectSegment
{
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public int GenerationIndex { get; set; }
}

public enum ProjectLoadStatus
{
    NotFound,
    Loaded,
    Mismatch,
    UnsupportedVersion,
    Invalid,
}

public sealed record ProjectLoadResult(ProjectLoadStatus Status, EditProject? Project, string Message);

/// <summary>项目文件读写：默认侧车 &lt;视频完整文件名&gt;.cvproj.json（与源视频同目录），目录不可写时回退 data/projects/。</summary>
public static class EditProjectStore
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxProjectSegments = 10000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
    private static readonly AppJsonContext JsonContext = new(JsonOptions);

    public static string SidecarPath(string videoPath) => Path.GetFullPath(videoPath) + ".cvproj.json";

    /// <summary>回退工程路径（sidecar 不可写时使用）；projectsDirectory 为空表示只写侧车。</summary>
    public static string FallbackPath(string videoPath, string projectsDirectory)
    {
        if (string.IsNullOrWhiteSpace(projectsDirectory)) return "";
        string normalized = Path.GetFullPath(videoPath).ToLowerInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        string name = Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
        return Path.Combine(projectsDirectory, name + ".cvproj.json");
    }

    public static EditProject BuildState(string videoPath, IReadOnlyList<ClipSegment> segments, int generationHighWater)
    {
        var fi = new FileInfo(videoPath);
        var project = new EditProject
        {
            SchemaVersion = CurrentSchemaVersion,
            SourcePath = Path.GetFullPath(videoPath),
            SourceSize = fi.Exists ? fi.Length : 0,
            SourceLastWriteUtcTicks = fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0,
            GenerationHighWater = Math.Max(0, generationHighWater),
        };
        foreach (var s in segments)
            project.Segments.Add(new EditProjectSegment
            {
                StartSeconds = s.StartSeconds,
                EndSeconds = s.EndSeconds,
                GenerationIndex = s.GenerationIndex,
            });
        return project;
    }

    public static ProjectLoadResult Load(string videoPath, string projectsDirectory = "")
    {
        string sidecar = SidecarPath(videoPath), fallback = FallbackPath(videoPath, projectsDirectory);
        string path = File.Exists(sidecar) ? sidecar : fallback.Length > 0 && File.Exists(fallback) ? fallback : "";
        if (path.Length == 0)
            return new ProjectLoadResult(ProjectLoadStatus.NotFound, null, "");
        try
        {
            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
                return new ProjectLoadResult(ProjectLoadStatus.Invalid, null, "项目文件为空，未自动恢复");
            var project = JsonSerializer.Deserialize(json, JsonContext.EditProject);
            if (project is null)
                return new ProjectLoadResult(ProjectLoadStatus.Invalid, null, "项目文件内容无效，未自动恢复");
            if (project.SchemaVersion > CurrentSchemaVersion)
                return new ProjectLoadResult(ProjectLoadStatus.UnsupportedVersion, null,
                    $"项目文件版本更高（schemaVersion={project.SchemaVersion}），未自动恢复");
            if (project.Segments is null || project.Segments.Count > MaxProjectSegments)
                return new ProjectLoadResult(ProjectLoadStatus.Invalid, null, "项目文件片段数量异常，未自动恢复");
            var fi = new FileInfo(videoPath);
            if (!fi.Exists || fi.Length != project.SourceSize || fi.LastWriteTimeUtc.Ticks != project.SourceLastWriteUtcTicks)
                return new ProjectLoadResult(ProjectLoadStatus.Mismatch, null, "项目文件与当前视频不匹配（文件大小或修改时间已变化），未自动恢复");
            if (!IsValid(project, videoPath, out string invalidReason))
                return new ProjectLoadResult(ProjectLoadStatus.Invalid, null, invalidReason);
            return new ProjectLoadResult(ProjectLoadStatus.Loaded, project, $"已从项目文件恢复 {project.Segments.Count} 个片段");
        }
        catch (Exception ex)
        {
            return new ProjectLoadResult(ProjectLoadStatus.Invalid, null, "项目文件读取失败，未自动恢复：" + ex.Message);
        }
    }

    /// <summary>保存项目（覆盖写）；优先侧车，失败回退 data/projects/。片段为空时由调用方改为删除。</summary>
    public static bool Save(string videoPath, EditProject project, string projectsDirectory = "")
    {
        project.SchemaVersion = CurrentSchemaVersion;
        project.SourcePath = Path.GetFullPath(videoPath);
        try
        {
            return TryWrite(SidecarPath(videoPath), project);
        }
        catch
        {
            /* 目录只读或无权限时回退应用数据目录 */
        }
        string fallback = FallbackPath(videoPath, projectsDirectory);
        if (fallback.Length == 0) return false;
        try
        {
            return TryWrite(fallback, project);
        }
        catch
        {
            return false;
        }
    }

    public static void Delete(string videoPath, string projectsDirectory = "")
    {
        TryDelete(SidecarPath(videoPath));
        string fallback = FallbackPath(videoPath, projectsDirectory);
        if (fallback.Length > 0) TryDelete(fallback);
    }

    private static bool TryWrite(string path, EditProject project)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        string partial = path + ".part-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(partial, JsonSerializer.Serialize(project, JsonContext.EditProject));
            File.Move(partial, path, overwrite: true);
            return true;
        }
        finally
        {
            TryDelete(partial);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            /* 清理失败不影响主流程 */
        }
    }

    private static bool IsValid(EditProject project, string videoPath, out string error)
    {
        error = "";
        foreach (var s in project.Segments)
        {
            if (!double.IsFinite(s.StartSeconds) || !double.IsFinite(s.EndSeconds) || s.StartSeconds < 0 || s.EndSeconds <= s.StartSeconds
                || s.GenerationIndex <= 0)
            {
                error = "项目文件包含非法片段，未自动恢复";
                return false;
            }
        }
        return true;
    }
}
