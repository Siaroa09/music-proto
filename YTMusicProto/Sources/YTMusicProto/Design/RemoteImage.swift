import CoreGraphics
import CoreImage
import ImageIO
import Observation
import SwiftUI

/// CGImage를 actor 밖으로 넘기기 위한 포장 (CGImage는 불변이라 스레드 간 공유가 안전하다).
struct DecodedImage: @unchecked Sendable {
    let cgImage: CGImage
}

/// 썸네일에서 뽑은 대표 색 (0…1)
struct ArtColor: Sendable, Equatable {
    var red: Double
    var green: Double
    var blue: Double

    var color: Color { Color(.sRGB, red: red, green: green, blue: blue, opacity: 1) }
}

/// 썸네일 내려받기·디코딩·대표 색 캐시. 같은 주소를 동시에 여러 번 요청해도 한 번만 받는다.
actor ImageStore {
    static let shared = ImageStore()

    private let session: URLSession = {
        let configuration = URLSessionConfiguration.default
        configuration.urlCache = URLCache(memoryCapacity: 32 << 20, diskCapacity: 256 << 20)
        configuration.requestCachePolicy = .returnCacheDataElseLoad
        return URLSession(configuration: configuration)
    }()

    private var images: [String: DecodedImage] = [:]
    private let ciContext = CIContext()
    private var colors: [URL: ArtColor] = [:]
    private var inFlight: [String: Task<DecodedImage?, Never>] = [:]

    func image(for url: URL, maxPixels: Int) async -> DecodedImage? {
        let key = "\(maxPixels)|\(url.absoluteString)"
        if let cached = images[key] { return cached }
        if let task = inFlight[key] { return await task.value }

        let session = session
        let task = Task<DecodedImage?, Never> {
            guard let (data, _) = try? await session.data(from: url) else { return nil }
            return Self.decode(data, maxPixels: maxPixels)
        }
        inFlight[key] = task
        let result = await task.value
        inFlight[key] = nil
        if let result { images[key] = result }
        return result
    }

    /// 앰비언트 워시에 쓸 대표 색. 채도와 밝기를 가중해 평균을 내고, 어두운 바탕에서 보기 좋게 다듬는다.
    func artColor(for url: URL) async -> ArtColor? {
        if let cached = colors[url] { return cached }
        guard let image = await image(for: url, maxPixels: 64) else { return nil }
        let color = Self.dominantColor(of: image.cgImage)
        if let color { colors[url] = color }
        return color
    }

    /// 워시용으로 한 번만 흐리게 만든 작은 이미지. 화면에서 매 프레임 블러를 계산하지 않게 한다.
    func blurred(for url: URL) async -> DecodedImage? {
        let key = "blur|\(url.absoluteString)"
        if let cached = images[key] { return cached }
        guard let small = await image(for: url, maxPixels: 160) else { return nil }
        let input = CIImage(cgImage: small.cgImage)
        let output = input.clampedToExtent().applyingGaussianBlur(sigma: 10).cropped(to: input.extent)
        guard let cgImage = ciContext.createCGImage(output, from: input.extent) else { return nil }
        let result = DecodedImage(cgImage: cgImage)
        images[key] = result
        return result
    }

    private static func decode(_ data: Data, maxPixels: Int) -> DecodedImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceShouldCacheImmediately: true,
            kCGImageSourceThumbnailMaxPixelSize: maxPixels,
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
        return DecodedImage(cgImage: image)
    }

    private static func dominantColor(of image: CGImage) -> ArtColor? {
        let side = 16
        var pixels = [UInt8](repeating: 0, count: side * side * 4)
        guard let context = CGContext(
            data: &pixels, width: side, height: side, bitsPerComponent: 8, bytesPerRow: side * 4,
            space: CGColorSpace(name: CGColorSpace.sRGB)!,
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: side, height: side))

        var r = 0.0, g = 0.0, b = 0.0, total = 0.0
        for i in stride(from: 0, to: pixels.count, by: 4) {
            let pr = Double(pixels[i]) / 255, pg = Double(pixels[i + 1]) / 255, pb = Double(pixels[i + 2]) / 255
            let maxC = max(pr, pg, pb), minC = min(pr, pg, pb)
            let saturation = maxC == 0 ? 0 : (maxC - minC) / maxC
            // 회색·검정·흰색보다 색이 있는 픽셀을 더 크게 센다.
            let weight = 0.05 + saturation * maxC
            r += pr * weight; g += pg * weight; b += pb * weight; total += weight
        }
        guard total > 0 else { return nil }
        r /= total; g /= total; b /= total

        // 탁한 중간색을 피하려고 채도를 조금 올린다 (평균에서 벌어진 만큼 더 벌린다).
        let mean = (r + g + b) / 3
        r = mean + (r - mean) * 1.5; g = mean + (g - mean) * 1.5; b = mean + (b - mean) * 1.5
        r = max(r, 0); g = max(g, 0); b = max(b, 0)

        // 너무 어둡거나 밝으면 워시가 안 보이거나 글자가 묻힌다: 밝기를 0.45 근처로 맞춘다.
        let maxC = max(r, g, b, 0.001)
        let target = min(max(maxC, 0.38), 0.55)
        let scale = target / maxC
        return ArtColor(red: min(r * scale, 1), green: min(g * scale, 1), blue: min(b * scale, 1))
    }
}

