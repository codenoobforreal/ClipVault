using System.Globalization;
using ClipVault.Config;
using ClipVault.Win.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ClipVault.Win.Views;

/// <summary>
/// 应用设置对话框：独立顶层窗口，编辑 AppConfig 副本。
/// 数值字段越界自动收敛到合法范围，非整数就地报错不关闭；点保存返回新配置，取消/关窗返回 null。
/// </summary>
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

    /// <summary>范围提示由 AppConfig 常量生成（与校验共用唯一来源，改范围不会让界面文案漂移）。</summary>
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
        for (int i = 0; i < DefaultQualityBox.Items.Count; i++)
        {
            if (DefaultQualityBox.Items[i] is ComboBoxItem { Tag: string key } && key == cfg.DefaultQuality)
            {
                DefaultQualityBox.SelectedIndex = i;
                break;
            }
        }
        SeekStepBox.Text = Text(cfg.SeekStepSeconds);
        ShowThumbnailsCheck.IsChecked = cfg.ShowThumbnails;
        ShowWaveformCheck.IsChecked = cfg.ShowWaveform;
        KeyframeWindowBox.Text = Text(cfg.KeyframeWindowSeconds);
        KeyframeThreadsBox.Text = Text(cfg.KeyframeThreads);
        KeyframeCacheCapacityBox.Text = Text(cfg.KeyframeCacheCapacity);
        KeyframeCacheTtlBox.Text = Text(cfg.KeyframeCacheTtlDays);
        FfmpegPathBox.Text = cfg.FfmpegPath ?? "";
        FfprobePathBox.Text = cfg.FfprobePath ?? "";
        LibmpvPathBox.Text = cfg.LibmpvPath ?? "";
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Submit();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Close();
    }

    private void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        try
        {
            int remaining = _clearCache();
            CacheCountTextBlock.Text = $"当前缓存 {remaining} 条（已清理）";
        }
        catch (Exception ex)
        {
            ShowError("清理缓存失败：" + ex.Message);
        }
    }

    private void OnEnterKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        Submit();
        args.Handled = true;
    }

    private void OnEscapeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        args.Handled = true;
        Close();
    }

    private void Submit()
    {
        if (!TryReadInt(SeekStepBox, AppConfig.MinSeekStepSeconds, AppConfig.MaxSeekStepSeconds, "快进步长", out int seek)
            || !TryReadInt(KeyframeWindowBox, AppConfig.MinKeyframeWindowSeconds, AppConfig.MaxKeyframeWindowSeconds, "优先解析半径", out int window)
            || !TryReadInt(KeyframeThreadsBox, AppConfig.MinKeyframeThreads, AppConfig.MaxKeyframeThreads, "解析线程数", out int threads)
            || !TryReadInt(KeyframeCacheCapacityBox, AppConfig.MinKeyframeCacheCapacity, AppConfig.MaxKeyframeCacheCapacity, "缓存条数上限", out int capacity)
            || !TryReadInt(KeyframeCacheTtlBox, AppConfig.MinKeyframeCacheTtlDays, AppConfig.MaxKeyframeCacheTtlDays, "缓存保留天数", out int ttl))
        {
            return;
        }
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
        string raw = (box.Text ?? "").Trim();
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            ShowError(label + "必须是整数");
            value = min;
            box.Focus(FocusState.Programmatic);
            return false;
        }
        value = Math.Clamp(parsed, min, max);
        box.Text = Text(value);
        return true;
    }

    private void ShowError(string message)
    {
        ErrorTextBlock.Text = message;
        ErrorTextBlock.Visibility = Visibility.Visible;
    }

    public static async Task<AppConfig?> ShowAsync(nint ownerHwnd, AppConfig current, int cacheCount, Func<int> clearCache)
    {
        if (ownerHwnd == nint.Zero)
        {
            return null;
        }
        var dlg = new SettingsDialog(current, cacheCount, clearCache);
        var tcs = new TaskCompletionSource<AppConfig?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ownerDisabled = false;
        dlg.Closed += (_, _) =>
        {
            if (ownerDisabled)
            {
                Win32.EnableWindow(ownerHwnd, true);
                ownerDisabled = false;
            }
            tcs.TrySetResult(dlg._result);
        };
        DialogUtil.PositionOverOwner(dlg, ownerHwnd, 640, 760);
        try
        {
            // 模态化宿主：对话框打开期间禁止宿主交互，避免重复打开设置窗口
            Win32.EnableWindow(ownerHwnd, false);
            ownerDisabled = true;
            dlg.Activate();
        }
        catch (Exception ex)
        {
            DiagLog.Write("settings dialog failed: " + ex.Message);
            if (ownerDisabled)
            {
                Win32.EnableWindow(ownerHwnd, true);
                ownerDisabled = false;
            }
            try
            {
                dlg.Close();
            }
            catch
            {
                // 激活前窗口尚未建立时忽略
            }
            tcs.TrySetResult(null);
        }
        return await tcs.Task;
    }
}
