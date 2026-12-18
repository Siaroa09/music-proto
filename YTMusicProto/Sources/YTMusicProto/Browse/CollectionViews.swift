import SwiftUI
import YTMCore

/// 앨범·재생목록·믹스 페이지 머리: 큰 아트 + 종류 · 제목 · 만든 사람 · 곡 수 + 재생 · 셔플.
/// 처음 열리면 아트가 기울어진 채 커지며 제자리에 서고, 글자와 버튼이 차례로 떠오른다.
struct CollectionHeaderView: View {
    let header: CollectionHeader
    let onOpen: (BrowseEndpoint, String) -> Void
    /// 곡 표가 있으면 걸러 보기 칸을 단다
    var query: Binding<String>?
    /// 걸러 보는 중일 때 "12곡" 같은 결과
    var summary: String?
    /// 곡 표의 곡들 (지금 재생 중인 곡이 있으면 그리로 가는 버튼을 단다)
    var tracks: [MediaItem] = []
    var onReveal: (MediaItem.ID) -> Void = { _ in }

    @Environment(\.itemAction) private var action
    @Environment(PlayerModel.self) private var player
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var shown = false

    /// "싱글 • 2026년" → ("싱글", "2026년")
    private var parts: (kind: String, rest: String) {
        let pieces = header.subtitle.components(separatedBy: " • ")
        return (pieces.first ?? "", pieces.dropFirst().joined(separator: " • "))
    }

