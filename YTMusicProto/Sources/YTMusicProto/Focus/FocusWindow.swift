import AppKit
import SwiftUI
import YTMCore

/// 집중 모드 창 (하나만 연다). 재생 막대 버튼, 보기 메뉴(⌥⌘F), 노치 플레이어에서 연다.
/// 소리는 그대로 메인 창의 숨은 웹 플레이어가 내고, 이 창은 같은 PlayerModel을 보여 주기만 한다.
@MainActor
@Observable
final class FocusWindowController: NSObject, NSWindowDelegate {
    static let shared = FocusWindowController()

    private(set) var isOpen = false
    private(set) var isFullScreen = false
    @ObservationIgnored weak var player: PlayerModel?
    @ObservationIgnored private var window: NSWindow?

    private static let frameName = "FocusWindow"

    /// 집중 모드 창이 지금 키 창인지 (제어 메뉴의 가사·재생목록이 이 창에 걸리게)
    var isKeyWindow: Bool { window?.isKeyWindow ?? false }

    /// 제어 메뉴에서 집중 모드의 재생목록을 열고 닫으라는 알림
    static let toggleQueueNotification = Notification.Name("FocusToggleQueue")

    func toggle() {
        if isOpen { close() } else { show() }
    }

    func show() {
        guard let player else { return }
        if let window {
            window.makeKeyAndOrderFront(nil)
            NSApp.activate()
            return
        }
        let window = NSWindow(contentRect: CGRect(x: 0, y: 0, width: 980, height: 800),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                              backing: .buffered, defer: false)
        window.title = "집중 모드"
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.isReleasedWhenClosed = false
        window.backgroundColor = .black
        window.appearance = NSAppearance(named: .darkAqua)
        window.collectionBehavior = [.fullScreenPrimary]
        window.minSize = CGSize(width: 560, height: 620)
        let hosting = NSHostingView(rootView: FocusView().environment(player))
        // 화면 내용의 이상적인 크기에 창을 맞추지 않는다 (창 크기는 사용자가 정한다)
        hosting.sizingOptions = []
        window.contentView = hosting
        window.setContentSize(CGSize(width: 980, height: 800))
        window.delegate = self
        if !window.setFrameUsingName(Self.frameName) { window.center() }
        window.setFrameAutosaveName(Self.frameName)
        self.window = window
        isOpen = true
        window.makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    func close() {
        window?.close()
    }

    func toggleFullScreen() {
        window?.toggleFullScreen(nil)
    }

    // MARK: NSWindowDelegate

    func windowWillClose(_ notification: Notification) {
        // 화면을 내려서 가사 따라가기 같은 작업도 같이 멈춘다.
        window?.contentView = nil
        window = nil
        isOpen = false
        isFullScreen = false
    }

    func windowWillEnterFullScreen(_ notification: Notification) {
        isFullScreen = true
    }

    func windowWillExitFullScreen(_ notification: Notification) {
        isFullScreen = false
    }
}

/// 집중 모드 화면: 가운데 큰 아트(영상은 16:9 썸네일, 노래는 1:1 앨범 사진), 그 아래 제목과 컨트롤.
/// 가사를 켜면 컨트롤 아래에 가사 세 줄(가운데가 지금 줄)이 붙고 아트가 그만큼 줄어든다.
/// 재생목록을 켜면 오른쪽에서 목록이 밀려 들어오고 무대가 왼쪽으로 자리를 내준다.
/// 전체화면에서는 포인터가 멈춰 있으면(기본 2.5초, 설정에서 바꿈) 위쪽 막대와 포인터가 사라진다.
struct FocusView: View {
    @Environment(PlayerModel.self) private var player
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    @AppStorage(AppSettings.focusShowsLyrics) private var showsLyrics = false
    @State private var showsQueue = false
    @State private var tint = ArtTint()
    @State private var appeared = false
    @State private var chromeVisible = true
    @State private var idleTask: Task<Void, Never>?

    private var controller: FocusWindowController { FocusWindowController.shared }
    private static let queueWidth: CGFloat = 360

