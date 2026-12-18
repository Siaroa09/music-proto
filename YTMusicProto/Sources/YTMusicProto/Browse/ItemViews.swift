import AppKit
import SwiftUI
import YTMCore

/// 항목을 눌렀을 때: 앱 안 페이지면 밀어 넣고, 재생할 수 있으면 재생하고, 아니면 music.youtube.com에서 연다.
struct ItemAction: Sendable {
    let open: @MainActor @Sendable (MediaItem) -> Void
    let play: @MainActor @Sendable (MediaItem) -> Void
}

private struct ItemActionKey: EnvironmentKey {
    static let defaultValue = ItemAction(open: { _ in }, play: { _ in })
}

extension EnvironmentValues {
    var itemAction: ItemAction {
        get { self[ItemActionKey.self] }
        set { self[ItemActionKey.self] = newValue }
    }
}

// MARK: - Shared menu

/// 카드·곡 행 공통 우클릭 메뉴 (Mac 음악 앱의 기본 동작)
struct ItemContextMenu: ViewModifier {
    let item: MediaItem
    @Environment(\.itemAction) private var action
    @Environment(\.openURL) private var openURL

    func body(content: Content) -> some View {
        content
            .contextMenu {
                if item.play != nil {
                    Button("재생") { action.play(item) }
                }
                if item.endpoint != nil {
                    Button("열기") { action.open(item) }
                }
                if let url = item.webURL {
                    Button(item.videoId != nil ? "YouTube Music에서 재생" : "YouTube Music에서 열기") { openURL(url) }
                    Divider()
                    Button("링크 복사") {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(url.absoluteString, forType: .string)
                    }
                }
            }
            .accessibilityAction(named: "YouTube Music에서 열기") {
                if let url = item.webURL { openURL(url) }
            }
    }
}

// MARK: - Card

/// 앨범·재생목록·믹스·아티스트·영상 카드.
/// 포인터를 올리거나 키보드로 고르면 카드 바탕이 살짝 올라오고, 아트가 어두워지며, 빨간 재생 버튼이 아래에서 올라온다.
struct MediaCard: View {
    let item: MediaItem
    var width: CGFloat = Theme.cardWidth
    /// 격자에서는 영상(16:9)도 정사각형으로 잘라 줄을 맞춘다.
    var uniform = false

    private enum Focus: Hashable { case card, play }

    @Environment(\.itemAction) private var action
    @Environment(\.openURL) private var openURL
    @Environment(Ambient.self) private var ambient
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(PlayerModel.self) private var player
    @State private var isHovering = false
    @FocusState private var focus: Focus?

    private var isWide: Bool { item.shape == .wide && !uniform }
    private var artWidth: CGFloat { isWide ? Theme.wideCardWidth : width }
    private var artHeight: CGFloat { isWide ? Theme.wideCardWidth * 9 / 16 : width }
    private var playSize: CGFloat { isWide ? 44 : 42 }
    private var keyboardFocus: Focus? { FocusVisibility.shared.isKeyboard ? focus : nil }
    /// 포인터가 올라와 있거나 키보드로 카드·재생 버튼을 고른 상태
    private var isActive: Bool { isHovering || keyboardFocus != nil }

    var body: some View {
        Button { action.open(item) } label: {
            VStack(alignment: .leading, spacing: 10) {
                art
                VStack(alignment: .leading, spacing: 3) {
                    Text(item.title)
                        .font(Theme.cardTitle)
                        .foregroundStyle(Theme.textPrimary)
                        .lineLimit(2)
                    if !item.subtitle.isEmpty {
                        Text(item.subtitle)
                            .font(Theme.cardSubtitle)
                            .foregroundStyle(Theme.textSecondary)
                            .lineLimit(2)
                    }
                }
                .multilineTextAlignment(item.shape == .circle ? .center : .leading)
                .frame(maxWidth: .infinity, alignment: item.shape == .circle ? .center : .leading)
            }
            .frame(width: artWidth)
            .padding(10)
            .background(RoundedRectangle(cornerRadius: 10).fill(isActive ? Theme.hover : .clear))
            .contentShape(RoundedRectangle(cornerRadius: 10))
        }
        .buttonStyle(PressableStyle())
        .focusEffectDisabled()
        .focused($focus, equals: .card)
        .overlay(
            RoundedRectangle(cornerRadius: 10)
                .strokeBorder(Color.white.opacity(keyboardFocus == .card ? 0.9 : 0), lineWidth: 2)
                .allowsHitTesting(false)
        )
        .overlay(alignment: item.shape == .circle ? .top : .topTrailing) { playOverlay }
        .animation(reduceMotion ? .easeOut(duration: 0.15) : .spring(response: 0.32, dampingFraction: 0.78), value: isActive)
        .onHover { hovering in
            withAnimation(.easeOut(duration: 0.18)) { isHovering = hovering }
            ambient.hover(item.thumbnailURL, isActive: hovering)
        }
        .onDisappear { if isHovering { isHovering = false; ambient.hover(nil, isActive: false) } }
        .modifier(ItemContextMenu(item: item))
        .help(item.subtitle.isEmpty ? item.title : "\(item.title)\n\(item.subtitle)")
        .accessibilityHint(item.endpoint != nil ? "앱에서 열기" : "YouTube Music에서 열기")
    }

