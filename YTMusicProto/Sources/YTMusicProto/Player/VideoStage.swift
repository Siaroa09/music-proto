import SwiftUI
import YTMCore

/// 영상 보기. 본문 패널 자리를 검은 무대로 덮고, 숨어 있던 재생 웹뷰를 가운데 16:9 틀로 옮겨 온다.
/// (같은 플레이어라 소리가 끊기지 않는다.) 노래에 짝꿍 뮤직비디오가 있으면 그 버전으로 바꿔 틀고,
/// 영상이 없는 곡이면 그 틀에 큰 아트를 보여 준다. 영상을 누르면 재생/일시정지, Esc나 ⌄로 닫는다.
///
/// 열리는 장면: 재생 막대 쪽 모서리에서 원이 퍼지며 무대가 열리고(iris), 뒤 페이지는 흐려지며 물러나고,
/// 아트 색 빛이 번진 뒤 영상 틀이 살짝 기울어진 채 아래에서 떠올라 제자리에 선다. 그동안은 썸네일을
/// 보여 주다가 실제 영상으로 녹아들며 바뀐다 (웹뷰가 자리를 옮기는 순간의 검은 화면을 가린다).
struct VideoStage: View {
    let onClose: () -> Void

    @Environment(PlayerModel.self) private var player
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var tint = ArtTint()
    @State private var appeared = false
    @State private var liveVisible = false
    @State private var showsPauseBadge = false

    var body: some View {
        ZStack {
            Color.black
            // 아트 색이 무대 가운데서 번진다
            RadialGradient(colors: [tint.color.opacity(0.45), tint.color.opacity(0.12), .clear],
                           center: .center, startRadius: 30, endRadius: 560)
                .scaleEffect(appeared ? 1 : 0.4)
                .opacity(appeared ? 1 : 0)
                .allowsHitTesting(false)

            VStack(spacing: 18) {
                HStack {
                    CircleIconButton(systemImage: "chevron.down", label: "영상 닫기 (Esc)", size: 32, filled: true, action: onClose)
                        .keyboardShortcut(.escape, modifiers: [])
                        .opacity(appeared ? 1 : 0)
                        .offset(y: appeared || reduceMotion ? 0 : -10)
                    Spacer()
                    if let label = versionLabel {
                        Text(label)
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundStyle(Theme.textSecondary)
                            .padding(.horizontal, 10)
                            .padding(.vertical, 5)
                            .background(Capsule().fill(Theme.fill))
                            .opacity(appeared ? 1 : 0)
                            .transition(.opacity)
                    }
                }

                GeometryReader { proxy in
                    let size = fitted(in: proxy.size)
                    videoFrame
                        .frame(width: size.width, height: size.height)
                        .background {
                            // 틀 뒤의 색 번짐
                            RoundedRectangle(cornerRadius: 20)
                                .fill(tint.color.opacity(0.55))
                                .blur(radius: 50)
                                .scaleEffect(appeared ? 1.04 : 0.6)
                                .opacity(appeared ? 0.9 : 0)
                        }
                        .scaleEffect(appeared || reduceMotion ? 1 : 0.8)
                        .rotation3DEffect(.degrees(appeared || reduceMotion ? 0 : 16), axis: (x: 1, y: 0, z: 0),
                                          anchor: .bottom, perspective: 0.5)
                        .offset(y: appeared || reduceMotion ? 0 : 80)
                        .opacity(appeared ? 1 : 0)
                        .position(x: proxy.size.width / 2, y: proxy.size.height / 2)
                }

                if let track = player.current {
                    VStack(spacing: 4) {
                        Text(track.title)
                            .font(.system(size: 22, weight: .bold))
                            .foregroundStyle(Theme.textPrimary)
                            .lineLimit(1)
                        Text(track.artist)
                            .font(.system(size: 14))
                            .foregroundStyle(Theme.textSecondary)
                            .lineLimit(1)
                    }
                    .id(track.id)
                    .transition(reduceMotion ? .opacity : .push(from: .bottom))
                    .animation(.spring(response: 0.45, dampingFraction: 0.85), value: track.id)
                    .opacity(appeared ? 1 : 0)
                    .offset(y: appeared || reduceMotion ? 0 : 24)
                }
            }
            .padding(.horizontal, 28)
            .padding(.top, 16)
            .padding(.bottom, 24)
        }
        .onAppear {
            tint.update(player.current?.thumbnailURL)
            withAnimation(reduceMotion ? .easeOut(duration: 0.25) : .spring(response: 0.62, dampingFraction: 0.8).delay(0.08)) {
                appeared = true
            }
            revealLive(after: 0.6)
        }
        .onChange(of: player.current?.videoId) { _, _ in tint.update(player.current?.thumbnailURL) }
        // 노래 → 뮤직비디오처럼 버전이 바뀌면 새 영상이 뜰 때까지 썸네일로 가린다
        .onChange(of: player.playingVideoId) { _, _ in
            withAnimation(.easeOut(duration: 0.2)) { liveVisible = false }
            revealLive(after: 1.0)
        }
    }

