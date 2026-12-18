import AppKit
import SwiftUI
import YTMCore

/// 노래에 맞춰 넘어가는 가사 (모바일 YouTube Music·Spotify 방식).
/// - 지금 줄은 흰색으로 빛나고, 지난 줄은 흐리게, 다음 줄은 반쯤.
/// - 지금 줄이 패널 위쪽 1/3 지점에 오도록 스프링으로 따라 스크롤한다.
/// - 사용자가 직접 스크롤하면 4초 동안 따라가기를 멈춘다.
/// - 줄을 누르면 그 줄의 시각으로 이동한다.
/// - 전주·간주·빈 줄 자리에는 점 세 개가 다음 줄까지 차례로 차오른다.
/// 시각은 웹 플레이어가 0.25초마다 알려 주는 값을 시계로 메운 추정치(`estimatedTime`)를 20Hz로 확인하고,
/// 줄이 바뀔 때만 화면을 갱신한다.
struct LyricsView: View {
    @Environment(PlayerModel.self) private var player
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    @State private var activeIndex: Int?
    @State private var scrollWatcher = UserScrollWatcher()
    @AppStorage(AppSettings.lyricsShowInterludes) private var showsInterludes = true

    var body: some View {
        Group {
            switch player.lyrics {
            case .idle, .loading:
                LyricsSkeleton()
            case .unavailable:
                message(symbol: "text.quote", "이 곡은 가사가 없어요.")
            case let .failed(error):
                VStack(alignment: .leading, spacing: 12) {
                    message(symbol: "exclamationmark.triangle", "가사를 불러오지 못했어요.\n\(error)")
                    PillButton(title: "다시 시도") { player.retryLyrics() }
                        .padding(.horizontal, 24)
                }
            case let .loaded(lyrics):
                content(lyrics)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        .onAppear { player.loadLyricsIfNeeded() }
        .onChange(of: player.current?.videoId) { _, _ in
            activeIndex = nil
            player.loadLyricsIfNeeded()
        }
    }

    // MARK: Lyrics

    private func content(_ lyrics: Lyrics) -> some View {
        let timeline = LyricTimeline(lyrics, interludes: showsInterludes)
        return ScrollViewReader { proxy in
            ScrollView(.vertical) {
                // 줄 사이 간격은 0: 대신 줄마다 위아래 여백을 붙여서 눌리는 범위가 빈틈없이 맞닿는다.
                LazyVStack(alignment: .leading, spacing: 0) {
                    Color.clear.frame(height: 24)
                    if !lyrics.isSynced {
                        Text("이 곡은 시간 정보가 없는 가사예요")
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundStyle(Theme.textTertiary)
                            .padding(.horizontal, 10)
                            .padding(.bottom, 8)
                    }
                    ForEach(Array(timeline.rows.enumerated()), id: \.element.id) { index, row in
                        Group {
                            switch row {
                            case let .line(line):
                                LyricLineView(line: line, state: lineState(index, in: timeline), isSynced: lyrics.isSynced) {
                                    jump(to: index, start: line.start)
                                }
                            case let .interlude(_, start, end):
                                InterludeRow(start: start, end: end, state: lineState(index, in: timeline)) {
                                    jump(to: index, start: start)
                                }
                            }
                        }
                        .id(row.id)
                    }
                    if let source = lyrics.source {
                        Text(source)
                            .font(.system(size: 11, weight: .medium))
                            .foregroundStyle(Theme.textTertiary)
                            .padding(.horizontal, 10)
                            .padding(.top, 20)
                    }
                    Color.clear.frame(height: 260)
                }
                .padding(.horizontal, 14)
            }
            .scrollIndicators(.never)
            .mask(LinearGradient(stops: [.init(color: .clear, location: 0), .init(color: .black, location: 0.06),
                                         .init(color: .black, location: 0.9), .init(color: .clear, location: 1)],
                                 startPoint: .top, endPoint: .bottom))
            .onHover { scrollWatcher.isPointerInside = $0 }
            .onAppear { scrollWatcher.install() }
            .onDisappear { scrollWatcher.uninstall() }
            .task(id: timeline) { await follow(timeline) }
            .onChange(of: activeIndex) { _, index in
                guard let index, timeline.rows.indices.contains(index), !scrollWatcher.isUserScrolling else { return }
                let id = timeline.rows[index].id
                withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.6, dampingFraction: 0.86)) {
                    proxy.scrollTo(id, anchor: UnitPoint(x: 0, y: 0.32))
                }
            }
        }
    }

    private func lineState(_ index: Int, in timeline: LyricTimeline) -> LineState {
        guard timeline.isSynced, let activeIndex else { return timeline.isSynced ? .upcoming : .plain }
        if index == activeIndex { return .current }
        return index < activeIndex ? .past : .upcoming
    }

