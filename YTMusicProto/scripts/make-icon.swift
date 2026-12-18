// 앱 아이콘을 그린다: 검은 판 위에 빨간 막대 다섯 개. 막대 키가 왼쪽에서 오른쪽으로 줄어서,
// 소리 막대(사이드바 마크의 waveform)이면서 전체 윤곽은 재생 삼각형으로 읽힌다.
// 실행: swift scripts/make-icon.swift  →  Support/AppIcon.icns, Support/AppIcon.png (1024 미리보기),
//       그리고 Windows판 아이콘 ../YTMusicWin/src/YTMusic.App/Assets/MusicProto.ico (있으면)
//
// 모양은 macOS 아이콘 격자를 따른다: 1024 캔버스 가운데 824×824 둥근 판, 둘레 100은 투명(그림자 자리).
// 작은 크기에서는 막대 다섯 개가 뭉개지니까 32px은 네 개, 16px은 세 개로 줄이고 화소 격자에 맞춰 그 크기로 직접 그린다
// (이 Mac의 모니터는 1x라서 Finder 목록·사이드바가 16·32px 그림을 그대로 쓴다).
import AppKit
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers

// 프로젝트 폴더에서 실행한다 (Support/ 가 있는 곳)
let root = URL(fileURLWithPath: FileManager.default.currentDirectoryPath)
guard FileManager.default.fileExists(atPath: root.appendingPathComponent("Support/Info.plist").path) else {
    fatalError("프로젝트 폴더에서 실행하세요: swift scripts/make-icon.swift")
}
let sRGB = CGColorSpace(name: CGColorSpace.sRGB)!

func rgb(_ hex: UInt32, _ alpha: CGFloat = 1) -> CGColor {
    CGColor(
        srgbRed: CGFloat((hex >> 16) & 0xFF) / 255,
        green: CGFloat((hex >> 8) & 0xFF) / 255,
        blue: CGFloat(hex & 0xFF) / 255,
        alpha: alpha
    )
}

/// macOS 아이콘 판 모양에 가까운 초타원 (|x|^n + |y|^n = 1)
func squircle(_ rect: CGRect, n: CGFloat = 5) -> CGPath {
    let path = CGMutablePath()
    let steps = 1440
    for i in 0..<steps {
        let t = CGFloat(i) / CGFloat(steps) * 2 * .pi
        let c = cos(t), s = sin(t)
        let point = CGPoint(
            x: rect.midX + rect.width / 2 * copysign(pow(abs(c), 2 / n), c),
            y: rect.midY + rect.height / 2 * copysign(pow(abs(s), 2 / n), s)
        )
        i == 0 ? path.move(to: point) : path.addLine(to: point)
    }
    path.closeSubpath()
    return path
}

/// 왼쪽 가장자리가 삼각형 빗변에 닿도록 키를 줄인 막대들. 마지막 막대는 점(지름 = 막대 폭).
func bars(count: Int, box: CGRect, gapRatio: CGFloat) -> CGPath {
    let width = box.width / (CGFloat(count) + CGFloat(count - 1) * gapRatio)
    let gap = width * gapRatio
    let path = CGMutablePath()
    for i in 0..<count {
        let left = CGFloat(i) * (width + gap)
        let height = max(width, box.height * (1 - left / box.width))
        let rect = CGRect(x: box.minX + left, y: box.midY - height / 2, width: width, height: height)
        path.addRoundedRect(in: rect, cornerWidth: width / 2, cornerHeight: width / 2)
    }
    return path
}

/// Windows 아이콘은 macOS처럼 둘레를 크게 비우거나 그림자를 넣지 않는다: 판이 캔버스를 거의 채운다.
var windowsStyle = false