    var body: some View {
        GeometryReader { proxy in
            // 창이 넓으면 재생목록이 무대를 옆으로 밀고, 좁으면(컨트롤 줄이 들어갈 자리가 없으면) 무대 위에 떠서 덮는다.
            let pushes = proxy.size.width >= Self.queueWidth + 12 + 540
            HStack(spacing: 0) {
                stage(size: CGSize(width: proxy.size.width - (showsQueue && pushes ? Self.queueWidth + 12 : 0),
                                   height: proxy.size.height))
                if showsQueue && pushes {
                    queuePanel
                }
            }
            .overlay(alignment: .trailing) {
                if showsQueue && !pushes {
                    queuePanel
                        .shadow(color: .black.opacity(0.5), radius: 30)
                }
            }
        }
        // 설정 창에서 가사를 켜고 꺼도(애니메이션 없이 값만 바뀜) 무대가 부드럽게 자리를 바꾸게
        .animation(toggleAnimation, value: showsLyrics)
        .background { backdrop }
        .ignoresSafeArea()
        .preferredColorScheme(.dark)
        .tint(.white)
        .background { shortcuts }
        .onReceive(NotificationCenter.default.publisher(for: FocusWindowController.toggleQueueNotification)) { _ in toggleQueue() }
        .onContinuousHover { phase in
            switch phase {
            case .active: wake()
            case .ended: rest()
            }
        }
        .onAppear {
            tint.update(player.current?.thumbnailURL)
            withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.7, dampingFraction: 0.86)) { appeared = true }
        }
        .onChange(of: player.current?.videoId) { _, _ in tint.update(player.current?.thumbnailURL) }
        .onChange(of: controller.isFullScreen) { _, _ in wake() }
        .onDisappear { idleTask?.cancel() }
    }

    private var queuePanel: some View {
        FocusQueue(onClose: toggleQueue)
            .frame(width: Self.queueWidth)
            .padding(.top, controller.isFullScreen ? 12 : 40)
            .padding(.bottom, 12)
            .padding(.trailing, 12)
            .transition(reduceMotion ? .opacity : .move(edge: .trailing).combined(with: .opacity))
    }

    // MARK: Stage

    /// 아트 크기는 남는 높이와 폭으로 정한다. 가사·재생목록을 켜고 끄면 이 값이 바뀌며 스프링으로 줄었다 늘어난다.
    private func stage(size: CGSize) -> some View {
        let aspect = max(player.displayArt.aspect, 0.5)
        let fixed = Layout.topBar + Layout.artGap + Layout.titleBlock + Layout.controls + Layout.bottomMargin
            + (showsLyrics ? Layout.lyricsBlock : 0)
        let maxArt: CGFloat = controller.isFullScreen ? 760 : 620
        let byHeight = size.height - fixed
        let byWidth = (size.width - 96) / aspect
        let artHeight = max(min(byHeight, byWidth, maxArt / max(aspect, 1)), 140)
        let controlWidth = min(max(size.width - 96, 320), 640)

        return VStack(spacing: 0) {
            topBar
                .frame(height: Layout.topBar)
            Spacer(minLength: 0)
            art(height: artHeight, aspect: aspect)
            Color.clear.frame(height: Layout.artGap)
            titleBlock
                .frame(width: controlWidth, height: Layout.titleBlock, alignment: .top)
            controls(width: controlWidth)
                .frame(height: Layout.controls, alignment: .top)
            if showsLyrics {
                FocusLyrics()
                    .frame(width: min(size.width - 64, 900))
                    .padding(.top, Layout.lyricsBlock - FocusLyrics.height)
                    .transition(reduceMotion ? .opacity : .move(edge: .bottom).combined(with: .opacity))
            }
            Spacer(minLength: 0)
            Color.clear.frame(height: Layout.bottomMargin)
        }
        .frame(width: size.width, height: size.height)
    }

    private enum Layout {
        static let topBar: CGFloat = 52
        static let artGap: CGFloat = 30
        static let titleBlock: CGFloat = 66
        static let controls: CGFloat = 104
        static let lyricsBlock: CGFloat = 12 + FocusLyrics.height
        static let bottomMargin: CGFloat = 28
    }

    // MARK: Top bar

    private var topBar: some View {
        HStack(spacing: 12) {
            if controller.isFullScreen {
                CircleIconButton(systemImage: "chevron.down", label: "집중 모드 닫기", size: 32, filled: true) {
                    controller.close()
                }
            } else {
                // 신호등 버튼 자리
                Color.clear.frame(width: 64, height: 1)
            }
            Spacer()
            VolumeControl()
        }
        .padding(.horizontal, 20)
        .padding(.top, controller.isFullScreen ? 12 : 4)
        .background(WindowDragArea())
        .opacity(chromeVisible && appeared ? 1 : 0)
        .animation(.easeInOut(duration: 0.35), value: chromeVisible)
    }

    // MARK: Art

    private func art(height: CGFloat, aspect: Double) -> some View {
        ZStack {
            RemoteImage(url: resized(player.displayArt.url, to: 1200), pointSize: 640)
                .id(player.displayArt.url)
                .transition(.opacity.animation(.easeInOut(duration: 0.5)))
        }
        .frame(width: height * aspect, height: height)
        .clipShape(RoundedRectangle(cornerRadius: 14))
        .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(Color.white.opacity(0.08), lineWidth: 1))
        // 아트 색으로 번지는 빛과 바닥 그림자
        .shadow(color: tint.color.opacity(0.55), radius: 60, y: 24)
        .shadow(color: .black.opacity(0.45), radius: 24, y: 14)
        // 일시정지하면 살짝 물러난다
        .scaleEffect(player.isPlaying || player.isBuffering ? 1 : 0.94)
        .scaleEffect(appeared || reduceMotion ? 1 : 0.9)
        .opacity(appeared ? 1 : 0)
        .blur(radius: appeared || reduceMotion ? 0 : 16)
        .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.55, dampingFraction: 0.8), value: aspect)
        .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.5, dampingFraction: 0.72), value: player.isPlaying)
        .onTapGesture { player.togglePlayPause() }
        .accessibilityLabel("앨범 아트")
        .accessibilityHint("눌러서 재생 또는 일시정지")
    }

    // MARK: Title

    @ViewBuilder
    private var titleBlock: some View {
        if let track = player.current {
            VStack(spacing: 6) {
                Text(track.title)
                    .font(.system(size: 28, weight: .bold))
                    .tracking(-0.5)
                    .foregroundStyle(Theme.textPrimary)
                    .lineLimit(1)
                Text([track.artist, track.album].compactMap { $0 }.joined(separator: " • "))
                    .font(.system(size: 16, weight: .medium))
                    .foregroundStyle(Theme.textSecondary)
                    .lineLimit(1)
            }
            .id(track.id)
            .transition(reduceMotion ? .opacity : .push(from: .bottom))
            .animation(.spring(response: 0.5, dampingFraction: 0.86), value: track.id)
            .opacity(appeared ? 1 : 0)
            .offset(y: appeared || reduceMotion ? 0 : 14)
            .help("\(track.title)\n\(track.artist)")
        }
    }

    // MARK: Controls

    private func controls(width: CGFloat) -> some View {
        VStack(spacing: 14) {
            FocusProgress()
                .frame(width: width)
            HStack(spacing: 22) {
                PanelToggleButton(systemImage: "quote.bubble", label: "가사 (⌥⌘L)", isActive: showsLyrics,
                                  size: 40, iconSize: 17, action: toggleLyrics)
                    .keyboardShortcut("l", modifiers: [.command, .option])
                RepeatButton(mode: player.repeatMode, size: 40, iconSize: 18) {
                    withAnimation(.spring(response: 0.35, dampingFraction: 0.7)) { player.cycleRepeat() }
                }
                TransportButton(systemImage: "backward.end.fill", label: "이전 곡 (⌘←)", size: 44, iconSize: 24) {
                    player.previous()
                }
                .keyboardShortcut(.leftArrow, modifiers: .command)
                playButton
                TransportButton(systemImage: "forward.end.fill", label: "다음 곡 (⌘→)", size: 44, iconSize: 24) {
                    player.next()
                }
                .keyboardShortcut(.rightArrow, modifiers: .command)
                .disabled(!player.hasNext)
                PanelToggleButton(systemImage: controller.isFullScreen
                                    ? "arrow.down.right.and.arrow.up.left"
                                    : "arrow.up.left.and.arrow.down.right",
                                  label: controller.isFullScreen ? "전체화면 끝내기 (F)" : "전체화면 (F)",
                                  isActive: false, size: 40, iconSize: 16) { controller.toggleFullScreen() }
                    .keyboardShortcut("f", modifiers: [])
                PanelToggleButton(systemImage: "list.bullet", label: "재생목록 (⌥⌘U)", isActive: showsQueue,
                                  size: 40, iconSize: 17, action: toggleQueue)
                    .keyboardShortcut("u", modifiers: [.command, .option])
            }
        }
        .opacity(appeared ? 1 : 0)
        .offset(y: appeared || reduceMotion ? 0 : 20)
    }

    private var playButton: some View {
        Button { player.togglePlayPause() } label: {
            ZStack {
                Circle().fill(Color.white)
                if player.isBuffering && !player.isPlaying {
                    ProgressView().controlSize(.regular).tint(.black)
                } else {
                    Image(systemName: player.isPlaying ? "pause.fill" : "play.fill")
                        .font(.system(size: 24, weight: .bold))
                        .foregroundStyle(.black)
                        .offset(x: player.isPlaying ? 0 : 2)
                        .contentTransition(.symbolEffect(.replace.downUp))
                }
            }
            .frame(width: 64, height: 64)
            .shadow(color: tint.color.opacity(0.5), radius: 18, y: 6)
            .contentShape(Circle())
        }
        .buttonStyle(PressableStyle(scale: 0.9))
        .focusRing(Circle())
        .help(player.isPlaying ? "일시정지 (Space)" : "재생 (Space)")
        .accessibilityLabel(player.isPlaying ? "일시정지" : "재생")
        .disabled(player.current == nil)
    }

    // MARK: Backdrop

    /// 아트를 크게 흐린 바탕 + 아트 색 빛 + 아래로 갈수록 어두워지는 막 (글자가 묻히지 않게)
    private var backdrop: some View {
        ZStack {
            Color.black
            WashImage(url: player.displayArt.url)
                .scaleEffect(1.25)
                .opacity(0.6)
                .animation(.easeInOut(duration: 0.8), value: player.displayArt.url)
            Aurora(base: tint.color, isAnimating: player.isPlaying)
                .opacity(0.28)
            LinearGradient(colors: [.black.opacity(0.35), .black.opacity(0.55), .black.opacity(0.8)],
                           startPoint: .top, endPoint: .bottom)
        }
        .opacity(appeared ? 1 : 0)
        .ignoresSafeArea()
        .allowsHitTesting(false)
    }

    // MARK: Shortcuts

    /// 눈에 안 보이는 단축키: Esc는 전체화면이면 빠져나오고, 아니면 집중 모드를 닫는다.
    private var shortcuts: some View {
        Button("") {
            if controller.isFullScreen { controller.toggleFullScreen() } else { controller.close() }
        }
        .keyboardShortcut(.escape, modifiers: [])
        .opacity(0)
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    // MARK: Actions

    private var toggleAnimation: Animation {
        reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.55, dampingFraction: 0.86)
    }

    private func toggleLyrics() {
        withAnimation(toggleAnimation) { showsLyrics.toggle() }
        if showsLyrics { player.loadLyricsIfNeeded() }
    }

    private func toggleQueue() {
        withAnimation(toggleAnimation) { showsQueue.toggle() }
    }

    /// 포인터가 창 밖으로 나가면 숨기기를 멈춘다 (다른 모니터에서 쓰는 포인터까지 숨기지 않게).
    private func rest() {
        idleTask?.cancel()
        idleTask = nil
        if !chromeVisible { chromeVisible = true }
    }

    /// 포인터가 움직이면 위쪽 막대를 다시 보이고, 전체화면이면 설정한 시간 뒤 다시 숨긴다 (0이면 숨기지 않음).
    private func wake() {
        if !chromeVisible { chromeVisible = true }
        idleTask?.cancel()
        let delay = AppSettings.autoHideDelay
        guard controller.isFullScreen, delay > 0 else { return }
        idleTask = Task {
            try? await Task.sleep(for: .seconds(delay))
            guard !Task.isCancelled, controller.isFullScreen else { return }
            chromeVisible = false
            NSCursor.setHiddenUntilMouseMoves(true)
        }
    }
}

