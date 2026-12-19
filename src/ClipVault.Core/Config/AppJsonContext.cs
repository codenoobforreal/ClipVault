using System.Text.Json.Serialization;
using ClipVault.Backup;
using ClipVault.Verification;

namespace ClipVault.Config;

[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(BackupManifest))]
[JsonSerializable(typeof(BackupLibrary))]
[JsonSerializable(typeof(SelfTestReport))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}