/// 16·32px용: 막대 폭·틈·키를 정수 화소로 정한 것 (왼쪽 x, 폭, 틈, 키들). 1024 단위로 바꿔서 그린다.
func pixelBars(px: Int) -> CGPath? {
    let spec: (left: Int, width: Int, gap: Int, heights: [Int])
    switch (px, windowsStyle) {
    case (16, false): spec = (4, 2, 1, [8, 6, 2])
    case (32, false): spec = (9, 3, 1, [16, 12, 8, 4])
    // Windows 판은 캔버스를 거의 채워서 막대도 조금 크다 (제목 막대가 이 16px을 쓴다)
    case (16, true): spec = (4, 2, 1, [10, 6, 2])
    default: return nil
    }
    let unit = 1024 / CGFloat(px)
    let path = CGMutablePath()
    for (i, height) in spec.heights.enumerated() {
        let x = spec.left + i * (spec.width + spec.gap)
        let rect = CGRect(
            x: CGFloat(x) * unit, y: CGFloat(px - height) / 2 * unit,
            width: CGFloat(spec.width) * unit, height: CGFloat(height) * unit
        )
        let radius = CGFloat(spec.width) * unit * (px == 16 ? 0.3 : 0.5)
        path.addRoundedRect(in: rect, cornerWidth: radius, cornerHeight: radius)
    }
    return path
}

func render(px: Int) -> CGImage {
    let ctx = CGContext(
        data: nil, width: px, height: px, bitsPerComponent: 8, bytesPerRow: 0, space: sRGB,
        bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
    )!
    let k = CGFloat(px) / 1024
    // 1024 단위, 왼쪽 위 원점으로 그린다. 그림자 오프셋·흐림은 CTM을 안 따르니 k를 곱한다.
    ctx.scaleBy(x: k, y: k)
    ctx.translateBy(x: 0, y: 1024)
    ctx.scaleBy(x: 1, y: -1)
    let small = px <= 32

    let plateRect = windowsStyle ? CGRect(x: 24, y: 24, width: 976, height: 976) : CGRect(x: 100, y: 100, width: 824, height: 824)
    let plate = squircle(plateRect, n: windowsStyle ? 4.4 : 5)
    let grow = plateRect.width / 824

    // 판 그림자 (macOS만)
    ctx.saveGState()
    if windowsStyle { ctx.setShadow(offset: .zero, blur: 0, color: nil) } else {
    ctx.setShadow(offset: CGSize(width: 0, height: -12 * k), blur: 28 * k, color: rgb(0x000000, 0.45))
    }
    ctx.addPath(plate)
    ctx.setFillColor(rgb(0x070707))
    ctx.fillPath()
    ctx.restoreGState()

    // 판: 막대 뒤가 어둡게 붉어지는 바탕 (앱 위쪽 색 번짐과 같은 생각)
    ctx.saveGState()
    ctx.addPath(plate)
    ctx.clip()
    let glow = CGGradient(
        colorsSpace: sRGB,
        colors: [rgb(0x3D0912), rgb(0x1A070B), rgb(0x080808)] as CFArray,
        locations: [0, 0.5, 1]
    )!
    ctx.drawRadialGradient(
        glow, startCenter: CGPoint(x: 490, y: 560), startRadius: 0,
        endCenter: CGPoint(x: 512, y: 512), endRadius: 560, options: [.drawsAfterEndLocation]
    )
    // 위쪽 은은한 광택
    let sheen = CGGradient(
        colorsSpace: sRGB, colors: [rgb(0xFFFFFF, 0.09), rgb(0xFFFFFF, 0)] as CFArray, locations: [0, 1]
    )!
    ctx.drawLinearGradient(sheen, start: CGPoint(x: 512, y: 100), end: CGPoint(x: 512, y: 470), options: [])
    ctx.restoreGState()

    // 판 테두리: 어두운 Dock 위에서도 모양이 보이게
    ctx.saveGState()
    ctx.addPath(plate)
    ctx.clip()
    ctx.addPath(plate)
    ctx.setStrokeColor(rgb(0xFFFFFF, small ? 0.12 : 0.13))
    ctx.setLineWidth(small ? 26 : 5)
    ctx.strokePath()
    ctx.restoreGState()

    // 막대 (재생 삼각형은 무게가 왼쪽에 쏠려서 상자를 오른쪽으로 조금 민다)
    let side: CGFloat = (small ? 500 : 452) * grow
    let box = CGRect(x: 512 - side / 2 + side * 0.045, y: 512 - side / 2, width: side, height: side)
    let count = px <= 16 ? 3 : small ? 4 : 5
    let glyph = pixelBars(px: px) ?? bars(count: count, box: box, gapRatio: small ? 0.45 : 0.55)

    if !small {
        ctx.saveGState()
        ctx.setShadow(offset: .zero, blur: 70 * k, color: rgb(0xFF0033, 0.55))
        ctx.addPath(glyph)
        ctx.setFillColor(rgb(0xFF0033))
        ctx.fillPath()
        ctx.restoreGState()
    }
    ctx.saveGState()
    ctx.addPath(glyph)
    ctx.clip()
    let fill = CGGradient(
        colorsSpace: sRGB, colors: [rgb(0xFF5C7A), rgb(0xFF0033), rgb(0xD1002A)] as CFArray,
        locations: [0, 0.5, 1]
    )!
    ctx.drawLinearGradient(
        fill, start: CGPoint(x: box.minX, y: box.minY), end: CGPoint(x: box.maxX, y: box.maxY),
        options: [.drawsBeforeStartLocation, .drawsAfterEndLocation]
    )
    ctx.restoreGState()

    return ctx.makeImage()!
}

