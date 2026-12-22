using ClipVault.Library;

namespace ClipVault.ViewModels;

/// <summary>「新建条目」对话框返回值：对话框已按字段表校验并规范化，工作台直接落库（不再二次解析字段）。</summary>
public sealed record ManualEntryInput(EntryMetadata Metadata);
