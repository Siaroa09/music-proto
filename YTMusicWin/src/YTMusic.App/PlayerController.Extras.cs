using YTMusic.Core;

namespace YTMusic.App;

/// <summary>가사 패널이 보여 줄 상태 (Mac LyricsState)</summary>
public abstract record LyricsState
{
    private LyricsState() { }
    public sealed record Idle : LyricsState;
    public sealed record Loading : LyricsState;
    public sealed record Loaded(Lyrics Value) : LyricsState;
    public sealed record Unavailable : LyricsState;
    public sealed record Failed(string Message) : LyricsState;
}

/// <summary>오른쪽 패널의 탭</summary>
public enum PanelTab { Queue, Lyrics }

/// <summary>
/// 재생 컨트롤러의 나머지 (Mac PlayerModel.swift): 가사 불러오기, 잠자기 타이머, 오른쪽 패널·영상 보기 상태.
/// </summary>
public sealed partial class PlayerController
{
    // MARK: 패널·영상

    /// <summary>오른쪽 패널(다음 트랙·가사)이 열려 있는지. 곡이 없으면 열려 있어도 보이지 않는다.</summary>
    public bool IsPanelOpen { get; private set; }
    public PanelTab PanelTab { get; private set; } = PanelTab.Queue;
    public bool IsVideoOpen { get; private set; }

    /// <summary>패널 버튼: 닫혀 있으면 그 탭으로 열고, 같은 탭이 열려 있으면 닫고, 다른 탭이면 탭만 바꾼다.</summary>
    public void TogglePanel(PanelTab tab)
    {
        if (IsPanelOpen && PanelTab == tab) IsPanelOpen = false;
        else
        {
            IsPanelOpen = true;
            PanelTab = tab;
        }
        if (IsPanelOpen && PanelTab == PanelTab.Lyrics) LoadLyricsIfNeeded();
        Notify();
    }

    public void SelectPanelTab(PanelTab tab)
    {
        PanelTab = tab;
        if (tab == PanelTab.Lyrics) LoadLyricsIfNeeded();
        Notify();
    }

    public void ClosePanel()
    {
        IsPanelOpen = false;
        Notify();
    }

    /// <summary>
    /// 영상 보기 열기/닫기 (Mac setVideoOpen). 노래(1:1)에 짝꿍 뮤직비디오가 있으면 같은 지점의 뮤직비디오로 바꿔 틀고,
    /// 닫으면 다시 노래로 돌아온다. 두 버전의 시간 차이(offset)도 반영한다.
    /// </summary>
    public void SetVideoOpen(bool open)
    {
        if (IsVideoOpen == open) return;
        IsVideoOpen = open;
        Web.SetVideoMode(open);
        if (Current is { IsVideo: false, Alternate: { } alternate } current)
        {
            var now = EstimatedTime();
            if (open && alternate.IsVideo && _playingVideoId != alternate.VideoId)
            {
                SwitchVersion(alternate.VideoId, current.PlaylistId ?? _queuePlaylistId, Math.Max(0, now + alternate.Offset));
            }
            else if (!open && _playingVideoId == alternate.VideoId)
            {
                SwitchVersion(current.VideoId, current.PlaylistId ?? _queuePlaylistId, Math.Max(0, now - alternate.Offset));
            }
        }
        Notify();
    }

    private void SwitchVersion(string videoId, string? playlistId, double time)
    {
        _playingVideoId = videoId;
        _expectedVideoId = videoId;
        _expectedSince = DateTimeOffset.Now;
        IsBuffering = true;
        _anchorTime = time;
        _anchorDate = DateTimeOffset.Now;
        Web.Play(videoId, playlistId, time);
        Web.SetVolume(Volume);
    }

    // MARK: 가사

    public LyricsState Lyrics { get; private set; } = new LyricsState.Idle();
    private readonly Dictionary<string, LyricsState> _lyricsCache = [];
    private string? _lyricsVideoId;
    private CancellationTokenSource? _lyricsCancel;

