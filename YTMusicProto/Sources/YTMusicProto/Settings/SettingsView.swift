import SwiftUI

/// 설정 창 (⌘,). macOS 기본 설정 창 모양 그대로: 위쪽 탭 + 묶음 목록, 시스템 스위치·슬라이더·메뉴.
/// 여기 있는 항목은 모두 실제 동작에 연결돼 있고, 바꾸면 바로 반영된다.
struct SettingsView: View {
    @AppStorage(AppSettings.settingsTab) private var tab = SettingsTab.general.rawValue

    var body: some View {
        TabView(selection: $tab) {
            GeneralSettings()
                .tabItem { Label("일반", systemImage: "gearshape") }
                .tag(SettingsTab.general.rawValue)
            SoundSettings()
                .tabItem { Label("소리", systemImage: "slider.vertical.3") }
                .tag(SettingsTab.sound.rawValue)
            LyricsSettings()
                .tabItem { Label("가사", systemImage: "quote.bubble") }
                .tag(SettingsTab.lyrics.rawValue)
            FocusSettings()
                .tabItem { Label("집중 모드", systemImage: "arrow.up.left.and.arrow.down.right") }
                .tag(SettingsTab.focus.rawValue)
        }
        .frame(width: 560)
        .preferredColorScheme(.dark)
    }
}

// MARK: - 일반

private struct GeneralSettings: View {
    @Environment(AuthStore.self) private var auth
    @AppStorage(AppSettings.islandEnabled) private var islandEnabled = true
    @AppStorage(AppSettings.islandPeek) private var islandPeek = true
    @AppStorage(AppSettings.menuBarPlayer) private var menuBarPlayer = true
    @State private var confirmsSignOut = false

    var body: some View {
        Form {
            Section {
                Toggle("노치 플레이어 보이기", isOn: Binding(
                    get: { islandEnabled },
                    set: { enabled in
                        islandEnabled = enabled
                        IslandController.shared.setEnabled(enabled)
                    }
                ))
                Toggle("곡이 바뀌면 잠깐 펼쳐서 제목 보여 주기", isOn: $islandPeek)
                    .disabled(!islandEnabled)
            } header: {
                Text("노치 플레이어")
            } footer: {
                Text("화면 맨 위 가운데에 떠 있는 작은 플레이어예요. 마우스를 올리면 크게 펼쳐져요. 노치가 없는 화면에서는 메뉴 막대 높이에 맞춰 그려요.")
            }

            Section {
                Toggle("메뉴 막대에 미니 플레이어 보이기", isOn: $menuBarPlayer)
            } header: {
                Text("메뉴 막대")
            } footer: {
                Text("메뉴 막대 오른쪽의 아이콘을 누르면 지금 곡과 재생 컨트롤, 잠자기 타이머가 나와요.")
            }

            Section("계정") {
                if auth.isSignedIn {
                    HStack(spacing: 12) {
                        AccountAvatar(image: auth.avatar, name: auth.account?.name, size: 40)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(auth.account?.name ?? "YouTube Music")
                                .font(.system(size: 13, weight: .semibold))
                            Text(auth.account?.handle ?? "로그인돼 있어요")
                                .font(.system(size: 12))
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        Button("로그아웃…") { confirmsSignOut = true }
                    }
                    .padding(.vertical, 2)
                    LabeledContent("Google 계정") {
                        Button("계정 관리…") { NSWorkspace.shared.open(URL(string: "https://myaccount.google.com/")!) }
                    }
                } else {
                    LabeledContent {
                        Button("로그인…") { MainWindowOpener.requestSignIn() }
                    } label: {
                        Text("YouTube Music")
                        Text("로그인하지 않았어요")
                    }
                }
            }
        }
        .formStyle(.grouped)
        .fixedSize(horizontal: false, vertical: true)
        .confirmationDialog("로그아웃할까요?", isPresented: $confirmsSignOut) {
            Button("로그아웃", role: .destructive) { Task { await auth.signOut() } }
        } message: {
            Text("이 Mac에 저장된 YouTube 로그인이 지워져요. 다시 쓰려면 Google 계정으로 다시 로그인해야 해요.")
        }
    }
}

// MARK: - 가사

private struct LyricsSettings: View {
    @Environment(PlayerModel.self) private var player
    @AppStorage(AppSettings.lyricsUseLRCLIB) private var usesLRCLIB = true
    @AppStorage(AppSettings.lyricsUseGenie) private var usesGenie = true
    @AppStorage(AppSettings.lyricsShowInterludes) private var showsInterludes = true
    @AppStorage(AppSettings.lyricsOffset) private var offset = 0.0

