import AppKit
import Observation
import SwiftUI

/// YouTube Music 데스크톱의 바탕(#030303)과 반투명 흰색 체계에, Spotify식 떠 있는 패널을 얹은 팔레트.
enum Theme {
    // MARK: Colour

    /// 창 바탕 (music.youtube.com body와 같은 값)
    static let ground = Color(red: 3 / 255, green: 3 / 255, blue: 3 / 255)
    /// 사이드바·본문 패널
    static let panel = Color(red: 18 / 255, green: 18 / 255, blue: 18 / 255)
    /// 패널 위로 한 단 올라온 면 (스켈레톤, 빈 썸네일)
    static let raised = Color.white.opacity(0.07)

    static let textPrimary = Color.white
    static let textSecondary = Color.white.opacity(0.7)
    static let textTertiary = Color.white.opacity(0.5)

    /// 칩·선택된 메뉴·알약 버튼 바탕
    static let fill = Color.white.opacity(0.1)
    static let fillHover = Color.white.opacity(0.16)
    /// 카드·행에 포인터를 올렸을 때
    static let hover = Color.white.opacity(0.06)
    /// 화살표·"더보기" 테두리
    static let hairline = Color.white.opacity(0.2)
    static let divider = Color.white.opacity(0.08)

    /// 재생 버튼과 마크에만 쓰는 단 하나의 강조색
    static let accent = Color(red: 1, green: 0, blue: 0.2)

    // MARK: Type (SF Pro)

    static let greeting = Font.system(size: 40, weight: .heavy)
    static let pageTitle = Font.system(size: 34, weight: .heavy)
    static let shelfTitle = Font.system(size: 28, weight: .bold)
    static let shelfStrapline = Font.system(size: 14, weight: .medium)
    static let cardTitle = Font.system(size: 15, weight: .semibold)
    static let cardSubtitle = Font.system(size: 13)
    static let rowTitle = Font.system(size: 14, weight: .semibold)
    static let rowSubtitle = Font.system(size: 13)
    static let nav = Font.system(size: 15, weight: .semibold)
    static let chip = Font.system(size: 14, weight: .medium)
    static let pill = Font.system(size: 13, weight: .semibold)

    // MARK: Metrics

    static let panelRadius: CGFloat = 12
    static let gutter: CGFloat = 8
    static let sidebarWidth: CGFloat = 240
    static let contentInset: CGFloat = 32
    static let cardWidth: CGFloat = 176
    static let wideCardWidth: CGFloat = 300
    static let artRadius: CGFloat = 6
    static let shelfSpacing: CGFloat = 44
}

extension Color {
    /// API가 주는 0xAARRGGBB 정수 색
    init(argb: UInt32) {
        self.init(
            .sRGB,
            red: Double((argb >> 16) & 0xFF) / 255,
            green: Double((argb >> 8) & 0xFF) / 255,
            blue: Double(argb & 0xFF) / 255,
            opacity: 1
        )
    }
}

/// 누르면 살짝 줄어드는 버튼 (카드·행·타일 공통)
struct PressableStyle: ButtonStyle {
    var scale: CGFloat = 0.97

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .scaleEffect(configuration.isPressed ? scale : 1)
            .animation(.spring(response: 0.25, dampingFraction: 0.7), value: configuration.isPressed)
    }
}

/// 테두리 있는 동그란 아이콘 버튼 (선반 ‹ ›, 뒤로, 새로고침)
struct CircleIconButton: View {
    let systemImage: String
    let label: String
    var size: CGFloat = 36
    var filled = false
    let action: () -> Void

    @State private var isHovering = false
    @Environment(\.isEnabled) private var isEnabled

    var body: some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: size * 0.38, weight: .bold))
                .foregroundStyle(Theme.textPrimary)
                .frame(width: size, height: size)
                .background(
                    Circle().fill(filled ? Color.black.opacity(isHovering ? 0.7 : 0.5) : (isHovering ? Theme.fill : .clear))
                )
                .overlay(Circle().strokeBorder(filled ? .clear : Theme.hairline, lineWidth: 1))
                .contentShape(Circle())
        }
        .buttonStyle(PressableStyle(scale: 0.92))
        .focusRing(Circle())
        .opacity(isEnabled ? 1 : 0.3)
        .onHover { isHovering = $0 }
        .help(label)
        .accessibilityLabel(label)
    }
}

/// 테두리 알약 버튼 ("더보기", "로그아웃")
struct PillButton: View {
    let title: String
    var prominent = false
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            Text(title)
                .font(Theme.pill)
                .lineLimit(1)
                .fixedSize()
                .foregroundStyle(prominent ? Color.black : Theme.textPrimary)
                .padding(.horizontal, 14)
                .frame(height: 32)
                .background(
                    Capsule().fill(prominent ? Color.white.opacity(isHovering ? 0.88 : 1) : (isHovering ? Theme.fill : .clear))
                )
                .overlay(Capsule().strokeBorder(prominent ? .clear : Theme.hairline, lineWidth: 1))
                .contentShape(Capsule())
        }
        .buttonStyle(PressableStyle(scale: 0.95))
        .focusRing(Capsule())
        .onHover { isHovering = $0 }
    }
}

/// 키보드로 이동 중인지 (Tab·방향키를 누르면 켜지고, 마우스를 누르면 꺼진다). 웹의 :focus-visible과 같은 역할.
@MainActor
@Observable
final class FocusVisibility {
    static let shared = FocusVisibility()
    private(set) var isKeyboard = false
    private var monitor: Any?

    func install() {
        guard monitor == nil else { return }
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .leftMouseDown, .rightMouseDown]) { event in
            let navigationKeys: Set<UInt16> = [48, 123, 124, 125, 126] // tab, ←, →, ↓, ↑
            let keyboard = event.type == .keyDown && navigationKeys.contains(event.keyCode)
            let mouse = event.type != .keyDown
            MainActor.assumeIsolated {
                if keyboard { FocusVisibility.shared.isKeyboard = true }
                if mouse { FocusVisibility.shared.isKeyboard = false }
            }
            return event
        }
    }
}

/// Space = 재생/일시정지. 글자를 입력 중이거나(검색창) 키보드로 버튼을 고르고 있을 때는 건드리지 않는다.
@MainActor
enum SpaceToPlay {
    private static var monitor: Any?

    static func install(_ toggle: @escaping @MainActor () -> Void) {
        guard monitor == nil else { return }
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            guard event.keyCode == 49,
                  event.modifierFlags.intersection([.command, .option, .control, .shift]).isEmpty
            else { return event }
            let consumed: Bool = MainActor.assumeIsolated {
                let typing = event.window?.firstResponder is NSText
                guard !typing, !FocusVisibility.shared.isKeyboard else { return false }
                toggle()
                return true
            }
            return consumed ? nil : event
        }
    }
}

/// 시스템 파란 포커스 링 대신 팔레트에 맞는 흰 링 (키보드로 이동할 때만 보인다).
private struct FocusRing<S: InsettableShape>: ViewModifier {
    let shape: S
    @FocusState private var isFocused: Bool

    func body(content: Content) -> some View {
        let visible = isFocused && FocusVisibility.shared.isKeyboard
        content
            .focusEffectDisabled()
            .focused($isFocused)
            .overlay(shape.strokeBorder(Color.white.opacity(visible ? 0.9 : 0), lineWidth: 2).allowsHitTesting(false))
    }
}

extension View {
    func focusRing<S: InsettableShape>(_ shape: S) -> some View {
        modifier(FocusRing(shape: shape))
    }
}
