import AppKit
import SwiftUI
import YTMCore

/// 창 전체: #030303 바탕 위에 사이드바 · 본문 · (재생목록) 패널을 8pt 간격으로 띄우고, 아래에 재생 막대.
/// 소리를 내는 숨은 웹뷰는 바탕 뒤에 1×1로 붙어 있다.
///
/// 창이 좁을 때: 오른쪽 패널은 300~360pt로 줄어들고, 그래도 본문이 560pt보다 좁아지면 패널을 본문 옆이 아니라
/// 본문 위(오른쪽)에 띄운다. 예전엔 최소 크기(1040pt)에서 패널을 열면 본문이 390pt쯤으로 눌려
/// 검색창이 새로고침 버튼을 패널 밑으로 밀어내고, 선반 제목이 "…"로, "더보기"가 두 줄로 깨졌다.
struct ContentView: View {
    @Environment(AuthStore.self) private var auth
    @Environment(PlayerModel.self) private var player
    @State private var navigator = Navigator()
    @State private var ambient = Ambient()
    @State private var showLogin = false
    /// 사이드바·본문·패널이 놓이는 줄의 폭 (창 폭 − 바깥 여백)
    @State private var rowWidth: CGFloat = 1344
    @Namespace private var artNamespace
    @Environment(\.openURL) private var openURL
    @Environment(\.openWindow) private var openWindow
    @Environment(\.openSettings) private var openSettings
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    /// 쿠키를 읽기 전엔 nil. 로그인/로그아웃하면 값이 바뀌어 모든 페이지를 새로 받는다.
    private var sessionKey: String? {
        guard auth.didLoad else { return nil }
        return auth.credentials?.sapisid ?? "signed-out"
    }

    private var showsPlayer: Bool { player.current != nil || player.isBuffering }
    private var showsQueue: Bool { player.isQueueOpen && player.current != nil }

    /// 본문이 이보다 좁아지면 선반 머리·위 막대가 깨지기 시작한다
    static let minMainWidth: CGFloat = 560

    /// 오른쪽 패널 폭과, 본문 위에 띄울지
    private var panelLayout: (width: CGFloat, overlays: Bool) {
        let room = rowWidth - Theme.sidebarWidth - Theme.gutter * 2      // 본문 + 패널
        let width = min(360, max(300, room - Self.minMainWidth))
        return (width, room - width < Self.minMainWidth)
    }

