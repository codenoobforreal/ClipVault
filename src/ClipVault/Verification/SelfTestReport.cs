using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClipVault.Config;

namespace ClipVault.Verification;

/// <summary>自测检查项：名称、是否通过、证据详情。</summary>
public sealed class SelfTestCheck
{
    public string Name { get; set; } = "";
    public bool Passed { get; set; }
    public string Detail { get; set; } = "";
}

/// <summary>自测报告指标字典的写入器：指标值为基础类型，裁剪后无需反射序列化。</summary>
internal sealed class SelfTestMetricsJsonConverter : JsonConverter<Dictionary<string, object?>>
{
    public override Dictionary<string, object?> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => throw new NotSupportedException();

    public override void Write(Utf8JsonWriter writer, Dictionary<string, object?> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (key, raw) in value)
        {
            writer.WritePropertyName(key);
            switch (raw)
            {
                case null:
                    writer.WriteNullValue();
                    break;
                case string s:
                    writer.WriteStringValue(s);
                    break;
                case bool b:
                    writer.WriteBooleanValue(b);
                    break;
                case int i:
                    writer.WriteNumberValue(i);
                    break;
                case long l:
                    writer.WriteNumberValue(l);
                    break;
                case double d:
                    writer.WriteNumberValue(d);
                    break;
                case float f:
                    writer.WriteNumberValue(f);
                    break;
                case decimal m:
                    writer.WriteNumberValue(m);
                    break;
                case uint ui:
                    writer.WriteNumberValue(ui);
                    break;
                default:
                    writer.WriteStringValue(Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "");
                    break;
            }
        }
        writer.WriteEndObject();
    }
}

/// <summary>自测报告：检查项、指标、错误与 mpv 相关日志，落盘为 JSON。</summary>
public sealed class SelfTestReport
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly AppJsonContext JsonContext = new(JsonOptions);

    public string Timestamp { get; set; } = DateTimeOffset.Now.ToString("o");
    public string App { get; set; } = "ClipVault 0.1.0 (M0)";
    public string VideoPath { get; set; } = "";
    public string LibmpvPath { get; set; } = "";
    public string MpvApiVersion { get; set; } = "";
    public bool Passed { get; set; }
    public long TotalMs { get; set; }
    public List<SelfTestCheck> Checks { get; set; } = new();
    [JsonConverter(typeof(SelfTestMetricsJsonConverter))]
    public Dictionary<string, object?> Metrics { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public List<string> RelevantMpvLogs { get; set; } = new();

    public string ToJson() => JsonSerializer.Serialize(this, JsonContext.SelfTestReport);

    public void AddCheck(string name, bool passed, string detail)
    {
        Checks.Add(new SelfTestCheck { Name = name, Passed = passed, Detail = detail });
        Console.WriteLine($"[SELFTEST] {(passed ? "PASS" : "FAIL")} | {name} | {detail}");
        DiagLog.Write($"selftest {(passed ? "PASS" : "FAIL")} | {name} | {detail}");
    }
}