    private var isPlayingThis: Bool {
        guard let id = header.playlistId else { return false }
        return player.source?.playlistId == id
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 26) {
            HStack(alignment: .bottom, spacing: 28) {
                art
                info
            }
            HStack(spacing: 12) {
                buttons
                Spacer(minLength: 12)
                if let query {
                    HStack(spacing: 10) {
                        RevealCurrentButton(tracks: tracks, query: query.wrappedValue, onReveal: onReveal)
                        if let summary {
                            Text(summary)
                                .font(.system(size: 13))
                                .foregroundStyle(Theme.textTertiary)
                                .lineLimit(1)
                        }
                        TrackFilterField(query: query)
                    }
                    .opacity(shown ? 1 : 0)
                    .animation(reduceMotion ? .easeOut(duration: 0.2) : .easeOut(duration: 0.4).delay(0.25), value: shown)
                }
            }
        }
        .padding(.horizontal, Theme.contentInset)
        .padding(.top, 76)
        .padding(.bottom, 28)
        .onAppear {
            guard !shown else { return }
            withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.7, dampingFraction: 0.8)) { shown = true }
        }
    }

    private var art: some View {
        RemoteImage(url: header.thumbnailURL, pointSize: 460)
            .frame(width: 228, height: 228)
            .clipShape(RoundedRectangle(cornerRadius: 8))
            .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(Color.white.opacity(0.08)))
            .background(
                // 아트 색이 뒤로 번진 빛 (한 번 흐린 작은 이미지라 가볍다)
                WashImage(url: header.thumbnailURL)
                    .frame(width: 228, height: 228)
                    .scaleEffect(1.18)
                    .opacity(shown ? 0.55 : 0)
                    .blur(radius: 24)
            )
            .scaleEffect(shown || reduceMotion ? 1 : 0.86)
            .rotation3DEffect(.degrees(shown || reduceMotion ? 0 : 14), axis: (x: 0.2, y: 1, z: 0), perspective: 0.6)
            .opacity(shown ? 1 : 0)
    }

    private var info: some View {
        VStack(alignment: .leading, spacing: 10) {
            if !parts.kind.isEmpty {
                Text(parts.kind)
                    .font(.system(size: 13, weight: .bold))
                    .foregroundStyle(Theme.textSecondary)
            }
            Text(header.title)
                .font(.system(size: header.title.count > 18 ? 40 : 56, weight: .black))
                .tracking(-1.2)
                .foregroundStyle(Theme.textPrimary)
                .lineLimit(2)
                .minimumScaleFactor(0.6)
            meta
            if let description = header.description {
                Text(description)
                    .font(.system(size: 13))
                    .foregroundStyle(Theme.textTertiary)
                    .lineLimit(2)
                    .frame(maxWidth: 560, alignment: .leading)
            }
        }
        .offset(y: shown || reduceMotion ? 0 : 18)
        .opacity(shown ? 1 : 0)
        .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.7, dampingFraction: 0.82).delay(0.08), value: shown)
    }

    private var meta: some View {
        HStack(spacing: 8) {
            if let owner = header.owner {
                if let thumbnail = header.ownerThumbnailURL {
                    RemoteImage(url: thumbnail, pointSize: 24)
                        .frame(width: 24, height: 24)
                        .clipShape(Circle())
                }
                if let endpoint = header.ownerEndpoint {
                    OwnerLink(title: owner) { onOpen(endpoint, owner) }
                } else {
                    Text(owner).font(.system(size: 14, weight: .bold)).foregroundStyle(Theme.textPrimary)
                }
            }
            let rest = [parts.rest, header.stats ?? ""].filter { !$0.isEmpty }
            if !rest.isEmpty {
                if header.owner != nil { Text("•").foregroundStyle(Theme.textTertiary) }
                Text(rest.joined(separator: " • "))
                    .font(.system(size: 14))
                    .foregroundStyle(Theme.textSecondary)
            }
        }
        .lineLimit(1)
    }

    private var buttons: some View {
        HStack(spacing: 18) {
            if let play = header.play {
                PlayButton(size: 56) {
                    action.play(MediaItem(title: header.title, subtitle: "", thumbnailURL: header.thumbnailURL, kind: .playlist, play: play))
                }
                .overlay(alignment: .topTrailing) {
                    if isPlayingThis {
                        Equalizer(isAnimating: player.isPlaying, color: .white, barWidth: 2.5, height: 10)
                            .padding(5)
                            .background(Circle().fill(Color.black.opacity(0.7)))
                            .offset(x: 6, y: -6)
                            .transition(.scale.combined(with: .opacity))
                    }
                }
            }
            if let shuffle = header.shuffle {
                CircleIconButton(systemImage: "shuffle", label: "셔플 재생", size: 40, filled: true) {
                    action.play(MediaItem(title: header.title, subtitle: "", thumbnailURL: header.thumbnailURL, kind: .playlist, play: shuffle))
                }
            }
        }
        .scaleEffect(shown || reduceMotion ? 1 : 0.7, anchor: .leading)
        .opacity(shown ? 1 : 0)
        .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.55, dampingFraction: 0.7).delay(0.18), value: shown)
        .animation(.spring(response: 0.35, dampingFraction: 0.75), value: isPlayingThis)
    }
}

/// 만든 사람 이름: 포인터를 올리면 밑줄, 누르면 아티스트 페이지.
private struct OwnerLink: View {
    let title: String
    let action: () -> Void
    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 14, weight: .bold))
                .foregroundStyle(Theme.textPrimary)
                .underline(isHovering)
        }
        .buttonStyle(.plain)
        .onHover { isHovering = $0 }
        .focusRing(RoundedRectangle(cornerRadius: 4))
    }
}

// MARK: - Track table

/// 곡 표를 걸러 보는 검색어 (재생목록·앨범 페이지의 머리·작은 막대 칸과 곡 표가 같이 본다)
private struct TrackQueryKey: EnvironmentKey {
    static let defaultValue = ""
}

extension EnvironmentValues {
    var trackQuery: String {
        get { self[TrackQueryKey.self] }
        set { self[TrackQueryKey.self] = newValue }
    }
}

extension MediaItem {
    /// 곡 표 걸러 보기: 띄어 쓴 낱말이 모두 제목·부른 사람·앨범 어딘가에 있으면 (대소문자·발음 기호 무시)
    func matchesTrackQuery(_ query: String) -> Bool {
        let words = query.split(whereSeparator: \.isWhitespace)
        guard !words.isEmpty else { return true }
        let haystack = [title, byline ?? subtitle, album ?? ""].joined(separator: " ")
        return words.allSatisfy { haystack.localizedStandardContains($0) }
    }
}