    var body: some View {
        Form {
            Section {
                Toggle("LRCLIB에서 시간 가사 찾기", isOn: $usesLRCLIB)
                Toggle(usesLRCLIB ? "LRCLIB에 없으면 지니에서 찾기" : "지니에서 시간 가사 찾기", isOn: $usesGenie)
            } header: {
                Text("시간 가사")
            } footer: {
                Text(timedLyricsNote)
            }

            Section {
                Toggle("간주 표시", isOn: $showsInterludes)
            } footer: {
                Text("전주와 간주 자리에 점 세 개를 두고, 다음 줄까지 하나씩 차오르게 해요.")
            }

            Section {
                // step을 주면 0.1초마다 눈금 41개가 찍혀서, 눈금 없이 0.1초 단위로 반올림한다.
                Slider(value: Binding(get: { offset }, set: { offset = ($0 * 10).rounded() / 10 }),
                       in: AppSettings.lyricsOffsetRange) {
                    Text("가사 타이밍")
                } minimumValueLabel: {
                    Text("빠르게")
                } maximumValueLabel: {
                    Text("늦게")
                }
                LabeledContent("지금 값") {
                    HStack(spacing: 10) {
                        Text(offsetText)
                            .monospacedDigit()
                        Button("0초로 되돌리기") { offset = 0 }
                            .disabled(isZero)
                    }
                }
            } header: {
                Text("타이밍")
            } footer: {
                Text("가사가 노래보다 먼저 넘어가면 ‘늦게’ 쪽으로, 늦게 넘어가면 ‘빠르게’ 쪽으로 옮기세요. 모든 곡에 똑같이 적용되고, 듣는 중에도 바로 반영돼요.")
            }
        }
        .formStyle(.grouped)
        .fixedSize(horizontal: false, vertical: true)
        .onChange(of: usesLRCLIB) { _, _ in player.reloadLyrics() }
        .onChange(of: usesGenie) { _, _ in player.reloadLyrics() }
    }

    private var timedLyricsNote: String {
        switch (usesLRCLIB, usesGenie) {
        case (true, true):
            "노래에 맞춰 넘어가는 가사를 lrclib.net에서 찾고, 없으면 지니(genie.co.kr)에서 찾아요. LRCLIB에는 지금 듣는 곡의 곡명·아티스트·앨범·길이를, 지니에는 곡명·아티스트만 보내요. 계정 정보는 보내지 않아요. 찾은 가사가 YouTube 가사와 다르면 쓰지 않아요."
        case (true, false):
            "노래에 맞춰 넘어가는 가사를 lrclib.net에서 찾아요. 지금 듣는 곡의 곡명·아티스트·앨범·길이만 보내고, 계정 정보는 보내지 않아요. 찾은 가사가 YouTube 가사와 다르면 쓰지 않아요."
        case (false, true):
            "노래에 맞춰 넘어가는 가사를 지니(genie.co.kr)에서 찾아요. 지금 듣는 곡의 곡명·아티스트만 보내고, 계정 정보는 보내지 않아요. 찾은 가사가 YouTube 가사와 다르면 쓰지 않아요."
        case (false, false):
            "YouTube 가사만 보여 줘요. 노래에 맞춰 넘어가지 않고, 다른 곳에는 아무것도 보내지 않아요."
        }
    }

    private var isZero: Bool { abs(offset) < 0.05 }

    private var offsetText: String {
        if isZero { return "0초" }
        return String(format: "%.1f초 %@", abs(offset), offset > 0 ? "늦게" : "빠르게")
    }
}

// MARK: - 집중 모드

private struct FocusSettings: View {
    @AppStorage(AppSettings.focusShowsLyrics) private var showsLyrics = false
    @AppStorage(AppSettings.focusAutoHideDelay) private var autoHideDelay = 2.5

    var body: some View {
        Form {
            Section {
                Toggle("가사 보이기", isOn: $showsLyrics)
            } footer: {
                Text("컨트롤 아래에 가사 세 줄을 보여 줘요. 가운데 줄이 지금 부르는 줄이에요. 집중 모드 창의 가사 버튼과 같은 설정이에요.")
            }

            Section {
                Picker("위쪽 막대와 포인터 숨기기", selection: $autoHideDelay) {
                    Text("2.5초 뒤").tag(2.5)
                    Text("5초 뒤").tag(5.0)
                    Text("10초 뒤").tag(10.0)
                    Divider()
                    Text("숨기지 않기").tag(0.0)
                }
            } header: {
                Text("전체화면")
            } footer: {
                Text("전체화면에서 포인터를 움직이지 않으면, 이 시간이 지난 뒤 위쪽 막대와 포인터를 숨겨요.")
            }
        }
        .formStyle(.grouped)
        .fixedSize(horizontal: false, vertical: true)
    }
}
