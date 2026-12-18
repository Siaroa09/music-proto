import AppKit
import SwiftUI
import YTMCore

/// 메뉴(AppKit)·Dock·메뉴 막대 플레이어처럼 SwiftUI 화면 밖에서 앱 기능을 부를 때 쓰는 연결점.
/// 실제 값은 메인 창의 ContentView가 나타날 때 채운다 (App.init은 여러 번 불릴 수 있어서).
@MainActor
enum AppLinks {
    static weak var player: PlayerModel?
    static weak var auth: AuthStore?
    /// SwiftUI의 openSettings
    static var openSettingsAction: (() -> Void)?
    /// 메인 창 오른쪽 패널 열고 닫기 (가사·재생목록)
    static var togglePanel: ((PanelTab) -> Void)?
    /// 영상 보기 열고 닫기
    static var toggleVideo: (() -> Void)?

    /// 설정 창을 특정 탭으로 연다.
    static func openSettings(tab: SettingsTab? = nil) {
        if let tab { UserDefaults.standard.set(tab.rawValue, forKey: AppSettings.settingsTab) }
        NSApp.activate()
        openSettingsAction?()
    }

    static func confirmSignOut() {
        guard let auth else { return }
        let alert = NSAlert()
        alert.messageText = "로그아웃할까요?"
        alert.informativeText = "이 Mac에 저장된 YouTube 로그인이 지워져요. 다시 쓰려면 Google 계정으로 다시 로그인해야 해요."
        alert.addButton(withTitle: "로그아웃")
        alert.addButton(withTitle: "취소")
        alert.buttons.first?.hasDestructiveAction = true
        if alert.runModal() == .alertFirstButtonReturn {
            Task { await auth.signOut() }
        }
    }
}

/// 설정 창의 탭
enum SettingsTab: String {
    case general, sound, lyrics, focus
}

// MARK: - 프로필 사진

/// 동그란 프로필 사진. 사진이 없으면 이름 첫 글자.
struct AccountAvatar: View {
    let image: NSImage?
    let name: String?
    var size: CGFloat = 30

    var body: some View {
        ZStack {
            Circle().fill(Theme.fill)
            if let image {
                Image(nsImage: image)
                    .resizable()
                    .interpolation(.high)
                    .aspectRatio(contentMode: .fill)
            } else if let initial = name?.first {
                Text(String(initial))
                    .font(.system(size: size * 0.45, weight: .semibold))
                    .foregroundStyle(Theme.textPrimary)
            } else {
                Image(systemName: "person.fill")
                    .font(.system(size: size * 0.45))
                    .foregroundStyle(Theme.textSecondary)
            }
        }
        .frame(width: size, height: size)
        .clipShape(Circle())
        .accessibilityHidden(true)
    }
}

// MARK: - 계정 메뉴 (네이티브 NSMenu)

