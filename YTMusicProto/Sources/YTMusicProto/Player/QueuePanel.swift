import SwiftUI
import YTMCore

/// 오른쪽 재생목록 패널. 이 앱의 대표 장면:
/// 1. 패널이 오른쪽에서 스프링으로 밀려 들어오고 본문이 자리를 내준다.
/// 2. 재생 막대의 아트가 패널 위쪽의 큰 아트 자리로 날아온다 (matchedGeometryEffect).
/// 3. 그 뒤에서 아트 색으로 만든 오로라가 피어나 천천히 돈다.
/// 4. 곡 목록이 한 줄씩 미끄러져 들어오고(블러가 걷히며), "지금 재생 중" 강조는 곡이 바뀔 때 목록을 따라 미끄러진다.
/// Reduce Motion이면 이동·블러 없이 페이드만 남는다.
struct QueuePanel: View {
    let artNamespace: Namespace.ID
    let onClose: () -> Void

    @Environment(PlayerModel.self) private var player
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Namespace private var rowNamespace
    @State private var tint = ArtTint()
    @State private var appeared = false

    @Namespace private var tabNamespace

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            header
            ZStack(alignment: .top) {
                if player.panelTab == .queue {
                    queueTab
                        .transition(reduceMotion ? .opacity : .asymmetric(
                            insertion: .offset(x: -40).combined(with: .opacity),
                            removal: .offset(x: -40).combined(with: .opacity)))
                } else {
                    lyricsTab
                        .transition(reduceMotion ? .opacity : .asymmetric(
                            insertion: .offset(x: 40).combined(with: .opacity),
                            removal: .offset(x: 40).combined(with: .opacity)))
                }
            }
            .frame(maxHeight: .infinity, alignment: .top)
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .background {
            // 패널 전체에 깔리는 빛. 위는 진하고 아래 목록 쪽은 은은하게.
            Aurora(base: tint.color, isAnimating: player.isPlaying)
                .opacity(appeared ? 0.85 : 0)
                .scaleEffect(appeared || reduceMotion ? 1 : 0.6, anchor: .top)
                .mask(LinearGradient(stops: [.init(color: .black, location: 0),
                                             .init(color: .black.opacity(0.55), location: 0.55),
                                             .init(color: .black.opacity(0.2), location: 1)],
                                     startPoint: .top, endPoint: .bottom))
                .overlay(LinearGradient(colors: [.clear, Theme.panel.opacity(0.55)], startPoint: .center, endPoint: .bottom))
                .allowsHitTesting(false)
        }
        .background(Theme.panel)
        .clipShape(RoundedRectangle(cornerRadius: Theme.panelRadius))
        .onAppear {
            tint.update(player.current?.thumbnailURL)
            withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .easeOut(duration: 0.9)) { appeared = true }
        }
        .onChange(of: player.current?.videoId) { _, _ in tint.update(player.current?.thumbnailURL) }
    }

    // MARK: Header (tabs)

    private var header: some View {
        HStack(spacing: 4) {
            ForEach(PanelTab.allCases, id: \.self) { tab in
                PanelTabButton(title: tab.title, isSelected: player.panelTab == tab, namespace: tabNamespace) {
                    withAnimation(reduceMotion ? .easeOut(duration: 0.15) : .spring(response: 0.42, dampingFraction: 0.86)) {
                        player.panelTab = tab
                    }
                }
            }
            Spacer()
            CircleIconButton(systemImage: "xmark", label: "패널 닫기", size: 28, filled: true, action: onClose)
        }
        .padding(.leading, 12)
        .padding(.trailing, 14)
        .padding(.top, 12)
        .padding(.bottom, 10)
    }

    // MARK: Tabs

    private var queueTab: some View {
        VStack(alignment: .leading, spacing: 0) {
            hero
            if let title = player.queueTitle, !title.isEmpty {
                Text("재생 중 · \(title)")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(Theme.textSecondary)
                    .lineLimit(1)
                    .padding(.horizontal, 20)
                    .padding(.top, 16)
                    .padding(.bottom, 6)
            } else {
                Spacer().frame(height: 14)
            }
            list
        }
    }

    /// 가사 탭: 위쪽에 작은 지금 곡(아트는 큰 아트 자리에서 여기로 날아온다) + 가사
    private var lyricsTab: some View {
        VStack(alignment: .leading, spacing: 0) {
            if let track = player.current {
                HStack(spacing: 12) {
                    RemoteImage(url: player.displayArt.url, pointSize: 96)
                        .id(player.displayArt.url)
                        .transition(.opacity)
                        .frame(width: 52 * player.displayArt.aspect, height: 52)
                        .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.55, dampingFraction: 0.8),
                                   value: player.displayArt.aspect)
                        .clipShape(RoundedRectangle(cornerRadius: 6))
                        .matchedGeometryEffect(id: "nowArt", in: artNamespace)
                        .shadow(color: tint.color.opacity(0.5), radius: 12, y: 6)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(track.title)
                            .font(.system(size: 15, weight: .bold))
                            .foregroundStyle(Theme.textPrimary)
                            .lineLimit(1)
                        Text(track.artist)
                            .font(.system(size: 12))
                            .foregroundStyle(Theme.textSecondary)
                            .lineLimit(1)
                    }
                    .id(track.id)
                    .transition(reduceMotion ? .opacity : .push(from: .bottom))
                    Spacer(minLength: 0)
                }
                .padding(.horizontal, 20)
                .padding(.bottom, 6)
                .animation(.spring(response: 0.45, dampingFraction: 0.85), value: track.id)
            }
            LyricsView()
        }
    }

    // MARK: Hero

    @ViewBuilder
    private var hero: some View {
        if let track = player.current {
            VStack(alignment: .leading, spacing: 14) {
                RemoteImage(url: resized(player.displayArt.url, to: 640), pointSize: 320)
                    .id(player.displayArt.url)
                    .transition(reduceMotion ? .opacity : .asymmetric(
                        insertion: .scale(scale: 1.06).combined(with: .opacity),
                        removal: .scale(scale: 0.94).combined(with: .opacity)))
                    // 노래는 정사각형, 영상은 16:9. 곡이 바뀌면 틀이 그 비율로 부드럽게 줄었다 늘어나고
                    // 아래 제목·목록이 함께 따라 움직인다.
                    .aspectRatio(player.displayArt.aspect, contentMode: .fit)
                    .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.55, dampingFraction: 0.8),
                               value: player.displayArt.aspect)
                    .clipShape(RoundedRectangle(cornerRadius: 10))
                    .matchedGeometryEffect(id: "nowArt", in: artNamespace)
                    // 아트 색으로 번지는 빛
                    .shadow(color: tint.color.opacity(0.55), radius: 34, y: 16)
                    .padding(.horizontal, 8)

                VStack(alignment: .leading, spacing: 4) {
                    Text(track.title)
                        .font(.system(size: 20, weight: .bold))
                        .tracking(-0.3)
                        .foregroundStyle(Theme.textPrimary)
                        .lineLimit(2)
                    Text([track.artist, track.album].compactMap { $0 }.joined(separator: " • "))
                        .font(.system(size: 13))
                        .foregroundStyle(Theme.textSecondary)
                        .lineLimit(1)
                }
                .id(track.id)
                .transition(reduceMotion ? .opacity : .push(from: .bottom))
            }
            .padding(.horizontal, 20)
            .animation(.spring(response: 0.5, dampingFraction: 0.84), value: track.id)
        }
    }

    // MARK: List

    private var list: some View {
        ScrollViewReader { proxy in
            ScrollView(.vertical) {
                LazyVStack(spacing: 2) {
                    ForEach(Array(player.queue.enumerated()), id: \.element.id) { index, track in
                        let rank = index - (player.currentIndex ?? 0)
                        QueueRow(
                            track: track,
                            isCurrent: index == player.currentIndex,
                            isPlayed: index < (player.currentIndex ?? 0),
                            isPlaying: player.isPlaying,
                            highlightNamespace: rowNamespace
                        ) {
                            withAnimation(.spring(response: 0.4, dampingFraction: 0.85)) { player.start(at: index) }
                        }
                        .id(track.id)
                        .opacity(appeared ? 1 : 0)
                        .offset(x: appeared || reduceMotion ? 0 : 36)
                        .blur(radius: appeared || reduceMotion ? 0 : 6)
                        .animation(
                            reduceMotion
                                ? .easeOut(duration: 0.2)
                                : .spring(response: 0.55, dampingFraction: 0.82).delay(0.12 + Double(min(max(rank, 0), 12)) * 0.035),
                            value: appeared
                        )
                    }
                }
                .padding(.horizontal, 10)
                .padding(.bottom, 16)
                .animation(.spring(response: 0.45, dampingFraction: 0.86), value: player.currentIndex)
            }
            .scrollIndicators(.never)
            .onAppear { scrollToCurrent(proxy, animated: false) }
            .onChange(of: player.currentIndex) { _, _ in scrollToCurrent(proxy, animated: true) }
        }
    }

    private func scrollToCurrent(_ proxy: ScrollViewProxy, animated: Bool) {
        guard let track = player.current else { return }
        if animated {
            withAnimation(.spring(response: 0.5, dampingFraction: 0.9)) { proxy.scrollTo(track.id, anchor: .top) }
        } else {
            proxy.scrollTo(track.id, anchor: .top)
        }
    }
}