/// 걸러 보기를 끝까지 받게 하는 신호 (걸러 보는 중인지 + 받은 곡 수)
struct TrackLoadKey: Hashable {
    let filtering: Bool
    let count: Int
}

enum TrackFilterSummary {
    /// "12곡" / "12곡 · 나머지 받는 중…" (걸러 보지 않으면 nil)
    @MainActor
    static func text(model: BrowseModel) -> String? {
        guard !model.trackQuery.isEmpty else { return nil }
        let count = model.trackItems.filter { $0.matchesTrackQuery(model.trackQuery) }.count
        return model.canLoadMore ? "\(count)곡 · 나머지 받는 중…" : "\(count)곡"
    }
}

/// 재생목록 안에서 곡 찾기 칸. Esc는 지우고 빠져나온다.
struct TrackFilterField: View {
    @Binding var query: String
    var width: CGFloat = 240
    var height: CGFloat = 34
    @FocusState private var focused: Bool

    var body: some View {
        HStack(spacing: 7) {
            Image(systemName: "magnifyingglass")
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(focused ? Theme.textSecondary : Theme.textTertiary)
            TextField("재생목록에서 찾기", text: $query)
                .textFieldStyle(.plain)
                .font(.system(size: 13))
                .focused($focused)
                .onExitCommand {
                    query = ""
                    focused = false
                }
            if !query.isEmpty {
                Button { query = "" } label: {
                    Image(systemName: "xmark.circle.fill")
                        .font(.system(size: 12))
                        .foregroundStyle(Theme.textTertiary)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("지우기")
            }
        }
        .padding(.horizontal, 12)
        .frame(minWidth: 150, maxWidth: width)
        .frame(height: height)
        .background(Capsule().fill(focused ? Theme.fillHover : Theme.fill))
        .overlay(Capsule().strokeBorder(focused ? Theme.hairline : .clear))
        .contentShape(Capsule())
        .onTapGesture { focused = true }
    }
}

/// 지금 재생 중인 곡이 이 표에 있으면: 그 곡으로 스크롤하는 버튼
private struct RevealCurrentButton: View {
    let tracks: [MediaItem]
    let query: String
    let onReveal: (MediaItem.ID) -> Void
    @Environment(PlayerModel.self) private var player
    @State private var isHovering = false

    var body: some View {
        if let current = tracks.first(where: { player.isCurrent($0) && $0.matchesTrackQuery(query) }) {
            Button { onReveal(current.id) } label: {
                HStack(spacing: 7) {
                    Equalizer(isAnimating: player.isPlaying, color: Theme.accent, barWidth: 2, height: 10)
                    Text("재생 중인 곡")
                        .font(.system(size: 12.5, weight: .semibold))
                        .foregroundStyle(Theme.textPrimary)
                }
                .padding(.horizontal, 12)
                .frame(height: 30)
                .background(Capsule().fill(isHovering ? Theme.fillHover : Theme.fill))
                .contentShape(Capsule())
            }
            .buttonStyle(PressableStyle())
            .focusRing(Capsule())
            .onHover { isHovering = $0 }
            .help("지금 재생 중인 곡으로 가기")
            .transition(.opacity.combined(with: .scale(scale: 0.9)))
        }
    }
}

/// 재생목록 머리가 위로 지나가면 위 막대 밑에 내려오는 작은 막대: 재생 · 셔플 · 재생 중인 곡 · 찾기
struct CollectionStickyBar: View {
    let model: BrowseModel
    let header: CollectionHeader
    let onReveal: (MediaItem.ID) -> Void
    @Environment(\.itemAction) private var action

