import Foundation

/// 설정 창(⌘,)에서 바꾸는 값들의 UserDefaults 키와 기본값.
/// 화면은 `@AppStorage(AppSettings.…)`로, 모델은 아래 읽기 전용 값으로 같은 키를 본다.
enum AppSettings {
    // 일반
    /// 노치 플레이어 보이기 (IslandController.enabledKey와 같은 키)
    static let islandEnabled = "islandEnabled"
    /// 곡이 바뀌면 노치를 잠깐 펼쳐 제목을 보여 주기
    static let islandPeek = "islandPeekOnTrackChange"

    // 가사
    /// LRCLIB에서 시간 가사 찾기. 끄면 YouTube 일반 가사만 쓰고 lrclib.net에 아무것도 보내지 않는다.
    static let lyricsUseLRCLIB = "lyricsUseLRCLIB"
    /// LRCLIB에서 못 찾았을 때 지니에서 시간 가사 찾기. 끄면 genie.co.kr에 아무것도 보내지 않는다.
    static let lyricsUseGenie = "lyricsUseGenie"
    /// 전주·간주 자리에 점 세 개 보이기
    static let lyricsShowInterludes = "lyricsShowInterludes"
    /// 가사 타이밍 (초). +면 가사를 늦게, −면 빠르게 넘긴다. 모든 곡에 같게 적용.
    static let lyricsOffset = "lyricsOffset"
    static let lyricsOffsetRange: ClosedRange<Double> = -2...2

    // 집중 모드
    /// 컨트롤 아래 가사 세 줄 보이기 (집중 모드 창의 가사 버튼과 같은 값)
    static let focusShowsLyrics = "focusShowsLyrics"
    /// 전체화면에서 포인터가 멈춘 뒤 위쪽 막대와 포인터를 숨기기까지 (초). 0이면 숨기지 않는다.
    static let focusAutoHideDelay = "focusAutoHideDelay"

    // 창·메뉴
    /// 설정 창에서 마지막으로 본 탭
    static let settingsTab = "settingsTab"
    /// 메뉴 막대에 미니 플레이어 보이기
    static let menuBarPlayer = "menuBarPlayer"

    // MARK: 모델에서 읽기

    static var showsMenuBarPlayer: Bool { bool(menuBarPlayer, default: true) }

    static var showsIslandPeek: Bool { bool(islandPeek, default: true) }
    static var usesLRCLIB: Bool { bool(lyricsUseLRCLIB, default: true) }
    static var usesGenie: Bool { bool(lyricsUseGenie, default: true) }
    static var lyricsOffsetSeconds: Double {
        min(max(UserDefaults.standard.double(forKey: lyricsOffset), lyricsOffsetRange.lowerBound), lyricsOffsetRange.upperBound)
    }
    static var autoHideDelay: Double { UserDefaults.standard.object(forKey: focusAutoHideDelay) as? Double ?? 2.5 }

    private static func bool(_ key: String, default value: Bool) -> Bool {
        UserDefaults.standard.object(forKey: key) as? Bool ?? value
    }
}
