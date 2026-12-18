using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipVault.Config;

/// <summary>根目录 config.json：自定义工具路径与默认预览画质。</summary>
public sealed class AppConfig
{
    /// <summary>自定义 ffmpeg.exe 路径；为空时使用 runtime/ffmpeg/ 或 PATH。</summary>
    public string? FfmpegPath { get; set; }

    /// <summary>自定义 ffprobe.exe 路径。</summary>
    public string? FfprobePath { get; set; }

    /// <summary>自定义 libmpv-2.dll 路径。</summary>
    public string? LibmpvPath { get; set; }

    /// <summary>默认预览画质：source / 1080p / 720p / 480p。</summary>
    public string DefaultQuality { get; set; } = "source";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly AppJsonContext JsonContext = new(JsonOptions);

    public static AppConfig LoadOrCreate(string path)
    {
        if (!File.Exists(path))
        {
            var created = new AppConfig();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.WriteAllText(path, JsonSerializer.Serialize(created, JsonContext.AppConfig));
            }
            catch
            {
                // 只读介质等场景忽略
            }
            return created;
        }

        try
        {
            var json = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize(json, JsonContext.AppConfig);
            return cfg ?? new AppConfig();
        }
        catch
        {
            return new AppConfig();
        }
    }
}
