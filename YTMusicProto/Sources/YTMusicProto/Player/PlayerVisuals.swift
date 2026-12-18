import AppKit
import SwiftUI

// MARK: - Equalizer

/// "지금 재생 중" 막대 세 개. Core Animation 레이어로 움직여서(렌더 서버가 돌림) 앱 메인 스레드를 쓰지 않는다.
/// 일시정지면 제자리에 멈추고, Reduce Motion이면 서 있다.
struct Equalizer: View {
    var isAnimating: Bool
    var color: Color = Theme.accent
    var barWidth: CGFloat = 3
    var height: CGFloat = 14

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        EqualizerLayers(isAnimating: isAnimating && !reduceMotion, color: NSColor(color), barWidth: barWidth)
            .frame(width: barWidth * 3 + barWidth * 0.7 * 2, height: height)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
    }
}

private struct EqualizerLayers: NSViewRepresentable {
    let isAnimating: Bool
    let color: NSColor
    let barWidth: CGFloat

    func makeNSView(context: Context) -> BarsView { BarsView() }

    func updateNSView(_ view: BarsView, context: Context) {
        view.configure(color: color, barWidth: barWidth, animating: isAnimating)
    }

    final class BarsView: NSView {
        private var bars: [CALayer] = []
        private var barWidth: CGFloat = 3
        private var animating = false
        private let rest: [CGFloat] = [0.45, 0.8, 0.6]
        private let patterns: [[CGFloat]] = [
            [0.3, 1.0, 0.55, 0.9, 0.4, 0.75, 0.3],
            [0.85, 0.4, 1.0, 0.5, 0.95, 0.35, 0.85],
            [0.5, 0.9, 0.3, 0.7, 1.0, 0.45, 0.5],
        ]
        private let durations: [CFTimeInterval] = [1.15, 0.95, 1.3]

        override init(frame frameRect: NSRect) {
            super.init(frame: frameRect)
            wantsLayer = true
            for index in 0..<3 {
                let bar = CALayer()
                bar.anchorPoint = CGPoint(x: 0.5, y: 0) // 아래에서 위로 자란다
                bar.transform = CATransform3DMakeScale(1, rest[index], 1)
                layer?.addSublayer(bar)
                bars.append(bar)
            }
        }

        required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

        func configure(color: NSColor, barWidth: CGFloat, animating: Bool) {
            self.barWidth = barWidth
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            bars.forEach { $0.backgroundColor = color.cgColor }
            CATransaction.commit()
            needsLayout = true
            setAnimating(animating)
        }

        override func layout() {
            super.layout()
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            for (index, bar) in bars.enumerated() {
                bar.bounds = CGRect(x: 0, y: 0, width: barWidth, height: bounds.height)
                bar.position = CGPoint(x: CGFloat(index) * barWidth * 1.7 + barWidth / 2, y: 0)
                bar.cornerRadius = barWidth / 2
            }
            CATransaction.commit()
        }

        private func setAnimating(_ on: Bool) {
            guard on != animating else { return }
            animating = on
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            for (index, bar) in bars.enumerated() {
                bar.removeAnimation(forKey: "level")
                if on {
                    bar.transform = CATransform3DIdentity
                    let animation = CAKeyframeAnimation(keyPath: "transform.scale.y")
                    animation.values = patterns[index]
                    animation.duration = durations[index]
                    animation.calculationMode = .cubic
                    animation.repeatCount = .infinity
                    animation.beginTime = CACurrentMediaTime() - Double(index) * 0.17
                    bar.add(animation, forKey: "level")
                } else {
                    bar.transform = CATransform3DMakeScale(1, rest[index], 1)
                }
            }
            CATransaction.commit()
        }
    }
}

// MARK: - Aurora

