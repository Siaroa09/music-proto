import SwiftUI
import YTMCore

/// 아래쪽 재생 막대: 지금 곡 · 컨트롤과 진행 막대 · 재생목록 버튼과 볼륨.
/// 재생목록을 열면 왼쪽 아트가 오른쪽 패널로 날아간다 (matchedGeometryEffect "nowArt").
struct PlayerBar: View {
    let artNamespace: Namespace.ID
    let onTogglePanel: (PanelTab) -> Void
    let onToggleVideo: () -> Void

    @Environment(PlayerModel.self) private var player
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var scrubPreview: Double?

    var body: some View {
        HStack(spacing: 20) {
            nowPlaying
                .frame(minWidth: 220, maxWidth: 320, alignment: .leading)
            Spacer(minLength: 0)
            VStack(spacing: 4) {
                controls
                progress
            }
            .frame(maxWidth: 560)
            Spacer(minLength: 0)
            trailing
                .frame(minWidth: 220, maxWidth: 320, alignment: .trailing)
        }
        .padding(.horizontal, 18)
        .frame(height: 84)
    }

    // MARK: Now playing

    @ViewBuilder
    private var nowPlaying: some View {
        if let track = player.current {
            HStack(spacing: 14) {
                ZStack {
                    if player.isQueueOpen {
                        // 아트는 오른쪽 패널에 가 있다. 그 자리엔 살아 있는 막대만.
                        RoundedRectangle(cornerRadius: 6)
                            .fill(Theme.raised)
                            .overlay(Equalizer(isAnimating: player.isPlaying, height: 18))
                            .transition(.opacity)
                    } else {
                        RemoteImage(url: player.displayArt.url, pointSize: 100)
                            .id(player.displayArt.url)
                            .transition(.opacity)
                            .clipShape(RoundedRectangle(cornerRadius: 6))
                            .matchedGeometryEffect(id: "nowArt", in: artNamespace)
                    }
                }
                // 영상(16:9)이면 틀이 옆으로 늘어나고 제목이 그만큼 밀려난다. 노래(1:1)로 돌아오면 다시 줄어든다.
                .frame(width: 56 * player.displayArt.aspect, height: 56)
                .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.55, dampingFraction: 0.8),
                           value: player.displayArt.aspect)

                VStack(alignment: .leading, spacing: 3) {
                    Text(track.title)
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundStyle(Theme.textPrimary)
                        .lineLimit(1)
                    Text(track.artist)
                        .font(.system(size: 12))
                        .foregroundStyle(Theme.textSecondary)
                        .lineLimit(1)
                }
                .id(track.id)
                .transition(reduceMotion ? .opacity : .push(from: .bottom))
            }
            .animation(.spring(response: 0.42, dampingFraction: 0.86), value: track.id)
            .help("\(track.title)\n\(track.artist)")
        } else {
            HStack(spacing: 12) {
                ProgressView().controlSize(.small)
                Text("불러오는 중…").font(.system(size: 13)).foregroundStyle(Theme.textSecondary)
            }
        }
    }

    // MARK: Controls

    private var controls: some View {
        HStack(spacing: 22) {
            // 반복 버튼과 짝을 맞춰 재생 버튼이 가운데 오게 하는 빈 자리
            Color.clear.frame(width: 32, height: 32)

            TransportButton(systemImage: "backward.end.fill", label: "이전 곡 (⌘←)") { player.previous() }
                .keyboardShortcut(.leftArrow, modifiers: .command)
                .disabled(player.current == nil)

            Button { player.togglePlayPause() } label: {
                ZStack {
                    Circle().fill(Color.white)
                    if player.isBuffering && !player.isPlaying {
                        ProgressView().controlSize(.small).tint(.black)
                    } else {
                        Image(systemName: player.isPlaying ? "pause.fill" : "play.fill")
                            .font(.system(size: 15, weight: .bold))
                            .foregroundStyle(.black)
                            .offset(x: player.isPlaying ? 0 : 1)
                            .contentTransition(.symbolEffect(.replace.downUp))
                    }
                }
                .frame(width: 36, height: 36)
                .contentShape(Circle())
            }
            .buttonStyle(PressableStyle(scale: 0.9))
            .focusRing(Circle())
            .help(player.isPlaying ? "일시정지 (Space)" : "재생 (Space)")
            .accessibilityLabel(player.isPlaying ? "일시정지" : "재생")
            .disabled(player.current == nil)

            TransportButton(systemImage: "forward.end.fill", label: "다음 곡 (⌘→)") { player.next() }
                .keyboardShortcut(.rightArrow, modifiers: .command)
                .disabled(!player.hasNext)

            RepeatButton(mode: player.repeatMode) {
                withAnimation(.spring(response: 0.35, dampingFraction: 0.7)) { player.cycleRepeat() }
            }
        }
    }

    private var progress: some View {
        let duration = max(player.duration, 0)
        let fraction = duration > 0 ? player.currentTime / duration : 0
        let shownTime = scrubPreview.map { $0 * duration } ?? player.currentTime
        return HStack(spacing: 10) {
            Text(PlayerModel.clock(shownTime))
                .frame(width: 44, alignment: .trailing)
            ScrubBar(value: fraction, isEnabled: duration > 0,
                     onPreview: { scrubPreview = $0 },
                     onCommit: { player.seek(to: $0 * duration) })
            Text(PlayerModel.clock(duration))
                .frame(width: 44, alignment: .leading)
        }
        .font(.system(size: 11, weight: .medium).monospacedDigit())
        .foregroundStyle(Theme.textTertiary)
    }

    // MARK: Trailing

    private var trailing: some View {
        HStack(spacing: 14) {
            PanelToggleButton(systemImage: "play.rectangle",
                              label: player.current?.videoVersionId != nil ? "영상 보기 (⌥⌘V)" : "영상 보기 (⌥⌘V) — 이 곡은 뮤직비디오가 없어 아트만 보여요",
                              isActive: player.isVideoOpen, action: onToggleVideo)
                .keyboardShortcut("v", modifiers: [.command, .option])
                .disabled(player.current == nil)
            PanelToggleButton(systemImage: "quote.bubble", label: "가사 (⌥⌘L)",
                              isActive: player.isQueueOpen && player.panelTab == .lyrics) { onTogglePanel(.lyrics) }
                .keyboardShortcut("l", modifiers: [.command, .option])
                .disabled(player.current == nil)
            PanelToggleButton(systemImage: "list.bullet", label: "재생목록 (⌥⌘U)",
                              isActive: player.isQueueOpen && player.panelTab == .queue) { onTogglePanel(.queue) }
                .keyboardShortcut("u", modifiers: [.command, .option])
            PanelToggleButton(systemImage: "arrow.up.left.and.arrow.down.right", label: "집중 모드 (⌥⌘F)",
                              isActive: FocusWindowController.shared.isOpen) { FocusWindowController.shared.toggle() }
                .disabled(player.current == nil)

            Image(systemName: volumeSymbol)
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(Theme.textSecondary)
                .frame(width: 20)
                .contentTransition(.symbolEffect(.replace))
            ScrubBar(value: player.volume, activeColor: .white,
                     onPreview: { value in if let value { player.volume = value } },
                     onCommit: { player.volume = $0 })
                .frame(width: 96)
                .accessibilityLabel("볼륨")
        }
    }

    private var volumeSymbol: String {
        switch player.volume {
        case ..<0.01: "speaker.slash.fill"
        case ..<0.34: "speaker.wave.1.fill"
        case ..<0.67: "speaker.wave.2.fill"
        default: "speaker.wave.3.fill"
        }
    }
}