func writePNG(_ image: CGImage, to url: URL) {
    let dest = CGImageDestinationCreateWithURL(url as CFURL, UTType.png.identifier as CFString, 1, nil)!
    CGImageDestinationAddImage(dest, image, nil)
    guard CGImageDestinationFinalize(dest) else { fatalError("PNG를 못 썼어요: \(url.path)") }
}

let iconset = FileManager.default.temporaryDirectory.appendingPathComponent("AppIcon-\(getpid()).iconset")
try? FileManager.default.removeItem(at: iconset)
try FileManager.default.createDirectory(at: iconset, withIntermediateDirectories: true)
for points in [16, 32, 128, 256, 512] {
    writePNG(render(px: points), to: iconset.appendingPathComponent("icon_\(points)x\(points).png"))
    writePNG(render(px: points * 2), to: iconset.appendingPathComponent("icon_\(points)x\(points)@2x.png"))
}

let support = root.appendingPathComponent("Support")
writePNG(render(px: 1024), to: support.appendingPathComponent("AppIcon.png"))
let iconutil = Process()
iconutil.executableURL = URL(fileURLWithPath: "/usr/bin/iconutil")
iconutil.arguments = ["-c", "icns", iconset.path, "-o", support.appendingPathComponent("AppIcon.icns").path]
try iconutil.run()
iconutil.waitUntilExit()
guard iconutil.terminationStatus == 0 else { fatalError("iconutil 실패") }
try? FileManager.default.removeItem(at: iconset)
print("만들어짐: Support/AppIcon.icns, Support/AppIcon.png")

// Windows판 .ico: 크기마다 PNG를 그대로 담는다 (Windows Vista 이후 형식)
let windowsAssets = root.deletingLastPathComponent().appendingPathComponent("YTMusicWin/src/YTMusic.App/Assets")
if FileManager.default.fileExists(atPath: windowsAssets.deletingLastPathComponent().path) {
    windowsStyle = true
    let sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    let images: [Data] = sizes.map { size in
        let data = NSMutableData()
        let dest = CGImageDestinationCreateWithData(data, UTType.png.identifier as CFString, 1, nil)!
        CGImageDestinationAddImage(dest, render(px: size), nil)
        CGImageDestinationFinalize(dest)
        return data as Data
    }
    var ico = Data()
    func le16(_ v: Int) { ico.append(contentsOf: [UInt8(v & 0xFF), UInt8((v >> 8) & 0xFF)]) }
    func le32(_ v: Int) { le16(v & 0xFFFF); le16((v >> 16) & 0xFFFF) }
    le16(0); le16(1); le16(sizes.count)
    var offset = 6 + 16 * sizes.count
    for (size, png) in zip(sizes, images) {
        ico.append(UInt8(size >= 256 ? 0 : size)); ico.append(UInt8(size >= 256 ? 0 : size))
        ico.append(0); ico.append(0)
        le16(1); le16(32); le32(png.count); le32(offset)
        offset += png.count
    }
    images.forEach { ico.append($0) }
    try FileManager.default.createDirectory(at: windowsAssets, withIntermediateDirectories: true)
    try ico.write(to: windowsAssets.appendingPathComponent("MusicProto.ico"))
    writePNG(render(px: 256), to: windowsAssets.appendingPathComponent("MusicProto-256.png"))
    print("만들어짐: YTMusicWin/src/YTMusic.App/Assets/MusicProto.ico (\(sizes.count)가지 크기)")
}
