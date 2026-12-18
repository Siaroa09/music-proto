import SwiftUI
import YTMCore

/// 집중 모드의 가사 세 줄: 가운데가 지금 줄, 위는 지난 줄, 아래는 다음 줄.
/// 높이는 늘 세 줄로 고정이고 줄마다 한 줄로만 쓴다 (길면 글자를 줄여 맞춘다). 그래서 줄이 바뀌어도
/// 아트와 컨트롤이 들썩이지 않는다. 줄이 바뀌면 목록 전체가 한 칸 위로 미끄러진다.
/// 전주·간주 자리에는 점 세 개가 다음 줄까지 차오른다. 줄을 누르면 그 시각으로 간다.
struct FocusLyrics: View {
    nonisolated static let rowHeight: CGFloat = 46
    nonisolated static let height: CGFloat = rowHeight * 3

    @Environment(PlayerModel.self) private var player
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var activeIndex: Int?
    @AppStorage(AppSettings.lyricsShowInterludes) private var showsInterludes = true

    var body: some View {
        Group {
            switch player.lyrics {
            case .idle, .loading:
                note("가사를 불러오는 중…")
            case .unavailable:
                note("이 곡은 가사가 없어요")
            case .failed:
                HStack(spacing: 12) {
                    note("가사를 불러오지 못했어요")
                    PillButton(title: "다시 시도") { player.retryLyrics() }
                }
            case let .loaded(lyrics):
                if lyrics.isSynced {
                    synced(LyricTimeline(lyrics, interludes: showsInterludes), lyrics: lyrics)
                } else {
                    note("이 곡은 시간 정보가 없는 가사라 따라갈 수 없어요")
                }
            }
        }
        .frame(maxWidth: .infinity)
        .frame(height: Self.height)
        .onAppear { player.loadLyricsIfNeeded() }
        .onChange(of: player.current?.videoId) { _, _ in
            activeIndex = nil
            player.loadLyricsIfNeeded()
        }
    }

    private func note(_ text: String) -> some View {
        Text(text)
            .font(.system(size: 15, weight: .medium))
            .foregroundStyle(Theme.textTertiary)
            .frame(height: Self.height)
    }

    // MARK: Synced

    private func synced(_ timeline: LyricTimeline, lyrics: Lyrics) -> some View {
        // 가운데 칸(1번)에 지금 행이 오도록 목록을 민다. 첫 줄 전(nil)이면 첫 줄이 아래 칸에서 기다린다.
        let slot = CGFloat(1 - (activeIndex ?? -1))
        return VStack(spacing: 0) {
            ForEach(Array(timeline.rows.enumerated()), id: \.element.id) { index, row in
                Group {
                    switch row {
                    case let .line(line):
                        lineView(line, state: state(of: index)) { jump(to: index, start: line.start) }
                    case let .interlude(_, start, end):
                        FocusInterlude(start: start, end: end, state: state(of: index)) { jump(to: index, start: start) }
                    }
                }
                .frame(height: Self.rowHeight)
                // 잘려서 안 보이는 줄도 자리는 그대로 있어서(위로 밀린 지난 줄이 컨트롤 위에 겹친다)
                // 보이는 세 줄만 눌리고 읽히게 한다.
                .allowsHitTesting(isVisible(index))
                .accessibilityHidden(!isVisible(index))
            }
        }
        .frame(maxWidth: .infinity)
        .offset(y: slot * Self.rowHeight)
        .frame(height: Self.height, alignment: .top)
        .clipped()
        .contentShape(Rectangle())
        .mask(LinearGradient(stops: [.init(color: .clear, location: 0), .init(color: .black, location: 0.24),
                                     .init(color: .black, location: 0.76), .init(color: .clear, location: 1)],
                             startPoint: .top, endPoint: .bottom))
        .task(id: timeline) { await follow(timeline) }
    }

    /// 세 칸(지난 줄·지금 줄·다음 줄) 안에 있는 행인지
    private func isVisible(_ index: Int) -> Bool {
        abs(index - (activeIndex ?? -1)) <= 1
    }

    private func state(of index: Int) -> LineState {
        guard let activeIndex else { return .upcoming }
        if index == activeIndex { return .current }
        return index < activeIndex ? .past : .upcoming
    }

    private func lineView(_ line: LyricLine, state: LineState, onTap: @escaping () -> Void) -> some View {
        let text = line.text.trimmingCharacters(in: .whitespaces).isEmpty ? "♪" : line.text
        return Text(text)
            .font(.system(size: 26, weight: .bold))
            .tracking(-0.3)
            .lineLimit(1)
            .minimumScaleFactor(0.55)
            .foregroundStyle(Color.white)
            .shadow(color: .white.opacity(state == .current ? 0.35 : 0), radius: 12)
            .opacity(state == .current ? 1 : (state == .past ? 0.32 : 0.45))
            .scaleEffect(state == .current ? 1 : 0.8)
            .padding(.horizontal, 24)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .contentShape(Rectangle())
            .onTapGesture(perform: onTap)
            .accessibilityAddTraits(state == .current ? .isSelected : [])
            .accessibilityHint("이 부분으로 이동")
    }

    private func jump(to index: Int, start: Double?) {
        guard let start else { return }
        player.seekLyrics(to: start)
        if !player.isPlaying { player.togglePlayPause() }
        withAnimation(slide) { activeIndex = index }
    }

    private var slide: Animation {
        reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.55, dampingFraction: 0.86)
    }

    /// 재생 위치를 보며 지금 행을 고른다 (메인 가사 패널과 같은 방식: 20Hz로 보고 행이 바뀔 때만 갱신).
    private func follow(_ timeline: LyricTimeline) async {
        while !Task.isCancelled {
            let index = timeline.activeRow(at: player.lyricsClock() + 0.12)
            if index != activeIndex {
                withAnimation(slide) { activeIndex = index }
            }
            try? await Task.sleep(for: .milliseconds(player.isPlaying ? 50 : 250))
        }
    }
}

/// 가사 세 줄 안의 간주 칸: 가운데에 점 세 개, 지금 간주면 또렷해지며 차오른다.
private struct FocusInterlude: View {
    let start: Double
    let end: Double
    let state: LineState
    let onTap: () -> Void

    @Environment(PlayerModel.self) private var player
    @State private var fill: Double = 0

    private var isActive: Bool { state == .current }

    var body: some View {
        InterludeDots(fill: isActive ? fill : (state == .past ? 3 : 0))
            .frame(width: 50, height: 18)
            .scaleEffect(isActive ? 1.3 : 0.9)
            .opacity(state == .past ? 0.25 : (isActive ? 1 : 0.45))
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .contentShape(Rectangle())
            .onTapGesture(perform: onTap)
            .animation(.easeInOut(duration: 0.45), value: state)
            .task(id: isActive) {
                guard isActive else { return }
                while !Task.isCancelled {
                    let progress = min(max((player.lyricsClock() - start) / max(end - start, 0.1), 0), 1)
                    let stepped = (progress * 24).rounded(.down) / 8
                    if stepped != fill { fill = stepped }
                    try? await Task.sleep(for: .milliseconds(120))
                }
            }
            .accessibilityLabel("간주")
            .accessibilityHint("이 부분으로 이동")
    }
}