/// 사이드바 프로필을 누르면 뜨는 메뉴. 머리에 사진·이름·핸들, 아래에 설정·소리·잠자기 타이머·재생 속도 등.
@MainActor
enum AccountMenu {
    static func show(above view: NSView) {
        guard let auth = AppLinks.auth else { return }
        let menu = NSMenu(title: "계정")
        menu.autoenablesItems = false

        if let account = auth.account {
            let header = NSMenuItem()
            let hosting = NSHostingView(rootView: AccountMenuHeader(account: account, avatar: auth.avatar))
            hosting.frame = CGRect(x: 0, y: 0, width: 280, height: 64)
            header.view = hosting
            menu.addItem(header)
            menu.addItem(.separator())
        }

        menu.addItem(item("설정…", symbol: "gearshape", key: ",") { AppLinks.openSettings(tab: .general) })
        menu.addItem(item("소리와 이퀄라이저…", symbol: "slider.vertical.3") { AppLinks.openSettings(tab: .sound) })
        menu.addItem(.separator())

        if let player = AppLinks.player {
            menu.addItem(submenuItem("잠자기 타이머", symbol: "moon.zzz", menu: sleepTimerMenu(player)))
            menu.addItem(submenuItem("재생 속도", symbol: "gauge.with.dots.needle.33percent", menu: speedMenu(player)))
            menu.addItem(submenuItem("필터", symbol: "sparkles", menu: effectMenu(player)))
            menu.addItem(.separator())
        }

        menu.addItem(item("집중 모드", symbol: "arrow.up.left.and.arrow.down.right", key: "f", modifiers: [.command, .option]) {
            FocusWindowController.shared.toggle()
        })
        let island = item("노치 플레이어", symbol: "capsule.portrait") {
            IslandController.shared.setEnabled(!IslandController.isEnabled)
        }
        island.state = IslandController.isEnabled ? .on : .off
        menu.addItem(island)
        let menuBar = item("메뉴 막대 플레이어", symbol: "menubar.rectangle") {
            UserDefaults.standard.set(!AppSettings.showsMenuBarPlayer, forKey: AppSettings.menuBarPlayer)
        }
        menuBar.state = AppSettings.showsMenuBarPlayer ? .on : .off
        menu.addItem(menuBar)
        menu.addItem(.separator())

        menu.addItem(item("YouTube Music 웹에서 열기", symbol: "safari") {
            NSWorkspace.shared.open(URL(string: "https://music.youtube.com/")!)
        })
        menu.addItem(item("Google 계정 관리…", symbol: "person.crop.circle") {
            NSWorkspace.shared.open(URL(string: "https://myaccount.google.com/")!)
        })
        menu.addItem(.separator())
        if auth.isSignedIn {
            menu.addItem(item("로그아웃…", symbol: "rectangle.portrait.and.arrow.right") { AppLinks.confirmSignOut() })
        } else {
            menu.addItem(item("로그인…", symbol: "person.crop.circle.badge.plus") { MainWindowOpener.requestSignIn() })
        }

        // 메뉴의 아래 끝이 프로필 줄 바로 위에 오게
        let origin = NSPoint(x: 0, y: view.isFlipped ? -6 : view.bounds.height + 6)
        let lifted = NSPoint(x: origin.x, y: view.isFlipped ? origin.y - menu.size.height : origin.y + menu.size.height)
        menu.popUp(positioning: nil, at: lifted, in: view)
    }

    // MARK: Submenus (Dock 메뉴도 같이 쓴다)

    static func sleepTimerMenu(_ player: PlayerModel) -> NSMenu {
        let menu = NSMenu(title: "잠자기 타이머")
        menu.autoenablesItems = false
        if let end = player.sleepTimerEnd {
            let minutes = max(Int(ceil(end.timeIntervalSinceNow / 60)), 1)
            let status = NSMenuItem(title: "\(minutes)분 뒤에 멈춰요", action: nil, keyEquivalent: "")
            status.isEnabled = false
            menu.addItem(status)
            menu.addItem(.separator())
        } else if player.sleepsAtTrackEnd {
            let status = NSMenuItem(title: "지금 곡이 끝나면 멈춰요", action: nil, keyEquivalent: "")
            status.isEnabled = false
            menu.addItem(status)
            menu.addItem(.separator())
        }
        let off = item("끄기") { player.cancelSleepTimer() }
        off.state = player.isSleepTimerActive ? .off : .on
        menu.addItem(off)
        for minutes in SleepTimerChoice.minutes {
            menu.addItem(item(SleepTimerChoice.title(minutes)) { player.setSleepTimer(minutes: minutes) })
        }
        let trackEnd = item("지금 곡이 끝나면") { player.setSleepAtTrackEnd() }
        trackEnd.state = player.sleepsAtTrackEnd ? .on : .off
        trackEnd.isEnabled = player.current != nil
        menu.addItem(trackEnd)
        return menu
    }

