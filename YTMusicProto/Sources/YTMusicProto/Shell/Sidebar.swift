import SwiftUI
import YTMCore

/// 왼쪽 패널: 마크, 섹션 메뉴(⌘1–4), 내 보관함 재생목록(찾기·정렬), 계정.
struct Sidebar: View {
    @Environment(Navigator.self) private var navigator
    @Environment(AuthStore.self) private var auth
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Namespace private var selectionNamespace
    let onSignIn: () -> Void

    /// 패널 왼쪽에서 신호등 버튼과 마크까지 (위에서 버튼까지도 거의 같아서 둥근 모서리 안에 고르게 앉는다)
    static let chromeInset: CGFloat = 12

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            // 신호등 버튼 자리: 창을 끌 수 있고, 닫기·최소화·확대 버튼을 이 띠 가운데로 옮긴다
            SidebarTopStrip(leadingInset: Self.chromeInset).frame(height: 36)

            // 왼쪽 끝을 신호등 버튼과 맞춘다
            mark
                .padding(.horizontal, Self.chromeInset)
                .padding(.bottom, 18)

            VStack(spacing: 2) {
                ForEach(SidebarSection.allCases) { section in
                    NavRow(section: section, isSelected: navigator.section == section, namespace: selectionNamespace) {
                        // 선택 알약이 메뉴 사이를 미끄러지고, 본문은 같은 스프링으로 바뀐다.
                        withAnimation(reduceMotion ? .easeOut(duration: 0.15) : .spring(response: 0.4, dampingFraction: 0.82)) {
                            navigator.select(section)
                        }
                    }
                }
            }
            .padding(.horizontal, 8)

            Rectangle().fill(Theme.divider).frame(height: 1)
                .padding(.horizontal, 16)
                .padding(.top, 14)
                .padding(.bottom, 10)

            PlaylistSection()

            Spacer(minLength: 0)
            account
        }
        .frame(width: Theme.sidebarWidth)
        .frame(maxHeight: .infinity)
        .background(RoundedRectangle(cornerRadius: Theme.panelRadius).fill(Theme.panel))
    }

    private var mark: some View {
        HStack(spacing: 8) {
            Image(systemName: "waveform")
                .font(.system(size: 17, weight: .black))
                .foregroundStyle(Theme.accent)
            Text("Music")
                .font(.system(size: 19, weight: .heavy))
                .tracking(-0.5)
                .foregroundStyle(Theme.textPrimary)
            Text("Proto")
                .font(.system(size: 19, weight: .regular))
                .tracking(-0.5)
                .foregroundStyle(Theme.textTertiary)
        }
        .accessibilityElement(children: .combine)
        .accessibilityLabel("Music Proto")
    }

    private var account: some View {
        Group {
            if auth.isSignedIn {
                ProfileButton()
                    .padding(.horizontal, 8)
                    .padding(.vertical, 8)
            } else {
                HStack(spacing: 10) {
                    PillButton(title: "로그인", prominent: true, action: onSignIn)
                    Spacer()
                    CircleIconButton(systemImage: "gearshape", label: "설정 (⌘,)", size: 32) {
                        AppLinks.openSettings(tab: .general)
                    }
                }
                .padding(14)
            }
        }
        .overlay(alignment: .top) { Rectangle().fill(Theme.divider).frame(height: 1) }
    }
}

/// 섹션 메뉴 한 줄. 고르면 흰 10% 알약 바탕 + 채운 아이콘 (YouTube Music과 같은 표현).
private struct NavRow: View {
    let section: SidebarSection
    let isSelected: Bool
    let namespace: Namespace.ID
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 16) {
                Image(systemName: section.symbol(selected: isSelected))
                    .font(.system(size: 18, weight: .medium))
                    .frame(width: 24)
                    .contentTransition(.symbolEffect(.replace))
                Text(section.title)
                    .font(Theme.nav)
                Spacer()
            }
            .foregroundStyle(isSelected || isHovering ? Theme.textPrimary : Theme.textSecondary)
            .padding(.horizontal, 14)
            .frame(height: 44)
            .background {
                if isSelected {
                    RoundedRectangle(cornerRadius: 8)
                        .fill(Theme.fill)
                        .matchedGeometryEffect(id: "navSelection", in: namespace)
                } else if isHovering {
                    RoundedRectangle(cornerRadius: 8).fill(Theme.hover)
                }
            }
            .contentShape(RoundedRectangle(cornerRadius: 8))
        }
        .buttonStyle(PressableStyle(scale: 0.98))
        .focusRing(RoundedRectangle(cornerRadius: 8))
        .keyboardShortcut(KeyEquivalent(section.shortcut), modifiers: .command)
        .onHover { hovering in withAnimation(.easeOut(duration: 0.12)) { isHovering = hovering } }
        .help("\(section.title) (⌘\(String(section.shortcut)))")
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
}

