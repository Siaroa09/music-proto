import AppKit
import SwiftUI

/// 노치 크기. 노치가 있는 맥북이면 화면이 알려 주는 실제 값, 없으면 메뉴 막대 높이로 만든 가짜 노치.
struct NotchGeometry: Equatable {
    var width: CGFloat
    var height: CGFloat
    var hasNotch: Bool

    static let fallback = NotchGeometry(width: 190, height: 32, hasNotch: false)

    /// 노치가 있는 화면을 먼저 고르고, 없으면 메뉴 막대가 있는 화면(첫 번째)에 가짜 노치를 둔다.
    static func detect() -> (screen: NSScreen, geometry: NotchGeometry)? {
        if let screen = NSScreen.screens.first(where: { $0.safeAreaInsets.top > 0 }) {
            let left = screen.auxiliaryTopLeftArea?.width ?? 0
            let right = screen.auxiliaryTopRightArea?.width ?? 0
            let width = left > 0 && right > 0 ? screen.frame.width - left - right : 200
            return (screen, NotchGeometry(width: width, height: screen.safeAreaInsets.top, hasNotch: true))
        }
        guard let screen = NSScreen.screens.first else { return nil }
        let menuBar = screen.frame.maxY - screen.visibleFrame.maxY
        // 메뉴 막대를 자동으로 숨기는 화면은 0이 나온다: 그때는 보통 노치 높이로.
        let height = (20...44).contains(menuBar) ? menuBar : 32
        return (screen, NotchGeometry(width: 190, height: height, hasNotch: false))
    }
}

/// 노치 플레이어의 상태. 화면(IslandView)과 마우스 감시(IslandController)가 같이 본다.
@MainActor
@Observable
final class IslandModel {
    enum Phase: Equatable { case hidden, compact, peek, expanded }

    var geometry = NotchGeometry.fallback
    private(set) var hasTrack = false
    private(set) var isHovering = false
    private(set) var isPeeking = false
    @ObservationIgnored private var peekTask: Task<Void, Never>?

    /// 확인용: 포인터 없이 펼친 화면을 보려고 잠시 상태를 고정한다 (YTM_ISLAND_DEMO=1로 켤 때만)
    var forcedPhase: Phase?

    var phase: Phase {
        guard hasTrack else { return .hidden }
        if let forcedPhase { return forcedPhase }
        if isHovering { return .expanded }
        if isPeeking { return .peek }
        return .compact
    }

    /// 위쪽 오목한 귀(메뉴 막대로 녹아드는 곡선)의 반지름
    func flare(for phase: Phase) -> CGFloat {
        phase == .expanded ? 14 : 7
    }

    func bottomRadius(for phase: Phase) -> CGFloat {
        switch phase {
        case .hidden, .compact: geometry.height * 0.36
        case .peek: 18
        case .expanded: 28
        }
    }

    /// 모양 전체 크기 (귀 포함)
    func size(for phase: Phase) -> CGSize {
        let wing = geometry.height + 14
        let flare = flare(for: phase) * 2
        switch phase {
        case .hidden:
            return CGSize(width: geometry.width + flare, height: geometry.height)
        case .compact:
            return CGSize(width: geometry.width + wing * 2 + flare, height: geometry.height)
        case .peek:
            return CGSize(width: max(geometry.width + wing * 2 + 90, 380) + flare, height: geometry.height + 58)
        case .expanded:
            return CGSize(width: max(geometry.width + 250, 460) + flare, height: geometry.height + 154)
        }
    }

    func setHovering(_ hovering: Bool) {
        guard hovering != isHovering else { return }
        isHovering = hovering
        if hovering { isPeeking = false }
    }

    /// 곡이 바뀌면 3초 동안 제목을 살짝 펼쳐 보여 준다 (아이폰 다이나믹 아일랜드처럼).
    func trackChanged(to id: String?) {
        hasTrack = id != nil
        peekTask?.cancel()
        guard id != nil, !isHovering, AppSettings.showsIslandPeek else {
            isPeeking = false
            return
        }
        isPeeking = true
        peekTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(3.2))
            guard !Task.isCancelled else { return }
            self?.isPeeking = false
        }
    }
}