/// 진행 막대 (재생 시각을 읽는 건 이 작은 뷰뿐이라, 시간이 흘러도 이것만 다시 그린다)
private struct FocusProgress: View {
    @Environment(PlayerModel.self) private var player
    @State private var scrubPreview: Double?

    var body: some View {
        let duration = max(player.duration, 0)
        let fraction = duration > 0 ? player.currentTime / duration : 0
        let shownTime = scrubPreview.map { $0 * duration } ?? player.currentTime
        HStack(spacing: 12) {
            Text(PlayerModel.clock(shownTime))
                .frame(width: 48, alignment: .trailing)
            ScrubBar(value: fraction, isEnabled: duration > 0,
                     onPreview: { scrubPreview = $0 },
                     onCommit: { player.seek(to: $0 * duration) })
            Text(PlayerModel.clock(duration))
                .frame(width: 48, alignment: .leading)
        }
        .font(.system(size: 12, weight: .medium).monospacedDigit())
        .foregroundStyle(Theme.textSecondary)
    }
}

/// 볼륨 아이콘 + 막대
private struct VolumeControl: View {
    @Environment(PlayerModel.self) private var player

    var body: some View {
        @Bindable var player = player
        HStack(spacing: 8) {
            Image(systemName: symbol)
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(Theme.textSecondary)
                .frame(width: 20)
                .contentTransition(.symbolEffect(.replace))
            ScrubBar(value: player.volume, activeColor: .white,
                     onPreview: { value in if let value { player.volume = value } },
                     onCommit: { player.volume = $0 })
                .frame(width: 110)
                .accessibilityLabel("볼륨")
        }
    }

