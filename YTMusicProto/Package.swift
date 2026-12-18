// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "YTMusicProto",
    platforms: [.macOS(.v14)],
    targets: [
        // InnerTube 요청·인증 헤더·응답 파싱 (UI와 무관한 순수 로직)
        .target(name: "YTMCore"),
        // SwiftUI 앱: 로그인 시트 + 홈 피드
        .executableTarget(name: "YTMusicProto", dependencies: ["YTMCore"]),
        // 터미널에서 파서/요청을 확인하는 작은 도구
        .executableTarget(name: "ytm-probe", dependencies: ["YTMCore"]),
    ]
)