/// 재생목록 패널 뒤의 살아 있는 빛: 지금 곡 아트의 색으로 만든 부드러운 빛 덩어리 셋이 느리게 떠돈다.
/// 방사형 그라데이션 레이어 + Core Animation이라 블러 계산도 메인 스레드 비용도 없다.
/// 재생 중일 때만 움직이고(일시정지면 그 자리에서 멈춤), Reduce Motion이면 멈춘 채 색만 바뀐다.
struct Aurora: View {
    let base: Color
    var isAnimating: Bool

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        AuroraLayers(colors: Self.palette(from: base).map { NSColor($0) }, animating: isAnimating && !reduceMotion)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
    }

    /// 아트 색 하나에서 비슷한 색 세 개 (같은 색, 색상환 이웃 두 개)
    static func palette(from color: Color) -> [Color] {
        let ns = NSColor(color).usingColorSpace(.sRGB) ?? .gray
        var hue: CGFloat = 0, saturation: CGFloat = 0, brightness: CGFloat = 0, alpha: CGFloat = 0
        ns.getHue(&hue, saturation: &saturation, brightness: &brightness, alpha: &alpha)
        // 거의 무채색인 아트(흑백 사진 등)는 보랏빛 쪽으로 피워서 빛이 죽지 않게 한다.
        if saturation < 0.15 {
            hue = 0.72
            saturation = 0.35
        }
        func shifted(_ dh: CGFloat, _ ds: CGFloat, _ db: CGFloat) -> Color {
            Color(hue: Double((hue + dh + 1).truncatingRemainder(dividingBy: 1)),
                  saturation: Double(min(max(saturation + ds, 0.45), 1)),
                  brightness: Double(min(max(brightness + db, 0.55), 0.95)))
        }
        return [shifted(0, 0.1, 0.1), shifted(0.08, 0.05, 0), shifted(-0.09, 0.15, 0.12)]
    }
}

private struct AuroraLayers: NSViewRepresentable {
    let colors: [NSColor]
    let animating: Bool

    func makeNSView(context: Context) -> GlowView { GlowView() }

    func updateNSView(_ view: GlowView, context: Context) {
        view.update(colors: colors, animating: animating)
    }

    final class GlowView: NSView {
        private var blobs: [CAGradientLayer] = []
        private var colors: [NSColor] = []
        private var installed = false
        private var animating = false
        /// (중심 x, 중심 y, 지름) — 너비 비율. y는 위에서부터.
        private let layout3: [(CGFloat, CGFloat, CGFloat)] = [(0.35, 0.18, 1.25), (0.78, 0.42, 1.05), (0.25, 0.62, 0.95)]
        private let drift: [(CGFloat, CGFloat, CFTimeInterval)] = [(0.28, 0.12, 7.5), (-0.3, 0.16, 9.5), (0.26, -0.14, 11.5)]

        override init(frame frameRect: NSRect) {
            super.init(frame: frameRect)
            wantsLayer = true
            layer?.masksToBounds = false
            for _ in 0..<3 {
                let blob = CAGradientLayer()
                blob.type = .radial
                blob.startPoint = CGPoint(x: 0.5, y: 0.5)
                blob.endPoint = CGPoint(x: 1, y: 1)
                layer?.addSublayer(blob)
                blobs.append(blob)
            }
        }

        required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

        override var isFlipped: Bool { true }

        func update(colors: [NSColor], animating: Bool) {
            if colors != self.colors {
                self.colors = colors
                CATransaction.begin()
                CATransaction.setAnimationDuration(1.0) // 곡이 바뀌면 색이 1초에 걸쳐 바뀐다
                for (index, blob) in blobs.enumerated() {
                    let c = colors[index % colors.count]
                    blob.colors = [c.withAlphaComponent(0.95).cgColor, c.withAlphaComponent(0.45).cgColor, c.withAlphaComponent(0).cgColor]
                    blob.locations = [0, 0.45, 1]
                }
                CATransaction.commit()
            }
            if animating != self.animating {
                self.animating = animating
                setRunning(animating)
            }
        }

        override func layout() {
            super.layout()
            let w = bounds.width
            guard w > 0 else { return }
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            for (index, blob) in blobs.enumerated() {
                let (cx, cy, d) = layout3[index]
                blob.bounds = CGRect(x: 0, y: 0, width: w * d, height: w * d)
                blob.position = CGPoint(x: w * cx, y: bounds.height * cy)
            }
            CATransaction.commit()
            if !installed { installDrift() }
        }