    private var art: some View {
        RemoteImage(url: item.thumbnailURL, pointSize: max(artWidth, artHeight))
            .frame(width: artWidth, height: artHeight)
            .overlay(Color.black.opacity(isActive ? 0.22 : 0))
            .clipShape(artShape)
            .overlay(alignment: item.shape == .circle ? .top : .topLeading) {
                if player.isCurrent(item) {
                    // 지금 재생 중인 카드: 아트 모서리에 살아 있는 막대
                    Equalizer(isAnimating: player.isPlaying, color: .white, barWidth: 3, height: 12)
                        .padding(.horizontal, 8)
                        .padding(.vertical, 6)
                        .background(Capsule().fill(Theme.accent))
                        .padding(8)
                        .transition(.scale(scale: 0.5).combined(with: .opacity))
                }
            }
            .animation(.spring(response: 0.35, dampingFraction: 0.75), value: player.isCurrent(item))
    }

    /// 재생 버튼은 카드 버튼 밖(겹친 층)에 두어 Tab으로 따로 닿을 수 있게 한다.
    @ViewBuilder
    private var playOverlay: some View {
        if isActive, item.play != nil || item.webURL != nil, item.kind != .navigation {
            PlayButton(size: playSize, isFocusVisible: keyboardFocus == .play) {
                if item.play != nil { action.play(item) } else if let url = item.webURL { openURL(url) }
            }
            .focused($focus, equals: .play)
            // 카드 안쪽 여백 10 + 아트 아래쪽 모서리에서 안으로 들인 자리
            .padding(.top, 10 + artHeight - playSize - (item.shape == .circle ? 4 : 10))
            .padding(.trailing, item.shape == .circle ? 0 : 20)
            .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 8)))
        }
    }

    private var artShape: AnyShape {
        item.shape == .circle ? AnyShape(Circle()) : AnyShape(RoundedRectangle(cornerRadius: Theme.artRadius))
    }
}

/// 빨간 원 + 흰 재생 아이콘. 재생은 아직 없어서 music.youtube.com에서 연다.
struct PlayButton: View {
    var size: CGFloat = 42
    var isFocusVisible = false
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            Image(systemName: "play.fill")
                .font(.system(size: size * 0.4, weight: .bold))
                .foregroundStyle(.white)
                .offset(x: size * 0.03)
                .frame(width: size, height: size)
                .background(Circle().fill(Theme.accent))
                .overlay(Circle().strokeBorder(Color.white.opacity(isFocusVisible ? 0.95 : 0), lineWidth: 2))
                .scaleEffect(isHovering ? 1.06 : 1)
                .shadow(color: .black.opacity(0.45), radius: 10, y: 6)
                .contentShape(Circle())
        }
        .buttonStyle(PressableStyle(scale: 0.9))
        .focusEffectDisabled()
        .onHover { hovering in withAnimation(.easeOut(duration: 0.15)) { isHovering = hovering } }
        .help("재생")
        .accessibilityLabel("재생")
    }
}

// MARK: - Row

/// 곡 한 줄 ("노래 믹스", 기록). 포인터를 올리면 바탕이 올라오고 썸네일 위에 재생 아이콘이 뜬다.
struct SongRow: View {
    let item: MediaItem
    var width: CGFloat?

    @Environment(\.itemAction) private var action
    @Environment(Ambient.self) private var ambient
    @Environment(PlayerModel.self) private var player
    @State private var isHovering = false