/// 내 보관함 재생목록: 머리(개수·찾기·정렬) + 표지가 달린 목록.
/// 재생목록이 많을 때 글자만 길게 늘어서 찾기 어려웠다: 표지로 알아보고, 이름으로 걸러 찾고, 이름순으로도 볼 수 있다.
private struct PlaylistSection: View {
    @Environment(Navigator.self) private var navigator
    @Environment(AuthStore.self) private var auth
    @Environment(\.itemAction) private var action
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @AppStorage("sidebarPlaylistsByName") private var sortByName = false
    @State private var query = ""
    @State private var isFiltering = false
    @FocusState private var fieldFocused: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            header
            if isFiltering { filterField }
            content
        }
    }

    private var header: some View {
        HStack(spacing: 6) {
            Text("재생목록")
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(Theme.textSecondary)
            if !navigator.playlists.isEmpty {
                Text("\(navigator.playlists.count)")
                    .font(.system(size: 11, weight: .medium))
                    .monospacedDigit()
                    .foregroundStyle(Theme.textTertiary)
            }
            Spacer(minLength: 4)
            if !navigator.playlists.isEmpty {
                SmallIconButton(systemImage: "magnifyingglass", label: "재생목록 찾기", isOn: isFiltering) {
                    setFiltering(!isFiltering)
                }
                Menu {
                    Picker("정렬", selection: $sortByName) {
                        Text("최근 활동 순").tag(false)
                        Text("이름순").tag(true)
                    }
                    .pickerStyle(.inline)
                } label: {
                    Image(systemName: "arrow.up.arrow.down")
                        .font(.system(size: 11, weight: .semibold))
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .frame(width: 24, height: 24)
                .help(sortByName ? "정렬: 이름순" : "정렬: 최근 활동 순")
                .accessibilityLabel("재생목록 정렬")
            }
        }
        .padding(.leading, 18)
        .padding(.trailing, 12)
        .frame(height: 24)
    }

    private var filterField: some View {
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass")
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(Theme.textTertiary)
            TextField("이름으로 찾기", text: $query)
                .textFieldStyle(.plain)
                .font(.system(size: 12.5))
                .focused($fieldFocused)
                .onSubmit { if let first = shown.first { action.open(first) } }
                .onExitCommand { setFiltering(false) }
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
        .padding(.horizontal, 9)
        .frame(height: 28)
        .background(RoundedRectangle(cornerRadius: 7).fill(Theme.fill))
        .padding(.horizontal, 12)
        .transition(.opacity.combined(with: .move(edge: .top)))
    }

    @ViewBuilder
    private var content: some View {
        if navigator.playlists.isEmpty {
            Text(auth.isSignedIn ? "재생목록 불러오는 중…" : "로그인하면 보관함 재생목록이 여기에 보여요.")
                .font(.system(size: 12))
                .foregroundStyle(Theme.textTertiary)
                .padding(.horizontal, 18)
                .padding(.top, 2)
        } else if shown.isEmpty {
            Text("‘\(query)’ 이름의 재생목록이 없어요.")
                .font(.system(size: 12))
                .foregroundStyle(Theme.textTertiary)
                .padding(.horizontal, 18)
                .padding(.top, 4)
        } else {
            ScrollView(.vertical) {
                LazyVStack(alignment: .leading, spacing: 1) {
                    ForEach(shown) { item in
                        PlaylistRow(item: item, detail: detail(for: item), isCurrent: isCurrent(item))
                    }
                }
                .padding(.horizontal, 8)
                .padding(.bottom, 12)
            }
            .scrollIndicators(.automatic)
            .mask(LinearGradient(stops: [.init(color: .black, location: 0.92), .init(color: .clear, location: 1)],
                                 startPoint: .top, endPoint: .bottom))
        }
    }

    // MARK: 걸러 보기·정렬

    private var shown: [MediaItem] {
        let needle = query.trimmingCharacters(in: .whitespaces)
        var items = navigator.playlists
        if !needle.isEmpty {
            items = items.filter { $0.title.localizedStandardContains(needle) || $0.subtitle.localizedStandardContains(needle) }
        }
        if sortByName {
            items.sort { $0.title.localizedStandardCompare($1.title) == .orderedAscending }
        }
        return items
    }

    private func setFiltering(_ on: Bool) {
        withAnimation(reduceMotion ? nil : .spring(response: 0.3, dampingFraction: 0.9)) {
            isFiltering = on
            if !on { query = "" }
        }
        fieldFocused = on
    }

    /// 부제에서 내 이름은 뺀다 ("내이름 • 트랙 222개" → "트랙 222개"): 내 보관함이라 다 내 것이다
    private func detail(for item: MediaItem) -> String {
        guard let me = auth.account?.name, !me.isEmpty else { return item.subtitle }
        let parts = item.subtitle.components(separatedBy: " • ").filter { $0 != me }
        return parts.joined(separator: " • ")
    }

    private func isCurrent(_ item: MediaItem) -> Bool {
        let id = item.endpoint?.browseId ?? item.browseId ?? (item.playlistId ?? item.play?.playlistId).map { "VL" + $0 }
        return id != nil && navigator.current.browseId == id
    }
}

