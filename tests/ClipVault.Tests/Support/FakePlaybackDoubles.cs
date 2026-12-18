using ClipVault.Playback;

namespace ClipVault.Tests;

/// <summary>同步执行的回调进度，避免测试引入线程调度。</summary>
internal sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}

/// <summary>播放源状态机的假播放器：只记录加载/seek/暂停动作。</summary>
internal sealed class FakeSourcePlayer : IPlaybackSourcePlayer
{
    public string CurrentPath { get; private set; } = "";

    public double Position { get; set; }

    public bool IsPaused { get; set; }

    public bool EofReached { get; set; }

    public List<string> Loaded { get; } = [];

    public List<double> Seeks { get; } = [];

    public void LoadFile(string path)
    {
        CurrentPath = path;
        Loaded.Add(path);
    }

    public void SeekExact(double seconds) => Seeks.Add(seconds);

    public void SetPaused(bool paused) => IsPaused = paused;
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

    public void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null)
        => UiStates.Add((paused, ended, positionSeconds));

    public void RefreshPlaybackBadge() => BadgeUpdates++;

    public void Log(string message)
    {
    }
}
