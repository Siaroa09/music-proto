import AppKit
import SwiftUI
import YTMCore

/// 본문 패널: 위쪽 앰비언트 워시 + 인사말/제목 + 칩 + 선반들. 스크롤하면 위 막대에 제목이 나타난다.
struct BrowseScreen: View {
    let model: BrowseModel
    let fallbackTitle: String
    let isHome: Bool
    /// 기록처럼 곡 목록인 페이지는 행 모양 자리 표시를 쓴다.
    var listSkeleton = false
    let isSignedIn: Bool
    let canGoBack: Bool
    let onBack: () -> Void
    let onMore: (BrowseEndpoint, String) -> Void
    let onSignIn: () -> Void

    @Environment(Ambient.self) private var ambient
    @Environment(Navigator.self) private var navigator
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var headerProgress = HeaderProgress()
    @Namespace private var chipNamespace

    /// 위 막대 높이. 오른쪽 스크롤 막대는 이 아래에서 시작한다 (막대·칩 상자가 스크롤 막대를 덮지 않게).
    static let topBarHeight: CGFloat = 56
    /// 오버레이 스크롤 막대가 차지하는 오른쪽 폭. 위 막대의 버튼과 칩 상자는 이만큼 비켜 선다.
    static let scrollerGutter: CGFloat = 16

    private var isArtistPage: Bool {
        if case .artist? = model.header { return true }
        return model.header == nil && !model.hasLoaded && model.root.browseId.hasPrefix("UC")
    }

    /// 섹션 첫 페이지는 사이드바 이름을 그대로 쓴다 (불러온 뒤 API 제목으로 바뀌며 튀지 않게).
    /// 밀어 넣은 페이지는 누른 선반·버튼 이름으로 시작해 API 제목으로 이어진다.
    private var displayTitle: String {
        if isHome { return model.selectedChip?.title ?? Self.greeting() }
        if !canGoBack { return fallbackTitle }
        return model.title ?? fallbackTitle
    }

    var body: some View {
        ScrollViewReader { proxy in
            scrollView(proxy)
        }
    }

    private func scrollView(_ proxy: ScrollViewProxy) -> some View {
        ScrollView(.vertical) {
            VStack(alignment: .leading, spacing: 0) {
                header(reveal: { id in reveal(id, with: proxy) })
                content(for: model)
            }
            // 내용이 좁아도(곡 목록 자리 표시 등) 본문은 항상 패널 폭을 꽉 채운다.
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.bottom, 48)
            .background(alignment: .top) { if !isArtistPage { wash } }
            // 실제 스크롤 위치는 NSScrollView에서 직접 듣는다 (SwiftUI 좌표 계산은 macOS 스크롤 안에서 갱신되지 않았다)
            .background(ScrollOffsetReader { headerProgress.update(offset: $0) })
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .scrollIndicators(.automatic)
        .contentMargins(.top, Self.topBarHeight, for: .scrollIndicators)
        .overlay(alignment: .top) {
            TopBar(
                title: displayTitle, header: headerProgress, model: model, canGoBack: canGoBack, isLoading: model.isLoading,
                onBack: onBack, onRefresh: { Task { await navigator.refresh(model) } },
                onReveal: { id in reveal(id, with: proxy) }
            )
        }
        .task { await model.loadIfNeeded() }
        // 곡 표를 걸러 보는 중이면 아직 안 받은 곡도 끝까지 받는다 (긴 재생목록은 100곡씩 온다)
        .task(id: TrackLoadKey(filtering: !model.trackQuery.isEmpty, count: model.loadedItemCount)) {
            guard !model.trackQuery.isEmpty, model.hasTrackTable, model.canLoadMore else { return }
            await model.loadMore()
        }
        .onChange(of: model.backgroundURL, initial: true) { _, url in ambient.setBase(from: url) }
        .onChange(of: model.header, initial: true) { _, header in
            switch header {
            case let .artist(artist)?:
                // 배너가 위 막대 밑으로 거의 다 지나간 뒤에 막대가 차오른다
                headerProgress.configure(fillStart: 260, tracksHero: true)
                ambient.setBase(from: artist.bannerURL ?? artist.avatarURL)
            case let .collection(collection)?:
                // 재생·찾기 버튼 줄이 위 막대 밑으로 지나가면 작은 막대가 내려온다
                headerProgress.configure(fillStart: 140, tracksHero: false, stickyAt: 340)
                if model.backgroundURL == nil { ambient.setBase(from: collection.thumbnailURL) }
            case nil:
                headerProgress.configure(fillStart: 40, tracksHero: false)
            }
        }
    }