    var body: some View {
        HStack(spacing: 10) {
            if let play = header.play {
                PlayButton(size: 34) { action.play(item(play)) }
                    .help("재생")
            }
            if let shuffle = header.shuffle {
                CircleIconButton(systemImage: "shuffle", label: "셔플 재생", size: 30) { action.play(item(shuffle)) }
            }
            Spacer(minLength: 8)
            RevealCurrentButton(tracks: model.trackItems, query: model.trackQuery, onReveal: onReveal)
            if let summary = TrackFilterSummary.text(model: model) {
                Text(summary)
                    .font(.system(size: 12.5))
                    .foregroundStyle(Theme.textTertiary)
                    .lineLimit(1)
            }
            TrackFilterField(query: Binding(get: { model.trackQuery }, set: { model.trackQuery = $0 }), width: 220, height: 30)
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 7)
        .background(RoundedRectangle(cornerRadius: 14).fill(Color(white: 0.1)))
        .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(Theme.hairline.opacity(0.5)))
        .clipShape(RoundedRectangle(cornerRadius: 14))
        .shadow(color: .black.opacity(0.45), radius: 18, y: 10)
    }

    private func item(_ play: PlayTarget) -> MediaItem {
        MediaItem(title: header.title, subtitle: "", thumbnailURL: header.thumbnailURL, kind: .playlist, play: play)
    }
}

/// 재생목록·앨범의 곡 표 (Spotify 방식): # · 제목/아티스트 · 앨범 · 길이.
/// 행 어디를 눌러도 그 곡부터 이 목록 안에서 이어 재생한다.
/// - 걸러 보기: 머리의 찾기 칸에 쓴 낱말과 맞는 곡만 (번호는 원래 자리 그대로)
/// - 표가 좁으면(760pt 아래: 창이 좁거나 옆 패널이 열려 있으면) 앨범 칸을 빼서 제목에 자리를 준다.
///   넓으면 제목 6 : 앨범 4로 나눈다 (예전엔 반반이라 제목이 많이 잘렸다)
struct TrackList: View {
    let shelf: HomeShelf
    @Environment(\.trackQuery) private var query
    @State private var width: CGFloat = 900

    private var showsArt: Bool { shelf.items.contains { $0.thumbnailURL != nil } }
    /// 앨범 칸은 앨범이 있는 곡이 넷 중 하나는 될 때만 (커버 영상이 많은 재생목록은 칸이 거의 비어 제목 자리만 뺏었다)
    private var hasAlbum: Bool {
        let withAlbum = shelf.items.filter { !($0.album ?? "").isEmpty }.count
        return withAlbum > 0 && withAlbum * 4 >= shelf.items.count
    }

    private var columns: TrackColumns {
        let number: CGFloat = shelf.items.count >= 1000 ? 40 : shelf.items.count >= 100 ? 32 : 28
        let inner = width - 24 - number - TrackColumns.durationWidth - TrackColumns.spacing * 3
        let album: CGFloat? = hasAlbum && width >= 760 ? (inner * 0.4).rounded() : nil
        return TrackColumns(number: number, album: album, showsArt: showsArt)
    }

    var body: some View {
        let columns = columns
        let rows = shelf.items.enumerated()
            .filter { query.isEmpty || $0.element.matchesTrackQuery(query) }
            .map { (number: $0.offset + 1, item: $0.element) }
        VStack(spacing: 6) {
            HStack(spacing: TrackColumns.spacing) {
                Text("#").frame(width: columns.number, alignment: .center)
                Text("제목").frame(maxWidth: .infinity, alignment: .leading)
                if let album = columns.album {
                    Text("앨범").frame(width: album, alignment: .leading)
                }
                Image(systemName: "clock").frame(width: TrackColumns.durationWidth, alignment: .trailing)
            }
            .font(.system(size: 12, weight: .semibold))
            .foregroundStyle(Theme.textTertiary)
            .padding(.horizontal, 12)
            .padding(.bottom, 6)
            .overlay(alignment: .bottom) { Rectangle().fill(Theme.divider).frame(height: 1) }

            if rows.isEmpty && !query.isEmpty {
                Text("‘\(query)’와 맞는 곡이 없어요.")
                    .font(.system(size: 14))
                    .foregroundStyle(Theme.textTertiary)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 18)
            }

            LazyVStack(spacing: 0) {
                ForEach(rows, id: \.item.id) { row in
                    TrackRow(number: row.number, item: row.item, columns: columns)
                        .id(row.item.id)
                }
            }
        }
        .padding(.horizontal, Theme.contentInset - 12)
        .background(GeometryReader { proxy in
            Color.clear
                .onAppear { width = proxy.size.width }
                .onChange(of: proxy.size.width) { _, newWidth in width = newWidth }
        })
    }
}

