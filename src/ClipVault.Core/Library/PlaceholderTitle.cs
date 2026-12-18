using System.Globalization;

namespace ClipVault.Library;

/// <summary>占位标题：无有效标题的条目使用全库递增编号，最少 3 位，溢出自动扩位。</summary>
public static class PlaceholderTitle
{
    public const string Prefix = "未知视频";

    /// <summary>000→001 起编；编号 1000 自然变成「未知视频1000」。</summary>
    public static string Format(long number)
        => Prefix + number.ToString("D3", CultureInfo.InvariantCulture);
}

/// <summary>文件名乱码识别：只做保守启发式，识别失败仍可入库，用户可随后录入标题。</summary>
internal static class TitleQuality
{
    /// <summary>替换字符或典型 UTF-8 被按单字节解码后的 mojibake 片段视为乱码。</summary>
    internal static bool LooksGarbled(string? fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName ?? "");
        if (name.Length == 0) return false;
        if (name.Contains('\uFFFD')) return true;

        int suspicious = 0;
        int cjk = 0;
        int latin = 0;
        foreach (char c in name)
        {
            if (c is >= '\u0080' and <= '\u00FF') suspicious++;
            else if (c is >= '\u4E00' and <= '\u9FFF') cjk++;
            else if (char.IsAsciiLetter(c)) latin++;
        }
        return cjk == 0 && suspicious >= 3 && suspicious * 2 >= latin;
    }
}