    /// 곡 표의 그 곡이 화면 가운데 오게 스크롤한다 (지금 재생 중인 곡으로 가기)
    private func reveal(_ id: MediaItem.ID, with proxy: ScrollViewProxy) {
        withAnimation(reduceMotion ? nil : .spring(response: 0.5, dampingFraction: 0.9)) {
            proxy.scrollTo(id, anchor: .center)
        }
    }

    // MARK: Header

    @ViewBuilder
    private func header(reveal: @escaping (MediaItem.ID) -> Void) -> some View {
        switch model.header {
        case let .artist(artist)?:
            ArtistHero(header: artist, progress: headerProgress)
                .padding(.bottom, 20)
                .transition(.opacity)
        case let .collection(collection)?:
            CollectionHeaderView(
                header: collection, onOpen: onMore,
                query: model.hasTrackTable ? Binding(get: { model.trackQuery }, set: { model.trackQuery = $0 }) : nil,
                summary: TrackFilterSummary.text(model: model),
                tracks: model.trackItems,
                onReveal: reveal
            )
        case nil:
            if isArtistPage {
                // 아티스트 페이지가 오는 중: 배너 자리를 비워 두어 도착할 때 본문이 튀지 않게
                Color.clear.frame(height: 400)
            } else {
                titleHeader
            }
        }
    }

    private var titleHeader: some View {
        VStack(alignment: .leading, spacing: 22) {
            Text(displayTitle)
                .font(isHome ? Theme.greeting : Theme.pageTitle)
                .tracking(-0.8)
                .foregroundStyle(Theme.textPrimary)
                .lineLimit(1)
                .contentTransition(.opacity)
                .animation(.easeOut(duration: 0.2), value: displayTitle)

            if !model.chips.isEmpty {
                ScrollView(.horizontal) {
                    HStack(spacing: 8) {
                        ForEach(model.chips) { chip in
                            ChipButton(chip: chip, namespace: chipNamespace) {
                                withAnimation(reduceMotion ? .easeOut(duration: 0.15) : .spring(response: 0.38, dampingFraction: 0.78)) {
                                    model.select(chip)
                                }
                                Task { await model.reload() }
                            }
                        }
                    }
                    .padding(.horizontal, Theme.contentInset)
                }
                .scrollIndicators(.never)
                .padding(.horizontal, -Theme.contentInset)
            }
        }
        .padding(.horizontal, Theme.contentInset)
        .padding(.top, 64)
        .padding(.bottom, 30)
    }

    /// 페이지 배경 이미지를 흐리게 깔고, 그 위에 지금 색(포인터가 머문 아트)을 얹어 패널색으로 녹인다.
    private var wash: some View {
        let height: CGFloat = 340
        return ZStack(alignment: .top) {
            if let background = model.backgroundURL {
                WashImage(url: background)
                    .frame(maxWidth: .infinity)
                    .frame(height: height)
                    .opacity(0.5)
            }
            LinearGradient(
                colors: [(ambient.color ?? Color.white.opacity(0.12)).opacity(0.85), .clear],
                startPoint: .top, endPoint: .bottom
            )
            .frame(height: height)
            .animation(reduceMotion ? .linear(duration: 0.2) : .easeInOut(duration: 0.6), value: ambient.color)
            LinearGradient(colors: [.clear, Theme.panel], startPoint: .center, endPoint: .bottom)
                .frame(height: height)
        }
        .frame(maxWidth: .infinity)
        .frame(height: height)
        .clipped()
        .allowsHitTesting(false)
    }

    // MARK: Body

