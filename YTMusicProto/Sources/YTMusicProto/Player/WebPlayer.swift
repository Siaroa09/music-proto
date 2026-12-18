import AppKit
import SwiftUI
import WebKit
import YTMCore

/// 웹 플레이어가 보내 주는 재생 상태 한 장
struct PlayerSnapshot: Sendable, Equatable {
    var videoId: String?
    var isPlaying: Bool
    var time: Double
    var duration: Double
    var isBuffering: Bool
    var ended: Bool
}

/// 소리를 내는 숨은 엔진: music.youtube.com을 웹뷰로 띄워 그 플레이어로 재생한다.
/// (UI는 전부 네이티브. 스트림 서명·PO Token·Premium 처리는 YouTube 웹 플레이어가 맡는다.)
///
/// - 첫 곡: `music.youtube.com/watch?v=…&list=…`를 연다.
/// - 다음 곡부터: 플레이어에 곡을 직접 싣는다 (`movie_player.loadVideoById`).
///   예전엔 YouTube Music 앱 내부 이동을 썼는데, 곡 정보만 바뀌고 소리는 이전 곡으로 남는 경우가 있었다.
///   3초 뒤 새 곡이 처음부터 재생되는지 확인하고, 아니면 watch 주소를 다시 연다.
/// - 상태: 주입한 스크립트가 `<video>` 이벤트와 0.25초 간격 점검으로 `proto` 메시지를 보낸다.
/// - 보통은 창 뒤에 1×1로 숨어 있고, 영상 보기를 열면 그 화면으로 옮겨 와 플레이어만 꽉 차게 보여 준다.
@MainActor
final class WebPlayer: NSObject, WKNavigationDelegate, WKScriptMessageHandler {
    let webView: WKWebView
    var onSnapshot: ((PlayerSnapshot) -> Void)?
    /// 소리 처리기 상태: "bypass"(그래프 없음), "running", "suspended", "waiting"(아직 <video> 없음), "error:…"
    private(set) var audioState = "bypass"
    var onAudioState: ((String) -> Void)?
    /// 페이지가 새로 열릴 때마다 다시 거는 소리 설정
    private var audioConfig: AudioConfig?
    /// 페이지가 새로 열릴 때마다 다시 거는 소리 크기 (0–100)
    private var volumePercent: Int?
    /// 시험용 소리 크기 기록 (YTM_VOLUME_LOG): 마지막으로 적은 줄
    private var lastVolumeLog = ""
    private var probeTask: Task<Void, Never>?

    private(set) var isDocumentLive = false
    private var pendingCheck: Task<Void, Never>?
    private var lastSnapshot: PlayerSnapshot?
    private var wantsVideoMode = false
    /// 평소 웹뷰가 머무는 1×1 자리
    private weak var hiddenHost: NSView?

    init(dataStore: WKWebsiteDataStore) {
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = dataStore
        // 우리 버튼에서 시작한 재생이 "사용자 동작 필요"로 막히지 않게
        configuration.mediaTypesRequiringUserActionForPlayback = []
        let controller = WKUserContentController()
        controller.addUserScript(WKUserScript(source: Self.bridgeScript, injectionTime: .atDocumentEnd, forMainFrameOnly: true))
        controller.addUserScript(WKUserScript(source: AudioFXScript.source, injectionTime: .atDocumentEnd, forMainFrameOnly: true))
        configuration.userContentController = controller

        webView = WKWebView(frame: CGRect(x: 0, y: 0, width: 2, height: 2), configuration: configuration)
        super.init()
        controller.add(self, name: "proto")
        webView.customUserAgent = InnerTubeClient.userAgent
        webView.navigationDelegate = self
        #if DEBUG
        webView.isInspectable = true
        #endif
    }

    // MARK: Loading

    /// 로그인 직후 홈을 미리 띄워 두면 첫 재생이 빨라진다 (홈은 저절로 재생되지 않는다).
    func preload() {
        guard !isDocumentLive, webView.url == nil else { return }
        webView.load(URLRequest(url: URL(string: "https://music.youtube.com/")!))
    }

