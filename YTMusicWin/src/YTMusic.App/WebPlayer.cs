using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace YTMusic.App;

/// 웹 플레이어가 보내 주는 재생 상태 한 장
public sealed record PlayerSnapshot(string? VideoId, bool IsPlaying, double Time, double Duration, bool IsBuffering, bool Ended);

/// 소리를 내는 숨은 엔진: music.youtube.com을 WebView2로 띄워 그 플레이어로 재생한다 (Mac 버전 WebPlayer.swift와 같은 방식).
/// UI는 전부 네이티브이고, 스트림 서명·Premium 처리는 YouTube 웹 플레이어가 맡는다.
///
/// - 첫 곡은 `music.youtube.com/watch?v=…&list=…`를 연다.
/// - 다음 곡부터는 플레이어에 곡을 직접 싣는다 (`movie_player.loadVideoById`). 3초 뒤 새 곡이 처음부터 나오는지 보고, 아니면 watch 주소를 다시 연다.
/// - 상태는 심어 둔 스크립트가 `<video>` 이벤트와 0.25초 간격 점검으로 `chrome.webview.postMessage`로 보낸다.
/// - 웹뷰는 창 안에 2×2, 투명하게 붙어 있다 (화면 트리에서 빼면 로드·재생이 멈출 수 있다).
public sealed class WebPlayer
{
    public WebView2 View { get; } = new()
    {
        Width = 2,
        Height = 2,
        Opacity = 0,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };

    public event Action<PlayerSnapshot>? SnapshotReceived;
    /// <summary>페이지가 보내는 명령: 미디어 키·Windows 미디어 컨트롤의 "next" / "previous"</summary>
    public event Action<string>? CommandReceived;
    /// <summary>소리 처리(EQ·필터) 상태: bypass / neutral / running / suspended / waiting / silent / blocked / error:…</summary>
    public event Action<string>? AudioStateReceived;
    public CoreWebView2? Core => View.CoreWebView2;
    public bool IsDocumentLive { get; private set; }

    private PlayerSnapshot? _last;
    /// <summary>페이지가 새로 열릴 때마다 다시 거는 소리 크기(0–100)와 재생 속도</summary>
    private int? _volumePercent;
    private (double Rate, bool PreservesPitch)? _rate;
    /// <summary>페이지가 새로 열릴 때마다 다시 거는 소리 처리 설정 (JSON)</summary>
    private string? _audioJson;
    private CancellationTokenSource? _pendingCheck;

    public async Task InitializeAsync(CoreWebView2Environment environment)
    {
        await View.EnsureCoreWebView2Async(environment);
        var core = View.CoreWebView2;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(AudioFxScript.Source);
        core.WebMessageReceived += (_, e) => Handle(e.WebMessageAsJson);
        core.NavigationStarting += (_, _) => IsDocumentLive = false;
        // 페이지 안에서 새 창을 열려고 하면 막는다 (보이지 않는 엔진이라 사용자가 닫을 수 없다)
        core.NewWindowRequested += (_, e) => e.Handled = true;
    }

    /// 로그인 직후 홈을 미리 띄워 두면 첫 재생이 빨라진다 (홈은 저절로 재생되지 않는다).
    public void Preload()
    {
        if (Core == null || IsDocumentLive) return;
        if (Core.Source is null or "about:blank" or "") Core.Navigate("https://music.youtube.com/");
    }

    public async void Play(string videoId, string? playlistId, double startAt = 0)
    {
        _pendingCheck?.Cancel();
        if (Core == null) return;
        if (!IsDocumentLive)
        {
            Load(videoId, playlistId, startAt);
            return;
        }
        var result = await Core.ExecuteScriptAsync(
            $"window.__protoLoad({JsonSerializer.Serialize(videoId, AppJson.Default.String)}, {Number(Math.Max(0, startAt))})");
        if (result != "true")
        {
            Load(videoId, playlistId, startAt);
            return;
        }
        // 새 곡이 실제로 처음부터 나오는지 확인한다. 곡 정보만 바뀌고 이전 곡 소리가 남아 있으면 페이지를 새로 연다.
        var check = new CancellationTokenSource();
        _pendingCheck = check;
        try { await Task.Delay(3000, check.Token); } catch (TaskCanceledException) { return; }
        var snapshot = _last;
        if (snapshot?.VideoId == videoId && Math.Abs(snapshot.Time - startAt) < 8)
        {
            if (!snapshot.IsPlaying) SetPlaying(true);
            return;
        }
        Load(videoId, playlistId, startAt);
    }