    @ViewBuilder
    private func content(for model: BrowseModel) -> some View {
        if !isSignedIn, let message = model.message {
            SignInPrompt(message: message, onSignIn: onSignIn)
        } else if !model.hasLoaded || (model.isLoading && model.shelves.isEmpty) {
            ShelfSkeleton(rows: listSkeleton)
        } else {
            LazyVStack(alignment: .leading, spacing: Theme.shelfSpacing) {
                if let error = model.errorText {
                    Notice(systemImage: "exclamationmark.triangle", text: error, actionTitle: "다시 시도") {
                        Task { await model.reload() }
                    }
                }
                if let message = model.message, isSignedIn {
                    Notice(systemImage: "info.circle", text: message)
                }
                if model.shelves.isEmpty, model.errorText == nil, model.message == nil {
                    Notice(systemImage: "music.note.list", text: "아직 여기에 보여 줄 게 없어요.")
                }
                ForEach(Array(model.shelves.enumerated()), id: \.element.id) { index, shelf in
                    ShelfView(shelf: shelf, onMore: onMore)
                        .modifier(ShelfEntrance(order: index < model.firstBatchCount ? index : nil))
                }
                .environment(\.trackQuery, model.trackQuery)
                if model.canLoadMore {
                    ProgressView()
                        .controlSize(.small)
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 24)
                        // 바닥이 보이면 다음 선반·곡을 받는다. 받은 항목 수가 그대로면 다시 부르지 않는다.
                        .task(id: model.loadedItemCount) { await model.loadMore() }
                }
            }
        }
    }

    private static func greeting(at date: Date = .now) -> String {
        switch Calendar.current.component(.hour, from: date) {
        case 5..<12: "좋은 아침이에요"
        case 12..<18: "좋은 오후예요"
        default: "좋은 저녁이에요"
        }
    }
}

/// 스크롤 위치를 0.1 단위 진행도로만 들고 있는다. 이 값을 읽는 건 위 막대뿐이라
/// 스크롤해도 본문 전체가 다시 그려지지 않는다.
@MainActor
@Observable
final class HeaderProgress {
    private(set) var value: CGFloat = 0
    /// 페이지 위의 칩 줄이 위로 지나갔는지 (지나가면 위 막대 아래에 칩 상자가 내려온다)
    private(set) var pastChips = false
    /// 아티스트 배너의 시차 효과에 쓰는 스크롤 거리 (배너가 있는 페이지에서만 1pt 단위로 갱신)
    private(set) var heroOffset: CGFloat = 0
    /// 재생목록·앨범 머리(재생·찾기 버튼 줄)가 위로 지나갔는지
    private(set) var pastCollection = false

    @ObservationIgnored private var fillStart: CGFloat = 40
    @ObservationIgnored private var stickyAt: CGFloat?
    @ObservationIgnored private var tracksHero = false
    @ObservationIgnored private var lastOffset: CGFloat = 0

    func configure(fillStart: CGFloat, tracksHero: Bool, stickyAt: CGFloat? = nil) {
        self.fillStart = fillStart
        self.tracksHero = tracksHero
        self.stickyAt = stickyAt
        update(offset: lastOffset)
    }

    func update(offset: CGFloat) {
        lastOffset = offset
        let raw = min(max((offset - fillStart) / 60, 0), 1)
        let stepped = (raw * 10).rounded() / 10
        if stepped != value { value = stepped }
        let past = offset > 150
        if past != pastChips { pastChips = past }
        let pastHeader = stickyAt.map { offset > $0 } ?? false
        if pastHeader != pastCollection { pastCollection = pastHeader }
        if tracksHero {
            // 배너가 다 지나간 뒤로는 갱신할 필요가 없다
            let clamped = min(offset, 720).rounded()
            if clamped != heroOffset { heroOffset = clamped }
        }
    }
}

/// 스크롤을 내리면 패널색으로 차오르며 제목이 나타나는 막대 (Spotify의 고정 머리).
private struct TopBar: View {
    let title: String
    let header: HeaderProgress
    let model: BrowseModel
    let canGoBack: Bool
    let isLoading: Bool
    let onBack: () -> Void
    let onRefresh: () -> Void
    let onReveal: (MediaItem.ID) -> Void