/// 노치 자리에 떠 있는 패널. 앱을 앞으로 가져오지 않고(non-activating), 모든 데스크톱·전체화면 위에 뜬다.
final class IslandPanel: NSPanel {
    init() {
        super.init(contentRect: CGRect(x: 0, y: 0, width: 10, height: 10),
                   styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isFloatingPanel = true
        level = NSWindow.Level(rawValue: NSWindow.Level.mainMenu.rawValue + 3)
        collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary, .ignoresCycle]
        backgroundColor = .clear
        isOpaque = false
        hasShadow = false
        isMovable = false
        hidesOnDeactivate = false
        ignoresMouseEvents = true
        animationBehavior = .none
        isReleasedWhenClosed = false
    }

    // 키 창이 되면 메인 창의 키보드 단축키를 빼앗는다: 버튼은 첫 클릭으로 바로 눌리게만 한다.
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

/// 비활성 창에서도 첫 클릭이 바로 버튼에 가게
final class IslandHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

/// 노치 플레이어를 띄우고, 마우스가 노치에 올라오면 펼치고 벗어나면 접는다.
/// 패널은 펼친 크기로 고정해 두고, 평소에는 마우스를 그대로 통과시킨다 (메뉴 막대·아래 창 클릭이 막히지 않게).
/// 포인터가 노치 모양 안에 들어올 때만 클릭을 받는다.
@MainActor
final class IslandController {
    static let shared = IslandController()

    let model = IslandModel()
    private weak var player: PlayerModel?
    private var panel: IslandPanel?
    private var monitors: [Any] = []
    private var timer: Timer?
    private var screenObserver: NSObjectProtocol?
    private var leftAt: Date?

    static let enabledKey = "islandEnabled"
    static var isEnabled: Bool { UserDefaults.standard.object(forKey: enabledKey) as? Bool ?? true }

    /// 패널 크기: 펼친 모양 + 그림자 여유
    private static let panelSize = CGSize(width: 680, height: 260)

    func install(player: PlayerModel) {
        self.player = player
        if Self.isEnabled { start() }
    }

    func setEnabled(_ enabled: Bool) {
        UserDefaults.standard.set(enabled, forKey: Self.enabledKey)
        if enabled { start() } else { stop() }
    }

    private func start() {
        guard panel == nil, let player else { return }
        let panel = IslandPanel()
        let root = IslandView(model: model,
                              onOpenFocus: { FocusWindowController.shared.show() },
                              onOpenApp: { Self.showMainWindow() })
            .environment(player)
        panel.contentView = IslandHostingView(rootView: root)
        self.panel = panel
        layout()
        panel.orderFrontRegardless()

        screenObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main
        ) { _ in
            MainActor.assumeIsolated { IslandController.shared.layout() }
        }
        // 마우스가 움직일 때 바로 확인 (다른 앱이 앞에 있을 때는 전역, 이 앱이 앞일 때는 로컬)
        if let global = NSEvent.addGlobalMonitorForEvents(matching: [.mouseMoved, .leftMouseDragged], handler: { _ in
            MainActor.assumeIsolated { IslandController.shared.checkPointer() }
        }) {
            monitors.append(global)
        }
        if let local = NSEvent.addLocalMonitorForEvents(matching: [.mouseMoved, .leftMouseDragged], handler: { event in
            MainActor.assumeIsolated { IslandController.shared.checkPointer() }
            return event
        }) {
            monitors.append(local)
        }
        // 메뉴 막대 위처럼 이벤트가 어느 쪽에도 안 오는 곳을 위한 느린 확인
        let timer = Timer(timeInterval: 0.15, repeats: true) { _ in
            MainActor.assumeIsolated { IslandController.shared.checkPointer() }
        }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer

        if ProcessInfo.processInfo.environment["YTM_ISLAND_DEMO"] == "1" { runDemo() }
    }

    /// 확인용 순서: 곡이 잡히면 살짝 펼침 6초 → 크게 펼침 40초 → 평소대로.
    private func runDemo() {
        Task { [model] in
            for _ in 0..<120 where !model.hasTrack { try? await Task.sleep(for: .milliseconds(500)) }
            model.forcedPhase = .peek
            try? await Task.sleep(for: .seconds(6))
            model.forcedPhase = .expanded
            try? await Task.sleep(for: .seconds(40))
            model.forcedPhase = nil
        }
    }