    func play(videoId: String, playlistId: String?, startAt: Double = 0) {
        pendingCheck?.cancel()
        guard isDocumentLive else {
            load(videoId: videoId, playlistId: playlistId, startAt: startAt)
            return
        }
        let arguments = Self.jsonArguments([videoId]) + ", \(max(0, startAt))"
        webView.evaluateJavaScript("window.__protoLoad(\(arguments))") { [weak self] result, _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                guard (result as? Bool) == true else {
                    self.load(videoId: videoId, playlistId: playlistId, startAt: startAt)
                    return
                }
                // 새 곡이 실제로 처음부터 나오는지 확인한다. 곡 정보만 바뀌고 이전 곡 소리가 남아 있으면
                // (재생 시각이 그대로 크게 남아 있으면) 페이지를 새로 여는 쪽으로 물러난다.
                self.pendingCheck = Task { [weak self] in
                    try? await Task.sleep(for: .seconds(3))
                    guard !Task.isCancelled, let self else { return }
                    let snapshot = self.lastSnapshot
                    if snapshot?.videoId == videoId, abs((snapshot?.time ?? 0) - startAt) < 8 {
                        if snapshot?.isPlaying == false { self.setPlaying(true) }
                        return
                    }
                    self.load(videoId: videoId, playlistId: playlistId, startAt: startAt)
                }
            }
        }
    }

    private func load(videoId: String, playlistId: String?, startAt: Double = 0) {
        var components = URLComponents(string: "https://music.youtube.com/watch")!
        components.queryItems = [URLQueryItem(name: "v", value: videoId)]
        if let playlistId, !playlistId.isEmpty { components.queryItems?.append(URLQueryItem(name: "list", value: playlistId)) }
        if startAt >= 1 { components.queryItems?.append(URLQueryItem(name: "t", value: "\(Int(startAt))s")) }
        isDocumentLive = false
        webView.load(URLRequest(url: components.url!))
    }

    func stop() {
        pendingCheck?.cancel()
        evaluate("(function(){var v=document.querySelector('video'); if(v) v.pause();})()")
        isDocumentLive = false
        webView.load(URLRequest(url: URL(string: "about:blank")!))
    }

    // MARK: Transport

    func setPlaying(_ playing: Bool) {
        evaluate(playing
            ? "(function(){var p=document.getElementById('movie_player'); if(p&&p.playVideo){p.playVideo()} else {var v=document.querySelector('video'); v&&v.play()}})()"
            : "(function(){var p=document.getElementById('movie_player'); if(p&&p.pauseVideo){p.pauseVideo()} else {var v=document.querySelector('video'); v&&v.pause()}})()")
    }

    func seek(to seconds: Double) {
        evaluate("(function(t){var p=document.getElementById('movie_player'); if(p&&p.seekTo){p.seekTo(t,true)} else {var v=document.querySelector('video'); if(v) v.currentTime=t}})(\(seconds))")
    }

    /// 앱이 정한 소리 크기를 페이지에 맡긴다. 페이지가 지키고(`__protoSetVolume`), 새 페이지가 열리면(ready) 다시 건다.
    /// YouTube Music은 곡을 실을 때 자기가 기억하는 크기로 되돌려서, 한 번 넣기만 하면 앱을 다시 켠 뒤
    /// 막대는 작은데 소리는 크게 나왔다.
    func setVolume(_ volume: Double) {
        let percent = Int((min(max(volume, 0), 1) * 100).rounded())
        volumePercent = percent
        evaluate("window.__protoSetVolume && window.__protoSetVolume(\(percent))")
    }

    /// EQ·필터·재생 속도를 건다. 페이지가 새로 열리면(ready) 다시 건다.
    func setAudio(_ config: AudioConfig) {
        audioConfig = config
        evaluate("window.__protoFX && window.__protoFX(\(config.json))")
    }

    private func evaluate(_ script: String) {
        guard isDocumentLive else { return }
        webView.evaluateJavaScript(script, completionHandler: nil)
    }

    // MARK: Hosting & video mode

    /// 평소 자리 (창 뒤 1×1)
    func registerHiddenHost(_ view: NSView) {
        hiddenHost = view
        if webView.superview == nil || !wantsVideoMode { move(into: view) }
    }

    /// 영상 보기: 웹뷰를 화면의 영상 자리로 옮기고, 페이지에선 플레이어만 꽉 차게 한다.
    func showVideo(in view: NSView) {
        wantsVideoMode = true
        move(into: view)
        applyVideoMode()
    }

    /// 영상 보기를 닫으면 다시 숨은 자리로
    func hideVideo(from view: NSView) {
        guard webView.superview === view else { return }
        wantsVideoMode = false
        applyVideoMode()
        if let hiddenHost { move(into: hiddenHost) }
    }

    private func move(into view: NSView) {
        guard webView.superview !== view else { return }
        webView.removeFromSuperview()
        if view is ScaledVideoContainer {
            webView.frame = CGRect(origin: .zero, size: ScaledVideoContainer.pageSize)
            webView.autoresizingMask = []
        } else {
            webView.frame = view.bounds
            webView.autoresizingMask = [.width, .height]
        }
        view.addSubview(webView)
    }

    private func applyVideoMode() {
        evaluate("window.__protoVideoMode && window.__protoVideoMode(\(wantsVideoMode ? "true" : "false"))")
    }

    // MARK: Bridge

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.frameInfo.isMainFrame, message.frameInfo.securityOrigin.host == "music.youtube.com",
              let body = message.body as? [String: Any] else { return }
        if body["ready"] != nil {
            isDocumentLive = true
            if wantsVideoMode { applyVideoMode() }
            if let audioConfig { setAudio(audioConfig) }
            if let volumePercent { evaluate("window.__protoSetVolume && window.__protoSetVolume(\(volumePercent))") }
            startProbeLogIfRequested()
            return
        }
        if let state = body["fx"] as? String {
            audioState = state
            onAudioState?(state)
            return
        }
        let snapshot = PlayerSnapshot(
            videoId: body["videoId"] as? String,
            isPlaying: body["playing"] as? Bool ?? false,
            time: (body["time"] as? NSNumber)?.doubleValue ?? 0,
            duration: (body["duration"] as? NSNumber)?.doubleValue ?? 0,
            isBuffering: body["buffering"] as? Bool ?? false,
            ended: body["ended"] as? Bool ?? false
        )
        lastSnapshot = snapshot
        logVolumeIfRequested(body)
        onSnapshot?(snapshot)
    }

    func webView(_ webView: WKWebView, didStartProvisionalNavigation navigation: WKNavigation!) {
        isDocumentLive = false
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        isDocumentLive = false
    }

    /// 시험용: 환경 변수 YTM_FX_LOG에 파일 경로를 주면 2초마다 소리 처리기 상태(대역별 세기 등)를 한 줄씩 적는다.
    private func startProbeLogIfRequested() {
        guard probeTask == nil, let path = ProcessInfo.processInfo.environment["YTM_FX_LOG"], !path.isEmpty else { return }
        probeTask = Task { [weak self] in
            let url = URL(fileURLWithPath: path)
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(2))
                guard let self, self.isDocumentLive else { continue }
                let result = try? await self.webView.evaluateJavaScript("JSON.stringify(window.__protoFXProbe ? window.__protoFXProbe() : {})")
                guard let line = result as? String else { continue }
                let stamp = ISO8601DateFormatter().string(from: .now)
                let text = "\(stamp) \(line)\n"
                if let handle = try? FileHandle(forWritingTo: url) {
                    handle.seekToEndOfFile()
                    handle.write(Data(text.utf8))
                    try? handle.close()
                } else {
                    try? Data(text.utf8).write(to: url)
                }
            }
        }
    }

    /// 시험용: YTM_VOLUME_LOG=경로 이면 페이지 플레이어의 소리 크기와 앱이 되돌린 횟수가 바뀔 때마다 한 줄씩 적는다.
    private func logVolumeIfRequested(_ body: [String: Any]) {
        guard let path = ProcessInfo.processInfo.environment["YTM_VOLUME_LOG"] else { return }
        let line = "want=\(volumePercent.map(String.init) ?? "-") player=\(body["volume"] ?? "-") muted=\(body["muted"] ?? "-") "
            + "fixes=\(body["volumeFixes"] ?? "-") seen=\(body["volumeSeen"] ?? "-") playing=\(body["playing"] ?? "-") video=\(body["videoId"] ?? "-")"
        guard line != lastVolumeLog else { return }
        lastVolumeLog = line
        let text = "\(ISO8601DateFormatter().string(from: .now)) \(line)\n"
        if let handle = FileHandle(forWritingAtPath: path) {
            handle.seekToEndOfFile()
            handle.write(Data(text.utf8))
            try? handle.close()
        } else {
            try? text.write(toFile: path, atomically: true, encoding: .utf8)
        }
    }

    // MARK: Scripts

    private static func jsonArguments(_ values: [String]) -> String {
        let data = (try? JSONSerialization.data(withJSONObject: values)) ?? Data("[]".utf8)
        let array = String(decoding: data, as: UTF8.self)
        return String(array.dropFirst().dropLast())
    }

    /// 페이지에 심는 다리: 상태 보고 + 곡 싣기 + 영상 무대
    private static let bridgeScript = """
    (function(){
      if (window.__protoBridge) return; window.__protoBridge = true;
      var handler = window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.proto;
      if (!handler) return;
      function player(){ return document.getElementById('movie_player'); }
      function videoId(){ try { var p = player(); var d = p && p.getVideoData && p.getVideoData(); return (d && d.video_id) || null; } catch(e) { return null; } }
      // 소리 크기: 앱이 정한 값(0–100)을 지킨다. YouTube Music은 곡을 실을 때 자기가 기억하는 크기로 되돌리므로
      // 소리 크기가 바뀔 때(volumechange)와 재생 이벤트, 0.25초 점검 때마다 플레이어 값을 보고 다르면 다시 건다.
      window.__protoVolume = null;
      window.__protoVolumeFixes = 0;
      window.__protoVolumeSeen = null;
      var enforcing = false;
      function enforceVolume(){
        var want = window.__protoVolume;
        if (want === null || want === undefined || enforcing) return;
        enforcing = true;   // 되돌리는 동안 생기는 volumechange로 다시 들어오지 않게
        try {
          var p = player();
          if (p && typeof p.getVolume === 'function' && typeof p.setVolume === 'function') {
            var now = p.getVolume();
            var muted = !!(p.isMuted && p.isMuted());
            if (Math.abs(now - want) > 0.5 || (want > 0 && muted)) {
              window.__protoVolumeFixes += 1;
              window.__protoVolumeSeen = now + (muted ? ' muted' : '');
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
        try { var pv = player(); if (pv && pv.getVolume) { s.volume = pv.getVolume(); s.muted = !!(pv.isMuted && pv.isMuted()); } } catch (e) {}
        s.volumeFixes = window.__protoVolumeFixes;
        s.volumeSeen = window.__protoVolumeSeen;
        var key = [s.videoId, s.playing, Math.floor(s.time * 4), Math.floor(s.duration), s.buffering, s.ended, s.volume, s.muted, s.volumeFixes].join('|');
        if (!force && key === last) return;
        last = key;
        try { handler.postMessage(s); } catch(e) {}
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

      // 영상 무대: 플레이어를 화면 전체를 덮는 검은 무대로 옮긴다 (원래 자리를 기억했다가 되돌린다)
      var style = document.createElement('style');
      style.textContent = [
        '#proto-video-stage{display:none}',
        'html.proto-video,html.proto-video body{overflow:hidden!important;background:#000!important}',
        'html.proto-video #proto-video-stage{display:block;position:fixed;left:0;top:0;right:0;bottom:0;z-index:2147483647;background:#000}',
        'html.proto-video #proto-video-stage #movie_player{position:absolute!important;left:0!important;top:0!important;width:100%!important;height:100%!important;background:#000!important}',
        'html.proto-video #proto-video-stage .html5-video-container{position:absolute!important;left:0!important;top:0!important;width:100%!important;height:100%!important}',
        'html.proto-video #proto-video-stage video{position:absolute!important;left:0!important;top:0!important;width:100%!important;height:100%!important;object-fit:contain!important}',
        'html.proto-video #proto-video-stage .ytp-chrome-bottom,html.proto-video #proto-video-stage .ytp-chrome-top,html.proto-video #proto-video-stage .ytp-gradient-bottom,html.proto-video #proto-video-stage .ytp-gradient-top,html.proto-video #proto-video-stage .ytp-pause-overlay,html.proto-video #proto-video-stage .ytp-ce-element{display:none!important}'
      ].join('\\n');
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
      handler.postMessage({ ready: true });
    })();
    """
}