    var body: some View {
        let isCurrent = player.isCurrent(item)
        Button { action.open(item) } label: {
            HStack(spacing: 14) {
                RemoteImage(url: item.thumbnailURL, pointSize: 48)
                    .frame(width: 48, height: 48)
                    .overlay {
                        if isCurrent {
                            ZStack {
                                Color.black.opacity(0.5)
                                Equalizer(isAnimating: player.isPlaying, height: 16)
                            }
                            .transition(.opacity)
                        } else if isHovering && item.playsOnClick {
                            ZStack {
                                Color.black.opacity(0.5)
                                Image(systemName: "play.fill")
                                    .font(.system(size: 16, weight: .bold))
                                    .foregroundStyle(.white)
                            }
                            .transition(.opacity)
                        }
                    }
                    .clipShape(item.shape == .circle ? AnyShape(Circle()) : AnyShape(RoundedRectangle(cornerRadius: 4)))

                VStack(alignment: .leading, spacing: 3) {
                    Text(item.title)
                        .font(Theme.rowTitle)
                        .foregroundStyle(isCurrent ? Theme.accent : Theme.textPrimary)
                        .lineLimit(1)
                    Text(item.subtitle)
                        .font(Theme.rowSubtitle)
                        .foregroundStyle(Theme.textSecondary)
                        .lineLimit(1)
                }
                Spacer(minLength: 0)
                // 앨범·아티스트·재생목록 행은 누르면 페이지가 열린다는 표시
                if item.endpoint != nil && !item.playsOnClick {
                    Image(systemName: "chevron.right")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(Theme.textTertiary)
                        .opacity(isHovering ? 1 : 0)
                        .padding(.trailing, 6)
                }
            }
            .padding(.horizontal, 8)
            .frame(width: width, height: 60)
            .background(RoundedRectangle(cornerRadius: 8).fill(isHovering ? Theme.hover : .clear))
            .contentShape(RoundedRectangle(cornerRadius: 8))
        }
        .buttonStyle(PressableStyle(scale: 0.985))
        .focusRing(RoundedRectangle(cornerRadius: 8))
        .onHover { hovering in
            withAnimation(.easeOut(duration: 0.15)) { isHovering = hovering }
            ambient.hover(item.thumbnailURL, isActive: hovering)
        }
        .onDisappear { if isHovering { isHovering = false; ambient.hover(nil, isActive: false) } }
        .modifier(ItemContextMenu(item: item))
        .help("\(item.title)\n\(item.subtitle)")
    }
}

// MARK: - Navigation tile

/// 둘러보기의 장르·무드 버튼. 유튜브의 색 띠를 Spotify의 "모두 둘러보기" 타일처럼 면 전체 색으로 쓴다.
/// 색이 없는 버튼(최신 음악·차트·분위기 및 장르)은 유튜브가 주는 아이콘 종류를 SF Symbol로 바꿔 단다.
struct NavigationTile: View {
    let item: MediaItem
    /// nil이면 격자 칸을 꽉 채운다.
    var width: CGFloat? = 200

    @Environment(\.itemAction) private var action
    @State private var isHovering = false

    private var tint: Color? { item.stripeColor.map(Color.init(argb:)) }

    private var symbol: String? {
        switch item.iconType {
        case nil: nil
        case "MUSIC_NEW_RELEASE": "sparkles"
        case "TRENDING_UP": "chart.line.uptrend.xyaxis"
        case "STICKER_EMOTICON": "face.smiling"
        default: "music.note"
        }
    }

    var body: some View {
        Button { action.open(item) } label: {
            HStack(spacing: 12) {
                if let symbol {
                    Image(systemName: symbol)
                        .font(.system(size: 18, weight: .semibold))
                        .frame(width: 22)
                }
                Text(item.title)
                    .font(.system(size: 15, weight: .bold))
                    .lineLimit(2)
                    .multilineTextAlignment(.leading)
                Spacer(minLength: 0)
            }
            .foregroundStyle(.white)
            .padding(.horizontal, 16)
            .frame(width: width, height: 60)
            .frame(maxWidth: width == nil ? .infinity : nil)
            .background(background)
            .overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(border))
            .contentShape(RoundedRectangle(cornerRadius: 10))
        }
        .buttonStyle(PressableStyle(scale: 0.96))
        .focusRing(RoundedRectangle(cornerRadius: 10))
        .onHover { hovering in withAnimation(.easeOut(duration: 0.15)) { isHovering = hovering } }
    }

    @ViewBuilder
    private var background: some View {
        if let tint {
            RoundedRectangle(cornerRadius: 10).fill(
                LinearGradient(
                    colors: [tint.opacity(isHovering ? 0.75 : 0.6), tint.opacity(isHovering ? 0.45 : 0.32)],
                    startPoint: .topLeading, endPoint: .bottomTrailing
                )
            )
        } else {
            RoundedRectangle(cornerRadius: 10).fill(isHovering ? Theme.fillHover : Theme.fill)
        }
    }

    private var border: Color {
        if tint == nil { return isHovering ? Color.white.opacity(0.3) : Theme.hairline }
        return Color.white.opacity(isHovering ? 0.18 : 0.08)
    }
}