    private func queuePanel(width: CGFloat) -> some View {
        QueuePanel(artNamespace: artNamespace, onClose: closePanel)
            .frame(width: width)
            .transition(reduceMotion
                ? .opacity
                : .asymmetric(insertion: .move(edge: .trailing).combined(with: .opacity),
                              removal: .move(edge: .trailing).combined(with: .opacity)))
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: Theme.gutter) {
                Sidebar { showLogin = true }
                    .layoutPriority(1)
                main
                    .overlay(alignment: .trailing) {
                        // 좁은 창: 본문을 누르지 않고 그 위에 띄운다
                        if showsQueue && panelLayout.overlays {
                            queuePanel(width: 340)
                                .shadow(color: .black.opacity(0.55), radius: 28, x: -10)
                        }
                    }
                if showsQueue && !panelLayout.overlays {
                    queuePanel(width: panelLayout.width)
                }
            }
            .background(GeometryReader { proxy in
                Color.clear
                    .onAppear { rowWidth = proxy.size.width }
                    .onChange(of: proxy.size.width) { _, width in rowWidth = width }
            })
            if showsPlayer {
                PlayerBar(artNamespace: artNamespace, onTogglePanel: togglePanel, onToggleVideo: toggleVideo)
                    .transition(reduceMotion ? .opacity : .move(edge: .bottom).combined(with: .opacity))
            }
        }
        .padding(Theme.gutter)
        .background {
            ZStack {
                Theme.ground
                // 소리 엔진 (보이지 않음)
                PlayerEngineHost(web: player.web)
                    .frame(width: 2, height: 2)
                    .opacity(0)
                    .allowsHitTesting(false)
            }
        }
        .ignoresSafeArea()
        .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.5, dampingFraction: 0.86), value: showsPlayer)
        .environment(navigator)
        .environment(ambient)
        .environment(\.itemAction, ItemAction(open: { item in open(item) }, play: { item in play(item) }))
        .preferredColorScheme(.dark)
        .tint(.white)
        .sheet(isPresented: $showLogin) { LoginSheet() }
        .task { await auth.refresh() }
        .onAppear {
            MainWindowOpener.open = { openWindow(id: "main") }
            MainWindowOpener.signIn = { showLogin = true }
            AppLinks.player = player
            MenuState.shared.follow(player)
            AppLinks.auth = auth
            AppLinks.openSettingsAction = { openSettings() }
            AppLinks.togglePanel = { tab in togglePanel(tab) }
            AppLinks.toggleVideo = { toggleVideo() }
            openTestWindowIfRequested()
            resizeTestWindowIfRequested()
            dumpUIIfRequested()
            if MainWindowOpener.wantsSignIn {
                MainWindowOpener.wantsSignIn = false
                showLogin = true
            }
            // SwiftUI는 App.init을 여러 번 부를 수 있어서, 실제로 쓰이는 플레이어는 여기서 넘긴다.
            FocusWindowController.shared.player = player
            IslandController.shared.install(player: player)
        }
        .onChange(of: sessionKey, initial: true) { _, key in
            guard key != nil else { return }
            navigator.use(credentials: auth.credentials)
            player.use(credentials: auth.credentials)
            runTestPlaybackIfRequested()
        }
        .overlay(alignment: .bottom) {
            if let error = player.errorText {
                Text(error)
                    .font(.system(size: 13, weight: .medium))
                    .padding(.horizontal, 16)
                    .padding(.vertical, 10)
                    .background(Capsule().fill(Color(white: 0.16)))
                    .padding(.bottom, showsPlayer ? 100 : 24)
                    .transition(.move(edge: .bottom).combined(with: .opacity))
                    .task(id: error) {
                        try? await Task.sleep(for: .seconds(4))
                        player.clearError()
                    }
            }
        }
        .animation(.spring(response: 0.4, dampingFraction: 0.85), value: player.errorText)
    }

    @ViewBuilder
    private var main: some View {
        Group {
            if sessionKey != nil, navigator.epoch > 0 {
                let endpoint = navigator.current
                BrowseScreen(
                    model: navigator.model(for: endpoint),
                    fallbackTitle: navigator.titleHints[endpoint] ?? navigator.section.title,
                    isHome: endpoint == .home,
                    listSkeleton: endpoint == .history,
                    isSignedIn: auth.isSignedIn,
                    canGoBack: navigator.canGoBack,
                    onBack: { withAnimation(pageAnimation) { navigator.back() } },
                    onMore: { more, title in openMore(more, title: title) },
                    onSignIn: { showLogin = true }
                )
                .id("\(navigator.epoch)|\(navigator.section.rawValue)|\(endpoint.browseId)|\(endpoint.params ?? "")|\(endpoint.query ?? "")")
                .transition(pageTransition)
            } else {
                Color.clear
            }
        }
        // 영상 무대가 열리면 뒤 페이지는 흐려지며 물러난다
        .blur(radius: player.isVideoOpen && !reduceMotion ? 16 : 0)
        .scaleEffect(player.isVideoOpen && !reduceMotion ? 0.94 : 1)
        .opacity(player.isVideoOpen ? 0.5 : 1)
        .frame(minWidth: 0, maxWidth: .infinity, minHeight: 0, maxHeight: .infinity)
        .background(Theme.panel)
        // 영상 보기는 본문 패널을 덮는다 (페이지는 그대로 남아 있어 닫으면 보던 곳으로 돌아온다)
        .overlay {
            if player.isVideoOpen && player.current != nil {
                VideoStage(onClose: toggleVideo)
                    .transition(reduceMotion ? .opacity : .videoStage)
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: Theme.panelRadius))
    }

    // MARK: Motion

    private var pageAnimation: Animation {
        reduceMotion ? .linear(duration: 0.15) : .spring(response: 0.42, dampingFraction: 0.88)
    }

    /// 들어가면 오른쪽에서, 뒤로 가면 왼쪽에서, 섹션을 바꾸면 제자리에서 살짝 커지며.
    private var pageTransition: AnyTransition {
        if reduceMotion { return .opacity }
        switch navigator.motion {
        case .forward:
            return .asymmetric(insertion: .offset(x: 80).combined(with: .opacity),
                               removal: .offset(x: -40).combined(with: .opacity))
        case .back:
            return .asymmetric(insertion: .offset(x: -80).combined(with: .opacity),
                               removal: .offset(x: 40).combined(with: .opacity))
        case .section:
            return .asymmetric(insertion: .scale(scale: 0.985, anchor: .top).combined(with: .opacity),
                               removal: .opacity)
        }
    }

    private var panelAnimation: Animation {
        reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.58, dampingFraction: 0.84)
    }

    /// 같은 탭 버튼을 다시 누르면 닫고, 다른 탭이면 그 탭으로 (닫혀 있으면 열면서).
    private func togglePanel(_ tab: PanelTab) {
        if player.isQueueOpen && player.panelTab == tab {
            closePanel()
            return
        }
        let wasOpen = player.isQueueOpen
        withAnimation(wasOpen ? .spring(response: 0.42, dampingFraction: 0.86) : panelAnimation) {
            player.panelTab = tab
            player.isQueueOpen = true
        }
        if tab == .lyrics { player.loadLyricsIfNeeded() }
    }

    private func closePanel() {
        withAnimation(panelAnimation) { player.isQueueOpen = false }
    }

    private func toggleVideo() {
        let opening = !player.isVideoOpen
        // 열 때는 천천히 퍼지고, 닫을 때는 빠르게 오므라든다
        let animation: Animation = reduceMotion
            ? .easeOut(duration: 0.2)
            : (opening ? .spring(response: 0.75, dampingFraction: 0.9) : .spring(response: 0.45, dampingFraction: 0.95))
        withAnimation(animation) {
            player.setVideoOpen(opening)
        }
    }

    // MARK: Actions

    /// 시험용 (화면을 건드리지 않고 소리 처리기를 확인할 때):
    /// YTM_TEST_PLAY=videoId[@초] 또는 search:검색어[@초] — 앱이 켜지면 그 곡(검색이면 첫 노래)을 튼다
    /// YTM_TEST_SLEEP=end|분 — 이어서 잠자기 타이머를 건다
    private func runTestPlaybackIfRequested() {
        let environment = ProcessInfo.processInfo.environment
        guard auth.isSignedIn, let spec = environment["YTM_TEST_PLAY"], !spec.isEmpty, !Self.didRunTestPlayback else { return }
        Self.didRunTestPlayback = true
        let parts = spec.split(separator: "@", maxSplits: 1).map(String.init)
        let startAt = parts.count > 1 ? Double(parts[1]) : nil
        let credentials = auth.credentials
        Task {
            var videoId: String? = parts[0]
            if parts[0].hasPrefix("search:") {
                let page = try? await InnerTubeClient(credentials: credentials).search(String(parts[0].dropFirst(7)))
                videoId = page?.shelves.flatMap(\.items).first { $0.kind == .song && $0.play?.videoId != nil }?.play?.videoId
            }
            guard let videoId else { return }
            await player.play(PlayTarget(videoId: videoId))
            if let startAt {
                try? await Task.sleep(for: .seconds(4))
                player.seek(to: startAt)
            }
            switch environment["YTM_TEST_SLEEP"] {
            case "end"?: player.setSleepAtTrackEnd()
            case let minutes? where Int(minutes) != nil: player.setSleepTimer(minutes: Int(minutes)!)
            default: break
            }
        }
    }

    private static var didRunTestPlayback = false

    /// 시험용: YTM_TEST_OPEN=settings:탭(general·sound·lyrics·focus) | shortcuts | menubar | queue | lyrics — 켜지면 그 창·패널을 연다
    private func openTestWindowIfRequested() {
        guard let spec = ProcessInfo.processInfo.environment["YTM_TEST_OPEN"], !Self.didOpenTestWindow else { return }
        Self.didOpenTestWindow = true
        Task {
            try? await Task.sleep(for: .seconds(2))
            if spec == "shortcuts" {
                openWindow(id: "shortcuts")
            } else if spec == "queue" || spec == "lyrics" {
                togglePanel(PanelTab(rawValue: spec) ?? .queue)
            } else if spec == "menubar" {
                // 메뉴 막대 아이콘을 누른 것처럼 (그 아이콘은 이 앱의 NSStatusBarWindow 안 버튼이다)
                let button = NSApp.windows
                    .filter { String(describing: type(of: $0)).contains("StatusBar") }
                    .compactMap { $0.contentView?.firstDescendant(of: NSStatusBarButton.self) }
                    .first
                button?.performClick(nil)
            } else if spec.hasPrefix("settings") {
                let tab = spec.split(separator: ":").dropFirst().first.flatMap { SettingsTab(rawValue: String($0)) }
                AppLinks.openSettings(tab: tab ?? .general)
            }
        }
    }

    private static var didOpenTestWindow = false

    /// 시험용: YTM_TEST_WINDOW=가로x세로 — 켜지면 본 창의 내용 크기를 그만큼으로 (최소 크기보다 작으면 macOS가 최소로 맞춘다)
    private func resizeTestWindowIfRequested() {
        guard let spec = ProcessInfo.processInfo.environment["YTM_TEST_WINDOW"], !Self.didResizeTestWindow else { return }
        let parts = spec.split(separator: "x").compactMap { Double($0) }
        guard parts.count == 2 else { return }
        Self.didResizeTestWindow = true
        Task {
            try? await Task.sleep(for: .seconds(1))
            let window = NSApp.windows.first { $0.identifier?.rawValue.hasPrefix("main") == true }
            window?.setContentSize(NSSize(width: parts[0], height: parts[1]))
        }
    }

    private static var didResizeTestWindow = false

    /// 시험용: YTM_UI_DUMP=파일 — 곡이 시작되고 3초 뒤, 앱의 창 목록(메뉴 막대 아이콘 창 포함)과
    /// 제어 메뉴 항목(제목·켜짐·단축키)을 파일에 적는다. 화면을 건드리지 않고 메뉴가 곡 상태를 따라가는지 본다.
    private func dumpUIIfRequested() {
        guard let path = ProcessInfo.processInfo.environment["YTM_UI_DUMP"], !path.isEmpty, !Self.didDumpUI else { return }
        Self.didDumpUI = true
        Task {
            for _ in 0..<60 where player.current == nil { try? await Task.sleep(for: .seconds(1)) }
            try? await Task.sleep(for: .seconds(3))
            let menu = MenuState.shared
            var lines = ["# 곡: \(player.current?.title ?? "-") hasNext=\(player.hasNext) playing=\(player.isPlaying)",
                         "# 메뉴 상태: hasTrack=\(menu.hasTrack) playing=\(menu.isPlaying) hasNext=\(menu.hasNext)", "# 창"]
            for window in NSApp.windows {
                lines.append("\(type(of: window)) title=\"\(window.title)\" visible=\(window.isVisible) level=\(window.level.rawValue) frame=\(window.frame)")
            }
            func walk(_ menu: NSMenu, depth: Int) {
                for item in menu.items {
                    let key = item.keyEquivalent.isEmpty ? "" : " key=\(item.keyEquivalentModifierMask.rawValue):\(item.keyEquivalent.unicodeScalars.map { String($0.value, radix: 16) }.joined())"
                    lines.append(String(repeating: "  ", count: depth) + (item.isSeparatorItem ? "—" : "\(item.title) enabled=\(item.isEnabled)\(key)"))
                    if let submenu = item.submenu, depth < 2 { walk(submenu, depth: depth + 1) }
                }
            }
            if let main = NSApp.mainMenu {
                for top in main.items where ["제어", "보기", "도움말"].contains(top.title) {
                    lines.append("# 메뉴 \(top.title)")
                    if let submenu = top.submenu {
                        // 실제로 열 때처럼: SwiftUI는 메뉴가 열리기 직전에 항목을 채운다
                        submenu.delegate?.menuNeedsUpdate?(submenu)
                        submenu.delegate?.menuWillOpen?(submenu)
                        submenu.update()
                        walk(submenu, depth: 1)
                        submenu.delegate?.menuDidClose?(submenu)
                    }
                }
            }
            // Dock 아이콘 오른쪽 클릭 메뉴 (macOS가 여는 것과 같은 메서드로 만든다)
            if let dock = NSApp.delegate?.applicationDockMenu?(NSApp) {
                lines.append("# Dock 메뉴")
                walk(dock, depth: 1)
            }
            try? lines.joined(separator: "\n").write(toFile: path, atomically: true, encoding: .utf8)
        }
    }

    private static var didDumpUI = false

    /// "더보기"·만든 사람 링크: 앱이 그릴 수 있는 페이지면 밀어 넣고, 아니면 웹에서 연다.
    private func openMore(_ endpoint: BrowseEndpoint, title: String) {
        if endpoint.isInAppPage {
            withAnimation(pageAnimation) { navigator.push(endpoint, title: title) }
        } else if let url = URL(string: "https://music.youtube.com/browse/\(endpoint.browseId)") {
            openURL(url)
        }
    }

    /// 카드·곡을 눌렀을 때: 곡·영상은 어디를 눌러도 재생, 앨범·재생목록·믹스·아티스트는 페이지를 연다
    /// (재생은 카드의 재생 버튼이나 페이지의 재생 버튼으로). 앱이 못 그리는 페이지는 웹으로.
    private func open(_ item: MediaItem) {
        if item.playsOnClick {
            play(item)
        } else if item.endpoint == nil, item.kind == .playlist || item.kind == .album,
                  let playlistId = item.play?.playlistId ?? item.playlistId {
            // 페이지 주소 없이 재생 목록 id만 있는 믹스·앨범 카드도 목록 페이지로 연다
            let endpoint = BrowseEndpoint(browseId: "VL" + playlistId)
            withAnimation(pageAnimation) { navigator.push(endpoint, title: item.title) }
        } else if let endpoint = item.endpoint {
            withAnimation(pageAnimation) { navigator.push(endpoint, title: item.title) }
        } else if item.play != nil {
            play(item)
        } else if let url = item.webURL {
            openURL(url)
        }
    }

    private func play(_ item: MediaItem) {
        guard let target = item.play else { return }
        Task { await player.play(target) }
    }
}

/// 제목 막대가 없는 창을 끌어 옮길 수 있게 하는 빈 영역.
struct WindowDragArea: NSViewRepresentable {
    final class DragView: NSView {
        override var mouseDownCanMoveWindow: Bool { true }
    }

    func makeNSView(context: Context) -> NSView { DragView() }
    func updateNSView(_ nsView: NSView, context: Context) {}
}

private extension NSView {
    /// 시험용: 하위 뷰 가운데 처음 나오는 T
    func firstDescendant<T: NSView>(of type: T.Type) -> T? {
        if let match = self as? T { return match }
        for child in subviews {
            if let match = child.firstDescendant(of: type) { return match }
        }
        return nil
    }
}