    @Environment(Ambient.self) private var ambient
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        VStack(spacing: 0) {
            bar
            // 긴 재생목록을 내려가도 재생·찾기·지금 곡으로 가기를 쓸 수 있게
            if header.pastCollection, case let .collection(collection)? = model.header, model.hasTrackTable {
                CollectionStickyBar(model: model, header: collection, onReveal: onReveal)
                    .padding(.leading, 14)
                    .padding(.trailing, BrowseScreen.scrollerGutter + 10)
                    .padding(.top, 4)
                    .transition(reduceMotion
                        ? .opacity
                        : .asymmetric(
                            insertion: .move(edge: .top).combined(with: .opacity).combined(with: .scale(scale: 0.94, anchor: .top)),
                            removal: .move(edge: .top).combined(with: .opacity)))
            }
            // 칩 줄(노래·앨범·아티스트… / 무드)이 위로 지나가면 막대 아래로 상자가 내려온다
            if header.pastChips && !model.chips.isEmpty {
                StickyChipBox(model: model)
                    .padding(.leading, 14)
                    .padding(.trailing, BrowseScreen.scrollerGutter + 10)
                    .padding(.top, 4)
                    .transition(reduceMotion
                        ? .opacity
                        : .asymmetric(
                            insertion: .move(edge: .top).combined(with: .opacity).combined(with: .scale(scale: 0.94, anchor: .top)),
                            removal: .move(edge: .top).combined(with: .opacity)))
            }
        }
        .animation(reduceMotion ? .easeOut(duration: 0.15) : .spring(response: 0.42, dampingFraction: 0.78), value: header.pastChips)
        .animation(reduceMotion ? .easeOut(duration: 0.15) : .spring(response: 0.42, dampingFraction: 0.78), value: header.pastCollection)
    }

    private var bar: some View {
        let progress = header.value
        return HStack(spacing: 12) {
            HStack(spacing: 12) {
                if canGoBack {
                    CircleIconButton(systemImage: "chevron.left", label: "뒤로 (⌘[)", size: 32, filled: true, action: onBack)
                        .keyboardShortcut("[", modifiers: .command)
                }
                Text(title)
                    .font(.system(size: 17, weight: .bold))
                    .foregroundStyle(Theme.textPrimary)
                    .lineLimit(1)
                    .opacity(progress)
            }
            .frame(maxWidth: .infinity, alignment: .leading)

            // 검색창은 막대 가운데
            // 본문이 좁으면 검색창이 먼저 줄어든다 (양옆 버튼을 밀어내지 않게)
            SearchField()
                .frame(minWidth: 170, maxWidth: 360)
                .layoutPriority(1)

            RefreshButton(isLoading: isLoading, action: onRefresh)
                .keyboardShortcut("r", modifiers: .command)
                .frame(maxWidth: .infinity, alignment: .trailing)
        }
        .padding(.leading, 16)
        // 오른쪽 스크롤 막대와 겹치지 않게 한 칸 더 비켜 선다
        .padding(.trailing, BrowseScreen.scrollerGutter + 12)
        .frame(height: BrowseScreen.topBarHeight)
        .background(
            ZStack {
                WindowDragArea()
                (ambient.color ?? Theme.panel).opacity(0.5 * progress)
                Theme.panel.opacity(0.75 * progress)
            }
        )
        .animation(.easeOut(duration: 0.15), value: progress)
    }
}

/// 새로고침: 받는 동안 화살표가 돈다. 지금 페이지와 함께 다른 페이지의 추천도 새로 받는다.
private struct RefreshButton: View {
    let isLoading: Bool
    let action: () -> Void

    @State private var spin = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        CircleIconButton(systemImage: "arrow.clockwise", label: "새로고침 (⌘R) — 추천도 새로 받아요", size: 32, filled: true, action: action)
            .rotationEffect(.degrees(spin ? 360 : 0))
            .disabled(isLoading)
            .onChange(of: isLoading, initial: true) { _, loading in
                guard !reduceMotion else { return }
                if loading {
                    withAnimation(.linear(duration: 0.8).repeatForever(autoreverses: false)) { spin = true }
                } else {
                    withAnimation(.spring(response: 0.4, dampingFraction: 0.8)) { spin = false }
                }
            }
    }
}

