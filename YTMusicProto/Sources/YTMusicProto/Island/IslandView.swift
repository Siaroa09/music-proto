import SwiftUI
import YTMCore

/// 노치 모양: 위는 화면 끝에 붙어 있고, 위쪽 양 끝은 메뉴 막대로 녹아드는 오목한 귀, 아래 모서리는 둥글다.
/// 귀·모서리 반지름도 애니메이션된다 (접힐 때 작게, 펼칠 때 크게).
struct NotchShape: Shape {
    var flare: CGFloat
    var bottomRadius: CGFloat

    var animatableData: AnimatablePair<CGFloat, CGFloat> {
        get { AnimatablePair(flare, bottomRadius) }
        set {
            flare = newValue.first
            bottomRadius = newValue.second
        }
    }

    func path(in rect: CGRect) -> Path {
        let t = max(min(flare, rect.width / 4, rect.height / 2), 0)
        let b = max(min(bottomRadius, (rect.width - t * 2) / 2, rect.height - t), 0)
        var path = Path()
        path.move(to: CGPoint(x: rect.minX, y: rect.minY))
        path.addQuadCurve(to: CGPoint(x: rect.minX + t, y: rect.minY + t), control: CGPoint(x: rect.minX + t, y: rect.minY))
        path.addLine(to: CGPoint(x: rect.minX + t, y: rect.maxY - b))
        path.addCurve(to: CGPoint(x: rect.minX + t + b, y: rect.maxY),
                      control1: CGPoint(x: rect.minX + t, y: rect.maxY - b * 0.45),
                      control2: CGPoint(x: rect.minX + t + b * 0.45, y: rect.maxY))
        path.addLine(to: CGPoint(x: rect.maxX - t - b, y: rect.maxY))
        path.addCurve(to: CGPoint(x: rect.maxX - t, y: rect.maxY - b),
                      control1: CGPoint(x: rect.maxX - t - b * 0.45, y: rect.maxY),
                      control2: CGPoint(x: rect.maxX - t, y: rect.maxY - b * 0.45))
        path.addLine(to: CGPoint(x: rect.maxX - t, y: rect.minY + t))
        path.addQuadCurve(to: CGPoint(x: rect.maxX, y: rect.minY), control: CGPoint(x: rect.maxX - t, y: rect.minY))
        path.closeSubpath()
        return path
    }
}

/// 노치 플레이어 화면.
/// - 접힘(compact): 노치 양옆으로 날개가 붙어 왼쪽엔 아트, 오른쪽엔 아트 색 이퀄라이저.
/// - 곡이 바뀌면(peek): 3초 동안 아래로 살짝 펼쳐 제목과 아티스트를 보여 준다.
/// - 포인터를 올리면(expanded): 아래로 크게 펼쳐 진행 막대와 이전·재생·다음, 집중 모드·앱 열기 버튼.
/// 모양은 튕기는 스프링으로 커지고 줄어들고, 안의 내용은 모양이 자리를 잡을 즈음 흐림이 걷히며 나타난다.
/// 접힌 상태에서는 재생 시각을 읽지 않아 시간이 흘러도 다시 그리지 않는다.
struct IslandView: View {
    let model: IslandModel
    let onOpenFocus: () -> Void
    let onOpenApp: () -> Void

    @Environment(PlayerModel.self) private var player
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var tint = ArtTint()

