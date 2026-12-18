import AppKit
import SwiftUI

/// 사이드바 맨 위 띠: 창을 끌 수 있고, 창 왼쪽 위 신호등 버튼(닫기·최소화·확대)을 이 띠 안으로 옮긴다.
///
/// 제목 막대를 숨긴 창(`.hiddenTitleBar`)에서 시스템은 버튼을 창 모서리에 둔다. 그런데 이 앱은 창 안쪽 8pt에
/// 둥근 사이드바 패널을 띄우니, 버튼이 패널의 둥근 모서리 위에 반쯤 걸쳐 보였다. 그래서 닫기 버튼을 패널 왼쪽에서
/// `leadingInset`만큼, 세로는 이 띠의 가운데로 옮긴다. 버튼 크기와 간격은 시스템 것을 그대로 쓴다.
///
/// AppKit은 창 크기를 바꾸거나, 전체화면에서 나오거나, 창이 앞뒤로 바뀔 때 제목 막대를 다시 배치하면서 버튼을
/// 원래 자리로 돌려놓는다. 그때마다 다시 옮긴다. 전체화면에서는 시스템 자리를 그대로 둔다.
struct SidebarTopStrip: NSViewRepresentable {
    var leadingInset: CGFloat

    func makeNSView(context: Context) -> StripView { StripView() }

    func updateNSView(_ view: StripView, context: Context) {
        view.leadingInset = leadingInset
        view.align()
    }

    final class StripView: NSView {
        var leadingInset: CGFloat = 12
        private var observers: [NSObjectProtocol] = []
        private var isAligning = false

        override var mouseDownCanMoveWindow: Bool { true }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            observers.forEach(NotificationCenter.default.removeObserver)
            observers.removeAll()
            guard let window else { return }
            let center = NotificationCenter.default
            let names: [Notification.Name] = [
                NSWindow.didResizeNotification, NSWindow.didEndLiveResizeNotification,
                NSWindow.didExitFullScreenNotification,
                NSWindow.didBecomeKeyNotification, NSWindow.didResignKeyNotification,
                NSWindow.didChangeScreenNotification,
            ]
            for name in names {
                observers.append(center.addObserver(forName: name, object: window, queue: .main) { [weak self] _ in
                    MainActor.assumeIsolated { self?.align() }
                })
            }
            // 시스템이 버튼만 되돌리는 경우도 잡는다
            for kind in [NSWindow.ButtonType.closeButton, .miniaturizeButton, .zoomButton] {
                guard let button = window.standardWindowButton(kind) else { continue }
                button.postsFrameChangedNotifications = true
                observers.append(center.addObserver(forName: NSView.frameDidChangeNotification, object: button, queue: .main) { [weak self] _ in
                    MainActor.assumeIsolated { self?.align() }
                })
            }
            align()
            DispatchQueue.main.async { [weak self] in self?.align() }
        }

        override func layout() {
            super.layout()
            align()
        }

        func align() {
            guard !isAligning, let window, !window.styleMask.contains(.fullScreen),
                  let close = window.standardWindowButton(.closeButton),
                  let host = close.superview,
                  let frameView = window.contentView?.superview
            else { return }
            isAligning = true
            defer { isAligning = false }

            // 이 띠의 창 좌표(아래 왼쪽 원점) → 닫기 버튼이 갈 자리.
            // 막 붙었을 때는 SwiftUI가 아직 자리를 안 잡아서 띠가 창 밖에 있을 수 있다: 그땐 건너뛴다.
            let strip = convert(bounds, to: nil)
            guard strip.height > 0, frameView.bounds.contains(strip) else { return }
            let size = close.frame.size
            let target = NSRect(x: strip.minX + leadingInset, y: strip.midY - size.height / 2,
                                width: size.width, height: size.height)

            // 버튼을 담은 뷰들이 새 자리까지 내려오도록 바깥 것부터 늘린다 (위에 붙인 채로).
            // 버튼이 담은 뷰 밖으로 나가면 그려지기는 해도 눌리지 않는다.
            let neededFromTop = frameView.bounds.height - target.minY + 2
            var chain: [NSView] = []
            var view: NSView? = host
            while let current = view, current !== frameView {
                chain.append(current)
                view = current.superview
            }
            for current in chain.reversed() {
                let inWindow = current.convert(current.bounds, to: nil)
                let fromTop = frameView.bounds.height - inWindow.minY
                if fromTop < neededFromTop, let parent = current.superview {
                    let grow = neededFromTop - fromTop
                    var frame = current.frame
                    frame.size.height += grow
                    if !parent.isFlipped { frame.origin.y -= grow }
                    current.frame = frame
                }
            }

            // 시스템이 준 버튼 사이 간격은 그대로 두고 셋을 같이 옮긴다
            let wanted = host.convert(target, from: nil)
            let dx = wanted.minX - close.frame.minX
            let dy = wanted.minY - close.frame.minY
            guard abs(dx) > 0.25 || abs(dy) > 0.25 else { return }
            for kind in [NSWindow.ButtonType.closeButton, .miniaturizeButton, .zoomButton] {
                guard let button = window.standardWindowButton(kind), button.superview === host else { continue }
                button.setFrameOrigin(NSPoint(x: button.frame.minX + dx, y: button.frame.minY + dy))
            }
            Self.logIfRequested(window: window, close: close)
        }

        /// 시험용: YTM_TITLEBAR_LOG=경로 이면 버튼부터 창까지 뷰 틀을 적는다
        private static func logIfRequested(window: NSWindow, close: NSButton) {
            guard let path = ProcessInfo.processInfo.environment["YTM_TITLEBAR_LOG"] else { return }
            var lines = ["window \(window.frame.size) fullScreen=\(window.styleMask.contains(.fullScreen))"]
            var view: NSView? = close
            while let current = view {
                lines.append("\(type(of: current)) frame=\(current.frame) inWindow=\(current.convert(current.bounds, to: nil)) flipped=\(current.isFlipped)")
                view = current.superview
            }
            for kind in [NSWindow.ButtonType.miniaturizeButton, .zoomButton] {
                if let button = window.standardWindowButton(kind) {
                    lines.append("\(kind.rawValue) inWindow=\(button.convert(button.bounds, to: nil))")
                }
            }
            let text = (lines + [""]).joined(separator: "\n")
            if let handle = FileHandle(forWritingAtPath: path) {
                handle.seekToEndOfFile()
                handle.write(Data(text.utf8))
                try? handle.close()
            } else {
                try? text.write(toFile: path, atomically: true, encoding: .utf8)
            }
        }
    }
}
