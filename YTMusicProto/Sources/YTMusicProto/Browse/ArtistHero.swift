import SwiftUI
import YTMCore

/// 아티스트 페이지 머리: 넓은 배너 한 장 위에 큰 이름, 월간 청취자·구독자, 셔플·믹스.
/// - 처음 열면 배너가 살짝 확대·흐림에서 제자리로 내려앉고, 이름과 버튼이 아래에서 떠오른다.
/// - 스크롤하면 배너가 본문보다 느리게 올라가며 어두워진다.
/// Reduce Motion이면 움직임 없이 페이드만.
struct ArtistHero: View {
    let header: ArtistHeader
    let progress: HeaderProgress

    @Environment(\.itemAction) private var action
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    @State private var banner: DecodedImage?
    @State private var backIn = false
    @State private var nameIn = false

    var body: some View {
        HeroFrame {
            GeometryReader { proxy in
                let size = proxy.size
                let scroll = reduceMotion ? 0 : min(progress.heroOffset, size.height)
                ZStack(alignment: .bottomLeading) {
                    Theme.panel
                    if let banner {
                        Placement(image: banner.cgImage, in: size).image(banner.cgImage)
                            .scaleEffect((backIn ? 1.0 : 1.14) + scroll / size.height * 0.1, anchor: .top)
                            .blur(radius: backIn || reduceMotion ? 0 : 18)
                            .opacity(backIn ? 1 : 0)
                            .offset(y: scroll * 0.5)
                    } else if header.bannerURL == nil {
                        avatarFallback
                    }
                    shade
                    name(size, scroll: scroll)
                    // 스크롤할수록 배너가 어두워지며 본문으로 넘어간다
                    Color.black.opacity(Double(scroll / size.height) * 0.75)
                        .allowsHitTesting(false)
                    controls
                        .padding(.horizontal, Theme.contentInset)
                        .padding(.bottom, 26)
                        .opacity(1 - Double(scroll / (size.height * 0.5)))
                }
                .frame(width: size.width, height: size.height)
                .clipped()
            }
        }
        .task(id: header.bannerURL) { await load() }
    }

    // MARK: Pieces

    /// 글씨가 읽히게: 아래로 패널색, 왼쪽으로 살짝 어둡게, 위는 위 막대 버튼이 보이게.
    private var shade: some View {
        ZStack {
            LinearGradient(stops: [.init(color: .clear, location: 0.3), .init(color: Theme.panel.opacity(0.75), location: 0.78),
                                   .init(color: Theme.panel, location: 1)],
                           startPoint: .top, endPoint: .bottom)
            LinearGradient(colors: [.black.opacity(0.4), .clear], startPoint: .leading, endPoint: UnitPoint(x: 0.6, y: 0.5))
            LinearGradient(colors: [.black.opacity(0.35), .clear], startPoint: .top, endPoint: UnitPoint(x: 0.5, y: 0.3))
        }
        .allowsHitTesting(false)
    }

    private func name(_ size: CGSize, scroll: CGFloat) -> some View {
        Text(header.name)
            .font(.system(size: min(max(size.width * 0.085, 56), 104), weight: .black))
            .tracking(-2)
            .foregroundStyle(.white)
            .lineLimit(1)
            .minimumScaleFactor(0.5)
            .shadow(color: .black.opacity(0.35), radius: 16, y: 4)
            .padding(.horizontal, Theme.contentInset)
            .padding(.bottom, 108)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
            .offset(y: (nameIn ? 0 : 36) + scroll * 0.25)
            .opacity(nameIn ? 1 - Double(scroll / (size.height * 0.7)) : 0)
            .allowsHitTesting(false)
    }

    /// 배너가 없는 채널: 동그란 사진을 크게 띄운다.
    private var avatarFallback: some View {
        ZStack(alignment: .bottomLeading) {
            if let avatar = header.avatarURL {
                WashImage(url: avatar).opacity(0.5)
                RemoteImage(url: avatar, pointSize: 200)
                    .frame(width: 200, height: 200)
                    .clipShape(Circle())
                    .padding(.leading, Theme.contentInset)
                    .padding(.bottom, 108)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
                    .opacity(nameIn ? 1 : 0)
                    .scaleEffect(nameIn ? 1 : 0.9)
            }
        }
    }

