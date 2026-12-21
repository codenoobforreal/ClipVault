namespace ClipVault.Library;

/// <summary>
/// 条目关系的引用：一条关系（同内容组成员或片段映射的另一端）在文本里如何被指认。
/// 编号是首选写法，但编号可空且可改——只靠编号寻址会让无编号成员在往返中被丢掉，
/// 或让指向无编号条目的片段映射无法保存。这里用「编号优先、编号缺失时退回条目 id」的规则，
/// 让读回与写回都能落到同一个条目上。
/// </summary>
public static class EntryRelationRef
{
    /// <summary>引用文本的前缀：编号缺失时用条目 id 兜底，格式为 #&lt;id&gt;。</summary>
    public const char IdPrefix = '#';

    /// <summary>按编号与条目 id 生成引用文本；编号为空时退回 #&lt;id&gt;。</summary>
    public static string Format(string? code, long entryId)
    {
        string trimmed = (code ?? "").Trim();
        return trimmed.Length > 0 ? trimmed : $"{IdPrefix}{entryId}";
    }

    /// <summary>引用文本是否是 #&lt;id&gt; 形式的条目 id 引用。</summary>
    public static bool IsIdRef(string? text)
    {
        string trimmed = (text ?? "").Trim();
        return trimmed.Length > 1 && trimmed[0] == IdPrefix && long.TryParse(trimmed[1..], out _);
    }

    /// <summary>从 #&lt;id&gt; 形式的引用文本取出条目 id；不是该形式时返回 null。</summary>
    public static long? ParseIdRef(string? text)
    {
        string trimmed = (text ?? "").Trim();
        if (!IsIdRef(trimmed)) return null;
        return long.TryParse(trimmed[1..], out long id) ? id : null;
    }

    /// <summary>引用文本是否为界面直接显示的编号（无 # 前缀）。</summary>
    public static bool IsCodeRef(string? text)
        => (text ?? "").Trim().Length > 0 && !IsIdRef(text);

    /// <summary>
    /// 规范化关系引用列表：去空白、丢弃空引用、按首次出现顺序去重。
    /// 与名称列表分开：引用的元素可能是 #&lt;id&gt;，不能按名称列表的口径处理。
    /// </summary>
    public static List<string> NormalizeRefs(IEnumerable<string>? refs)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in refs ?? [])
        {
            string trimmed = (raw ?? "").Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }
        return result;
    }

    /// <summary>解析分隔文本为关系引用列表：按名称列表的分隔符拆分，再按引用口径规范化。</summary>
    public static List<string> ParseRefs(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? new List<string>()
            : NormalizeRefs(text.Split(NameListRules.Separators, StringSplitOptions.RemoveEmptyEntries));
}