    private func jump(to index: Int, start: Double?) {
        guard let start else { return }
        player.seekLyrics(to: start)
        if !player.isPlaying { player.togglePlayPause() }
        withAnimation(.spring(response: 0.4, dampingFraction: 0.85)) { activeIndex = index }
        scrollWatcher.resume()
    }

    /// 재생 위치를 보며 지금 행을 고른다. 행이 바뀔 때만 상태를 바꿔 화면 갱신을 최소로.
    private func follow(_ timeline: LyricTimeline) async {
        guard timeline.isSynced else { return }
        while !Task.isCancelled {
            // 줄이 살짝 먼저 켜지는 쪽이 귀에 더 맞게 느껴진다 (0.12초 앞당김)
            let index = timeline.activeRow(at: player.lyricsClock() + 0.12)
            if index != activeIndex {
                withAnimation(reduceMotion ? .easeOut(duration: 0.15) : .easeOut(duration: 0.35)) { activeIndex = index }
            }
            try? await Task.sleep(for: .milliseconds(player.isPlaying ? 50 : 250))
        }
    }

    private func message(symbol: String, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: symbol)
                .font(.system(size: 16, weight: .semibold))
                .foregroundStyle(Theme.textTertiary)
            Text(text)
                .font(.system(size: 14, weight: .medium))
                .foregroundStyle(Theme.textSecondary)
        }
        .padding(.horizontal, 24)
        .padding(.top, 28)
    }
}

enum LineState { case past, current, upcoming, plain }

/// 가사 한 줄
private struct LyricLineView: View {
    let line: LyricLine
    let state: LineState
    let isSynced: Bool
    let onTap: () -> Void

    @State private var isHovering = false

    private var text: String { line.text.trimmingCharacters(in: .whitespaces).isEmpty ? "♪" : line.text }

    private var color: Color {
        switch state {
        case .current: .white
        case .past: .white.opacity(isHovering ? 0.75 : 0.32)
        case .upcoming: .white.opacity(isHovering ? 0.85 : 0.5)
        case .plain: .white.opacity(0.85)
        }
    }

    var body: some View {
        Text(text)
            .font(.system(size: isSynced ? 24 : 18, weight: .bold))
            .tracking(-0.3)
            .lineSpacing(3)
            .foregroundStyle(color)
            .frame(maxWidth: .infinity, alignment: .leading)
            .fixedSize(horizontal: false, vertical: true)
            // 지금 줄은 은은하게 빛난다
            .shadow(color: .white.opacity(state == .current ? 0.35 : 0), radius: 10)
            .scaleEffect(state == .current ? 1 : 0.985, anchor: .leading)
            // 줄 사이 공백을 이 줄의 위아래 여백으로: 빈 곳을 눌러도 가장 가까운 줄로 간다
            .padding(.horizontal, 10)
            .padding(.vertical, isSynced ? 8 : 5)
            .background(
                RoundedRectangle(cornerRadius: 10)
                    .fill(Color.white.opacity(isHovering ? 0.06 : 0))
            )
            .contentShape(Rectangle())
            .onTapGesture { if isSynced { onTap() } }
            .onHover { hovering in
                guard isSynced else { return }
                withAnimation(.easeOut(duration: 0.12)) { isHovering = hovering }
                if hovering { NSCursor.pointingHand.push() } else { NSCursor.pop() }
            }
            .animation(.easeOut(duration: 0.35), value: state)
            .accessibilityAddTraits(state == .current ? .isSelected : [])
            .accessibilityHint(isSynced ? "이 부분으로 이동" : "")
    }
}

/// 간주 자리: 지금 간주면 점 세 개가 또렷해지고, 다음 줄까지 남은 시간에 맞춰 하나씩 차오른다.
/// 줄 높이는 늘 같아서 간주가 켜지고 꺼져도 가사가 밀리지 않는다 (튕김·숨쉬기 없이 부드럽게 바뀐다).
/// 눌러도 그 시각으로 간다.
private struct InterludeRow: View {
    let start: Double
    let end: Double
    let state: LineState
    let onTap: () -> Void

    @Environment(PlayerModel.self) private var player
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// 0…3 (점 세 개가 얼마나 찼는지, 1/8 단위)
    @State private var fill: Double = 0
    @State private var isHovering = false

    private var isActive: Bool { state == .current }

