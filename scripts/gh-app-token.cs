#!/usr/bin/env dotnet
// GitHub App installation token 现取现用：给 agent 提供非交互、仓库级、短时的 GitHub 写权限。
//
// 为什么要它：AI agent 需要自己跑完「推分支 → 开 PR → 等检查」，但任何一种长期凭据都有代价——
// 账号 OAuth token 覆盖账号下所有仓库；细粒度 PAT 会到期，到期就得有人再操作一次；
// SSH 用户密钥同样是账号级。GitHub App 的 installation token 只有一小时，权限在安装那一刻
// 就固定为「仅本仓库的 contents/workflows/pull requests」，卸载 App 即刻全部失效。
//
// 默认不打印 token：token 一旦进到终端输出，就留在日志与会话记录里。默认只写到
// .artifacts/gh-token（已 gitignore）；要跑 git / gh 就用 --with-git / --with-gh 代执行，
// 让凭据只活在这个进程和子进程里，不进日志。
//
// 前置（一次性）：GitHub App 建好并安装到本仓库，私钥存 ~/.ssh/clipvault-agent.pem。
//
// 用法（仓库根目录）：
//   dotnet run scripts/gh-app-token.cs                          # 写 .artifacts/gh-token，只报长度
//   dotnet run scripts/gh-app-token.cs -- --with-git push origin HEAD
//   dotnet run scripts/gh-app-token.cs -- --with-gh pr create --fill
//   dotnet run scripts/gh-app-token.cs -- --print               # 明示风险：把 token 打到标准输出
//
// App ID / Installation ID 也可用环境变量 CLIPVAULT_GH_APP_ID / CLIPVAULT_GH_INSTALLATION_ID，
// 私钥路径可用 CLIPVAULT_GH_APP_KEY 或 --key 覆盖。

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string? appId = null;
string? installationId = null;
string? keyPath = null;
string? outPath = null;
string mode = "write"; // write | print | with-git | with-gh
var passthrough = new List<string>();

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-h" or "--help":
            Console.WriteLine("用法: dotnet run scripts/gh-app-token.cs -- [--app-id <id>] [--installation-id <id>] [--key <pem>] [--out <file>]");
            Console.WriteLine("       [--print] [--with-git <git 参数...>] [--with-gh <gh 参数...>]");
            Console.WriteLine("  默认把 token 写到 .artifacts/gh-token 并只报长度；--with-git/--with-gh 代执行，token 不进日志。");
            Console.WriteLine("  App ID / Installation ID 也可用环境变量 CLIPVAULT_GH_APP_ID / CLIPVAULT_GH_INSTALLATION_ID。");
            return 0;
        case "--app-id":
            if (!TryNext(args, ref i, out appId))
            {
                return 2;
            }
            break;
        case "--installation-id":
            if (!TryNext(args, ref i, out installationId))
            {
                return 2;
            }
            break;
        case "--key":
            if (!TryNext(args, ref i, out keyPath))
            {
                return 2;
            }
            break;
        case "--out":
            if (!TryNext(args, ref i, out string? outValue))
            {
                return 2;
            }
            outPath = outValue;
            break;
        case "--print":
            mode = "print";
            break;
        case "--with-git":
            mode = "with-git";
            passthrough.AddRange(args[(i + 1)..]);
            i = args.Length;
            break;
        case "--with-gh":
            mode = "with-gh";
            passthrough.AddRange(args[(i + 1)..]);
            i = args.Length;
            break;
        default:
            Console.Error.WriteLine($"[gh-app] 错误：未知参数 {args[i]}（--help 查看用法）");
            return 2;
    }
}

appId ??= Environment.GetEnvironmentVariable("CLIPVAULT_GH_APP_ID");
installationId ??= Environment.GetEnvironmentVariable("CLIPVAULT_GH_INSTALLATION_ID");
string resolvedKey = ExpandHome(
    keyPath
    ?? Environment.GetEnvironmentVariable("CLIPVAULT_GH_APP_KEY")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "clipvault-agent.pem"));

if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(installationId))
{
    Console.Error.WriteLine("[gh-app] 错误：缺少 App ID 或 Installation ID；用 --app-id/--installation-id 传入，" +
                            "或设 CLIPVAULT_GH_APP_ID / CLIPVAULT_GH_INSTALLATION_ID（GitHub App 页面与安装页可查）");
    return 2;
}
if (!File.Exists(resolvedKey))
{
    Console.Error.WriteLine($"[gh-app] 错误：找不到私钥 {resolvedKey}；在 GitHub App 页面 Generate a private key 后放到该路径，" +
                            "或用 --key 指定（私钥不要放进仓库）");
    return 2;
}

string token;
try
{
    token = await MintInstallationTokenAsync(appId!, installationId!, resolvedKey);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[gh-app] 错误：换取 installation token 失败：{ex.Message}");
    return 1;
}

