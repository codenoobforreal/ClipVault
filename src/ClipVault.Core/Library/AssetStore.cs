using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ClipVault.Library;

/// <summary>用户图片资产 module：独占命名/校验/写入去重/路径解析/文件删除与备份包资产提取；不碰 SQLite。</summary>
public sealed class AssetStore
{
    public const int MaxAssetBytes = 20 * 1024 * 1024;

    public static IReadOnlyList<string> AllowedExtensions { get; } = [".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp"];

    private static readonly Regex AssetNamePattern = new(
        "^[0-9a-f]{64}\\.(jpg|jpeg|png|webp|gif|bmp)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public AssetStore(string assetsDir)
    {
        if (string.IsNullOrWhiteSpace(assetsDir)) throw new ArgumentException("资产目录为空", nameof(assetsDir));
        AssetsDir = Path.GetFullPath(assetsDir);
    }

    public string AssetsDir { get; }

    public static bool IsValidAssetName(string? asset) => !string.IsNullOrWhiteSpace(asset) && AssetNamePattern.IsMatch(asset);

    public string PathOf(string? asset) => IsValidAssetName(asset) ? Path.Combine(AssetsDir, asset!) : "";

    public bool Exists(string? asset) => IsValidAssetName(asset) && File.Exists(PathOf(asset!));

    /// <summary>把本地图片按 sha256+扩展名去重写入资产目录，返回资产名。</summary>
    public string ImportFromFile(string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath)) throw new InvalidOperationException("图片路径为空");
        string src = Path.GetFullPath(sourceFilePath);
        if (!File.Exists(src)) throw new InvalidOperationException("图片文件不存在：" + src);
        string ext = Path.GetExtension(src).ToLowerInvariant();
        if (!AllowedExtensions.Contains(ext, StringComparer.Ordinal))
            throw new InvalidOperationException("不支持的图片格式（支持 jpg/jpeg/png/webp/gif/bmp）：" + ext);
        var info = new FileInfo(src);
        if (info.Length <= 0) throw new InvalidOperationException("图片文件为空：" + src);
        if (info.Length > MaxAssetBytes)
            throw new InvalidOperationException($"单张图片不能超过 {MaxAssetBytes / (1024 * 1024)} MB：{info.Name}");
        string hash;
        using (var stream = File.OpenRead(src))
            hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        string asset = hash + ext;
        Directory.CreateDirectory(AssetsDir);
        string dest = Path.Combine(AssetsDir, asset);
        if (!File.Exists(dest))
        {
            string temp = Path.Combine(AssetsDir, asset + "." + Guid.NewGuid().ToString("N") + ".part");
            try
            {
                File.Copy(src, temp, overwrite: true);
                File.Move(temp, dest, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        return asset;
    }

    /// <summary>从备份包提取引用的资产：校验资产名与路径穿越、已存在跳过、缺失抛 InvalidDataException，返回引用数。</summary>
    public int ImportFromArchive(string archivePath, string folderPrefix, IEnumerable<string> referenced)
    {
        ArgumentNullException.ThrowIfNull(referenced);
        var names = referenced.Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return 0;
        foreach (string asset in names)
        {
            if (!IsValidAssetName(asset))
                throw new InvalidDataException("备份包图片资产引用无效：" + asset);
        }
        Directory.CreateDirectory(AssetsDir);
        using var zip = ZipFile.OpenRead(archivePath);
        int extracted = 0;
        foreach (string asset in names)
        {
            var entry = zip.GetEntry(folderPrefix + asset)
                ?? throw new InvalidDataException("备份包缺少图片资产：" + asset);
            string dest = PathOf(asset);
            if (File.Exists(dest))
            {
                extracted++;
                continue;
            }
            string temp = dest + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using (var input = entry.Open())
                using (var output = File.Create(temp))
                    input.CopyTo(output);
                File.Move(temp, dest, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            extracted++;
        }
        return extracted;
    }

    /// <summary>删除资产文件；文件不存在或资产名无效时静默。</summary>
    public void DeleteFile(string asset)
    {
        if (!IsValidAssetName(asset)) return;
        try
        {
            string path = PathOf(asset);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            DiagLog.Write("asset cleanup failed: " + ex.Message);
        }
    }
}
