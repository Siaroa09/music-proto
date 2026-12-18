import SwiftUI
import YTMCore

/// 선반 하나: 머리(프로필 사진·제목·부제·더보기·‹ ›)와 레이아웃별 본문.
struct ShelfView: View {
    let shelf: HomeShelf
    let onMore: (BrowseEndpoint, String) -> Void

    /// 가로 스크롤 위치 (맨 앞에 보이는 열의 인덱스)
    @State private var position: Int?
    @State private var viewportWidth: CGFloat = 800

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            if hasHeader { header }
            content
        }
    }

    // MARK: Header

    /// 제목도 "더보기"도 넘길 칸도 없으면 머리 줄을 그리지 않는다 (둘러보기 맨 위 버튼 묶음 등).
    private var hasHeader: Bool {
        !shelf.title.isEmpty || shelf.more != nil || isPaged
    }

    private var header: some View {
        HStack(alignment: .center, spacing: 14) {
            if let avatar = shelf.headerThumbnailURL {
                RemoteImage(url: avatar, pointSize: 56)
                    .frame(width: 56, height: 56)
                    .clipShape(Circle())
            }
            VStack(alignment: .leading, spacing: 2) {
                Text(shelf.title)
                    .font(Theme.shelfTitle)
                    .tracking(-0.4)
                    .foregroundStyle(Theme.textPrimary)
                    .lineLimit(1)
                if let strapline = shelf.strapline {
                    Text(strapline)
                        .font(Theme.shelfStrapline)
                        .foregroundStyle(Theme.textSecondary)
                        .lineLimit(1)
                }
            }
            Spacer(minLength: 16)
            if let more = shelf.more {
                PillButton(title: "더보기") { onMore(more, shelf.title) }
            }
            if isPaged {
                CircleIconButton(systemImage: "chevron.left", label: "이전") { page(by: -1) }
                    .disabled((position ?? 0) <= 0)
                CircleIconButton(systemImage: "chevron.right", label: "다음") { page(by: 1) }
                    .disabled((position ?? 0) >= lastStart)
            }
        }
        .padding(.horizontal, Theme.contentInset)
    }

    // MARK: Content

    @ViewBuilder
    private var content: some View {
        switch shelf.layout {
        case .topResult:
            TopResultView(shelf: shelf)
        case .tracks:
            TrackList(shelf: shelf)
        case .carousel:
            carousel(columns: shelf.items.map { [$0] }) { item in
                MediaCard(item: item)
            }
        case let .rowCarousel(rows):
            let columns = stride(from: 0, to: shelf.items.count, by: rows).map {
                Array(shelf.items[$0..<min($0 + rows, shelf.items.count)])
            }
            carousel(columns: columns) { item in
                if item.kind == .navigation {
                    NavigationTile(item: item)
                } else {
                    SongRow(item: item, width: 360)
                }
            }
        case .list:
            LazyVStack(spacing: 2) {
                ForEach(shelf.items) { item in
                    SongRow(item: item)
                }
            }
            .padding(.horizontal, Theme.contentInset - 8)
        case .grid:
            if shelf.items.allSatisfy({ $0.kind == .navigation }) {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 200), spacing: 12)], alignment: .leading, spacing: 12) {
                    ForEach(shelf.items) { NavigationTile(item: $0, width: nil) }
                }
                .padding(.horizontal, Theme.contentInset)
            } else {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: Theme.cardWidth + 20), spacing: 4)],
                          alignment: .leading, spacing: 8) {
                    ForEach(shelf.items) { MediaCard(item: $0, uniform: true) }
                }
                .padding(.horizontal, Theme.contentInset - 10)
            }
        }
    }

    private func carousel<Cell: View>(
        columns: [[MediaItem]], @ViewBuilder cell: @escaping (MediaItem) -> Cell
    ) -> some View {
        ScrollView(.horizontal) {
            // 한 선반은 수십 칸이라 다 그려 둔다. LazyHStack은 아직 안 그린 칸의 자리를 어림해서,
            // 폭이 섞인 선반(정사각형 + 16:9)에서 ‹ › 로 넘기면 어림한 곳까지 갔다가 실제 자리로 툭 튀었다.
            HStack(alignment: .top, spacing: columnSpacing) {
                ForEach(columns.indices, id: \.self) { index in
                    VStack(alignment: .leading, spacing: 4) {
                        ForEach(columns[index]) { cell($0) }
                    }
                    .id(index)
                }
            }
            .scrollTargetLayout()
        }
        // 양옆 여백은 안쪽 padding이 아니라 content margin으로 준다. padding이면 ‹ › 로 넘길 때
        // 맨 앞 칸이 여백을 무시하고 패널 끝에 딱 붙어서, 카드가 가장자리에서 잘려 보이고
        // 처음으로 돌아와도 첫 카드(다시보기 믹스 등)가 원래 자리보다 왼쪽에 붙었다.
        .contentMargins(.horizontal, sideInset, for: .scrollContent)
        .scrollIndicators(.never)
        // 손으로 굴릴 때는 macOS 기본 스크롤 그대로 (트랙패드 관성, 마우스 휠 가속, Shift+휠 가로 스크롤).
        // 카드 단위로 딱 맞춰 멈추게(.viewAligned) 하면 휠 한 칸마다 다음 카드로 튀고 가속·관성이 먹지 않는다.
        // ‹ › 버튼만 한 화면씩 넘긴다 (scrollPosition).
        .scrollPosition(id: $position, anchor: .leading)
        .background(GeometryReader { proxy in
            Color.clear.onAppear { viewportWidth = proxy.size.width }
                .onChange(of: proxy.size.width) { _, width in viewportWidth = width }
        })
    }

    // MARK: Paging

    private var isPaged: Bool {
        switch shelf.layout {
        case .carousel, .rowCarousel: lastStart > 0
        case .list, .grid, .topResult, .tracks: false
        }
    }

    private var columnCount: Int {
        if case let .rowCarousel(rows) = shelf.layout { return (shelf.items.count + rows - 1) / rows }
        return shelf.items.count
    }

    private var columnSpacing: CGFloat {
        shelf.layout == .carousel ? 4 : 16
    }

    /// 선반 양옆 여백 (카드는 자기 둘레 10pt 여백이 있어서 그만큼 덜 준다)
    private var sideInset: CGFloat {
        Theme.contentInset - (shelf.layout == .carousel ? 10 : 8)
    }

    /// 칸마다 폭. 카드 선반은 정사각형(176)과 16:9(300) 카드가 섞일 수 있다 (다시 듣기: 믹스 + 영상).
    private var columnWidths: [CGFloat] {
        switch shelf.layout {
        case .carousel:
            shelf.items.map { ($0.shape == .wide ? Theme.wideCardWidth : Theme.cardWidth) + 20 }
        case .rowCarousel:
            Array(repeating: shelf.items.first?.kind == .navigation ? 200 : 360, count: columnCount)
        case .list, .grid, .topResult, .tracks:
            []
        }
    }

    /// 여백 안쪽으로 보이는 폭
    private var visibleWidth: CGFloat { viewportWidth - sideInset * 2 }

    /// 끝까지 넘겼을 때 맨 앞에 오는 칸: 여기서부터 끝까지가 한 화면에 다 들어간다.
    private var lastStart: Int {
        let widths = columnWidths
        var used: CGFloat = 0
        var start = widths.count
        while start > 0 {
            let width = widths[start - 1] + (start < widths.count ? columnSpacing : 0)
            if used + width > visibleWidth + 0.5 { break }
            used += width
            start -= 1
        }
        return min(start, max(0, widths.count - 1))
    }

    /// 한 화면 넘기기. 앞으로: 지금 화면에 다 안 들어가는 첫 칸이 맨 앞에 온다.
    /// 뒤로: 지금 맨 앞 칸 바로 앞까지가 한 화면에 꽉 차도록 거슬러 간다. 칸 폭이 섞여도 건너뛰는 카드가 없다.
    private func page(by direction: Int) {
        let widths = columnWidths
        guard !widths.isEmpty else { return }
        let current = min(max(0, position ?? 0), widths.count - 1)
        var index = current
        var used: CGFloat = 0
        if direction > 0 {
            while index < widths.count {
                let width = widths[index] + (index > current ? columnSpacing : 0)
                if used + width > visibleWidth + 0.5 { break }
                used += width
                index += 1
            }
            index = min(max(index, current + 1), lastStart)
        } else {
            while index > 0 {
                let width = widths[index - 1] + (index < current ? columnSpacing : 0)
                if used + width > visibleWidth + 0.5 { break }
                used += width
                index -= 1
            }
            index = max(0, min(index, current - 1))
        }
        withAnimation(.spring(response: 0.45, dampingFraction: 0.9)) { position = index }
    }
}