    var body: some View {
        let phase = model.phase
        let size = model.size(for: phase)
        let shape = NotchShape(flare: model.flare(for: phase), bottomRadius: model.bottomRadius(for: phase))

        ZStack(alignment: .top) {
            shape
                .fill(Color.black)
                .frame(width: size.width, height: size.height)
                .shadow(color: .black.opacity(phase == .expanded || phase == .peek ? 0.55 : 0), radius: 18, y: 8)

            content(phase)
                .id(phase)
                .transition(contentTransition)
                .frame(width: size.width - model.flare(for: phase) * 2, height: size.height, alignment: .top)
                .frame(width: size.width, height: size.height)
                .clipShape(shape)
        }
        .opacity(phase == .hidden ? 0 : 1)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.42, dampingFraction: 0.76), value: phase)
        .animation(.easeInOut(duration: 0.3), value: model.geometry)
        .preferredColorScheme(.dark)
        .onChange(of: player.current?.videoId, initial: true) { _, id in
            model.trackChanged(to: id)
            tint.update(player.current?.thumbnailURL)
        }
    }

    private var contentTransition: AnyTransition {
        if reduceMotion { return .opacity }
        return .asymmetric(
            insertion: .modifier(active: BlurFade(radius: 10, scale: 0.86), identity: BlurFade(radius: 0, scale: 1))
                .animation(.easeOut(duration: 0.28).delay(0.1)),
            removal: .modifier(active: BlurFade(radius: 6, scale: 0.92), identity: BlurFade(radius: 0, scale: 1))
                .animation(.easeIn(duration: 0.12))
        )
    }

    @ViewBuilder
    private func content(_ phase: IslandModel.Phase) -> some View {
        switch phase {
        case .hidden:
            Color.clear
        case .compact:
            compact
        case .peek:
            peek
        case .expanded:
            expanded
        }
    }

    // MARK: Compact

    private var compact: some View {
        let height = model.geometry.height
        let art = min(height - 10, 22)
        return HStack(spacing: 0) {
            artwork(size: art, radius: 6)
            Spacer(minLength: 0)
            Equalizer(isAnimating: player.isPlaying, color: tint.color.lighter, barWidth: 2.5, height: art * 0.6)
                .frame(width: art)
        }
        .padding(.horizontal, (height + 14 - art) / 2)
        .frame(height: height)
    }

    // MARK: Peek

    private var peek: some View {
        VStack(spacing: 0) {
            Color.clear.frame(height: model.geometry.height)
            HStack(spacing: 12) {
                artwork(size: 38, radius: 9)
                titles(titleSize: 14, artistSize: 12)
                Spacer(minLength: 8)
                Equalizer(isAnimating: player.isPlaying, color: tint.color.lighter, barWidth: 3, height: 16)
            }
            .padding(.horizontal, 20)
            .padding(.top, 4)
        }
    }

    // MARK: Expanded

    private var expanded: some View {
        VStack(spacing: 0) {
            Color.clear.frame(height: model.geometry.height)
            HStack(spacing: 14) {
                Button(action: onOpenApp) {
                    artwork(size: 58, radius: 12)
                }
                .buttonStyle(PressableStyle(scale: 0.94))
                .help("Music Proto 열기")
                titles(titleSize: 16, artistSize: 13)
                Spacer(minLength: 8)
                Equalizer(isAnimating: player.isPlaying, color: tint.color.lighter, barWidth: 3.5, height: 20)
            }
            .padding(.top, 8)

            IslandProgress()
                .padding(.top, 14)

            HStack(spacing: 0) {
                IslandIconButton(systemImage: "arrow.up.left.and.arrow.down.right", label: "집중 모드", action: onOpenFocus)
                Spacer()
                TransportButton(systemImage: "backward.end.fill", label: "이전 곡", size: 40, iconSize: 20) { player.previous() }
                playButton
                    .padding(.horizontal, 14)
                TransportButton(systemImage: "forward.end.fill", label: "다음 곡", size: 40, iconSize: 20) { player.next() }
                    .disabled(!player.hasNext)
                Spacer()
                IslandIconButton(systemImage: "macwindow", label: "Music Proto 열기", action: onOpenApp)
            }
            .padding(.top, 6)
        }
        .padding(.horizontal, 24)
    }

    private var playButton: some View {
        Button { player.togglePlayPause() } label: {
            ZStack {
                Circle().fill(Color.white)
                if player.isBuffering && !player.isPlaying {
                    ProgressView().controlSize(.small).tint(.black)
                } else {
                    Image(systemName: player.isPlaying ? "pause.fill" : "play.fill")
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(.black)
                        .offset(x: player.isPlaying ? 0 : 1)
                        .contentTransition(.symbolEffect(.replace.downUp))
                }
            }
            .frame(width: 40, height: 40)
            .contentShape(Circle())
        }
        .buttonStyle(PressableStyle(scale: 0.88))
        .accessibilityLabel(player.isPlaying ? "일시정지" : "재생")
    }

    // MARK: Pieces

    @ViewBuilder
    private func artwork(size: CGFloat, radius: CGFloat) -> some View {
        RemoteImage(url: player.displayArt.url, pointSize: max(size, 60))
            .id(player.displayArt.url)
            .transition(.opacity)
            .frame(width: size, height: size)
            .clipShape(RoundedRectangle(cornerRadius: radius))
    }

    @ViewBuilder
    private func titles(titleSize: CGFloat, artistSize: CGFloat) -> some View {
        if let track = player.current {
            VStack(alignment: .leading, spacing: 2) {
                Text(track.title)
                    .font(.system(size: titleSize, weight: .semibold))
                    .foregroundStyle(Theme.textPrimary)
                    .lineLimit(1)
                Text(track.artist)
                    .font(.system(size: artistSize))
                    .foregroundStyle(Theme.textSecondary)
                    .lineLimit(1)
            }
            .id(track.id)
            .transition(reduceMotion ? .opacity : .push(from: .bottom))
            .animation(.spring(response: 0.45, dampingFraction: 0.85), value: track.id)
        }
    }
}