/// 곡 표 칸 폭
struct TrackColumns: Equatable {
    static let spacing: CGFloat = 14
    static let durationWidth: CGFloat = 52
    let number: CGFloat
    /// nil이면 앨범 칸을 그리지 않는다
    let album: CGFloat?
    let showsArt: Bool
}

private struct TrackRow: View {
    let number: Int
    let item: MediaItem
    let columns: TrackColumns

    @Environment(\.itemAction) private var action
    @Environment(PlayerModel.self) private var player
    @State private var isHovering = false

    var body: some View {
        let isCurrent = player.isCurrent(item)
        Button { action.play(item) } label: {
            HStack(spacing: TrackColumns.spacing) {
                ZStack {
                    if isCurrent {
                        Equalizer(isAnimating: player.isPlaying, color: Theme.accent, barWidth: 3, height: 14)
                    } else if isHovering {
                        Image(systemName: "play.fill")
                            .font(.system(size: 13, weight: .bold))
                            .foregroundStyle(Theme.textPrimary)
                    } else {
                        Text("\(number)")
                            .font(.system(size: 13, weight: .medium).monospacedDigit())
                            .foregroundStyle(Theme.textSecondary)
                            .minimumScaleFactor(0.8)
                    }
                }
                .frame(width: columns.number)

                HStack(spacing: 12) {
                    if columns.showsArt {
                        RemoteImage(url: item.thumbnailURL, pointSize: 36)
                            .frame(width: 36, height: 36)
                            .clipShape(RoundedRectangle(cornerRadius: 4))
                    }
                    VStack(alignment: .leading, spacing: 2) {
                        Text(item.title)
                            .font(Theme.rowTitle)
                            .foregroundStyle(isCurrent ? Theme.accent : Theme.textPrimary)
                            .lineLimit(1)
                        if let byline = item.byline {
                            Text(byline)
                                .font(.system(size: 12.5))
                                .foregroundStyle(Theme.textSecondary)
                                .lineLimit(1)
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)

                if let album = columns.album {
                    Text(item.album ?? "")
                        .font(.system(size: 13))
                        .foregroundStyle(Theme.textSecondary)
                        .lineLimit(1)
                        .frame(width: album, alignment: .leading)
                }

                Text(item.duration ?? "")
                    .font(.system(size: 13).monospacedDigit())
                    .foregroundStyle(Theme.textSecondary)
                    .frame(width: TrackColumns.durationWidth, alignment: .trailing)
            }
            .padding(.horizontal, 12)
            .frame(height: columns.showsArt ? 52 : 44)
            .background(RoundedRectangle(cornerRadius: 6).fill(isCurrent ? Theme.hover : isHovering ? Theme.hover : .clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(PressableStyle(scale: 0.99))
        .focusRing(RoundedRectangle(cornerRadius: 6))
        .onHover { hovering in withAnimation(.easeOut(duration: 0.12)) { isHovering = hovering } }
        .modifier(ItemContextMenu(item: item))
        .animation(.easeOut(duration: 0.2), value: isCurrent)
        .help(helpText)
        .accessibilityLabel("\(number). \(item.title)")
    }

    /// 잘린 제목·부른 사람·앨범을 다 보여 주는 도움말
    private var helpText: String {
        [item.title, item.byline, item.album].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " — ")
    }
}