/// 엔진 웹뷰의 평소 자리: 창 뒤에 1×1, 투명 (창 밖으로 빼면 WebKit이 재생을 멈출 수 있다).
struct PlayerEngineHost: NSViewRepresentable {
    let web: WebPlayer

    func makeNSView(context: Context) -> NSView {
        let container = NSView(frame: CGRect(x: 0, y: 0, width: 2, height: 2))
        web.registerHiddenHost(container)
        return container
    }

    func updateNSView(_ nsView: NSView, context: Context) {}
}

/// 영상 틀. 틀 크기가 애니메이션으로 바뀌어도 안의 웹 페이지는 늘 1280×720 그대로 두고 그림만 비례로 줄였다 늘린다
/// (bounds ≠ frame → AppKit이 레이어 변환으로 처리). 매 프레임 웹 페이지를 다시 배치하며 영상이
/// 뚝뚝 끊기던 문제를 없앤다.
final class ScaledVideoContainer: NSView {
    static let pageSize = CGSize(width: 1280, height: 720)

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        wantsLayer = true
        layer?.backgroundColor = NSColor.black.cgColor
        setBoundsSize(Self.pageSize)
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override func setFrameSize(_ newSize: NSSize) {
        let changed = newSize != frame.size
        super.setFrameSize(newSize)
        // 실제로 크기가 바뀔 때만 다시 맞춘다 (매번 지정하면 레이아웃이 끝없이 다시 돈다)
        if changed || bounds.size != Self.pageSize { setBoundsSize(Self.pageSize) }
    }

    override func layout() {
        super.layout()
        for subview in subviews where subview.frame != CGRect(origin: .zero, size: Self.pageSize) {
            subview.frame = CGRect(origin: .zero, size: Self.pageSize)
        }
    }
}

/// 영상 보기 자리. 나타나면 엔진 웹뷰를 이리로 옮기고, 사라지면 숨은 자리로 돌려보낸다.
struct VideoSurface: NSViewRepresentable {
    let web: WebPlayer

    func makeNSView(context: Context) -> NSView {
        let container = ScaledVideoContainer(frame: CGRect(origin: .zero, size: ScaledVideoContainer.pageSize))
        DispatchQueue.main.async { web.showVideo(in: container) }
        return container
    }

    func updateNSView(_ nsView: NSView, context: Context) {}

    static func dismantleNSView(_ nsView: NSView, coordinator: ()) {
        MainActor.assumeIsolated {
            if let webView = nsView.subviews.first as? WKWebView,
               let web = webView.navigationDelegate as? WebPlayer {
                web.hideVideo(from: nsView)
            }
        }
    }
}