    private void Load(string videoId, string? playlistId, double startAt)
    {
        var url = $"https://music.youtube.com/watch?v={Uri.EscapeDataString(videoId)}";
        if (!string.IsNullOrEmpty(playlistId)) url += $"&list={Uri.EscapeDataString(playlistId)}";
        if (startAt >= 1) url += $"&t={(int)startAt}s";
        IsDocumentLive = false;
        Core?.Navigate(url);
    }

    public void Stop()
    {
        _pendingCheck?.Cancel();
        Evaluate("(function(){var v=document.querySelector('video'); if(v) v.pause();})()");
        IsDocumentLive = false;
        Core?.Navigate("about:blank");
    }

    public void SetPlaying(bool playing) => Evaluate(playing
        ? "(function(){var p=document.getElementById('movie_player'); if(p&&p.playVideo){p.playVideo()} else {var v=document.querySelector('video'); v&&v.play()}})()"
        : "(function(){var p=document.getElementById('movie_player'); if(p&&p.pauseVideo){p.pauseVideo()} else {var v=document.querySelector('video'); v&&v.pause()}})()");

    public void Seek(double seconds) =>
        Evaluate($"(function(t){{var p=document.getElementById('movie_player'); if(p&&p.seekTo){{p.seekTo(t,true)}} else {{var v=document.querySelector('video'); if(v) v.currentTime=t}}}})({Number(seconds)})");

    /// <summary>
    /// 앱이 정한 소리 크기를 페이지에 맡긴다. 페이지가 지키고(__protoSetVolume), 새 페이지가 열리면(ready) 다시 건다.
    /// YouTube Music은 곡을 실을 때 자기가 기억하는 크기로 되돌려서, 한 번 넣기만 하면 다시 켠 뒤
    /// 막대는 작은데 소리는 크게 나왔다 (Mac에서 겪은 일, 2026-12-18).
    /// </summary>
    public void SetVolume(double volume)
    {
        var percent = (int)Math.Round(Math.Clamp(volume, 0, 1) * 100);
        _volumePercent = percent;
        Evaluate($"window.__protoSetVolume && window.__protoSetVolume({percent})");
    }

    /// <summary>재생 속도와 음높이 유지. YouTube가 되돌리면 페이지가 이벤트마다 다시 건다.</summary>
    public void SetRate(double rate, bool preservesPitch)
    {
        _rate = (rate, preservesPitch);
        Evaluate($"window.__protoSetRate && window.__protoSetRate({Number(rate)}, {(preservesPitch ? "true" : "false")})");
    }

    /// <summary>영상 보기: 페이지에서는 플레이어만 꽉 차게 한다 (웹뷰를 화면에 보이게 하는 건 창이 한다).</summary>
    public bool IsVideoMode { get; private set; }

    public void SetVideoMode(bool on)
    {
        IsVideoMode = on;
        Evaluate($"window.__protoVideoMode && window.__protoVideoMode({(on ? "true" : "false")})");
    }

    /// <summary>EQ·필터 설정을 페이지에 건다 (JSON 그대로 JS 값으로 넘긴다)</summary>
    public void SetAudio(string json)
    {
        _audioJson = json;
        Evaluate($"window.__protoFX && window.__protoFX({json})");
    }

    /// <summary>페이지를 새로 열어 그 곡을 그 자리에서 다시 튼다 (소리 처리 그래프를 떼어 낼 때: 한 번 붙이면 페이지 안에서는 못 뗀다)</summary>
    public void Reload(string videoId, string? playlistId, double startAt)
    {
        _pendingCheck?.Cancel();
        Load(videoId, playlistId, startAt);
    }

    private void ApplyRemembered()
    {
        if (_audioJson is { } audio) Evaluate($"window.__protoFX && window.__protoFX({audio})");
        if (IsVideoMode) Evaluate("window.__protoVideoMode && window.__protoVideoMode(true)");
        if (_volumePercent is int percent) Evaluate($"window.__protoSetVolume && window.__protoSetVolume({percent})");
        if (_rate is var (rate, pitch)) Evaluate($"window.__protoSetRate && window.__protoSetRate({Number(rate)}, {(pitch ? "true" : "false")})");
    }