    private var symbol: String {
        switch player.volume {
        case ..<0.01: "speaker.slash.fill"
        case ..<0.34: "speaker.wave.1.fill"
        case ..<0.67: "speaker.wave.2.fill"
        default: "speaker.wave.3.fill"
        }
    }
}

/// 집중 모드 오른쪽 재생목록 (메인 창 패널과 따로 열고 닫는다)
private struct FocusQueue: View {
    let onClose: () -> Void

    @Environment(PlayerModel.self) private var player
    @Namespace private var rowNamespace

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(alignment: .top) {
                VStack(alignment: .leading, spacing: 3) {
                    Text("다음 트랙")
                        .font(.system(size: 18, weight: .bold))
                        .foregroundStyle(Theme.textPrimary)
                    if let title = player.queueTitle, !title.isEmpty {
                        Text("재생 중 · \(title)")
                            .font(.system(size: 12, weight: .medium))
                            .foregroundStyle(Theme.textSecondary)
                            .lineLimit(1)
                    }
                }
                Spacer()
                CircleIconButton(systemImage: "xmark", label: "재생목록 닫기", size: 28, filled: true, action: onClose)
            }
            .padding(.horizontal, 18)
            .padding(.top, 16)
            .padding(.bottom, 10)

            ScrollViewReader { proxy in
                ScrollView(.vertical) {
                    LazyVStack(spacing: 2) {
                        ForEach(Array(player.queue.enumerated()), id: \.element.id) { index, track in
                            QueueRow(
                                track: track,
                                isCurrent: index == player.currentIndex,
                                isPlayed: index < (player.currentIndex ?? 0),
                                isPlaying: player.isPlaying,
                                highlightNamespace: rowNamespace
                            ) {
                                withAnimation(.spring(response: 0.4, dampingFraction: 0.85)) { player.start(at: index) }
                            }
                            .id(track.id)
                        }
                    }
                    .padding(.horizontal, 8)
                    .padding(.bottom, 12)
                    .animation(.spring(response: 0.45, dampingFraction: 0.86), value: player.currentIndex)
                }
                .scrollIndicators(.never)
                .onAppear { if let id = player.current?.id { proxy.scrollTo(id, anchor: .top) } }
                .onChange(of: player.currentIndex) { _, _ in
                    guard let id = player.current?.id else { return }
                    withAnimation(.spring(response: 0.5, dampingFraction: 0.9)) { proxy.scrollTo(id, anchor: .top) }
                }
            }
        }
        .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 16))
        .background(RoundedRectangle(cornerRadius: 16).fill(Color.black.opacity(0.25)))
        .overlay(RoundedRectangle(cornerRadius: 16).strokeBorder(Color.white.opacity(0.08), lineWidth: 1))
    }
}