/// 이전·다음 같은 테두리 없는 아이콘 버튼 (집중 모드·노치 플레이어에서 크기만 바꿔 같이 쓴다)
struct TransportButton: View {
    let systemImage: String
    let label: String
    var size: CGFloat = 32
    var iconSize: CGFloat = 17
    let action: () -> Void

    @State private var isHovering = false
    @Environment(\.isEnabled) private var isEnabled

    var body: some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: iconSize, weight: .semibold))
                .foregroundStyle(isHovering && isEnabled ? Theme.textPrimary : Theme.textSecondary)
                .frame(width: size, height: size)
                .contentShape(Rectangle())
        }
        .buttonStyle(PressableStyle(scale: 0.85))
        .focusRing(Circle())
        .opacity(isEnabled ? 1 : 0.35)
        .onHover { isHovering = $0 }
        .help(label)
        .accessibilityLabel(label)
    }
}

/// 반복: 끄기(회색) → 재생목록 반복(빨강) → 한 곡 반복(빨강 + 1). 켜져 있으면 아래 점이 붙는다.
struct RepeatButton: View {
    let mode: RepeatMode
    var size: CGFloat = 32
    var iconSize: CGFloat = 15
    let action: () -> Void

    @State private var isHovering = false

    private var label: String {
        switch mode {
        case .off: "반복 끔"
        case .all: "재생목록 반복"
        case .one: "한 곡 반복"
        }
    }

    var body: some View {
        Button(action: action) {
            VStack(spacing: 2) {
                Image(systemName: mode == .one ? "repeat.1" : "repeat")
                    .font(.system(size: iconSize, weight: .bold))
                    .foregroundStyle(mode == .off ? (isHovering ? Theme.textPrimary : Theme.textSecondary) : Theme.accent)
                    .contentTransition(.symbolEffect(.replace))
                Circle()
                    .fill(Theme.accent)
                    .frame(width: 4, height: 4)
                    .opacity(mode == .off ? 0 : 1)
                    .scaleEffect(mode == .off ? 0.2 : 1)
            }
            .frame(width: size, height: size)
            .contentShape(Rectangle())
        }
        .buttonStyle(PressableStyle(scale: 0.85))
        .focusRing(Circle())
        .onHover { isHovering = $0 }
        .help("\(label) — 눌러서 바꾸기")
        .accessibilityLabel("반복")
        .accessibilityValue(label)
    }
}

/// 가사·재생목록 패널 버튼. 열려 있는 탭이면 흰 원 위에 검은 아이콘.
struct PanelToggleButton: View {
    let systemImage: String
    let label: String
    let isActive: Bool
    var size: CGFloat = 32
    var iconSize: CGFloat = 15
    let action: () -> Void

    @State private var isHovering = false
    @Environment(\.isEnabled) private var isEnabled

    var body: some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: iconSize, weight: .semibold))
                .foregroundStyle(isActive ? Color.black : (isHovering ? Theme.textPrimary : Theme.textSecondary))
                .frame(width: size, height: size)
                .background(Circle().fill(isActive ? Color.white : .clear))
                .contentShape(Circle())
        }
        .buttonStyle(PressableStyle(scale: 0.9))
        .focusRing(Circle())
        .opacity(isEnabled ? 1 : 0.35)
        .onHover { isHovering = $0 }
        .help(label)
        .accessibilityLabel(label)
        .animation(.easeOut(duration: 0.18), value: isActive)
    }
}
