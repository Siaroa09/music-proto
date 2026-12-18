import SwiftUI

/// 도움말 › 키보드 단축키: 앱에서 쓸 수 있는 단축키 한 장
struct ShortcutsView: View {
    private struct Group: Identifiable {
        let title: String
        let rows: [(keys: String, action: String)]
        var id: String { title }
    }

    private let groups: [Group] = [
        Group(title: "재생", rows: [
            ("Space", "재생 / 일시정지"),
            ("⌘ →", "다음 곡"),
            ("⌘ ←", "이전 곡 (3초 넘게 들었으면 처음으로)"),
            ("⌘ ↑ / ⌘ ↓", "볼륨 높이기 / 낮추기"),
            ("⇧ ⌘ C", "지금 곡 링크 복사"),
        ]),
        Group(title: "화면", rows: [
            ("⌥ ⌘ L", "가사 열기·닫기"),
            ("⌥ ⌘ U", "재생목록 열기·닫기"),
            ("⌥ ⌘ V", "영상 보기 (Esc로 닫기)"),
            ("⌥ ⌘ F", "집중 모드"),
            ("F", "집중 모드에서 전체화면"),
            ("Esc", "집중 모드에서 전체화면 끝내기 / 닫기"),
        ]),
        Group(title: "이동", rows: [
            ("⌘ 1 – 4", "홈 · 둘러보기 · 보관함 · 기록"),
            ("⌘ F", "검색"),
            ("⌘ [", "뒤로"),
            ("⌘ R", "새로고침 (추천도 새로)"),
        ]),
        Group(title: "앱", rows: [
            ("⌘ ,", "설정"),
            ("⌘ W", "창 닫기 (소리는 계속 나요)"),
        ]),
    ]

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                ForEach(groups) { group in
                    VStack(alignment: .leading, spacing: 8) {
                        Text(group.title)
                            .font(.system(size: 13, weight: .bold))
                            .foregroundStyle(Theme.textSecondary)
                        VStack(spacing: 0) {
                            ForEach(Array(group.rows.enumerated()), id: \.offset) { index, row in
                                HStack {
                                    Text(row.action)
                                        .font(.system(size: 13))
                                    Spacer(minLength: 16)
                                    Text(row.keys)
                                        .font(.system(size: 12, weight: .semibold).monospaced())
                                        .padding(.horizontal, 8)
                                        .padding(.vertical, 3)
                                        .background(RoundedRectangle(cornerRadius: 5).fill(Theme.fill))
                                }
                                .padding(.horizontal, 12)
                                .padding(.vertical, 8)
                                if index < group.rows.count - 1 {
                                    Rectangle().fill(Theme.divider).frame(height: 1).padding(.leading, 12)
                                }
                            }
                        }
                        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.raised))
                    }
                }
            }
            .padding(24)
        }
        .frame(width: 440, height: 620)
        .background(Theme.panel)
        .preferredColorScheme(.dark)
    }
}

/// 도움말 메뉴에 "키보드 단축키" 추가
struct HelpCommands: Commands {
    @Environment(\.openWindow) private var openWindow

    var body: some Commands {
        CommandGroup(before: .help) {
            Button("키보드 단축키") { openWindow(id: "shortcuts") }
                .keyboardShortcut("/", modifiers: .command)
            Divider()
        }
    }
}