/// 보관함 재생목록 한 줄: 표지 + 제목 + 부제. 누르면 앱 안에서 재생목록 페이지를 연다.
private struct PlaylistRow: View {
    let item: MediaItem
    let detail: String
    let isCurrent: Bool
    @Environment(\.itemAction) private var action
    @State private var isHovering = false

    var body: some View {
        Button {
            action.open(item)
        } label: {
            HStack(spacing: 10) {
                RemoteImage(url: item.thumbnailURL, pointSize: 36)
                    .frame(width: 36, height: 36)
                    .clipShape(RoundedRectangle(cornerRadius: 4))
                VStack(alignment: .leading, spacing: 1) {
                    Text(item.title)
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(Theme.textPrimary)
                        .lineLimit(1)
                    if !detail.isEmpty {
                        Text(detail)
                            .font(.system(size: 11.5))
                            .foregroundStyle(Theme.textTertiary)
                            .lineLimit(1)
                    }
                }
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 6)
            .padding(.vertical, 4)
            .background(RoundedRectangle(cornerRadius: 6).fill(isCurrent ? Theme.fill : isHovering ? Theme.hover : .clear))
            .contentShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .focusRing(RoundedRectangle(cornerRadius: 6))
        .onHover { isHovering = $0 }
        .help(item.title)
        .accessibilityLabel(detail.isEmpty ? item.title : "\(item.title), \(detail)")
        .accessibilityAddTraits(isCurrent ? .isSelected : [])
    }
}

/// 사이드바 머리에 쓰는 작은 아이콘 버튼 (켜짐 상태가 있다)
private struct SmallIconButton: View {
    let systemImage: String
    let label: String
    var isOn = false
    let action: () -> Void
    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(isOn || isHovering ? Theme.textPrimary : Theme.textSecondary)
                .frame(width: 24, height: 24)
                .background(Circle().fill(isOn ? Theme.fill : isHovering ? Theme.hover : .clear))
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .focusRing(Circle())
        .onHover { isHovering = $0 }
        .help(label)
        .accessibilityLabel(label)
        .accessibilityAddTraits(isOn ? .isSelected : [])
    }
}

/// 사이드바 맨 아래 프로필: Google 계정 사진·이름·핸들. 누르면 계정 메뉴(설정·소리·잠자기 타이머 등)가 위로 열린다.
private struct ProfileButton: View {
    @Environment(AuthStore.self) private var auth
    @State private var anchor = AnchorHolder()
    @State private var isHovering = false

    var body: some View {
        Button {
            if let view = anchor.view { AccountMenu.show(above: view) }
        } label: {
            HStack(spacing: 10) {
                AccountAvatar(image: auth.avatar, name: auth.account?.name, size: 32)
                VStack(alignment: .leading, spacing: 1) {
                    Text(auth.account?.name ?? "로그인됨")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(Theme.textPrimary)
                        .lineLimit(1)
                    if let handle = auth.account?.handle {
                        Text(handle)
                            .font(.system(size: 12))
                            .foregroundStyle(Theme.textTertiary)
                            .lineLimit(1)
                    }
                }
                Spacer(minLength: 4)
                Image(systemName: "chevron.up.chevron.down")
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundStyle(isHovering ? Theme.textSecondary : Theme.textTertiary)
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 7)
            .background(RoundedRectangle(cornerRadius: 8).fill(isHovering ? Theme.hover : .clear))
            .contentShape(RoundedRectangle(cornerRadius: 8))
        }
        .buttonStyle(PressableStyle())
        .focusRing(RoundedRectangle(cornerRadius: 8))
        .background(MenuAnchor(holder: anchor))
        .onHover { hovering in withAnimation(.easeOut(duration: 0.12)) { isHovering = hovering } }
        .help("계정 메뉴")
        .accessibilityLabel("\(auth.account?.name ?? "계정") 메뉴")
    }
}