/// 비동기로 받아 페이드인하는 썸네일. 비어 있을 땐 한 단 올라온 면을 보여 준다.
struct RemoteImage: View {
    let url: URL?
    /// 화면에 그릴 가장 긴 변(pt). 레티나를 위해 2배로 디코딩한다.
    var pointSize: CGFloat = 200
    var contentMode: ContentMode = .fill

    @State private var image: DecodedImage?

    var body: some View {
        ZStack {
            Theme.raised
            if let image {
                Image(decorative: image.cgImage, scale: 1)
                    .resizable()
                    .aspectRatio(contentMode: contentMode)
                    .transition(.opacity)
            }
        }
        .task(id: url) {
            guard let url else { image = nil; return }
            let loaded = await ImageStore.shared.image(for: url, maxPixels: Int(pointSize * 2))
            withAnimation(.easeOut(duration: 0.25)) { image = loaded }
        }
    }
}

/// 미리 흐리게 만든 배경 이미지 (워시 바닥층)
struct WashImage: View {
    let url: URL?
    @State private var image: DecodedImage?

    var body: some View {
        // GeometryReader로 받은 크기를 꽉 채운다 (높이만 정하면 이미지가 원래 폭으로 가운데에 놓여 세로 경계가 생겼다).
        GeometryReader { proxy in
            if let image {
                Image(decorative: image.cgImage, scale: 1)
                    .resizable()
                    .interpolation(.high)
                    .aspectRatio(contentMode: .fill)
                    .frame(width: proxy.size.width, height: proxy.size.height)
                    .clipped()
                    .transition(.opacity)
            }
        }
        .task(id: url) {
            guard let url else { image = nil; return }
            let loaded = await ImageStore.shared.blurred(for: url)
            withAnimation(.easeOut(duration: 0.4)) { image = loaded }
        }
    }
}

/// 본문 상단 워시의 색. 카드에 포인터를 올리면 그 아트의 색으로 천천히 바뀐다 (Spotify의 홈 동작).
@MainActor
@Observable
final class Ambient {
    private(set) var color: Color?
    private var baseColor: Color?
    private var pending: Task<Void, Never>?

    /// 페이지 배경 이미지에서 기본 색을 잡는다.
    func setBase(from url: URL?) {
        pending?.cancel()
        pending = nil
        guard let url else { baseColor = nil; color = nil; return }
        Task {
            guard let art = await ImageStore.shared.artColor(for: url) else { return }
            baseColor = art.color
            if pending == nil { color = art.color }
        }
    }

    /// 포인터가 아트 위에 머물면(120ms) 그 색으로, 떠나면 기본 색으로.
    func hover(_ url: URL?, isActive: Bool) {
        pending?.cancel()
        guard isActive, let url else {
            pending = Task {
                try? await Task.sleep(for: .milliseconds(200))
                guard !Task.isCancelled else { return }
                color = baseColor
                pending = nil
            }
            return
        }
        pending = Task {
            try? await Task.sleep(for: .milliseconds(120))
            guard !Task.isCancelled, let art = await ImageStore.shared.artColor(for: url), !Task.isCancelled else { return }
            color = art.color
        }
    }
}
