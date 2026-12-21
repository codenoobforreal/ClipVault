using ClipVault.Playback;

namespace ClipVault.Tests;

/// <summary>同步执行的回调进度，避免测试引入线程调度。</summary>
internal sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}

/// <summary>播放源状态机的假播放器：记录加载/seek/暂停/音量/静音/参数动作，观测字段可配置。</summary>
internal sealed class FakeSourcePlayer : IPlaybackSourcePlayer
{
    public string CurrentPath { get; private set; } = "";
    public double Position { get; set; }
    public bool IsPaused { get; set; }
    public bool EofReached { get; set; }
    public bool IsInitialized { get; set; } = true;
    public double Duration { get; set; }
    public long VideoWidth { get; set; }
    public long VideoHeight { get; set; }
    public string VideoCodec { get; set; } = "";
    public string HwdecCurrent { get; set; } = "";
    public string ApiVersionText { get; set; } = "fake";
    public List<string> Loaded { get; } = [];
    public List<double> Seeks { get; } = [];
    public List<double> KeyframeSeeks { get; } = [];
    public List<int> Volumes { get; } = [];
    public List<bool> Mutes { get; } = [];
    public List<string> Scalings { get; } = [];
    public List<bool> HardwareDecodes { get; } = [];
    public int DisposeCount { get; private set; }
    public void LoadFile(string path)
    {
        CurrentPath = path;
        Loaded.Add(path);
    }
    public void SeekExact(double seconds) => Seeks.Add(seconds);
    public void SeekKeyframe(double seconds) => KeyframeSeeks.Add(seconds);
    public void SetPaused(bool paused) => IsPaused = paused;
    public void SetVolume(int percent) => Volumes.Add(percent);
    public void SetMute(bool muted) => Mutes.Add(muted);
    public void SetPreviewScaling(string mode) => Scalings.Add(mode);
    public void SetHardwareDecode(bool enabled) => HardwareDecodes.Add(enabled);
    public IReadOnlyList<string> GetRecentLogs(int max = 80) => [];
    public Dictionary<string, string?> Properties { get; } = new();
    public string? GetPropertyString(string name) => Properties.TryGetValue(name, out var value) ? value : null;
    public void Dispose() => DisposeCount++;
}

/// <summary>播放源状态机的假宿主：记录代理状态、状态栏与界面状态写入。</summary>
internal sealed class FakeSourceHost : IPlaybackSourceHost
{
    public bool IsClosing { get; set; }
    public bool HasFile { get; set; }
    public string SelectedQualityKey { get; set; } = PlaybackSourceMachine.SourceKey;
    public List<string> ProxyStatuses { get; } = [];
    public List<string> Statuses { get; } = [];
    public List<string> SilentQualitySelections { get; } = [];
    public List<(bool Paused, bool Ended, double? Position)> UiStates { get; } = [];
    public int BadgeUpdates { get; private set; }
    public void PostToUi(Action action) => action();
    public void SetSelectedQualitySilently(string key)
    {
        SilentQualitySelections.Add(key);
        SelectedQualityKey = key;
    }
    public void SetProxyStatus(string text) => ProxyStatuses.Add(text);
    public void SetStatus(string text) => Statuses.Add(text);
    public void SetHasFile(bool hasFile) => HasFile = hasFile;
    public void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null) => UiStates.Add((paused, ended, positionSeconds));
    public void RefreshPlaybackBadge() => BadgeUpdates++;
    public void Log(string message)
    {
    }
}
