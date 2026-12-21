using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClipVault.Tests;

/// <summary>测试套件自身的约定：单框架（MSTest）与每个 TestClass 都有合法 TestCategory。
/// 这些原先由 scripts/check-repeated-mistakes.cs 的文本扫描守卫，改为在测试运行期用反射校验。</summary>
[TestClass]
[TestCategory("Unit")]
public sealed class TestSuiteConventionsTests
{
    private static readonly string[] AllowedCategories = ["Unit", "Integration", "EndToEnd"];

    [TestMethod]
    public void TestClassesDeclareAllowedCategory()
    {
        var offenders = Assembly.GetExecutingAssembly().GetTypes()
            .Where(t => t.GetCustomAttribute<TestClassAttribute>() is not null)
            .Where(t => t.Name != nameof(TestEnvironment)) // 只做 AssemblyInitialize/Cleanup，无测试用例
            .Where(t => !t.GetCustomAttributes<TestCategoryAttribute>()
                .SelectMany(a => a.TestCategories)
                .Any(AllowedCategories.Contains))
            .Select(t => t.FullName)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.AreEqual(0, offenders.Length,
            "TestClass 缺少 Unit/Integration/EndToEnd 之一：[TestCategory] —— " + string.Join(", ", offenders));
    }

    [TestMethod]
    public void TestAssemblyUsesSingleFramework()
    {
        string[] competing = ["xunit", "nunit", "tunit", "fixie"];
        var offenders = Assembly.GetExecutingAssembly().GetReferencedAssemblies()
            .Select(a => a.Name ?? "")
            .Where(n => competing.Any(c => n.Equals(c, StringComparison.OrdinalIgnoreCase)
                || n.StartsWith(c + ".", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        Assert.AreEqual(0, offenders.Length,
            "测试工程只允许 MSTest；发现第二套测试框架引用：" + string.Join(", ", offenders));
    }
}
