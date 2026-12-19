using System.Text.Json.Serialization;
using ClipVault.Backup;
using ClipVault.Editing;
using ClipVault.Verification;

namespace ClipVault.Config;

[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(EditProject))]
[JsonSerializable(typeof(BackupManifest))]
[JsonSerializable(typeof(BackupLibrary))]
[JsonSerializable(typeof(SelfTestReport))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}