/// 펼친 노치의 진행 막대 (펼쳤을 때만 있어서, 접혀 있을 땐 재생 시각 때문에 다시 그리는 일이 없다)
private struct IslandProgress: View {
    @Environment(PlayerModel.self) private var player
    @State private var scrubPreview: Double?

    var body: some View {
        let duration = max(player.duration, 0)
        let fraction = duration > 0 ? player.currentTime / duration : 0
        let shownTime = scrubPreview.map { $0 * duration } ?? player.currentTime
        HStack(spacing: 10) {
            Text(PlayerModel.clock(shownTime))
                .frame(width: 40, alignment: .leading)
            ScrubBar(value: fraction, isEnabled: duration > 0,
                     onPreview: { scrubPreview = $0 },
                     onCommit: { player.seek(to: $0 * duration) })
            Text(PlayerModel.clock(duration))
                .frame(width: 40, alignment: .trailing)
        }
        .font(.system(size: 11, weight: .medium).monospacedDigit())
        .foregroundStyle(Theme.textTertiary)
    }
}

/// 노치 안의 작은 아이콘 버튼
private struct IslandIconButton: View {
    let systemImage: String
    let label: String
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(isHovering ? Theme.textPrimary : Theme.textSecondary)
                .frame(width: 32, height: 32)
                .background(Circle().fill(isHovering ? Theme.fill : Color.white.opacity(0.06)))
                .contentShape(Circle())
        }
        .buttonStyle(PressableStyle(scale: 0.9))
        .onHover { isHovering = $0 }
        .help(label)
        .accessibilityLabel(label)
    }
}

/// 흐림 + 크기 + 투명도를 함께 바꾸는 전환
private struct BlurFade: ViewModifier {
    let radius: CGFloat
    let scale: CGFloat

    func body(content: Content) -> some View {
        content
            .blur(radius: radius)
            .scaleEffect(scale, anchor: .top)
            .opacity(radius == 0 ? 1 : 0)
    }
}

private extension Color {
    /// 검은 노치 위에서도 보이게 아트 색을 밝힌다
    var lighter: Color {
        let ns = NSColor(self).usingColorSpace(.sRGB) ?? .white
        var hue: CGFloat = 0, saturation: CGFloat = 0, brightness: CGFloat = 0, alpha: CGFloat = 0
        ns.getHue(&hue, saturation: &saturation, brightness: &brightness, alpha: &alpha)
        return Color(hue: Double(hue), saturation: Double(min(saturation, 0.75)), brightness: Double(max(brightness, 0.85)))
    }
}
