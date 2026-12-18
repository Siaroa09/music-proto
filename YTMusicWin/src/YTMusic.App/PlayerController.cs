using Microsoft.UI.Dispatching;
using YTMusic.Core;

namespace YTMusic.App;

public enum RepeatMode { Off, All, One }

/// 재생 상태와 큐 (Mac 버전 PlayerModel.swift의 재생 부분).
/// - 곡을 누르면 `next`로 큐를 받아 그 곡부터 튼다.
/// - 곡 넘김은 앱이 직접 한다: 끝나기 0.35초 전에 한 곡 반복 / 다음 곡 / 첫 곡(재생목록 반복).
///   플레이어에 곡을 직접 싣기 때문에 YouTube 쪽 큐는 우리 큐를 모른다.
/// - 웹이 알려 주는 시각(0.25초 간격) 사이는 시계로 메운다.
public sealed partial class PlayerController
{
    public WebPlayer Web { get; }
    public event Action? Changed;

    public List<QueueTrack> Queue { get; private set; } = [];
    public int? CurrentIndex { get; private set; }
    public QueueTrack? Current => CurrentIndex is int i && i >= 0 && i < Queue.Count ? Queue[i] : null;
    public string? QueueTitle { get; private set; }
    public PlayTarget? Source { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool IsBuffering { get; private set; }
    public double CurrentTime { get; private set; }
    public double Duration { get; private set; }
    /// <summary>저장해 두고 다시 켜도 그 크기로 (설정 파일)</summary>
    public double Volume { get; private set; } = AppSettings.Volume;
    public RepeatMode Repeat { get; private set; } = AppSettings.Repeat;
    public double PlaybackRate { get; private set; } = AppSettings.PlaybackRate;
    public bool PreservesPitch { get; private set; } = AppSettings.PreservesPitch;
    public string? ErrorText { get; private set; }

    public bool HasNext => CurrentIndex is int i && i + 1 < Queue.Count;

    private InnerTubeClient _client = new(null);
    private string? _queuePlaylistId;
    private string? _continuation;
    private bool _loadingMore;
    private int _requestGeneration;
    private string? _playingVideoId;
    private string? _expectedVideoId;
    private DateTimeOffset _expectedSince;
    private double _anchorTime;
    private DateTimeOffset _anchorDate = DateTimeOffset.Now;
    private string? _repeatFiredFor;
    private string? _adoptingVideoId;
    private readonly DispatcherQueueTimer _watch;

    public PlayerController(WebPlayer web)
    {
        Web = web;
        Web.SnapshotReceived += Handle;
        Web.CommandReceived += command =>
        {
            if (command == "next") Next();
            else if (command == "previous") Previous();
        };
        Web.SetVolume(Volume);
        Web.SetRate(PlaybackRate, PreservesPitch);
        // 이퀄라이저·필터: 페이지 안 Web Audio (AudioFxScript). 소리 설정이 바뀌면 바로 다시 건다.
        Web.AudioStateReceived += OnAudioState;
        ApplyAudio();
        AppSettings.Changed += key =>
        {
            if (AudioConfig.IsAudioKey(key)) ApplyAudio();
        };
        _watch = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _watch.Interval = TimeSpan.FromMilliseconds(100);
        _watch.Tick += (_, _) => WatchEnding();
    }

    public void Use(Credentials? credentials)
    {
        _client = new InnerTubeClient(credentials, App.Language);
        Reset();
    }

    // MARK: Starting playback

    /// 카드·곡을 눌렀을 때: 큐를 받아 오고 첫 곡(또는 누른 곡)부터 재생한다.
    public async Task PlayAsync(PlayTarget target)
    {
        var generation = ++_requestGeneration;
        ErrorText = null;
        IsBuffering = true;
        Source = target;
        Notify();
        try
        {
            var result = await _client.NextAsync(target);
            if (generation != _requestGeneration) return;
            if (result.Tracks.Count == 0)
            {
                ErrorText = "재생할 곡을 찾지 못했어요.";
                IsBuffering = false;
                Notify();
                return;
            }
            Queue = [.. result.Tracks];
            QueueTitle = result.Title;
            _queuePlaylistId = result.PlaylistId ?? target.PlaylistId;
            _continuation = result.Continuation;
            var index = result.SelectedIndex
                ?? (target.VideoId != null ? Queue.FindIndex(t => t.VideoId == target.VideoId) : -1);
            Start(index is int found && found >= 0 ? found : 0);
        }
        catch (Exception error)
        {
            if (generation != _requestGeneration) return;
            ErrorText = error.Message;
            IsBuffering = false;
            Notify();
        }
    }

    /// 큐의 다른 곡으로 건너뛰기
    public void Start(int index)
    {
        if (index < 0 || index >= Queue.Count) return;
        var track = Queue[index];
        CurrentIndex = index;
        // 영상 보기 중이면 뮤직비디오 버전이 있는 곡은 그 버전으로 이어서 튼다.
        var id = IsVideoOpen ? track.VideoVersionId ?? track.VideoId : track.VideoId;
        _playingVideoId = id;
        _expectedVideoId = id;
        _expectedSince = DateTimeOffset.Now;
        IsBuffering = true;
        CurrentTime = 0;
        _anchorTime = 0;
        Duration = Seconds(track.Length) ?? 0;
        Web.Play(id, track.PlaylistId ?? _queuePlaylistId, 0);
        Web.SetVolume(Volume);
        Notify();
        _ = LoadMoreIfNeededAsync();
    }

    // MARK: Transport

    public void TogglePlayPause()
    {
        if (Current == null) return;
        IsPlaying = !IsPlaying;
        Web.SetPlaying(IsPlaying);
        Notify();
    }

    public void Next()
    {
        if (CurrentIndex is int i && HasNext) Start(i + 1);
    }

    public void Previous()
    {
        if (CurrentTime > 3 || (CurrentIndex ?? 0) == 0) Seek(0);
        else if (CurrentIndex is int i) Start(i - 1);
    }

    public void Seek(double seconds)
    {
        CurrentTime = Math.Clamp(seconds, 0, Duration > 0 ? Duration : seconds);
        _anchorTime = CurrentTime;
        _anchorDate = DateTimeOffset.Now;
        Web.Seek(CurrentTime);
        Notify();
    }

    public void SetVolume(double volume)
    {
        Volume = Math.Clamp(volume, 0, 1);
        AppSettings.Volume = Volume;
        Web.SetVolume(Volume);
        Notify();
    }

    /// <summary>볼륨 한 단계 (Ctrl+↑/↓, 5% 단위)</summary>
    public void ChangeVolume(double delta) => SetVolume(Math.Round((Volume + delta) * 20) / 20);

    public void SetPlaybackRate(double rate, bool? preservesPitch = null)
    {
        PlaybackRate = Math.Clamp(rate, 0.5, 2);
        if (preservesPitch is bool pitch) PreservesPitch = pitch;
        AppSettings.PlaybackRate = PlaybackRate;
        AppSettings.PreservesPitch = PreservesPitch;
        Web.SetRate(PlaybackRate, PreservesPitch);
        Notify();
    }

    public void CycleRepeat()
    {
        Repeat = Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        AppSettings.Repeat = Repeat;
        Notify();
    }

    public void ClearError()
    {
        ErrorText = null;
        Notify();
    }

    public void Reset()
    {
        _requestGeneration++;
        Web.Stop();
        Queue = [];
        CurrentIndex = null;
        IsPlaying = false;
        IsBuffering = false;
        CurrentTime = 0;
        Duration = 0;
        Source = null;
        _playingVideoId = null;
        IsPanelOpen = false;
        _lyricsCancel?.Cancel();
        _lyricsVideoId = null;
        Lyrics = new LyricsState.Idle();
        if (IsVideoOpen)
        {
            IsVideoOpen = false;
            Web.SetVideoMode(false);
        }
        Notify();
    }

    /// 지금 곡 / 지금 재생 목록인지 (카드·행의 "재생 중" 표시)
    public bool IsCurrent(MediaItem item)
    {
        if (item.VideoId != null) return Current?.VideoId == item.VideoId;
        return item.Play != null && Source != null && item.Play == Source;
    }

    /// 지금 재생 위치 추정 (웹은 0.25초 간격으로 알려 주므로 그 사이를 시계로 메운다)
    public double EstimatedTime()
    {
        if (!IsPlaying) return _anchorTime;
        return _anchorTime + Math.Max(0, (DateTimeOffset.Now - _anchorDate).TotalSeconds);
    }

    // MARK: Web state

    private void Handle(PlayerSnapshot snapshot)
    {
        if (_expectedVideoId != null && (DateTimeOffset.Now - _expectedSince).TotalSeconds > 15)
        {
            // 15초가 지나도 안 바뀌면 기다리기를 그만두고 웹이 실제로 트는 곡을 따른다.
            _expectedVideoId = null;
        }
        if (_expectedVideoId != null)
        {
            // 새 곡이 실제로 나오기 전에 오는 이전 곡 상태는 무시한다.
            if (snapshot.VideoId != _expectedVideoId) return;
            _expectedVideoId = null;
            Web.SetVolume(Volume);
        }
        else if (snapshot.VideoId is string id && id != _playingVideoId)
        {
            // YouTube가 스스로 넘어갔다 (곡 끝, 미디어 키). 우리 큐에서 위치를 찾는다 (짝꿍 버전 포함).
            bool Matches(QueueTrack t) => t.VideoId == id || t.Alternate?.VideoId == id;
            var start = CurrentIndex ?? 0;
            var found = Queue.FindIndex(start, t => Matches(t));
            if (found < 0) found = Queue.FindIndex(t => Matches(t));
            if (found >= 0)
            {
                CurrentIndex = found;
                _playingVideoId = id;
                _ = LoadMoreIfNeededAsync();
            }
            else
            {
                // 우리 큐에 없는 곡이면 그 곡 기준으로 큐를 새로 받는다.
                _ = AdoptAsync(id);
            }
        }
        _anchorTime = snapshot.Time;
        _anchorDate = DateTimeOffset.Now;
        IsPlaying = snapshot.IsPlaying;
        IsBuffering = snapshot.IsBuffering;
        CurrentTime = snapshot.Time;
        if (snapshot.Duration > 0) Duration = snapshot.Duration;

        var needsWatch = IsPlaying && Duration > 1 && (Repeat == RepeatMode.One || HasNext || Repeat == RepeatMode.All || SleepsAtTrackEnd);
        if (needsWatch && !_watch.IsRunning) _watch.Start();
        if (!needsWatch && _watch.IsRunning) _watch.Stop();

        if (snapshot.Ended && _expectedVideoId == null && snapshot.VideoId == _playingVideoId)
        {
            // 지켜보기를 놓치고 곡이 끝까지 갔으면 여기서라도 넘긴다.
            AdvanceAtEnd();
        }
        Notify();
    }

    /// 곡이 끝나기 0.35초 전에 먼저 움직인다 (끝까지 두면 YouTube가 자기 큐의 엉뚱한 곡으로 넘어갈 수 있다).
    private void WatchEnding()
    {
        if (_expectedVideoId != null) return; // 곡을 싣는 중엔 기다린다
        var remaining = Duration - EstimatedTime();
        var key = $"{Current?.VideoId}|{(int)Duration}";
        if (remaining > 2) _repeatFiredFor = null;
        if (remaining >= 0.35 || _repeatFiredFor == key) return;
        _repeatFiredFor = key;
        AdvanceAtEnd();
    }

    private void AdvanceAtEnd()
    {
        // 잠자기 타이머 "지금 곡이 끝나면": 넘기지 않고 멈춘다
        if (StopIfSleepingAtTrackEnd()) return;
        if (Repeat == RepeatMode.One)
        {
            Seek(0);
            Web.SetPlaying(true);
        }
        else if (HasNext)
        {
            Next();
        }
        else if (Repeat == RepeatMode.All)
        {
            Start(0);
        }
    }

    /// 라디오 큐 끝이 다가오면 다음 곡들을 이어 받는다.
    private async Task LoadMoreIfNeededAsync()
    {
        if (_loadingMore || _continuation == null || Source == null || CurrentIndex is not int index) return;
        if (Queue.Count - index > 5) return;
        _loadingMore = true;
        try
        {
            var more = await _client.NextContinuationAsync(_continuation, Source);
            var known = Queue.Select(t => t.VideoId).ToHashSet();
            Queue.AddRange(more.Tracks.Where(t => known.Add(t.VideoId)));
            _continuation = more.Continuation;
            Notify();
        }
        catch
        {
            _continuation = null;
        }
        finally
        {
            _loadingMore = false;
        }
    }

    private async Task AdoptAsync(string videoId)
    {
        if (_adoptingVideoId == videoId) return;
        _adoptingVideoId = videoId;
        try
        {
            var result = await _client.NextAsync(new PlayTarget(videoId, null, null));
            if (result.Tracks.Count == 0) return;
            Queue = [.. result.Tracks];
            _queuePlaylistId = result.PlaylistId;
            _continuation = result.Continuation;
            CurrentIndex = Math.Max(0, Queue.FindIndex(t => t.VideoId == videoId));
            _playingVideoId = videoId;
            Notify();
        }
        catch
        {
        }
        finally
        {
            _adoptingVideoId = null;
        }
    }

    /// <summary>집중 모드 창처럼 패널 밖에서 가사를 보여 주는 곳의 수 (0보다 크면 곡이 바뀔 때 가사를 받는다)</summary>
    public int ExternalLyricsViewers { get; set; }

    private bool LyricsWanted => (IsPanelOpen && PanelTab == PanelTab.Lyrics) || ExternalLyricsViewers > 0;

    private void Notify()
    {
        // 가사를 보는 곳이 있으면 곡이 바뀔 때 새 곡 가사를 받는다 (같은 곡이면 아무것도 안 한다)
        if (LyricsWanted && Current?.VideoId != _lyricsVideoId) LoadLyricsIfNeeded();
        Changed?.Invoke();
    }

    /// "3:45" / "1:02:03" → 초
    internal static double? Seconds(string? length)
    {
        if (string.IsNullOrEmpty(length)) return null;
        double total = 0;
        foreach (var part in length.Split(':'))
        {
            if (!int.TryParse(part, out var value)) return null;
            total = total * 60 + value;
        }
        return total;
    }
}
