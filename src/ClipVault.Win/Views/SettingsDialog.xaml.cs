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

    private SettingsDialog(AppConfig current, int cacheCount, Func<int> clearCache)
    {
        InitializeComponent();
        _clearCache = clearCache;
        SetRangeLabels();
        Populate(current.Clone());
        CacheCountTextBlock.Text = $"当前缓存 {cacheCount} 条";
    }

    private void SetRangeLabels()
    {
        SeekStepLabel.Text = $"←/→ 快进步长（秒，{AppConfig.MinSeekStepSeconds}–{AppConfig.MaxSeekStepSeconds}）";
        KeyframeWindowLabel.Text = $"播放头附近优先解析半径（±秒，{AppConfig.MinKeyframeWindowSeconds}–{AppConfig.MaxKeyframeWindowSeconds}）";
        KeyframeThreadsLabel.Text = $"解析线程数（{AppConfig.MinKeyframeThreads}–{AppConfig.MaxKeyframeThreads}）";
        KeyframeCacheCapacityLabel.Text = $"条数上限（{AppConfig.MinKeyframeCacheCapacity}–{AppConfig.MaxKeyframeCacheCapacity}）";
        KeyframeCacheTtlLabel.Text = $"保留天数（{AppConfig.MinKeyframeCacheTtlDays}–{AppConfig.MaxKeyframeCacheTtlDays}，按最近使用滚动过期）";
    }

    private void Populate(AppConfig cfg)
    {
        cfg.Normalize();
        int match = Enumerable.Range(0, DefaultQualityBox.Items.Count).FirstOrDefault(i =>
            DefaultQualityBox.Items[i] is ComboBoxItem { Tag: string key } && key == cfg.DefaultQuality, -1);
        if (match >= 0) DefaultQualityBox.SelectedIndex = match;
        (SeekStepBox.Text, KeyframeWindowBox.Text, KeyframeThreadsBox.Text, KeyframeCacheCapacityBox.Text, KeyframeCacheTtlBox.Text) =
            (Text(cfg.SeekStepSeconds), Text(cfg.KeyframeWindowSeconds), Text(cfg.KeyframeThreads), Text(cfg.KeyframeCacheCapacity), Text(cfg.KeyframeCacheTtlDays));
        (ShowThumbnailsCheck.IsChecked, ShowWaveformCheck.IsChecked) = (cfg.ShowThumbnails, cfg.ShowWaveform);
        (FfmpegPathBox.Text, FfprobePathBox.Text, LibmpvPathBox.Text) = (cfg.FfmpegPath ?? "", cfg.FfprobePath ?? "", cfg.LibmpvPath ?? "");
    }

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

    private void OnEnterKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        Submit();
        args.Handled = true;
    }
    private void OnEscapeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => DialogUtil.CloseHandled(this, args);

    private void Submit()
    {
        if (!TryReadInt(SeekStepBox, AppConfig.MinSeekStepSeconds, AppConfig.MaxSeekStepSeconds, "快进步长", out int seek)
            || !TryReadInt(KeyframeWindowBox, AppConfig.MinKeyframeWindowSeconds, AppConfig.MaxKeyframeWindowSeconds, "优先解析半径", out int window)
            || !TryReadInt(KeyframeThreadsBox, AppConfig.MinKeyframeThreads, AppConfig.MaxKeyframeThreads, "解析线程数", out int threads)
            || !TryReadInt(KeyframeCacheCapacityBox, AppConfig.MinKeyframeCacheCapacity, AppConfig.MaxKeyframeCacheCapacity, "缓存条数上限", out int capacity)
            || !TryReadInt(KeyframeCacheTtlBox, AppConfig.MinKeyframeCacheTtlDays, AppConfig.MaxKeyframeCacheTtlDays, "缓存保留天数", out int ttl))
            return;
        var cfg = new AppConfig
        {
            FfmpegPath = FfmpegPathBox.Text,
            FfprobePath = FfprobePathBox.Text,
            LibmpvPath = LibmpvPathBox.Text,
            DefaultQuality = DefaultQualityBox.SelectedItem is ComboBoxItem { Tag: string key } ? key : "source",
            ShowThumbnails = ShowThumbnailsCheck.IsChecked == true,
            ShowWaveform = ShowWaveformCheck.IsChecked == true,
            SeekStepSeconds = seek,
            KeyframeWindowSeconds = window,
            KeyframeThreads = threads,
            KeyframeCacheCapacity = capacity,
            KeyframeCacheTtlDays = ttl,
        };
        cfg.Normalize();
        _result = cfg;
        Close();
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
    }

    public static Task<AppConfig?> ShowAsync(nint ownerHwnd, AppConfig current, int cacheCount, Func<int> clearCache) =>
        DialogUtil.ShowModalAsync<SettingsDialog, AppConfig?>(ownerHwnd, () => new SettingsDialog(current, cacheCount, clearCache),
            dlg => dlg._result, null, 640, 760, "settings dialog");
}
