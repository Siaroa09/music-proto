import Foundation

/// `JSONSerialization` 결과를 키(String)와 인덱스(Int, 음수면 뒤에서부터)로 따라 내려간다.
/// InnerTube 응답은 렌더러가 깊게 중첩돼 있어서 Codable보다 이 방식이 훨씬 덜 깨진다.
func dig(_ value: Any?, _ path: Any...) -> Any? {
    var current = value
    for key in path {
        switch key {
        case let name as String:
            current = (current as? [String: Any])?[name]
        case let index as Int:
            guard let array = current as? [Any] else { return nil }
            let resolved = index < 0 ? array.count + index : index
            guard array.indices.contains(resolved) else { return nil }
            current = array[resolved]
        default:
            return nil
        }
        if current == nil { return nil }
    }
    return current
}

/// `{"runs": [{"text": "a"}, {"text": " • "}, ...]}` 의 runs 배열을 한 줄로 합친다.
func joinRuns(_ runs: Any?) -> String {
    guard let runs = runs as? [[String: Any]] else { return "" }
    return runs.compactMap { $0["text"] as? String }.joined()
}

/// 썸네일 배열에서 가장 큰(마지막) 것을 고른다.
func bestThumbnail(_ thumbnails: Any?) -> URL? {
    guard let list = thumbnails as? [[String: Any]],
          var raw = list.last?["url"] as? String else { return nil }
    if raw.hasPrefix("//") { raw = "https:" + raw }
    return URL(string: raw)
}

/// googleusercontent / ggpht 썸네일 주소의 크기 지시자(`=w120-h120…`, `=s88…`)를 바꿔 더 선명한 이미지를 받는다.
/// 다른 호스트(i.ytimg.com 등)는 그대로 둔다.
public func resized(_ url: URL?, to pixels: Int) -> URL? {
    guard let url, let host = url.host, host.contains("googleusercontent") || host.contains("ggpht") else { return url }
    var string = url.absoluteString
    if let range = string.range(of: #"=w\d+-h\d+"#, options: .regularExpression) {
        string.replaceSubrange(range, with: "=w\(pixels)-h\(pixels)")
    } else if let range = string.range(of: #"=s\d+"#, options: .regularExpression) {
        string.replaceSubrange(range, with: "=s\(pixels)")
    }
    return URL(string: string) ?? url
}
