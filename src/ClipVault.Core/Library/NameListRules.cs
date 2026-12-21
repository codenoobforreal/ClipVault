namespace ClipVault.Library;

/// <summary>
/// 名称列表规则：把人员、导演、类别、别名与关系等名称集合规范化为去重且保序的列表。
/// 条目元数据 module、媒体库存储层与草稿共用这一份实现，分隔符与去重口径只此一处。
/// </summary>
public static class NameListRules
{
    /// <summary>名称列表分隔符：逗号、中文逗号、顿号、分号、中文分号与换行。</summary>
    public static readonly char[] Separators = [',', '，', '、', ';', '；', '\n', '\r'];

    /// <summary>名称列表的展示分隔符：顿号，用于把列表写回单行文本框。</summary>
    public const char DisplaySeparator = '、';

    /// <summary>规范化名称集合：去首尾空白、丢弃空名、按首次出现顺序去重（忽略大小写）。</summary>
    public static List<string> Normalize(IEnumerable<string>? names)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in names ?? [])
        {
            if ((raw ?? "").Trim() is { Length: > 0 } name && seen.Add(name))
            {
                result.Add(name);
            }
        }
        return result;
    }

    /// <summary>解析分隔文本为名称列表：先按分隔符拆分，再规范化。</summary>
    public static List<string> Parse(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? new List<string>()
            : Normalize(text.Split(Separators, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>把名称列表写回单行文本：用展示分隔符连接。</summary>
    public static string Format(IEnumerable<string>? names)
        => string.Join(DisplaySeparator, Normalize(names));

    /// <summary>往名称列表文本追加一个名称：已存在（忽略大小写）则保持原样，否则追加到末尾。</summary>
    public static string Append(string? text, string? name)
    {
        string trimmed = (name ?? "").Trim();
        List<string> names = Parse(text);
        if (trimmed.Length > 0 && !names.Any(n => string.Equals(n, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            names.Add(trimmed);
        }
        return Format(names);
    }
}
