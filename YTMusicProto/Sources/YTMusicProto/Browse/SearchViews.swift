import SwiftUI
import YTMCore

/// 위 막대의 검색창 (⌘F). 입력하면 추천어·바로가기가 아래로 펼쳐지고, ↑↓로 고르고 Return으로 검색한다.
struct SearchField: View {
    @Environment(Navigator.self) private var navigator
    @Environment(\.itemAction) private var action
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    @State private var text = ""
    @State private var suggestions = SearchSuggestions()
    @State private var highlighted: Int?
    @State private var isHovering = false
    @FocusState private var isFocused: Bool

    private var showsDropdown: Bool { isFocused && !text.isEmpty && !suggestions.isEmpty }
    private var rowCount: Int { suggestions.queries.count + suggestions.items.count }

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: "magnifyingglass")
                .font(.system(size: 14, weight: .semibold))
                .foregroundStyle(isFocused ? Theme.textPrimary : Theme.textSecondary)
            TextField("노래, 앨범, 아티스트 검색", text: $text)
                .textFieldStyle(.plain)
                .font(.system(size: 14))
                .foregroundStyle(Theme.textPrimary)
                .focused($isFocused)
                .onSubmit { submit(highlightedQuery ?? text) }
                .onKeyPress(.downArrow) { move(1); return .handled }
                .onKeyPress(.upArrow) { move(-1); return .handled }
                .onKeyPress(.escape) {
                    if text.isEmpty { isFocused = false } else { text = "" }
                    return .handled
                }
            if !text.isEmpty {
                Button {
                    text = ""
                    isFocused = true
                } label: {
                    Image(systemName: "xmark.circle.fill")
                        .font(.system(size: 14))
                        .foregroundStyle(Theme.textTertiary)
                }
                .buttonStyle(.plain)
                .help("지우기")
                .transition(.scale.combined(with: .opacity))
            }
        }
        .padding(.horizontal, 14)
        .frame(height: 38)
        .background(
            RoundedRectangle(cornerRadius: 10)
                .fill(isFocused ? Color(white: 0.16) : (isHovering ? Color(white: 0.13) : Color.black.opacity(0.35)))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 10)
                .strokeBorder(isFocused ? Color.white.opacity(0.35) : Theme.hairline.opacity(0.6), lineWidth: 1)
        )
        .onHover { hovering in withAnimation(.easeOut(duration: 0.12)) { isHovering = hovering } }
        .animation(.easeOut(duration: 0.15), value: isFocused)
        .animation(.easeOut(duration: 0.15), value: text.isEmpty)
        .overlay(alignment: .topLeading) {
            if showsDropdown {
                dropdown
                    .offset(y: 46)
                    .transition(reduceMotion ? .opacity : .scale(scale: 0.96, anchor: .top).combined(with: .opacity))
            }
        }
        .animation(.spring(response: 0.3, dampingFraction: 0.85), value: showsDropdown)
        .zIndex(10)
        // ⌘F로 검색창에 들어간다
        .background {
            Button("검색") { isFocused = true }
                .keyboardShortcut("f", modifiers: .command)
                .opacity(0)
                .frame(width: 0, height: 0)
                .accessibilityHidden(true)
        }
        .onAppear { text = navigator.current.query ?? "" }
        .task(id: text) { await loadSuggestions(for: text) }
    }

    // MARK: Dropdown

    private var dropdown: some View {
        VStack(alignment: .leading, spacing: 2) {
            ForEach(Array(suggestions.queries.enumerated()), id: \.offset) { index, query in
                SuggestionRow(isHighlighted: highlighted == index) {
                    HStack(spacing: 12) {
                        Image(systemName: "magnifyingglass")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(Theme.textTertiary)
                            .frame(width: 32)
                        Text(query).font(.system(size: 14, weight: .medium))
                        Spacer(minLength: 0)
                    }
                } action: { submit(query) }
            }
            if !suggestions.items.isEmpty && !suggestions.queries.isEmpty {
                Rectangle().fill(Theme.divider).frame(height: 1).padding(.vertical, 4)
            }
            ForEach(Array(suggestions.items.enumerated()), id: \.element.id) { offset, item in
                SuggestionRow(isHighlighted: highlighted == suggestions.queries.count + offset) {
                    HStack(spacing: 12) {
                        RemoteImage(url: item.thumbnailURL, pointSize: 32)
                            .frame(width: 32, height: 32)
                            .clipShape(item.shape == .circle ? AnyShape(Circle()) : AnyShape(RoundedRectangle(cornerRadius: 4)))
                        VStack(alignment: .leading, spacing: 1) {
                            Text(item.title).font(.system(size: 13, weight: .semibold)).lineLimit(1)
                            Text(item.subtitle).font(.system(size: 12)).foregroundStyle(Theme.textSecondary).lineLimit(1)
                        }
                        Spacer(minLength: 0)
                    }
                } action: {
                    isFocused = false
                    action.open(item)
                }
            }
        }
        .padding(6)
        .frame(width: 420)
        .background(RoundedRectangle(cornerRadius: 12).fill(Color(white: 0.13)))
        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(Theme.hairline.opacity(0.6)))
        .shadow(color: .black.opacity(0.5), radius: 24, y: 12)
    }

    // MARK: Behaviour

    private var highlightedQuery: String? {
        guard let highlighted, highlighted < suggestions.queries.count else { return nil }
        return suggestions.queries[highlighted]
    }

    private func move(_ delta: Int) {
        guard rowCount > 0 else { return }
        let next = (highlighted ?? (delta > 0 ? -1 : rowCount)) + delta
        highlighted = min(max(next, 0), rowCount - 1)
    }

    private func submit(_ query: String) {
        if let highlighted, highlighted >= suggestions.queries.count {
            let item = suggestions.items[highlighted - suggestions.queries.count]
            isFocused = false
            action.open(item)
            return
        }
        let trimmed = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        text = trimmed
        isFocused = false
        withAnimation(reduceMotion ? .linear(duration: 0.15) : .spring(response: 0.42, dampingFraction: 0.88)) {
            navigator.search(trimmed)
        }
    }

    private func loadSuggestions(for input: String) async {
        highlighted = nil
        let trimmed = input.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, isFocused else {
            suggestions = SearchSuggestions()
            return
        }
        try? await Task.sleep(for: .milliseconds(160)) // 타자 치는 동안은 기다린다
        guard !Task.isCancelled else { return }
        let result = await navigator.suggestions(for: trimmed)
        guard !Task.isCancelled else { return }
        suggestions = result
    }
}