switch (mode)
{
    case "print":
        Console.Error.WriteLine("[gh-app] 警告：token 已输出到标准输出，会留在终端历史与会话日志里；" +
                                "能用 --with-git/--with-gh 就不要用 --print");
        Console.WriteLine(token);
        return 0;

    case "with-git":
    {
        // GitHub 接受 x-access-token 作用户名、installation token 作密码；转成 Basic 头交给 git。
        string header = Convert.ToBase64String(Encoding.UTF8.GetBytes($"x-access-token:{token}"));
        var gitArgs = new List<string>();
        // remote 是 SSH 别名时，把这次调用改写成 HTTPS，否则仍会走 deploy key，改了 workflow 会被拒。
        if (SshAliasPrefixForOrigin() is { } alias)
        {
            gitArgs.AddRange(["-c", $"url.https://github.com/.insteadOf={alias}"]);
        }
        gitArgs.AddRange(["-c", $"http.extraheader=Authorization: Basic {header}"]);
        gitArgs.AddRange(passthrough);
        return Exec("git", gitArgs, extraEnv: null);
    }

    case "with-gh":
        return Exec("gh", passthrough, extraEnv: new() { ["GH_TOKEN"] = token });

    default:
    {
        string full = Path.GetFullPath(outPath ?? Path.Combine(".artifacts", "gh-token"));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, token);
        Console.WriteLine($"[gh-app] token 已写入 {full}（{token.Length} 字符，约 1 小时后失效）。" +
                          "用 --with-git / --with-gh 代执行可避免它进入日志。");
        return 0;
    }
}

// --------------------------------------------------------------------------- helpers

static bool TryNext(string[] argv, ref int i, [NotNullWhen(true)] out string? value)
{
    if (i + 1 >= argv.Length)
    {
        Console.Error.WriteLine($"[gh-app] 错误：{argv[i]} 需要一个值");
        value = null;
        return false;
    }
    value = argv[++i];
    return true;
}

static string ExpandHome(string path)
{
    if (!path.StartsWith('~'))
    {
        return Path.GetFullPath(path);
    }
    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    return Path.GetFullPath(Path.Combine(home, path.TrimStart('~', '/', '\\')));
}

// remote.origin.url 形如 git@github-clipvault:owner/repo.git 时，返回 "git@github-clipvault:"。
static string? SshAliasPrefixForOrigin()
{
    var psi = new ProcessStartInfo("git")
    {
        RedirectStandardOutput = true,
        UseShellExecute = false,
    };
    psi.ArgumentList.Add("config");
    psi.ArgumentList.Add("--get");
    psi.ArgumentList.Add("remote.origin.url");
    using var proc = Process.Start(psi);
    if (proc is null)
    {
        return null;
    }
    string url = proc.StandardOutput.ReadToEnd().Trim();
    proc.WaitForExit();
    var match = Regex.Match(url, @"^(git@[^:]+:)(.+)$");
    return match.Success ? match.Groups[1].Value : null;
}

static async Task<string> MintInstallationTokenAsync(string appId, string installationId, string keyPath)
{
    string jwt = CreateJwt(appId, keyPath);
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
    http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ClipVault-Agent", "1.0"));

    using var response = await http.PostAsync(
        $"https://api.github.com/app/installations/{installationId}/access_tokens", content: null);
    string body = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode)
    {
        throw new InvalidOperationException(
            $"HTTP {(int)response.StatusCode}：{Truncate(body)}（检查 App ID / Installation ID 是否正确、App 是否已安装到本仓库）");
    }
    using var doc = JsonDocument.Parse(body);
    return doc.RootElement.GetProperty("token").GetString()
           ?? throw new InvalidOperationException("响应里没有 token 字段");
}

// GitHub 要求 App 用 RS256 签的 JWT：iat 提前 60 秒容忍时钟漂移，exp 不超过 10 分钟。
static string CreateJwt(string appId, string keyPath)
{
    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    string header = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"RS256","typ":"JWT"}"""));
    string payload = Base64Url(Encoding.UTF8.GetBytes(
        $$"""{"iat":{{now - 60}},"exp":{{now + 540}},"iss":"{{appId}}"}"""));
    string signingInput = header + "." + payload;

    using var rsa = RSA.Create();
    rsa.ImportFromPem(File.ReadAllText(keyPath));
    byte[] signature = rsa.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256,
        RSASignaturePadding.Pkcs1);
    return signingInput + "." + Base64Url(signature);
}

static string Base64Url(byte[] bytes) =>
    Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

static string Truncate(string text) => text.Length <= 300 ? text : text[..300] + "…";

static int Exec(string exe, List<string> exeArgs, Dictionary<string, string>? extraEnv)
{
    var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
    foreach (var a in exeArgs)
    {
        psi.ArgumentList.Add(a);
    }
    if (extraEnv is not null)
    {
        foreach (var (k, v) in extraEnv)
        {
            psi.Environment[k] = v;
        }
    }
    using var proc = Process.Start(psi);
    if (proc is null)
    {
        Console.Error.WriteLine($"[gh-app] 错误：无法启动 {exe}");
        return 127;
    }
    proc.WaitForExit();
    return proc.ExitCode;
}
