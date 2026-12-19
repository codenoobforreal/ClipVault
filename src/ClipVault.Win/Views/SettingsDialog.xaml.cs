using System.Globalization;
using ClipVault.Config;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ClipVault.Win.Views;

public sealed partial class SettingsDialog : Window
{
    private readonly Func<int> _clearCache;
    private AppConfig? _result;
    private AppConfig _base = new();
    private int _preservedVolume = AppConfig.DefaultVolumePercent;
    private bool _preservedMuted;

    private SettingsDialog(AppConfig current, int cacheCount, Func<int> clearCache)
    {
        InitializeComponent();
        _clearCache = clearCache;
        _base = current.Clone();
        (_preservedVolume, _preservedMuted) = (current.VolumePercent, current.Muted);
        SetRangeLabels();
        Populate(current.Clone());
        CacheCountTextBlock.Text = $"当前缓存 {cacheCount} 条";
    }

    private void SetRangeLabels()
    {
        SeekStepLabel.Text = $"←/→ 快进步长（秒，{AppConfig.MinSeekStepSeconds}–{AppConfig.MaxSeekStepSeconds}）";
        WaveformHeightLabel.Text = $"声波轨道高度（{AppConfig.MinWaveformHeight}–{AppConfig.MaxWaveformHeight} DIP）";
        KeyframeWindowLabel.Text = $"播放头附近优先解析半径（±秒，{AppConfig.MinKeyframeWindowSeconds}–{AppConfig.MaxKeyframeWindowSeconds}）";
        KeyframeThreadsLabel.Text = $"解析线程数（{AppConfig.MinKeyframeThreads}–{AppConfig.MaxKeyframeThreads}）";
        KeyframeCacheCapacityLabel.Text = $"条数上限（{AppConfig.MinKeyframeCacheCapacity}–{AppConfig.MaxKeyframeCacheCapacity}）";
        KeyframeCacheTtlLabel.Text = $"保留天数（{AppConfig.MinKeyframeCacheTtlDays}–{AppConfig.MaxKeyframeCacheTtlDays}，按最近使用滚动过期）";
        WheelSensitivityLabel.Text = $"时间轴滚轮灵敏度（{AppConfig.MinWheelSensitivity}–{AppConfig.MaxWheelSensitivity}，默认 {AppConfig.DefaultWheelSensitivity}）";
    }

    private void Populate(AppConfig cfg)
    {
        cfg.Normalize();
        SelectTag(ThemeBox, cfg.ThemeMode);
        SelectTag(VideoScalingBox, cfg.VideoScaling);
        SelectTag(TimecodeBox, cfg.TimecodeDisplay);
        SelectTag(DefaultQualityBox, cfg.DefaultQuality);
        SelectTag(SegmentModifierBox, cfg.SegmentModifierKey);
        SelectTag(WheelZoomModifierBox, cfg.WheelZoomModifierKey);
        SelectTag(WheelFrameModifierBox, cfg.WheelFrameModifierKey);
        SelectTag(WheelKeyframeModifierBox, cfg.WheelKeyframeModifierKey);
        (SeekStepBox.Text, WaveformHeightBox.Text, KeyframeWindowBox.Text, KeyframeThreadsBox.Text,
            KeyframeCacheCapacityBox.Text, KeyframeCacheTtlBox.Text, WheelSensitivityBox.Text) =
            (Text(cfg.SeekStepSeconds), Text(cfg.WaveformHeight), Text(cfg.KeyframeWindowSeconds), Text(cfg.KeyframeThreads),
                Text(cfg.KeyframeCacheCapacity), Text(cfg.KeyframeCacheTtlDays), Text(cfg.WheelSensitivity));
        (ShowThumbnailsCheck.IsChecked, ShowWaveformCheck.IsChecked, ShowKeyframeDensityCheck.IsChecked) =
            (cfg.ShowThumbnails, cfg.ShowWaveform, cfg.ShowKeyframeDensity);
        (ConfirmOnCloseCheck.IsChecked, AskOpenCheck.IsChecked, ShowExportDialogCheck.IsChecked) =
            (cfg.ConfirmOnClose, cfg.AskOnOpenNewFile, cfg.ShowExportDialog);
        (HardwareDecodeCheck.IsChecked, WheelInvertCheck.IsChecked) = (cfg.HardwareDecode, cfg.WheelInvert);
        (FfmpegPathBox.Text, FfprobePathBox.Text, LibmpvPathBox.Text) = (cfg.FfmpegPath ?? "", cfg.FfprobePath ?? "", cfg.LibmpvPath ?? "");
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

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private void OnSaveClick(object sender, RoutedEventArgs e) => Submit();
    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        try
        {
            CacheCountTextBlock.Text = $"当前缓存 {_clearCache()} 条（已清理）";
        }
        catch (Exception ex)
        {
            ShowError("清理缓存失败：" + ex.Message);
        }
    }

