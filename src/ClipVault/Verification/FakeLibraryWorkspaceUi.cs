using ClipVault.ViewModels;

namespace ClipVault.Verification;

/// <summary>自测用界面适配器：以回调替代原生选择器与确认对话框，使工作台流程可脱离窗口驱动。</summary>
internal sealed class FakeLibraryWorkspaceUi : ILibraryWorkspaceUi
{
    public Func<Task<IReadOnlyList<string>>>? OnPickIngestFiles { get; set; }
    public Func<Task<ManualEntryInput?>>? OnCreateManualEntry { get; set; }
    public Func<Task<string?>>? OnPickLinkFile { get; set; }
    public Func<Task<string?>>? OnPickExportPath { get; set; }
    public Func<Task<string?>>? OnPickImportPath { get; set; }
    public Func<string, Task<string?>>? OnPickFolder { get; set; }
    public Func<string, string, Task<bool>>? OnConfirm { get; set; }
    public List<string> FolderTitles { get; } = new();
    public List<string> ConfirmMessages { get; } = new();
    public List<string> ConfirmLabels { get; } = new();
    public int ConfirmCalls { get; private set; }

    public Task<IReadOnlyList<string>> PickIngestFilesAsync()
        => OnPickIngestFiles != null ? OnPickIngestFiles() : Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    public Task<ManualEntryInput?> CreateManualEntryAsync()
        => OnCreateManualEntry != null ? OnCreateManualEntry() : Task.FromResult<ManualEntryInput?>(null);

    public Task<string?> PickLinkFileAsync()
        => OnPickLinkFile != null ? OnPickLinkFile() : Task.FromResult<string?>(null);

    public Task<string?> PickBackupExportPathAsync()
        => OnPickExportPath != null ? OnPickExportPath() : Task.FromResult<string?>(null);

    public Task<string?> PickBackupImportPathAsync()
        => OnPickImportPath != null ? OnPickImportPath() : Task.FromResult<string?>(null);

    public Task<string?> PickFolderAsync(string title)
    {
        FolderTitles.Add(title);
        return OnPickFolder != null ? OnPickFolder(title) : Task.FromResult<string?>(null);
    }

    public Task<bool> ConfirmAsync(string message, string confirmLabel)
    {
        ConfirmCalls++;
        ConfirmMessages.Add(message);
        ConfirmLabels.Add(confirmLabel);
        return OnConfirm != null ? OnConfirm(message, confirmLabel) : Task.FromResult(true);
    }
}