    private func stop() {
        monitors.forEach { NSEvent.removeMonitor($0) }
        monitors = []
        timer?.invalidate()
        timer = nil
        if let screenObserver { NotificationCenter.default.removeObserver(screenObserver) }
        screenObserver = nil
        model.setHovering(false)
        panel?.orderOut(nil)
        panel?.contentView = nil
        panel = nil
    }

    private func layout() {
        guard let panel, let found = NotchGeometry.detect() else { return }
        if model.geometry != found.geometry { model.geometry = found.geometry }
        let size = Self.panelSize
        let frame = CGRect(x: found.screen.frame.midX - size.width / 2, y: found.screen.frame.maxY - size.height,
                           width: size.width, height: size.height)
        if panel.frame != frame { panel.setFrame(frame, display: true) }
    }

    /// 포인터가 지금 모양(조금 넉넉하게) 안에 있으면 펼친다. 벗어나면 0.25초 뒤에 접는다.
    private func checkPointer() {
        guard let panel else { return }
        let phase = model.phase
        guard phase != .hidden else {
            leftAt = nil
            model.setHovering(false)
            if !panel.ignoresMouseEvents { panel.ignoresMouseEvents = true }
            return
        }
        let size = model.size(for: phase)
        let flare = model.flare(for: phase)
        let rect = CGRect(x: panel.frame.midX - size.width / 2 + flare, y: panel.frame.maxY - size.height,
                          width: size.width - flare * 2, height: size.height)
        // 접힌 노치는 작아서 위아래로 조금 넉넉히 잡는다 (화면 맨 위로 밀어붙여도 잡히게)
        let hit = rect.insetBy(dx: -6, dy: phase == .expanded ? -6 : -4)
        let point = NSEvent.mouseLocation
        let dragging = NSEvent.pressedMouseButtons != 0 && model.isHovering
        let inside = hit.contains(point) || dragging

        if inside {
            leftAt = nil
            model.setHovering(true)
        } else if model.isHovering {
            if let leftAt {
                if Date.now.timeIntervalSince(leftAt) > 0.25 {
                    self.leftAt = nil
                    model.setHovering(false)
                }
            } else {
                leftAt = .now
            }
        }
        // 클릭은 포인터가 모양 안에 있을 때만 받는다 (접히기를 기다리는 0.25초 동안에도 바깥 클릭은 그대로 통과)
        if panel.ignoresMouseEvents == inside { panel.ignoresMouseEvents = !inside }
    }

    /// 메인 창을 앞으로 (닫혀 있으면 SwiftUI에 다시 열어 달라고 한다)
    /// 메인 창을 앞으로. 이미 있던 창을 앞으로 가져왔으면 true, 새로 열어야 했으면 false.
    @discardableResult
    static func showMainWindow() -> Bool {
        NSApp.activate()
        let main = NSApp.windows.first { window in
            !(window is NSPanel)
                && (window.identifier?.rawValue.hasPrefix("main") == true || window.title == "Music Proto")
                && (window.isVisible || window.isMiniaturized)
        }
        if let main {
            if main.isMiniaturized { main.deminiaturize(nil) }
            main.makeKeyAndOrderFront(nil)
            return true
        } else {
            MainWindowOpener.open?()
            return false
        }
    }
}

/// SwiftUI의 openWindow를 AppKit 쪽(노치 플레이어)에서 부를 수 있게 담아 둔다.
@MainActor
enum MainWindowOpener {
    /// 메인 창의 로그인 시트 열기 (지금 떠 있는 메인 창의 ContentView가 넣어 둔다)
    static var signIn: (() -> Void)?
    /// 메인 창이 닫혀 있을 때 받은 로그인 요청. 창이 다시 열리면 ContentView가 시트를 띄우고 지운다.
    static var wantsSignIn = false

    /// 설정 창의 "로그인…": 메인 창을 앞으로 가져와 로그인 시트를 연다 (창이 닫혀 있었으면 새로 열리고 나서).
    static func requestSignIn() {
        if IslandController.showMainWindow() {
            signIn?()
        } else {
            wantsSignIn = true
        }
    }
    static var open: (() -> Void)?
}