        private func installDrift() {
            installed = true
            let w = bounds.width
            for (index, blob) in blobs.enumerated() {
                let (dx, dy, duration) = drift[index]
                let move = CABasicAnimation(keyPath: "position")
                move.fromValue = NSValue(point: blob.position)
                move.toValue = NSValue(point: CGPoint(x: blob.position.x + w * dx, y: blob.position.y + w * dy))
                move.duration = duration
                move.autoreverses = true
                move.repeatCount = .infinity
                move.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
                let breathe = CABasicAnimation(keyPath: "transform.scale")
                breathe.fromValue = 0.9
                breathe.toValue = 1.12
                breathe.duration = duration * 0.7
                breathe.autoreverses = true
                breathe.repeatCount = .infinity
                breathe.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
                blob.add(move, forKey: "drift")
                blob.add(breathe, forKey: "breathe")
            }
            setRunning(animating)
        }

        /// 멈출 땐 그 자리에서 얼리고(speed 0), 다시 틀면 이어서 움직인다.
        private func setRunning(_ running: Bool) {
            guard let root = layer else { return }
            if running {
                guard root.speed == 0 else { return }
                let paused = root.timeOffset
                root.speed = 1
                root.timeOffset = 0
                root.beginTime = 0
                root.beginTime = root.convertTime(CACurrentMediaTime(), from: nil) - paused
            } else {
                guard root.speed != 0 else { return }
                let now = root.convertTime(CACurrentMediaTime(), from: nil)
                root.speed = 0
                root.timeOffset = now
            }
        }
    }
}

// MARK: - Scrub bar

/// 진행 막대·볼륨 막대. 포인터를 올리면 두꺼워지며 빨갛게 바뀌고 손잡이가 나온다.
/// 끄는 동안은 미리보기 값만 바뀌고 손을 떼면 `onCommit`이 한 번 불린다.
struct ScrubBar: View {
    let value: Double
    var isEnabled = true
    var activeColor: Color = Theme.accent
    let onPreview: (Double?) -> Void
    let onCommit: (Double) -> Void

    @State private var isHovering = false
    @State private var dragValue: Double?

    var body: some View {
        let shown = min(max(dragValue ?? value, 0), 1)
        let active = (isHovering || dragValue != nil) && isEnabled
        GeometryReader { proxy in
            let width = proxy.size.width
            ZStack(alignment: .leading) {
                Capsule().fill(Color.white.opacity(0.2))
                Capsule().fill(active ? activeColor : Color.white)
                    .frame(width: max(width * shown, active ? 4 : 0))
                Circle()
                    .fill(Color.white)
                    .frame(width: 12, height: 12)
                    .shadow(color: .black.opacity(0.4), radius: 3, y: 1)
                    .offset(x: width * shown - 6)
                    .scaleEffect(active ? 1 : 0.01)
                    .opacity(active ? 1 : 0)
            }
            .frame(height: active ? 6 : 4)
            .frame(maxHeight: .infinity)
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { gesture in
                        guard isEnabled, width > 0 else { return }
                        let fraction = min(max(gesture.location.x / width, 0), 1)
                        dragValue = fraction
                        onPreview(fraction)
                    }
                    .onEnded { gesture in
                        guard isEnabled, width > 0 else { return }
                        let fraction = min(max(gesture.location.x / width, 0), 1)
                        dragValue = nil
                        onPreview(nil)
                        onCommit(fraction)
                    }
            )
        }
        .frame(height: 16)
        .onHover { hovering in withAnimation(.easeOut(duration: 0.15)) { isHovering = hovering } }
        .animation(.easeOut(duration: 0.15), value: active)
    }
}

// MARK: - Art colour

/// 썸네일 주소 → 대표 색 (오로라·지금 재생 강조에 쓴다)
@MainActor
@Observable
final class ArtTint {
    private(set) var color: Color = Theme.accent.opacity(0.6)
    private var url: URL?

    func update(_ newURL: URL?) {
        guard newURL != url else { return }
        url = newURL
        guard let newURL else { return }
        Task {
            guard let art = await ImageStore.shared.artColor(for: newURL), newURL == url else { return }
            withAnimation(.easeInOut(duration: 0.8)) { color = art.color }
        }
    }
}