    /// <summary>
    /// 지금 곡의 가사를 (캐시에 없으면) 받아 온다. 시간 가사는 LRCLIB, 없으면 지니에서 찾고,
    /// 둘 다 없으면 YouTube 일반 가사(시간 없음)를 쓴다. 두 시간 가사 모두 YouTube 가사 글과 내용이 맞는지 확인한다.
    /// 지니에는 LRCLIB에서 못 찾았을 때만 묻는다. 설정에서 끈 곳에는 아무것도 보내지 않는다.
    /// </summary>
    public void LoadLyricsIfNeeded()
    {
        if (Current is not { } track)
        {
            Lyrics = new LyricsState.Idle();
            return;
        }
        var videoId = track.VideoId;
        if (videoId == _lyricsVideoId) return;
        _lyricsVideoId = videoId;
        _lyricsCancel?.Cancel();
        if (_lyricsCache.TryGetValue(videoId, out var cached))
        {
            Lyrics = cached;
            Notify();
            return;
        }
        Lyrics = new LyricsState.Loading();
        Notify();
        var cancel = new CancellationTokenSource();
        _lyricsCancel = cancel;
        _ = LoadLyricsAsync(track, videoId, cancel.Token);
    }

    private async Task LoadLyricsAsync(QueueTrack track, string videoId, CancellationToken cancellationToken)
    {
        var client = _client;
        var duration = Duration > 0 ? Duration : Seconds(track.Length);
        var usesLRCLIB = AppSettings.LyricsUseLRCLIB;
        var usesGenie = AppSettings.LyricsUseGenie;

        // YouTube 일반 가사: 화면에 바로 쓸 수도 있고, 시간 가사가 맞는지 비교하는 기준도 된다.
        var plainTask = Task.Run(async () =>
        {
            var browseId = await client.LyricsBrowseIdAsync(videoId, cancellationToken).ConfigureAwait(false);
            return browseId == null ? null : await client.LyricsAsync(browseId, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
        async Task<string?> PlainText()
        {
            try { return await plainTask.ConfigureAwait(false) is { } plain ? string.Join("\n", plain.Lines.Select(l => l.Text)) : null; }
            catch { return null; }
        }

        Lyrics? synced = null;
        try
        {
            if (usesLRCLIB)
            {
                synced = await new LRCLibClient().SyncedLyricsAsync(track.Title, track.Artist, track.Album, duration, PlainText, cancellationToken);
            }
            if (synced == null && usesGenie && !cancellationToken.IsCancellationRequested)
            {
                synced = await new GenieLyricsClient().SyncedLyricsAsync(track.Title, track.Artist, duration, PlainText, cancellationToken);
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            synced = null;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        LyricsState state;
        if (synced is { Lines.Count: > 0 })
        {
            state = new LyricsState.Loaded(synced);
        }
        else
        {
            try
            {
                var plain = await plainTask;
                state = plain is { Lines.Count: > 0 } ? new LyricsState.Loaded(plain) : new LyricsState.Unavailable();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception error)
            {
                state = new LyricsState.Failed(error.Message);
            }
        }
        if (cancellationToken.IsCancellationRequested || _lyricsVideoId != videoId) return;
        if (state is not LyricsState.Failed) _lyricsCache[videoId] = state;
        Lyrics = state;
        Notify();
    }

    /// <summary>가사 설정(LRCLIB·지니 켜고 끄기)이 바뀌었을 때: 받아 둔 가사를 버리고, 보고 있던 가사는 새 설정으로 다시 받는다.</summary>
    public void ReloadLyrics()
    {
        _lyricsCancel?.Cancel();
        _lyricsCache.Clear();
        _lyricsVideoId = null;
        if (Lyrics is not LyricsState.Idle) LoadLyricsIfNeeded();
    }

    public void RetryLyrics()
    {
        _lyricsVideoId = null;
        LoadLyricsIfNeeded();
    }

    /// <summary>가사 줄을 눌렀을 때: 설정의 가사 타이밍만큼 비켜서 그 줄 처음으로</summary>
    public void SeekToLyric(double start) => Seek(Math.Max(0, start + AppSettings.LyricsOffset));

    /// <summary>가사에 쓸 지금 시각 (가사 타이밍 설정 반영: +면 가사를 늦게)</summary>
    public double LyricsTime() => EstimatedTime() - AppSettings.LyricsOffset;

    // MARK: 잠자기 타이머

    /// <summary>시간으로 멈출 때의 끝 시각</summary>
    public DateTimeOffset? SleepTimerEnd { get; private set; }
    /// <summary>지금 곡이 끝나면 멈춘다</summary>
    public bool SleepsAtTrackEnd { get; private set; }
    public bool IsSleepTimerActive => SleepTimerEnd != null || SleepsAtTrackEnd;
    private CancellationTokenSource? _sleepCancel;

    /// <summary>몇 분 뒤에 4초 동안 소리를 줄이며 멈춘다.</summary>
    public void SetSleepTimer(int minutes)
    {
        CancelSleepTimer();
        var end = DateTimeOffset.Now.AddMinutes(minutes);
        SleepTimerEnd = end;
        var cancel = new CancellationTokenSource();
        _sleepCancel = cancel;
        _ = SleepAfterAsync(end, cancel.Token);
        Notify();
    }

    /// <summary>지금 곡이 끝나면 멈춘다 (다음 곡으로 넘기지 않는다).</summary>
    public void SetSleepAtTrackEnd()
    {
        CancelSleepTimer();
        SleepsAtTrackEnd = true;
        if (IsPlaying && Duration > 1 && !_watch.IsRunning) _watch.Start();
        Notify();
    }

    public void CancelSleepTimer()
    {
        _sleepCancel?.Cancel();
        _sleepCancel = null;
        SleepTimerEnd = null;
        SleepsAtTrackEnd = false;
        Notify();
    }

    private async Task SleepAfterAsync(DateTimeOffset end, CancellationToken cancellationToken)
    {
        try
        {
            var wait = end - DateTimeOffset.Now;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken);
            SleepTimerEnd = null;
            _sleepCancel = null;
            if (!IsPlaying)
            {
                Notify();
                return;
            }
            // 4초 동안 소리를 줄이고 멈춘 뒤 볼륨을 되돌린다
            for (var step = 1; step <= 16; step++)
            {
                Web.SetVolume(Volume * (1 - step / 16.0));
                await Task.Delay(250, cancellationToken);
            }
            IsPlaying = false;
            Web.SetPlaying(false);
            await Task.Delay(300, CancellationToken.None);
            Web.SetVolume(Volume);
            Notify();
        }
        catch (TaskCanceledException)
        {
            Web.SetVolume(Volume);
        }
    }

    /// <summary>곡 끝에서 "지금 곡이 끝나면 멈춤"이 걸려 있으면 멈추고 true</summary>
    private bool StopIfSleepingAtTrackEnd()
    {
        if (!SleepsAtTrackEnd) return false;
        SleepsAtTrackEnd = false;
        IsPlaying = false;
        Web.SetPlaying(false);
        Notify();
        return true;
    }

    /// <summary>계정 메뉴·설정에서 쓰는 지금 클라이언트 (계정 정보 받기)</summary>
    public InnerTubeClient Client => _client;

    // MARK: 이퀄라이저·필터

    /// <summary>페이지의 소리 처리 상태 (설정 창에 보여 준다)</summary>
    public string AudioState { get; private set; } = "bypass";
    /// <summary>소리 처리가 소리를 못 받아 원래 소리로 돌린 뒤인지. 설정에서 "다시 시도"하면 풀린다.</summary>
    public bool IsAudioBlocked { get; private set; }

    /// <summary>설정 값으로 페이지의 소리 처리를 맞춘다 (시작할 때, 소리 설정이 바뀔 때)</summary>
    internal void ApplyAudio() => Web.SetAudio(AudioConfig.Json(IsAudioBlocked));

    internal void OnAudioState(string state)
    {
        AudioState = state;
        if (state == "silent" && !IsAudioBlocked)
        {
            // 그래프로 소리가 안 들어온다: 소리 처리를 끄고 페이지를 새로 열어 원래 소리로 돌린다 (그래프는 페이지 안에서 못 뗀다)
            IsAudioBlocked = true;
            ApplyAudio();
            if (Current is { } track) Web.Reload(_playingVideoId ?? track.VideoId, track.PlaylistId ?? _queuePlaylistId, EstimatedTime());
        }
        Notify();
    }

    /// <summary>"다시 시도": 막아 둔 소리 처리를 다시 켠다</summary>
    public void RetryAudio()
    {
        IsAudioBlocked = false;
        ApplyAudio();
        Notify();
    }
}