    private async void OnExportSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryBuildConfig(out AppConfig? cfg))
                return;
            nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero)
                return;
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.SuggestedFileName = $"clipvault-settings-{DateTime.Now:yyyyMMdd-HHmmss}";
            picker.DefaultFileExtension = ".json";
            picker.FileTypeChoices.Add("ClipVault 设置 (JSON)", [".json"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null || string.IsNullOrEmpty(file.Path))
                return;
            if (cfg!.TryExportToFile(file.Path, out string error))
                ShowInfo("已导出设置：" + file.Path);
            else
                ShowError("导出设置失败：" + error);
        }
        catch (Exception ex)
        {
            ShowError("导出设置失败：" + ex.Message);
        }
    }

    private async void OnImportSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero)
                return;
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeFilter.Add(".json");
            var file = await picker.PickSingleFileAsync();
            if (file is null || string.IsNullOrEmpty(file.Path))
                return;
            if (!AppConfig.TryImportFromFile(file.Path, out AppConfig? imported, out string error) || imported is null)
            {
                ShowError("导入设置失败：" + error);
                return;
            }
            _base = imported.Clone();
            (_preservedVolume, _preservedMuted) = (imported.VolumePercent, imported.Muted);
            Populate(imported);
            ShowInfo($"已导入设置（schemaVersion {imported.SchemaVersion}），点击「保存」后生效");
        }
        catch (Exception ex)
        {
            ShowError("导入设置失败：" + ex.Message);
        }
    }

    private async void OnShortcutsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hwnd != IntPtr.Zero)
                await ShortcutsDialog.ShowAsync(hwnd, AppServices.Config);
        }
        catch (Exception ex)
        {
            ShowError("打开快捷键一览失败：" + ex.Message);
        }
    }

    private void OnEnterKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        Submit();
        args.Handled = true;
    }

    private void OnEscapeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => DialogUtil.CloseHandled(this, args);

    private void Submit()
    {
        if (!TryBuildConfig(out AppConfig? cfg) || cfg is null)
            return;
        _result = cfg;
        Close();
    }

    private bool TryBuildConfig(out AppConfig? cfg)
    {
        cfg = null;
        if (!TryReadInt(SeekStepBox, AppConfig.MinSeekStepSeconds, AppConfig.MaxSeekStepSeconds, "快进步长", out int seek)
            || !TryReadInt(WaveformHeightBox, AppConfig.MinWaveformHeight, AppConfig.MaxWaveformHeight, "声波轨道高度", out int waveHeight)
            || !TryReadInt(KeyframeWindowBox, AppConfig.MinKeyframeWindowSeconds, AppConfig.MaxKeyframeWindowSeconds, "优先解析半径", out int window)
            || !TryReadInt(KeyframeThreadsBox, AppConfig.MinKeyframeThreads, AppConfig.MaxKeyframeThreads, "解析线程数", out int threads)
            || !TryReadInt(KeyframeCacheCapacityBox, AppConfig.MinKeyframeCacheCapacity, AppConfig.MaxKeyframeCacheCapacity, "缓存条数上限", out int capacity)
            || !TryReadInt(KeyframeCacheTtlBox, AppConfig.MinKeyframeCacheTtlDays, AppConfig.MaxKeyframeCacheTtlDays, "缓存保留天数", out int ttl)
            || !TryReadInt(WheelSensitivityBox, AppConfig.MinWheelSensitivity, AppConfig.MaxWheelSensitivity, "滚轮灵敏度", out int sensitivity))
            return false;
        cfg = _base.Clone();
        cfg.FfmpegPath = FfmpegPathBox.Text;
        cfg.FfprobePath = FfprobePathBox.Text;
        cfg.LibmpvPath = LibmpvPathBox.Text;
        cfg.DefaultQuality = TagOf(DefaultQualityBox, "source");
        cfg.SeekStepSeconds = seek;
        cfg.WaveformHeight = waveHeight;
        cfg.KeyframeWindowSeconds = window;
        cfg.KeyframeThreads = threads;
        cfg.KeyframeCacheCapacity = capacity;
        cfg.KeyframeCacheTtlDays = ttl;
        cfg.ShowThumbnails = ShowThumbnailsCheck.IsChecked == true;
        cfg.ShowWaveform = ShowWaveformCheck.IsChecked == true;
        cfg.ShowKeyframeDensity = ShowKeyframeDensityCheck.IsChecked == true;
        cfg.ThemeMode = TagOf(ThemeBox, "dark");
        cfg.VideoScaling = TagOf(VideoScalingBox, "fit");
        cfg.TimecodeDisplay = TagOf(TimecodeBox, "seconds");
        cfg.HardwareDecode = HardwareDecodeCheck.IsChecked == true;
        cfg.ConfirmOnClose = ConfirmOnCloseCheck.IsChecked == true;
        cfg.AskOnOpenNewFile = AskOpenCheck.IsChecked == true;
        cfg.ShowExportDialog = ShowExportDialogCheck.IsChecked == true;
        cfg.SegmentModifierKey = TagOf(SegmentModifierBox, "ctrl");
        cfg.WheelZoomModifierKey = TagOf(WheelZoomModifierBox, "ctrl");
        cfg.WheelFrameModifierKey = TagOf(WheelFrameModifierBox, "alt");
        cfg.WheelKeyframeModifierKey = TagOf(WheelKeyframeModifierBox, "shift");
        cfg.WheelSensitivity = sensitivity;
        cfg.WheelInvert = WheelInvertCheck.IsChecked == true;
        cfg.VolumePercent = _preservedVolume;
        cfg.Muted = _preservedMuted;
        cfg.Normalize();
        return true;
    }

    private bool TryReadInt(TextBox box, int min, int max, string label, out int value)
    {
        if (int.TryParse((box.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            box.Text = Text(value = Math.Clamp(parsed, min, max));
            return true;
        }
        ShowError(label + "必须是整数");
        value = min;
        box.Focus(FocusState.Programmatic);
        return false;
    }

    private void ShowError(string message)
    {
        ErrorTextBlock.Text = message;
        ErrorTextBlock.Visibility = Visibility.Visible;
        FileStatusTextBlock.Text = "";
    }

    private void ShowInfo(string message)
    {
        ErrorTextBlock.Visibility = Visibility.Collapsed;
        FileStatusTextBlock.Text = message;
    }

    public static Task<AppConfig?> ShowAsync(nint ownerHwnd, AppConfig current, int cacheCount, Func<int> clearCache) =>
        DialogUtil.ShowModalAsync<SettingsDialog, AppConfig?>(ownerHwnd, () => new SettingsDialog(current, cacheCount, clearCache),
            dlg => dlg._result, null, 760, 760, "settings dialog");
}