    private var versionLabel: String? {
        guard let current = player.current else { return nil }
        if !current.isVideo, player.isShowingVideoVersion { return "뮤직비디오" }
        if current.videoVersionId == nil { return "이 곡은 뮤직비디오가 없어요" }
        return nil
    }

    private func revealLive(after seconds: Double) {
        Task {
            try? await Task.sleep(for: .seconds(seconds))
            withAnimation(.easeInOut(duration: 0.45)) { liveVisible = true }
        }
    }

    /// 16:9 틀 (영상은 그 안에서 비율을 지켜 맞춰진다)
    private func fitted(in size: CGSize) -> CGSize {
        let aspect: CGFloat = 16 / 9
        let width = max(0, min(size.width, size.height * aspect))
        return CGSize(width: width, height: width / aspect)
    }

    private var videoFrame: some View {
        let showsVideo = player.isShowingVideoVersion
        return ZStack {
            VideoSurface(web: player.web)

            // 실제 영상이 뜨기 전까지, 그리고 영상이 없는 곡일 때의 그림
            if let track = player.current {
                let art = player.displayArt
                ZStack {
                    Color.black
                    if showsVideo {
                        RemoteImage(url: art.url, pointSize: 640)
                            .blur(radius: liveVisible ? 12 : 0)
                    } else {
                        RemoteImage(url: resized(track.thumbnailURL, to: 720), pointSize: 360, contentMode: .fit)
                            .clipShape(RoundedRectangle(cornerRadius: 8))
                            .padding(28)
                            .shadow(color: tint.color.opacity(0.5), radius: 30, y: 12)
                    }
                }
                .id(track.videoId + (showsVideo ? "-video" : "-song"))
                .opacity(showsVideo && liveVisible ? 0 : 1)
                .allowsHitTesting(false)
            }

            // 영상 위 클릭 = 재생/일시정지 (웹 페이지에 클릭이 닿지 않게 막는 층이기도 하다)
            Color.clear
                .contentShape(Rectangle())
                .onTapGesture {
                    player.togglePlayPause()
                    flashPauseBadge()
                }

            if showsPauseBadge {
                Image(systemName: player.isPlaying ? "play.fill" : "pause.fill")
                    .font(.system(size: 28, weight: .bold))
                    .foregroundStyle(.white)
                    .frame(width: 72, height: 72)
                    .background(Circle().fill(Color.black.opacity(0.55)))
                    .transition(.scale(scale: 0.7).combined(with: .opacity))
                    .allowsHitTesting(false)
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 14))
        .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(Color.white.opacity(0.08)))
        .shadow(color: .black.opacity(0.6), radius: 30, y: 16)
        .animation(.easeOut(duration: 0.3), value: showsVideo)
    }

    private func flashPauseBadge() {
        withAnimation(.spring(response: 0.3, dampingFraction: 0.7)) { showsPauseBadge = true }
        Task {
            try? await Task.sleep(for: .milliseconds(650))
            withAnimation(.easeOut(duration: 0.25)) { showsPauseBadge = false }
        }
    }
}

/// 원이 퍼지며 드러나는 전환. 원의 중심은 패널 왼쪽 아래(재생 막대의 아트 쪽).
struct IrisReveal: ViewModifier, @preconcurrency Animatable {
    var progress: CGFloat

    var animatableData: CGFloat {
        get { progress }
        set { progress = newValue }
    }

    func body(content: Content) -> some View {
        content.mask {
            GeometryReader { proxy in
                let center = CGPoint(x: 36, y: proxy.size.height - 20)
                let radius = hypot(proxy.size.width, proxy.size.height) * 1.05 * max(progress, 0.001)
                Circle()
                    .frame(width: radius * 2, height: radius * 2)
                    .position(center)
            }
        }
    }
}

extension AnyTransition {
    /// 영상 무대: 열 때는 원이 퍼지고, 닫을 때는 원이 재생 막대 쪽으로 오므라든다.
    static var videoStage: AnyTransition {
        .asymmetric(
            insertion: .modifier(active: IrisReveal(progress: 0), identity: IrisReveal(progress: 1)),
            removal: .modifier(active: IrisReveal(progress: 0), identity: IrisReveal(progress: 1))
                .combined(with: .opacity)
        )
    }
}