    private void Evaluate(string script)
    {
        if (!IsDocumentLive || Core == null) return;
        _ = Core.ExecuteScriptAsync(script);
    }

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private void Handle(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty("ready", out _))
            {
                IsDocumentLive = true;
                ApplyRemembered();
                return;
            }
            if (root.TryGetProperty("fx", out var fx) && fx.ValueKind == JsonValueKind.String)
            {
                AudioStateReceived?.Invoke(fx.GetString() ?? "");
                return;
            }
            if (root.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String)
            {
                CommandReceived?.Invoke(command.GetString() ?? "");
                return;
            }
            var snapshot = new PlayerSnapshot(
                root.TryGetProperty("videoId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null,
                root.TryGetProperty("playing", out var playing) && playing.ValueKind == JsonValueKind.True,
                root.TryGetProperty("time", out var time) && time.ValueKind == JsonValueKind.Number ? time.GetDouble() : 0,
                root.TryGetProperty("duration", out var duration) && duration.ValueKind == JsonValueKind.Number ? duration.GetDouble() : 0,
                root.TryGetProperty("buffering", out var buffering) && buffering.ValueKind == JsonValueKind.True,
                root.TryGetProperty("ended", out var ended) && ended.ValueKind == JsonValueKind.True);
            IsDocumentLive = true;
            _last = snapshot;
            SnapshotReceived?.Invoke(snapshot);
        }
        catch (JsonException)
        {
        }
    }

    /// 페이지에 심는 다리: 상태 보고 + 곡 싣기. 문서가 만들어질 때 들어가므로 DOM이 준비되면 시작한다.
    private const string BridgeScript = """
        (function(){
          if (window.top !== window || window.__protoBridge) return; window.__protoBridge = true;
          var bridge = window.chrome && window.chrome.webview;
          if (!bridge) return;
          function start(){
            function player(){ return document.getElementById('movie_player'); }
            function videoId(){ try { var p = player(); var d = p && p.getVideoData && p.getVideoData(); return (d && d.video_id) || null; } catch(e) { return null; } }
            // 소리 크기: 앱이 정한 값(0–100)을 지킨다 (Mac WebPlayer.swift와 같은 코드).
            // YouTube Music은 곡을 실을 때 자기가 기억하는 크기로 되돌리므로, 소리 크기가 바뀔 때(volumechange)와
            // 재생 이벤트, 0.25초 점검 때마다 플레이어 값을 보고 다르면 다시 건다. 음소거되면 푼다.
            window.__protoVolume = null;
            var enforcing = false;
            function enforceVolume(){
              var want = window.__protoVolume;
              if (want === null || want === undefined || enforcing) return;
              enforcing = true;
              try {
                var p = player();
                if (p && typeof p.getVolume === 'function' && typeof p.setVolume === 'function') {
                  var muted = !!(p.isMuted && p.isMuted());
                  if (Math.abs(p.getVolume() - want) > 0.5 || (want > 0 && muted)) {
                    if (want > 0 && muted && p.unMute) p.unMute();
                    if (Math.abs(p.getVolume() - want) > 0.5) p.setVolume(want);
                  }
                } else {
                  var v = document.querySelector('video');
                  if (v && Math.abs(v.volume - want / 100) > 0.005) v.volume = want / 100;
                }
              } catch (e) {}
              enforcing = false;
            }
            window.__protoSetVolume = function(x){ window.__protoVolume = x; enforceVolume(); };
            document.addEventListener('volumechange', enforceVolume, true);

            // 재생 속도·음높이 유지 (Mac AudioFXScript와 같은 방식): 곡이 바뀌거나 YouTube가 되돌리면 다시 건다
            var rate = null;
            function applyRate(){
              var v = document.querySelector('#movie_player video') || document.querySelector('video');
              if (!v || !rate) return;
              try { v.preservesPitch = rate.preserve; } catch (e) {}
              if (Math.abs(v.playbackRate - rate.value) > 0.001) {
                var p = player();
                try { if (p && p.setPlaybackRate) p.setPlaybackRate(rate.value); } catch (e) {}
                if (Math.abs(v.playbackRate - rate.value) > 0.001) v.playbackRate = rate.value;
              }
            }
            window.__protoSetRate = function(value, preserve){ rate = { value: value, preserve: preserve }; applyRate(); };
            ['playing', 'loadedmetadata', 'ratechange'].forEach(function(name){ document.addEventListener(name, applyRate, true); });

            // 미디어 키·Windows 미디어 컨트롤의 다음/이전은 앱의 큐로 보낸다 (YouTube 쪽 큐는 우리 큐를 모른다).
            // YouTube가 자기 처리기를 다시 걸 수 있어서 재생될 때와 5초마다 다시 건다.
            function claimMediaKeys(){
              try {
                var session = navigator.mediaSession;
                if (!session || !session.setActionHandler) return;
                session.setActionHandler('nexttrack', function(){ bridge.postMessage({ command: 'next' }); });
                session.setActionHandler('previoustrack', function(){ bridge.postMessage({ command: 'previous' }); });
              } catch (e) {}
            }
            claimMediaKeys();
            document.addEventListener('playing', claimMediaKeys, true);
            setInterval(claimMediaKeys, 5000);

            var last = '';
            function send(force){
              var v = document.querySelector('#movie_player video') || document.querySelector('video');
              var s = {
                videoId: videoId(),
                playing: !!(v && !v.paused && !v.ended),
                time: v ? (v.currentTime || 0) : 0,
                duration: (v && isFinite(v.duration)) ? v.duration : 0,
                buffering: !!(v && !v.paused && v.readyState < 3),
                ended: !!(v && v.ended)
              };
              var key = [s.videoId, s.playing, Math.floor(s.time * 4), Math.floor(s.duration), s.buffering, s.ended].join('|');
              if (!force && key === last) return;
              last = key;
              try { bridge.postMessage(s); } catch(e) {}
            }
            ['play','pause','playing','waiting','ended','durationchange','seeked','loadedmetadata','emptied'].forEach(function(name){
              document.addEventListener(name, function(){ enforceVolume(); send(true); }, true);
            });
            setInterval(function(){ enforceVolume(); send(false); }, 250);

            // 곡 싣기: 플레이어에 직접 (앱 내부 이동은 곡 정보만 바뀌고 소리가 남는 경우가 있었다)
            window.__protoLoad = function(v, start){
              try {
                var p = player();
                if (!p || typeof p.loadVideoById !== 'function') return false;
                var d = p.getVideoData && p.getVideoData();
                if (d && d.video_id === v) { if (p.seekTo) p.seekTo(start || 0, true); if (p.playVideo) p.playVideo(); }
                else { p.loadVideoById({ videoId: v, startSeconds: start || 0 }); }
                send(true);
                return true;
              } catch (e) { return false; }
            };
            // 영상 보기: 플레이어를 화면 전체를 덮는 검은 무대로 옮긴다 (원래 자리를 기억했다가 되돌린다, Mac과 같은 코드)
            var style = document.createElement('style');
            style.textContent = [
              '#proto-video-stage{display:none}',
              'html.proto-video,html.proto-video body{overflow:hidden!important;background:#000!important}',
              'html.proto-video #proto-video-stage{display:block;position:fixed;left:0;top:0;right:0;bottom:0;z-index:2147483647;background:#000}',
              'html.proto-video #proto-video-stage #movie_player{position:absolute!important;left:0!important;top:0!important;width:100%!important;height:100%!important;background:#000!important}',
              'html.proto-video #proto-video-stage .html5-video-container{position:absolute!important;left:0!important;top:0!important;width:100%!important;height:100%!important}',
              'html.proto-video #proto-video-stage video{position:absolute!important;left:0!important;top:0!important;width:100%!important;height:100%!important;object-fit:contain!important}',
              'html.proto-video #proto-video-stage .ytp-chrome-bottom,html.proto-video #proto-video-stage .ytp-chrome-top,html.proto-video #proto-video-stage .ytp-gradient-bottom,html.proto-video #proto-video-stage .ytp-gradient-top,html.proto-video #proto-video-stage .ytp-pause-overlay,html.proto-video #proto-video-stage .ytp-ce-element{display:none!important}'
            ].join('\n');
            (document.head || document.documentElement).appendChild(style);
            window.__protoVideoMode = function(on){
              var p = player();
              if (!p) return false;
              var stage = document.getElementById('proto-video-stage');
              if (!stage) { stage = document.createElement('div'); stage.id = 'proto-video-stage'; document.body.appendChild(stage); }
              if (on) {
                if (p.parentNode !== stage) { window.__protoPlayerHome = { parent: p.parentNode, next: p.nextSibling }; stage.appendChild(p); }
                document.documentElement.classList.add('proto-video');
              } else {
                var home = window.__protoPlayerHome;
                if (home && home.parent && p.parentNode === stage) {
                  home.parent.insertBefore(p, (home.next && home.next.parentNode === home.parent) ? home.next : null);
                }
                document.documentElement.classList.remove('proto-video');
              }
              try { if (p.setSize) p.setSize(); } catch (e) {}
              window.dispatchEvent(new Event('resize'));
              return true;
            };

            bridge.postMessage({ ready: true });
          }
          if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
        })();
        """;
}

/// AOT에서도 되는 JSON 직렬화 (문자열 하나를 JS 인자로 넣을 때만 쓴다)
[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class AppJson : System.Text.Json.Serialization.JsonSerializerContext
{
}
