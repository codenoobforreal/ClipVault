using ClipVault.Config;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClipVault.Win.Views;

/// <summary>快捷键与鼠标操作只读一览：内容取自当前配置的步长与鼠标修饰键，避免与实际绑定脱节。</summary>
public sealed partial class ShortcutsDialog : Window
{
    private ShortcutsDialog(AppConfig cfg)
    {
        InitializeComponent();
        int seek = Math.Clamp(cfg.SeekStepSeconds, AppConfig.MinSeekStepSeconds, AppConfig.MaxSeekStepSeconds);
        string zoom = SettingsApplier.ModifierLabel(cfg.WheelZoomModifierKey);
        string frame = SettingsApplier.ModifierLabel(cfg.WheelFrameModifierKey);
        string keyframe = SettingsApplier.ModifierLabel(cfg.WheelKeyframeModifierKey);
        string segment = SettingsApplier.ModifierLabel(cfg.SegmentModifierKey);
        PlaybackTextBlock.Text =
            $"空格：播放 / 暂停；重播（片尾）\n← / →：后退 / 前进 {seek} 秒（快进步长可在设置调整）\n↑ / ↓：监听音量 ±5%\nM：静音开关\nCtrl+O：打开视频；Ctrl+L：返回媒体库；Ctrl+E：播放页进剪辑台 / 媒体库对选中条目进剪辑台";
        EditTextBlock.Text =
            "I：设为起点（选中片段时调整该片段起点；未选中时开始新片段）\nO：设为终点（选中片段时调整终点；有待定起点时完成新片段）\nEsc：取消选中 / 丢弃待定起点\nS：在播放头处分割片段\nDelete：删除选中片段\nCtrl+Z：撤销；Ctrl+Y：重做\nCtrl+Shift+E：导出";
        MouseTextBlock.Text =
            $"滚轮：平移时间轴（已缩放时）\n{zoom}+滚轮：缩放时间轴\n{frame}+滚轮：逐帧跳转\n{keyframe}+滚轮：逐关键帧跳转\n{segment}+点击时间轴：只跳转、不改变片段选中\n灵敏度与反转方向可在设置中调整";
        ListTextBlock.Text = "拖拽卡片右侧手柄：调整导出顺序\n按开始时间重排按钮：按原片开始时间升序重排\n卡片左侧圆形数字为排列位置，标题为生成序号（均不复用）";
        DialogKeysTextBlock.Text = "Enter：保存 / 确认\nEsc：取消 / 关闭";
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    public static Task ShowAsync(nint ownerHwnd, AppConfig cfg) =>
        DialogUtil.ShowModalAsync<ShortcutsDialog, bool>(ownerHwnd, () => new ShortcutsDialog(cfg), _ => true, true,
            620, 680, "shortcuts dialog");
}