/// 재생목록 한 줄. 지금 곡은 흰 10% 알약 위에 빨간 이퀄라이저, 지난 곡은 흐리게.
struct QueueRow: View {
    let track: QueueTrack
    let isCurrent: Bool
    let isPlayed: Bool
    let isPlaying: Bool
    let highlightNamespace: Namespace.ID
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 12) {
                RemoteImage(url: track.thumbnailURL, pointSize: 44)
                    .frame(width: 44, height: 44)
                    .overlay {
                        if isCurrent {
                            ZStack {
                                Color.black.opacity(0.45)
                                Equalizer(isAnimating: isPlaying, height: 16)
                            }
                            .transition(.opacity)
                        } else if isHovering {
                            ZStack {
                                Color.black.opacity(0.45)
                                Image(systemName: "play.fill").font(.system(size: 14, weight: .bold)).foregroundStyle(.white)
                            }
                        }
                    }
                    .clipShape(RoundedRectangle(cornerRadius: 4))

                VStack(alignment: .leading, spacing: 2) {
                    Text(track.title)
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(isCurrent ? Theme.accent : Theme.textPrimary)
                        .lineLimit(1)
                    Text(track.artist)
                        .font(.system(size: 12))
                        .foregroundStyle(Theme.textSecondary)
                        .lineLimit(1)
                }
                Spacer(minLength: 0)
                if let length = track.length {
                    Text(length)
                        .font(.system(size: 11, weight: .medium).monospacedDigit())
                        .foregroundStyle(Theme.textTertiary)
                }
            }
            .padding(.horizontal, 8)
            .frame(height: 56)
            .background {
                if isCurrent {
                    RoundedRectangle(cornerRadius: 8)
                        .fill(Theme.fill)
                        .matchedGeometryEffect(id: "nowPlayingRow", in: highlightNamespace)
                } else if isHovering {
                    RoundedRectangle(cornerRadius: 8).fill(Theme.hover)
                }
            }
            .opacity(isPlayed && !isHovering ? 0.5 : 1)
            .contentShape(RoundedRectangle(cornerRadius: 8))
        }
        .buttonStyle(PressableStyle(scale: 0.98))
        .focusRing(RoundedRectangle(cornerRadius: 8))
        .onHover { hovering in withAnimation(.easeOut(duration: 0.12)) { isHovering = hovering } }
        .help("\(track.title)\n\(track.artist)")
        .accessibilityAddTraits(isCurrent ? .isSelected : [])
    }
}

/// 패널 탭 버튼. 고른 탭 아래 흰 막대가 탭 사이를 미끄러진다.
private struct PanelTabButton: View {
    let title: String
    let isSelected: Bool
    let namespace: Namespace.ID
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            VStack(spacing: 6) {
                Text(title)
                    .font(.system(size: 14, weight: isSelected ? .bold : .semibold))
                    .foregroundStyle(isSelected || isHovering ? Theme.textPrimary : Theme.textSecondary)
                ZStack {
                    Capsule().fill(Color.clear).frame(height: 2)
                    if isSelected {
                        Capsule().fill(Color.white)
                            .frame(height: 2)
                            .matchedGeometryEffect(id: "tabUnderline", in: namespace)
                    }
                }
            }
            .padding(.horizontal, 10)
            .padding(.top, 6)
            .fixedSize()
            .contentShape(Rectangle())
        }
        .buttonStyle(PressableStyle(scale: 0.96))
        .focusRing(RoundedRectangle(cornerRadius: 6))
        .onHover { hovering in withAnimation(.easeOut(duration: 0.12)) { isHovering = hovering } }
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
}
