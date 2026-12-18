import Foundation

/// 로그인한 Google 계정의 표시 정보 (YouTube Music 오른쪽 위 프로필 메뉴와 같은 내용)
public struct AccountInfo: Sendable, Equatable {
    public var name: String
    /// "@handle" (채널이 없으면 nil)
    public var handle: String?
    public var photoURL: URL?

    public init(name: String, handle: String? = nil, photoURL: URL? = nil) {
        self.name = name
        self.handle = handle
        self.photoURL = photoURL
    }
}

/// `account/account_menu` 응답 파서 (ytmusicapi get_account_info와 같은 경로)
public enum AccountParser {
    public static func parse(_ data: Data) throws -> AccountInfo? {
        let root = try JSONSerialization.jsonObject(with: data)
        let header = dig(root, "actions", 0, "openPopupAction", "popup", "multiPageMenuRenderer",
                         "header", "activeAccountHeaderRenderer")
        let name = joinRuns(dig(header, "accountName", "runs"))
        guard !name.isEmpty else { return nil }
        let handle = joinRuns(dig(header, "channelHandle", "runs")).nonEmpty
        // 가장 큰 사진
        let photos = dig(header, "accountPhoto", "thumbnails") as? [[String: Any]] ?? []
        let photo = photos.max { (($0["width"] as? NSNumber)?.intValue ?? 0) < (($1["width"] as? NSNumber)?.intValue ?? 0) }
        let url = (photo?["url"] as? String).flatMap { URL(string: $0.hasPrefix("//") ? "https:" + $0 : $0) }
        return AccountInfo(name: name, handle: handle, photoURL: url)
    }
}