    var body: some View {
        InterludeDots(fill: isActive ? fill : (state == .past ? 3 : 0))
            .frame(width: 66, height: 18)
            .scaleEffect(isActive ? 1.15 : 0.9, anchor: .leading)
            .opacity(state == .past ? 0.2 : (isActive ? 1 : 0.45))
            .frame(maxWidth: .infinity, alignment: .leading)
            .frame(height: 40)
            .padding(.horizontal, 12)
            .background(RoundedRectangle(cornerRadius: 10).fill(Color.white.opacity(isHovering ? 0.06 : 0)))
            .contentShape(Rectangle())
            .onTapGesture(perform: onTap)
            .onHover { hovering in
                withAnimation(.easeOut(duration: 0.12)) { isHovering = hovering }
                if hovering { NSCursor.pointingHand.push() } else { NSCursor.pop() }
            }
            .animation(.easeInOut(duration: reduceMotion ? 0.2 : 0.45), value: state)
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

/// 점 세 개 (Core Animation 레이어). 앱은 찬 정도만 바꾸고, 레이어가 0.3초에 걸쳐 부드럽게 채운다.
struct InterludeDots: NSViewRepresentable {
    let fill: Double

    func makeNSView(context: Context) -> DotsView { DotsView() }

    func updateNSView(_ view: DotsView, context: Context) {
        view.update(fill: fill)
    }

    final class DotsView: NSView {
        private let group = CALayer()
        private var dots: [CALayer] = []

        override init(frame frameRect: NSRect) {
            super.init(frame: frameRect)
            wantsLayer = true
            layer?.addSublayer(group)
            for _ in 0..<3 {
                let dot = CALayer()
                dot.backgroundColor = NSColor.white.cgColor
                dot.opacity = 0.3
                group.addSublayer(dot)
                dots.append(dot)
            }
        }

        required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

        override func layout() {
            super.layout()
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            let side = bounds.height * 0.62
            let gap = side * 0.75
            let width = side * 3 + gap * 2
            group.bounds = CGRect(x: 0, y: 0, width: width, height: bounds.height)
            group.anchorPoint = CGPoint(x: 0, y: 0.5)
            group.position = CGPoint(x: 0, y: bounds.midY)
            for (index, dot) in dots.enumerated() {
                dot.bounds = CGRect(x: 0, y: 0, width: side, height: side)
                dot.cornerRadius = side / 2
                dot.position = CGPoint(x: side / 2 + CGFloat(index) * (side + gap), y: bounds.height / 2)
            }
            CATransaction.commit()
        }

        func update(fill: Double) {
            CATransaction.begin()
            CATransaction.setAnimationDuration(0.3)
            CATransaction.setAnimationTimingFunction(CAMediaTimingFunction(name: .easeInEaseOut))
            for (index, dot) in dots.enumerated() {
                let level = min(max(fill - Double(index), 0), 1)
                dot.opacity = Float(0.28 + 0.72 * level)
            }
            CATransaction.commit()
        }
    }
}

/// 가사를 받는 동안: 길이가 다른 막대들 위로 빛 띠가 지나간다.
private struct LyricsSkeleton: View {
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var sweep = false
    private let widths: [CGFloat] = [0.82, 0.64, 0.9, 0.5, 0.74, 0.86, 0.58]

    var body: some View {
        let bars = VStack(alignment: .leading, spacing: 18) {
            ForEach(widths.indices, id: \.self) { index in
                GeometryReader { proxy in
                    RoundedRectangle(cornerRadius: 6).fill(Theme.raised)
                        .frame(width: proxy.size.width * widths[index], height: 22)
                }
                .frame(height: 22)
            }
        }
        .padding(.horizontal, 24)
        .padding(.top, 28)

        bars.overlay {
            if !reduceMotion {
                GeometryReader { proxy in
                    LinearGradient(colors: [.clear, Color.white.opacity(0.08), .clear], startPoint: .leading, endPoint: .trailing)
                        .frame(width: proxy.size.width * 0.5)
                        .offset(x: sweep ? proxy.size.width : -proxy.size.width * 0.5)
                }
                .mask(bars)
                .allowsHitTesting(false)
            }
        }
        .onAppear { withAnimation(.linear(duration: 1.3).repeatForever(autoreverses: false)) { sweep = true } }
        .accessibilityLabel("가사 불러오는 중")
    }
}

/// 가사 위에서 사용자가 휠·트랙패드로 스크롤하면 잠시(4초) 자동 따라가기를 멈춘다.
@MainActor
@Observable
final class UserScrollWatcher {
    var isPointerInside = false
    private(set) var pausedUntil = Date.distantPast
    @ObservationIgnored private var monitor: Any?

    var isUserScrolling: Bool { Date.now < pausedUntil }

    func install() {
        guard monitor == nil else { return }
        monitor = NSEvent.addLocalMonitorForEvents(matching: .scrollWheel) { [weak self] event in
            MainActor.assumeIsolated {
                if let self, self.isPointerInside, abs(event.scrollingDeltaY) > 0.5 {
                    self.pausedUntil = .now.addingTimeInterval(4)
                }
            }
            return event
        }
    }

    func uninstall() {
        if let monitor { NSEvent.removeMonitor(monitor) }
        monitor = nil
    }

    func resume() { pausedUntil = .distantPast }
}
