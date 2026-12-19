#!/usr/bin/env dotnet
// 发布说明脚手架：docs/releases/*.md 按 .editorconfig 必须是 CRLF + UTF-8 无 BOM + 末行换行；
// 直接新建文本常落成 LF，被 pre-commit 拒绝；再用 sed/perl 在 CRLF 文件上改写会损坏内容。
// 本脚本把「创建骨架」与「安全修复行尾」收敛成一条命令。
//
//   dotnet run scripts/release-note.cs -- <X.Y.Z>            新建 docs/releases/v<X.Y.Z>.md 骨架（已存在则拒绝）
//   dotnet run scripts/release-note.cs -- --fix-eol <文件>    把 md/文本修复为 UTF-8 无 BOM + CRLF + 末行换行
//
// 只做文本规范化与骨架生成，不提交、不推送；内容填写仍走编辑器。

using System.Text;

string root = FindRepoRoot(Environment.CurrentDirectory);
string releasesDir = Path.Combine(root, "docs", "releases");

if (args.Length == 2 && args[0] == "--fix-eol")
{
    string path = Path.GetFullPath(args[1]);
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"[release-note] 错误：文件不存在 {path}");
        return 1;
    }
    string text = ReadTextLoose(path);
    string fixedText = NormalizeCrlf(text);
    File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(fixedText));
    int lineCount = fixedText.AsSpan().Count('\n');
    Console.WriteLine($"[release-note] 已修复：{path}（UTF-8 无 BOM + CRLF，{lineCount} 行）");
    return 0;
}

if (args.Length != 1)
{
    PrintUsage();
    return 2;
}

string version = args[0].Trim();
if (version.StartsWith('v') || version.StartsWith('V'))
{
    version = version[1..];
}
if (!System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d+\.\d+\.\d+$"))
{
    Console.Error.WriteLine("[release-note] 错误：版本号应为 X.Y.Z 形式（例如 0.5.1）");
    return 2;
}

string target = Path.Combine(releasesDir, $"v{version}.md");
if (File.Exists(target))
{
    Console.Error.WriteLine($"[release-note] 错误：发布说明已存在 {target}；直接编辑该文件，不要重建");
    return 1;
}
Directory.CreateDirectory(releasesDir);
string skeleton = NormalizeCrlf(
    $"# v{version}\n" +
    "\n" +
    "## 变更摘要\n" +
    "\n" +
    "## 构建与校验\n" +
    "\n" +
    "## 已知限制\n");
File.WriteAllBytes(target, new UTF8Encoding(false).GetBytes(skeleton));
Console.WriteLine($"[release-note] 已创建：{target}（UTF-8 无 BOM + CRLF）");
Console.WriteLine("[release-note] 下一步：填写变更摘要与门禁证据后提交；发布流程见 README「快速开始」第 7 步");
return 0;

static void PrintUsage()
{
    Console.WriteLine("用法: dotnet run scripts/release-note.cs -- <X.Y.Z> | --fix-eol <文件>");
    Console.WriteLine("  <X.Y.Z>            新建 docs/releases/vX.Y.Z.md 骨架（CRLF + UTF-8 无 BOM + 末行换行）");
    Console.WriteLine("  --fix-eol <文件>   把已有 md/文本修复为 UTF-8 无 BOM + CRLF + 末行换行（不用 sed/perl）");
}

static string ReadTextLoose(string path)
{
    byte[] bytes = File.ReadAllBytes(path);
    if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
    {
        return new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
    }
    return new UTF8Encoding(false).GetString(bytes);
}

static string NormalizeCrlf(string text)
{
    string unified = text.Replace("\r\n", "\n").Replace('\r', '\n');
    if (unified.Length > 0 && !unified.EndsWith('\n'))
    {
        unified += "\n";
    }
    return unified.Replace("\n", "\r\n");
}

static string FindRepoRoot(string startDir)
{
    var dir = new DirectoryInfo(startDir);
    while (dir is not null)
    {
        if (Directory.Exists(Path.Combine(dir.FullName, ".git")) ||
            File.Exists(Path.Combine(dir.FullName, "ClipVault.slnx")))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }
    throw new InvalidOperationException("未找到仓库根目录（缺 .git 或 ClipVault.slnx）");
}
