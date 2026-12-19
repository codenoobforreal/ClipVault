using ClipVault.Editing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ClipVault.Win.Views;

public sealed class ExportDialogResult
{
    public ExportOptions Options { get; init; } = new();
    public bool SkipDialogFuture { get; init; }
}

/// <summary>无损导出设置对话框：容器/片段模式/轨道/输出目录与命名模板/覆盖策略/faststart/元数据章节/导出后行为；不提供重编码。</summary>
public sealed partial class ExportOptionsDialog : Window
{
    private ExportDialogResult? _result;

    private ExportOptionsDialog(ExportOptions options)
    {
        InitializeComponent();
        Populate(options);
    }

    private void Populate(ExportOptions options)
    {
        options.Normalize();
        SelectTag(ContainerBox, options.Container);
        SelectTag(CutModeBox, options.CutMode);
        SelectTag(OverwriteBox, options.Overwrite);
        (OutputDirBox.Text, TemplateBox.Text) = (options.OutputDirectory, options.FileNameTemplate);
        (AudioCheck.IsChecked, SubtitleCheck.IsChecked, FastStartCheck.IsChecked) = (options.KeepAudio, options.KeepSubtitles, options.FastStart);
        (MetadataCheck.IsChecked, ChaptersCheck.IsChecked, RevealCheck.IsChecked, AutoIngestCheck.IsChecked) =
            (options.KeepMetadata, options.KeepChapters, options.RevealAfter, options.AutoIngest);
        SkipDialogCheck.IsChecked = false;
    }

    private static void SelectTag(ComboBox box, string tag)
    {
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem { Tag: string value } && value == tag)
            {
                box.SelectedIndex = i;
                return;
            }
        }
        box.SelectedIndex = 0;
    }

    private static string TagOf(ComboBox box, string fallback)
        => box.SelectedItem is ComboBoxItem { Tag: string value } ? value : fallback;

    private void OnConfirmClick(object sender, RoutedEventArgs e) => Submit();
    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
    private void OnEnterKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => DialogUtil.CloseHandled(this, args);
    private void OnEscapeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => DialogUtil.CloseHandled(this, args);

    private void Submit()
    {
        var options = new ExportOptions
        {
            Container = TagOf(ContainerBox, "mp4"),
            CutMode = TagOf(CutModeBox, "keep"),
            Overwrite = TagOf(OverwriteBox, "ask"),
            OutputDirectory = OutputDirBox.Text ?? "",
            FileNameTemplate = TemplateBox.Text ?? "",
            KeepAudio = AudioCheck.IsChecked == true,
            KeepSubtitles = SubtitleCheck.IsChecked == true,
            FastStart = FastStartCheck.IsChecked == true,
            KeepMetadata = MetadataCheck.IsChecked == true,
            KeepChapters = ChaptersCheck.IsChecked == true,
            RevealAfter = RevealCheck.IsChecked == true,
            AutoIngest = AutoIngestCheck.IsChecked == true,
        }.Normalize();
        _result = new ExportDialogResult { Options = options, SkipDialogFuture = SkipDialogCheck.IsChecked == true };
        Close();
    }

    public static Task<ExportDialogResult?> ShowAsync(nint ownerHwnd, ExportOptions options) =>
        DialogUtil.ShowModalAsync<ExportOptionsDialog, ExportDialogResult?>(ownerHwnd, () => new ExportOptionsDialog(options),
            dlg => dlg._result, null, 640, 760, "export options dialog");
}