/// 스크롤하면 위에 떠 있는 칩 상자. 고르면 페이지 위 칩과 똑같이 그 필터·무드로 바뀐다.
private struct StickyChipBox: View {
    let model: BrowseModel
    @Namespace private var namespace
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 8) {
                ForEach(model.chips) { chip in
                    ChipButton(chip: chip, namespace: namespace) {
                        withAnimation(reduceMotion ? .easeOut(duration: 0.15) : .spring(response: 0.38, dampingFraction: 0.78)) {
                            model.select(chip)
                        }
                        Task { await model.reload() }
                    }
                }
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 8)
        }
        .scrollIndicators(.never)
        .background(
            RoundedRectangle(cornerRadius: 14)
                .fill(Color(white: 0.1))
        )
        .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(Theme.hairline.opacity(0.5)))
        .clipShape(RoundedRectangle(cornerRadius: 14))
        .shadow(color: .black.opacity(0.45), radius: 18, y: 10)
    }
}

/// 페이지가 처음 열릴 때 첫 선반 묶음이 차례로 떠오른다 (최대 6개까지 0.07초 간격).
/// 이어받기로 붙는 선반은 순서가 없어 조용히 나타나고, Reduce Motion이면 페이드만.
private struct ShelfEntrance: ViewModifier {
    let order: Int?
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var shown = false

    func body(content: Content) -> some View {
        content
            .opacity(shown ? 1 : 0)
            .offset(y: shown || reduceMotion || order == nil ? 0 : 22)
            .onAppear {
                guard !shown else { return }
                let delay = Double(min(order ?? 0, 5)) * 0.07
                let animation: Animation = reduceMotion || order == nil
                    ? .easeOut(duration: 0.25)
                    : .spring(response: 0.6, dampingFraction: 0.86).delay(delay)
                withAnimation(animation) { shown = true }
            }
    }
}

/// 감싸고 있는 NSScrollView의 스크롤 위치(위에서부터 내려간 거리)를 알려 준다.
private struct ScrollOffsetReader: NSViewRepresentable {
    let onChange: @MainActor (CGFloat) -> Void

    func makeNSView(context: Context) -> ReaderView {
        let view = ReaderView()
        view.onChange = onChange
        return view
    }

    func updateNSView(_ view: ReaderView, context: Context) {
        view.onChange = onChange
    }

    final class ReaderView: NSView {
        var onChange: (@MainActor (CGFloat) -> Void)?
        private var observer: NSObjectProtocol?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let observer { NotificationCenter.default.removeObserver(observer) }
            observer = nil
            guard window != nil, let clip = enclosingScrollView?.contentView else { return }
            clip.postsBoundsChangedNotifications = true
            observer = NotificationCenter.default.addObserver(
                forName: NSView.boundsDidChangeNotification, object: clip, queue: .main
            ) { [weak self] _ in
                MainActor.assumeIsolated { self?.report(clip) }
            }
            report(clip)
        }

        private func report(_ clip: NSClipView) {
            let offset: CGFloat
            if clip.isFlipped {
                offset = clip.bounds.origin.y
            } else if let document = clip.documentView {
                offset = document.frame.height - clip.bounds.maxY
            } else {
                offset = 0
            }
            onChange?(max(0, offset))
        }

        override func hitTest(_ point: NSPoint) -> NSView? { nil }
    }
}

// MARK: - Pieces

/// YouTube Music의 칩 (반투명 → 고르면 흰 바탕에 검은 글씨)
private struct ChipButton: View {
    let chip: MoodChip
    let namespace: Namespace.ID
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            Text(chip.title)
                .font(Theme.chip)
                .foregroundStyle(chip.isSelected ? Color.black : Theme.textPrimary)
                .padding(.horizontal, 14)
                .frame(height: 34)
                .background {
                    RoundedRectangle(cornerRadius: 8).fill(isHovering ? Theme.fillHover : Theme.fill)
                    if chip.isSelected {
                        RoundedRectangle(cornerRadius: 8)
                            .fill(Color.white)
                            .matchedGeometryEffect(id: "chipSelection", in: namespace)
                    }
                }
                .contentShape(RoundedRectangle(cornerRadius: 8))
        }
        .buttonStyle(PressableStyle(scale: 0.95))
        .focusRing(RoundedRectangle(cornerRadius: 8))
        .onHover { hovering in withAnimation(.easeOut(duration: 0.12)) { isHovering = hovering } }
        .accessibilityAddTraits(chip.isSelected ? .isSelected : [])
    }
}

