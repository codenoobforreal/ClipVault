using System.Text.Json.Serialization;
using ClipVault.Backup;
using ClipVault.Verification;

namespace ClipVault.Config;

/// <summary>System.Text.Json 源生成上下文：为配置、备份与自测报告提供裁剪安全的序列化元数据。</summary>
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(BackupManifest))]
[JsonSerializable(typeof(BackupLibrary))]
[JsonSerializable(typeof(SelfTestReport))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}
