import AppKit
import SwiftUI
import YTMCore

@main
struct YTMusicProtoApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @State private var auth: AuthStore
    @State private var player: PlayerModel
    @AppStorage(AppSettings.menuBarPlayer) private var showsMenuBarPlayer = true

    init() {
        // `swift run`처럼 .app 번들 없이 실행해도 Dock 아이콘·키보드 포커스가 생기게
        NSApplication.shared.setActivationPolicy(.regular)
        FocusVisibility.shared.install()
        let auth = AuthStore()
        _auth = State(initialValue: auth)
        // 재생 엔진은 로그인 쿠키와 같은 저장소를 써야 Premium 계정으로 재생된다.
        let player = PlayerModel(dataStore: auth.dataStore)
        _player = State(initialValue: player)
        SpaceToPlay.install { player.togglePlayPause() }
        // 자동 업데이트: 켤 때 Sparkle을 시작한다 (하루에 한 번 GitHub의 appcast.xml 확인)
        _ = AppUpdater.shared
    }

    var body: some Scene {
        WindowGroup("Music Proto", id: "main") {
            ContentView()
                .environment(auth)
                .environment(player)
                .frame(minWidth: 1040, minHeight: 640)
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 1360, height: 880)
        .commands {
            UpdateCommands()
            PlayerCommands()
            ControlCommands(player: player)
            HelpCommands()
        }

        // 도움말 › 키보드 단축키 (⌘/)
        Window("키보드 단축키", id: "shortcuts") {
            ShortcutsView()
        }
        .windowResizability(.contentSize)

        // 앱 메뉴의 "설정…"(⌘,)
        Settings {
            SettingsView()
                .environment(auth)
                .environment(player)
        }

        // 메뉴 막대 미니 플레이어 (설정 › 일반에서 끄고 켬)
        MenuBarExtra(isInserted: $showsMenuBarPlayer) {
            MenuBarPlayerView()
                .environment(player)
        } label: {
            Image(systemName: player.isPlaying ? "waveform" : "music.note")
                .accessibilityLabel("Music Proto 미니 플레이어")
        }
        .menuBarExtraStyle(.window)
    }
}

/// Dock 아이콘을 오른쪽 클릭했을 때의 메뉴: 지금 곡, 재생 컨트롤, 잠자기 타이머, 필터, 집중 모드
final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDockMenu(_ sender: NSApplication) -> NSMenu? {
        guard let player = AppLinks.player else { return nil }
        let menu = NSMenu()
        menu.autoenablesItems = false
        if let track = player.current {
            let title = NSMenuItem(title: track.title, action: nil, keyEquivalent: "")
            title.isEnabled = false
            menu.addItem(title)
            let artist = NSMenuItem(title: track.artist, action: nil, keyEquivalent: "")
            artist.isEnabled = false
            menu.addItem(artist)
            menu.addItem(.separator())
            menu.addItem(AccountMenu.item(player.isPlaying ? "일시정지" : "재생") { player.togglePlayPause() })
            let next = AccountMenu.item("다음 곡") { player.next() }
            next.isEnabled = player.hasNext
            menu.addItem(next)
            menu.addItem(AccountMenu.item("이전 곡") { player.previous() })
            menu.addItem(.separator())
        }
        menu.addItem(AccountMenu.submenuItem("잠자기 타이머", symbol: "moon.zzz", menu: AccountMenu.sleepTimerMenu(player)))
        menu.addItem(AccountMenu.submenuItem("필터", symbol: "sparkles", menu: AccountMenu.effectMenu(player)))
        menu.addItem(AccountMenu.submenuItem("재생 속도", symbol: "gauge.with.dots.needle.33percent", menu: AccountMenu.speedMenu(player)))
        menu.addItem(.separator())
        let focus = AccountMenu.item("집중 모드") { FocusWindowController.shared.toggle() }
        focus.isEnabled = player.current != nil
        menu.addItem(focus)
        return menu
    }
}

/// 보기 메뉴: 집중 모드(⌥⌘F)와 노치 플레이어 켜고 끄기
struct PlayerCommands: Commands {
    @AppStorage(IslandController.enabledKey) private var islandEnabled = true
    @AppStorage(AppSettings.menuBarPlayer) private var menuBarPlayer = true

    var body: some Commands {
        CommandGroup(after: .toolbar) {
            Button("집중 모드") { FocusWindowController.shared.toggle() }
                .keyboardShortcut("f", modifiers: [.command, .option])
            Toggle("노치 플레이어", isOn: Binding(
                get: { islandEnabled },
                set: { enabled in
                    islandEnabled = enabled
                    IslandController.shared.setEnabled(enabled)
                }
            ))
            Toggle("메뉴 막대 플레이어", isOn: $menuBarPlayer)
            Divider()
        }
    }
}