private struct Notice: View {
    let systemImage: String
    let text: String
    var actionTitle: String?
    var action: (() -> Void)?

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: systemImage)
                .font(.system(size: 17, weight: .semibold))
                .foregroundStyle(Theme.textSecondary)
            Text(text)
                .font(.system(size: 14))
                .foregroundStyle(Theme.textSecondary)
                .frame(maxWidth: .infinity, alignment: .leading)
            if let actionTitle, let action {
                PillButton(title: actionTitle, action: action)
            }
        }
        .padding(16)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.raised))
        .padding(.horizontal, Theme.contentInset)
    }
}

/// 로그인 전: Premium 안내 문구와 로그인 버튼
private struct SignInPrompt: View {
    let message: String
    let onSignIn: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("로그인하면 내 추천이 여기에 나와요")
                .font(.system(size: 22, weight: .bold))
                .foregroundStyle(Theme.textPrimary)
            Text(message)
                .font(.system(size: 14))
                .foregroundStyle(Theme.textSecondary)
            PillButton(title: "Google 계정으로 로그인", prominent: true, action: onSignIn)
                .padding(.top, 6)
        }
        .padding(.horizontal, Theme.contentInset)
        .padding(.top, 12)
    }
}

/// 첫 응답이 오기 전 자리 표시 (선반 두 줄). Reduce Motion이면 반짝이지 않는다.
private struct ShelfSkeleton: View {
    var rows = false

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var sweep = false

    var body: some View {
        Group {
            if rows { rowSkeleton } else { cardSkeleton }
        }
        .padding(.horizontal, Theme.contentInset)
        // 빛 띠가 왼쪽에서 오른쪽으로 지나간다 (자리 표시 모양에만 보이게 마스크)
        .overlay {
            if !reduceMotion {
                GeometryReader { proxy in
                    LinearGradient(colors: [.clear, Color.white.opacity(0.07), .clear], startPoint: .leading, endPoint: .trailing)
                        .frame(width: proxy.size.width * 0.5)
                        .offset(x: sweep ? proxy.size.width : -proxy.size.width * 0.5)
                }
                .mask { Group { if rows { rowSkeleton } else { cardSkeleton } }.padding(.horizontal, Theme.contentInset) }
                .allowsHitTesting(false)
            }
        }
        .onAppear {
            withAnimation(.linear(duration: 1.4).repeatForever(autoreverses: false)) { sweep = true }
        }
        .accessibilityLabel("불러오는 중")
    }

    private var rowSkeleton: some View {
        VStack(alignment: .leading, spacing: 16) {
            RoundedRectangle(cornerRadius: 6).fill(Theme.raised).frame(width: 120, height: 26)
            VStack(alignment: .leading, spacing: 12) {
                ForEach(0..<8, id: \.self) { _ in
                    HStack(spacing: 14) {
                        RoundedRectangle(cornerRadius: 4).fill(Theme.raised).frame(width: 48, height: 48)
                        VStack(alignment: .leading, spacing: 8) {
                            RoundedRectangle(cornerRadius: 4).fill(Theme.raised).frame(width: 220, height: 12)
                            RoundedRectangle(cornerRadius: 4).fill(Theme.raised).frame(width: 140, height: 10)
                        }
                    }
                }
            }
        }
    }

    private var cardSkeleton: some View {
        VStack(alignment: .leading, spacing: Theme.shelfSpacing) {
            ForEach(0..<2, id: \.self) { _ in
                VStack(alignment: .leading, spacing: 16) {
                    RoundedRectangle(cornerRadius: 6).fill(Theme.raised).frame(width: 220, height: 26)
                    HStack(spacing: 24) {
                        ForEach(0..<6, id: \.self) { _ in
                            VStack(alignment: .leading, spacing: 10) {
                                RoundedRectangle(cornerRadius: Theme.artRadius).fill(Theme.raised)
                                    .frame(width: Theme.cardWidth, height: Theme.cardWidth)
                                RoundedRectangle(cornerRadius: 4).fill(Theme.raised).frame(width: 130, height: 12)
                                RoundedRectangle(cornerRadius: 4).fill(Theme.raised).frame(width: 90, height: 10)
                            }
                        }
                    }
                    .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)
                    .clipped()
                }
            }
        }
    }
}
