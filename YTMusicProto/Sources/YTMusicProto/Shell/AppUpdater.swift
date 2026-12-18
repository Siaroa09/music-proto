import Sparkle
import SwiftUI

/// 자동 업데이트 (Sparkle).
/// - Info.plist의 SUFeedURL(GitHub 저장소의 YTMusicProto/appcast.xml)을 하루에 한 번 확인하고, 새 버전이 있으면
///   Sparkle 창으로 알려 받아서 바꾼다. 받은 묶음은 SUPublicEDKey로 서명을 확인한다 (서명 키는 이 Mac의 키체인에만 있다).
/// - 새 버전은 scripts/release-mac.sh가 이 Mac의 개발 인증서로 서명해 올린다. 서명이 늘 같아서 업데이트 뒤에도
///   "시스템 오디오 녹음" 권한(EQ·필터)을 다시 묻지 않는다.
/// - `swift run`처럼 .app 번들이 아니거나 SUFeedURL이 없으면 켜지 않는다.
@MainActor
final class AppUpdater {
    static let shared = AppUpdater()

    private let controller: SPUStandardUpdaterController?

    private init() {
        let bundled = Bundle.main.bundleURL.pathExtension == "app"
            && Bundle.main.object(forInfoDictionaryKey: "SUFeedURL") != nil
        controller = bundled
            ? SPUStandardUpdaterController(startingUpdater: true, updaterDelegate: nil, userDriverDelegate: nil)
            : nil
    }

    var isAvailable: Bool { controller != nil }

    func checkForUpdates() {
        controller?.checkForUpdates(nil)
    }
}

/// 앱 메뉴 › 업데이트 확인…
struct UpdateCommands: Commands {
    var body: some Commands {
        CommandGroup(after: .appInfo) {
            Button("업데이트 확인…") { AppUpdater.shared.checkForUpdates() }
                .disabled(!AppUpdater.shared.isAvailable)
        }
    }
}