/// "제어" 메뉴 (macOS 음악 앱처럼): 재생·곡 넘김·볼륨·반복·속도·필터·잠자기 타이머·패널
/// ⌘←/⌘→·⌥⌘L/U/V는 재생 막대와 집중 모드 창의 버튼이 이미 갖고 있어서 메뉴에는 달지 않는다
/// (한 키를 두 곳이 잡으면 한 번 누름이 두 번 처리되거나 막힐 수 있다). 메뉴에만 있는 ⌘↑/⌘↓·⇧⌘C만 단다.
struct ControlCommands: Commands {
    let player: PlayerModel
    @ObservedObject private var state = MenuState.shared

    var body: some Commands {
        CommandMenu("제어") {
            Button(state.isPlaying ? "일시정지" : "재생") { player.togglePlayPause() }
                .disabled(!state.hasTrack)
            Button("다음 곡  (⌘→)") { player.next() }
                .disabled(!state.hasNext)
            Button("이전 곡  (⌘←)") { player.previous() }
                .disabled(!state.hasTrack)
            Divider()
            Button("볼륨 높이기") { player.changeVolume(by: 0.1) }
                .keyboardShortcut(.upArrow, modifiers: .command)
            Button("볼륨 낮추기") { player.changeVolume(by: -0.1) }
                .keyboardShortcut(.downArrow, modifiers: .command)
            Divider()
            Picker("반복", selection: Binding(get: { state.repeatMode }, set: { player.repeatMode = $0 })) {
                Text("끄기").tag(RepeatMode.off)
                Text("전체 반복").tag(RepeatMode.all)
                Text("한 곡 반복").tag(RepeatMode.one)
            }
            Picker("재생 속도", selection: Binding(get: { state.playbackRate }, set: { player.setPlaybackRate($0) })) {
                ForEach(AudioKeys.rates, id: \.self) { Text(AudioKeys.rateTitle($0)).tag($0) }
            }
            Picker("필터", selection: Binding(get: { state.soundEffect }, set: { player.setSoundEffect($0) })) {
                Text(SoundEffect.none.title).tag(SoundEffect.none)
                ForEach(SoundEffect.groups, id: \.title) { group in
                    Section(group.title) {
                        ForEach(group.effects) { Text($0.title).tag($0) }
                    }
                }
            }
            Menu("잠자기 타이머") {
                if let end = state.sleepTimerEnd {
                    Text("\(max(Int(ceil(end.timeIntervalSinceNow / 60)), 1))분 뒤에 멈춰요")
                    Divider()
                } else if state.sleepsAtTrackEnd {
                    Text("지금 곡이 끝나면 멈춰요")
                    Divider()
                }
                Button("끄기") { player.cancelSleepTimer() }
                    .disabled(state.sleepTimerEnd == nil && !state.sleepsAtTrackEnd)
                ForEach(SleepTimerChoice.minutes, id: \.self) { minutes in
                    Button(SleepTimerChoice.title(minutes)) { player.setSleepTimer(minutes: minutes) }
                }
                Button("지금 곡이 끝나면") { player.setSleepAtTrackEnd() }
                    .disabled(!state.hasTrack)
            }
            Divider()
            Button("가사  (⌥⌘L)") { togglePanel(.lyrics) }
                .disabled(!state.hasTrack)
            Button("재생목록  (⌥⌘U)") { togglePanel(.queue) }
                .disabled(!state.hasTrack)
            Button("영상 보기  (⌥⌘V)") { AppLinks.toggleVideo?() }
                .disabled(!state.hasTrack)
            Divider()
            Button("소리와 이퀄라이저…") { AppLinks.openSettings(tab: .sound) }
            Button("지금 곡 링크 복사") { copyLink() }
                .keyboardShortcut("c", modifiers: [.command, .shift])
        }
    }

    /// 집중 모드 창이 앞에 있으면 그 창의 가사·재생목록을, 아니면 메인 창의 오른쪽 패널을 연다.
    private func togglePanel(_ tab: PanelTab) {
        if FocusWindowController.shared.isKeyWindow {
            switch tab {
            case .lyrics:
                let key = AppSettings.focusShowsLyrics
                UserDefaults.standard.set(!UserDefaults.standard.bool(forKey: key), forKey: key)
                player.loadLyricsIfNeeded()
            case .queue:
                NotificationCenter.default.post(name: FocusWindowController.toggleQueueNotification, object: nil)
            }
            return
        }
        AppLinks.togglePanel?(tab)
    }

    private func copyLink() {
        guard let id = player.current?.videoId else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString("https://music.youtube.com/watch?v=\(id)", forType: .string)
    }
}
