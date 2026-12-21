namespace ClipVault.Library;

/// <summary>
/// 导入重建时的字段级警告：某条目的某个元数据字段被丢弃。
/// 导入的数据来自外部备份包，非法值不阻断整次导入，但必须让用户看见丢了什么。
/// </summary>
/// <param name="EntryCode">条目编号；无编号时为空。</param>
/// <param name="FieldKey">被丢弃的元数据字段键。</param>
/// <param name="FieldLabel">字段的中文名，供界面直接展示。</param>
/// <param name="RawValue">被丢弃的原值。</param>
/// <param name="Reason">丢弃原因。</param>
public sealed record MetadataImportWarning(string EntryCode, string FieldKey, string FieldLabel, string RawValue, string Reason);