    /// 이름 아래: 월간 청취자 · 구독자, 셔플 · 믹스
    private var controls: some View {
        VStack(alignment: .leading, spacing: 14) {
            let stats = [header.monthlyListeners, header.subscribers].compactMap { $0 }
            if !stats.isEmpty {
                Text(stats.joined(separator: "  ·  "))
                    .font(.system(size: 14, weight: .semibold))
                    .foregroundStyle(.white.opacity(0.85))
                    .shadow(color: .black.opacity(0.4), radius: 6)
            }
            HStack(spacing: 10) {
                if let shuffle = header.shuffle {
                    HeroButton(title: "셔플", systemImage: "shuffle", prominent: true) {
                        action.play(Self.item(header.name, shuffle))
                    }
                }
                if let radio = header.radio {
                    HeroButton(title: "믹스", systemImage: "dot.radiowaves.left.and.right", prominent: false) {
                        action.play(Self.item("\(header.name) 믹스", radio))
                    }
                }
            }
        }
        .opacity(nameIn ? 1 : 0)
        .offset(y: nameIn ? 0 : 20)
    }

    private static func item(_ title: String, _ target: PlayTarget) -> MediaItem {
        MediaItem(title: title, subtitle: "", thumbnailURL: nil, kind: .playlist, play: target)
    }

    // MARK: Loading

    private func load() async {
        guard let url = header.bannerURL,
              let image = await ImageStore.shared.image(for: url, maxPixels: 1920)
        else {
            withAnimation(.spring(response: 0.6, dampingFraction: 0.85)) { nameIn = true }
            return
        }
        banner = image
        if reduceMotion {
            withAnimation(.easeOut(duration: 0.3)) { backIn = true; nameIn = true }
        } else {
            withAnimation(.easeOut(duration: 1.0)) { backIn = true }
            withAnimation(.spring(response: 0.7, dampingFraction: 0.82).delay(0.25)) { nameIn = true }
        }
    }
}

/// 배너 높이: 패널 폭 ÷ 2.4 (배너 원본 비율)를 380…520으로 묶는다.
private struct HeroFrame: Layout {
    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let width = proposal.width ?? 900
        return CGSize(width: width, height: min(max(width / 2.4, 380), 520))
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        for subview in subviews {
            subview.place(at: bounds.origin, proposal: ProposedViewSize(bounds.size))
        }
    }
}

/// 배너를 꽉 채우되 위쪽을 조금 더 남겨 얼굴이 잘리지 않게 놓는다.
private struct Placement {
    let size: CGSize
    let drawSize: CGSize
    let center: CGPoint

    init(image: CGImage, in size: CGSize) {
        let imageSize = CGSize(width: image.width, height: image.height)
        let scale = max(size.width / imageSize.width, size.height / imageSize.height)
        let draw = CGSize(width: imageSize.width * scale, height: imageSize.height * scale)
        self.size = size
        self.drawSize = draw
        self.center = CGPoint(x: size.width / 2, y: draw.height / 2 - (draw.height - size.height) * 0.3)
    }

    func image(_ cgImage: CGImage) -> some View {
        Image(decorative: cgImage, scale: 1)
            .resizable()
            .interpolation(.high)
            .frame(width: drawSize.width, height: drawSize.height)
            .position(center)
            .frame(width: size.width, height: size.height)
    }
}

/// 배너 위 셔플(흰색)·믹스(유리) 버튼
private struct HeroButton: View {
    let title: String
    let systemImage: String
    let prominent: Bool
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            Label(title, systemImage: systemImage)
                .font(.system(size: 14, weight: .bold))
                .foregroundStyle(prominent ? Color.black : Color.white)
                .padding(.horizontal, 18)
                .frame(height: 38)
                .background {
                    if prominent {
                        Capsule().fill(Color.white.opacity(isHovering ? 0.88 : 1))
                    } else {
                        Capsule().fill(.ultraThinMaterial)
                        Capsule().fill(Color.white.opacity(isHovering ? 0.16 : 0.06))
                    }
                }
                .overlay(Capsule().strokeBorder(Color.white.opacity(prominent ? 0 : 0.3)))
                .contentShape(Capsule())
        }
        .buttonStyle(PressableStyle(scale: 0.95))
        .focusRing(Capsule())
        .onHover { hovering in withAnimation(.easeOut(duration: 0.15)) { isHovering = hovering } }
    }
}
