// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "YTMusicProto",
    platforms: [.macOS(.v14)],
    dependencies: [
        // 자동 업데이트 (GitHub의 appcast.xml을 보고 새 버전을 받아 바꾼다)
        .package(url: "https://github.com/sparkle-project/Sparkle", from: "2.11.0"),
    ],
    targets: [
        // InnerTube 요청·인증 헤더·응답 파싱 (UI와 무관한 순수 로직)
        .target(name: "YTMCore"),
        // SwiftUI 앱: 로그인 시트 + 홈 피드
        .executableTarget(
            name: "YTMusicProto",
            dependencies: ["YTMCore", .product(name: "Sparkle", package: "Sparkle")],
            // .app 안에서는 Sparkle.framework를 Contents/Frameworks에 둔다 (scripts/build-app.sh)
            linkerSettings: [.unsafeFlags(["-Xlinker", "-rpath", "-Xlinker", "@executable_path/../Frameworks"])]
        ),
        // 터미널에서 파서/요청을 확인하는 작은 도구
        .executableTarget(name: "ytm-probe", dependencies: ["YTMCore"]),
    ]
)
