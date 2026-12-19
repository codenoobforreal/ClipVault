using System.Reflection;
using ClipVault.Config;

namespace ClipVault.Tests;

/// <summary>AppConfig 字段完整性：CopyFrom/Clone 必须覆盖全部公有可写属性（防止新增设置字段在保存/克隆时静默丢失）。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class AppConfigCopyTests
{
    [TestMethod]
    public void CopyFromAndCloneCoverEveryPublicWritableProperty()
    {
        var defaults = new AppConfig();
        var source = new AppConfig();
        var properties = typeof(AppConfig).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead && property.CanWrite)
            .ToArray();
        Assert.IsTrue(properties.Length >= 25, $"AppConfig 公有可写属性仅 {properties.Length} 个，疑似反射失效");
        int offset = 0;
        foreach (var property in properties)
        {
            object? baseValue = property.GetValue(defaults);
            object? sample = baseValue switch
            {
                bool flag => !flag,
                int number => number + 100 + offset,
                string text => text + "-copy-test",
                null when property.PropertyType == typeof(string) => "copy-test-" + property.Name,
                _ => null,
            };
            Assert.IsNotNull(sample, $"{property.Name} 的类型 {property.PropertyType.Name} 缺少测试取值");
            property.SetValue(source, sample);
            offset++;
        }
        var target = new AppConfig();
        target.CopyFrom(source);
        foreach (var property in properties)
            Assert.AreEqual(property.GetValue(source), property.GetValue(target), $"CopyFrom 漏拷字段 {property.Name}：新增或修改 AppConfig 字段时必须同步 CopyFrom");
        var clone = source.Clone();
        foreach (var property in properties)
            Assert.AreEqual(property.GetValue(source), property.GetValue(clone), $"Clone 漏拷字段 {property.Name}");
    }
}
