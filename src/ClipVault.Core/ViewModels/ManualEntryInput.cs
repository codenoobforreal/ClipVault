namespace ClipVault.ViewModels;

/// <summary>「新建条目」对话框返回值；字段保持界面原文，由工作台统一解析。</summary>
public sealed record ManualEntryInput(
    string Code,
    string Title,
    string Actors,
    string Directors,
    string Categories);