private struct SuggestionRow<Label: View>: View {
    let isHighlighted: Bool
    @ViewBuilder let label: () -> Label
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            label()
                .foregroundStyle(Theme.textPrimary)
                .padding(.horizontal, 8)
                .frame(height: 42)
                .background(RoundedRectangle(cornerRadius: 8).fill(isHighlighted || isHovering ? Theme.fill : .clear))
                .contentShape(RoundedRectangle(cornerRadius: 8))
        }
        .buttonStyle(.plain)
        .focusable(false)
        .onHover { isHovering = $0 }
    }
}

// MARK: - Top result

/// 검색 "상위 검색결과": 왼쪽 큰 카드(Spotify식), 오른쪽 곡 4개
struct TopResultView: View {
    let shelf: HomeShelf

    @Environment(\.itemAction) private var action
    @Environment(PlayerModel.self) private var player
    @Environment(Ambient.self) private var ambient
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var isHovering = false

    var body: some View {
        if let top = shelf.items.first {
            HStack(alignment: .top, spacing: 20) {
                bigCard(top)
                if shelf.items.count > 1 {
                    VStack(spacing: 2) {
                        ForEach(shelf.items.dropFirst().prefix(4)) { SongRow(item: $0) }
                    }
                    .frame(maxWidth: .infinity)
                }
            }
            .padding(.horizontal, Theme.contentInset)
        }
    }

    private func bigCard(_ item: MediaItem) -> some View {
        Button { action.open(item) } label: {
            VStack(alignment: .leading, spacing: 16) {
                RemoteImage(url: item.thumbnailURL, pointSize: 112)
                    .frame(width: 112, height: 112)
                    .clipShape(item.shape == .circle ? AnyShape(Circle()) : AnyShape(RoundedRectangle(cornerRadius: 8)))
                    .shadow(color: .black.opacity(0.4), radius: 12, y: 6)
                VStack(alignment: .leading, spacing: 6) {
                    Text(item.title)
                        .font(.system(size: 28, weight: .heavy))
                        .tracking(-0.5)
                        .foregroundStyle(player.isCurrent(item) ? Theme.accent : Theme.textPrimary)
                        .lineLimit(2)
                    Text(item.subtitle)
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(Theme.textSecondary)
                        .lineLimit(1)
                }
            }
            .padding(20)
            .frame(width: 380, height: 250, alignment: .topLeading)
            .background(RoundedRectangle(cornerRadius: 12).fill(isHovering ? Color.white.opacity(0.1) : Color.white.opacity(0.05)))
            .contentShape(RoundedRectangle(cornerRadius: 12))
            .overlay(alignment: .bottomTrailing) {
                if isHovering, item.play != nil {
                    PlayButton(size: 48) { action.play(item) }
                        .padding(18)
                        .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 8)))
                }
            }
        }
        .buttonStyle(PressableStyle(scale: 0.985))
        .focusRing(RoundedRectangle(cornerRadius: 12))
        .onHover { hovering in
            withAnimation(.spring(response: 0.3, dampingFraction: 0.8)) { isHovering = hovering }
            ambient.hover(item.thumbnailURL, isActive: hovering)
        }
        .help(item.subtitle.isEmpty ? item.title : "\(item.title)\n\(item.subtitle)")
    }
}