    static func speedMenu(_ player: PlayerModel) -> NSMenu {
        let menu = NSMenu(title: "재생 속도")
        menu.autoenablesItems = false
        let config = AudioConfig.current
        for rate in AudioKeys.rates {
            let entry = item(AudioKeys.rateTitle(rate)) { player.setPlaybackRate(rate) }
            entry.state = abs(config.rate - rate) < 0.001 ? .on : .off
            menu.addItem(entry)
        }
        menu.addItem(.separator())
        let pitch = item("음높이 유지") { player.setPreservesPitch(!AudioConfig.current.preservesPitch) }
        pitch.state = config.preservesPitch ? .on : .off
        menu.addItem(pitch)
        return menu
    }

    static func effectMenu(_ player: PlayerModel) -> NSMenu {
        let menu = NSMenu(title: "필터")
        menu.autoenablesItems = false
        let current = AudioConfig.current.effect
        let none = item(SoundEffect.none.title, symbol: SoundEffect.none.symbol) { player.setSoundEffect(.none) }
        none.state = current == SoundEffect.none.rawValue ? .on : .off
        menu.addItem(none)
        for group in SoundEffect.groups {
            menu.addItem(.separator())
            menu.addItem(.sectionHeader(title: group.title))
            for effect in group.effects {
                let entry = item(effect.title, symbol: effect.symbol) { player.setSoundEffect(effect) }
                entry.state = current == effect.rawValue ? .on : .off
                menu.addItem(entry)
            }
        }
        return menu
    }

    // MARK: Helpers

    static func item(_ title: String, symbol: String? = nil, key: String = "",
                     modifiers: NSEvent.ModifierFlags = .command, action: @escaping @MainActor () -> Void) -> NSMenuItem {
        let entry = ClosureMenuItem(title: title, keyEquivalent: key, action: action)
        entry.keyEquivalentModifierMask = modifiers
        if let symbol { entry.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil) }
        return entry
    }

    static func submenuItem(_ title: String, symbol: String, menu: NSMenu) -> NSMenuItem {
        let entry = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        entry.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)
        entry.submenu = menu
        return entry
    }
}

/// 잠자기 타이머 고르기 (메뉴들이 같이 쓴다)
enum SleepTimerChoice {
    static let minutes = [15, 30, 45, 60, 90, 120]

    static func title(_ minutes: Int) -> String {
        if minutes < 60 { return "\(minutes)분" }
        return minutes % 60 == 0 ? "\(minutes / 60)시간" : "\(minutes / 60)시간 \(minutes % 60)분"
    }
}

/// 누르면 클로저를 부르는 메뉴 항목
@MainActor
final class ClosureMenuItem: NSMenuItem {
    private let handler: @MainActor () -> Void

    init(title: String, keyEquivalent: String, action handler: @escaping @MainActor () -> Void) {
        self.handler = handler
        super.init(title: title, action: #selector(run), keyEquivalent: keyEquivalent)
        target = self
    }

    required init(coder: NSCoder) { fatalError("init(coder:) is not used") }

    @objc private func run() {
        handler()
    }
}

/// 계정 메뉴 머리: 큰 사진, 이름, 핸들
private struct AccountMenuHeader: View {
    let account: AccountInfo
    let avatar: NSImage?

    var body: some View {
        HStack(spacing: 12) {
            AccountAvatar(image: avatar, name: account.name, size: 40)
            VStack(alignment: .leading, spacing: 2) {
                Text(account.name)
                    .font(.system(size: 14, weight: .semibold))
                    .lineLimit(1)
                if let handle = account.handle {
                    Text(handle)
                        .font(.system(size: 12))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 14)
        .frame(width: 280, height: 64)
    }
}

/// SwiftUI 버튼 자리의 NSView를 잡아 두는 닻 (NSMenu를 그 위에 띄우려고)
struct MenuAnchor: NSViewRepresentable {
    let holder: AnchorHolder

    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        holder.view = view
        return view
    }

    func updateNSView(_ nsView: NSView, context: Context) { holder.view = nsView }
}

final class AnchorHolder {
    weak var view: NSView?
}
