import AppKit
import Foundation
import Observation
import WebKit
import YTMCore

/// 로그인 상태 = WKWebView 쿠키 저장소에 YouTube 세션 쿠키가 있느냐.
/// 웹뷰는 로그인할 때만 띄우고, 이후 API 요청은 여기서 꺼낸 쿠키로 URLSession이 직접 보낸다.
@MainActor
@Observable
final class AuthStore {
    private(set) var credentials: Credentials?
    /// 로그인한 Google 계정의 이름·핸들·사진 (사이드바 프로필과 계정 메뉴에 쓴다)
    private(set) var account: AccountInfo?
    /// 프로필 사진 (계정 메뉴는 열려 있는 동안 비동기 이미지를 그리지 못해서 미리 받아 둔다)
    private(set) var avatar: NSImage?
    /// 앱 시작 후 쿠키를 한 번이라도 읽었는지 (그 전엔 홈을 부르지 않는다)
    private(set) var didLoad = false

    var isSignedIn: Bool { credentials != nil }

    /// 앱 재시작 후에도 로그인이 유지되도록 기본(영구) 저장소를 쓴다.
    /// 쿠키는 ~/Library/HTTPStorages/<번들ID>.binarycookies 에 저장된다.
    let dataStore = WKWebsiteDataStore.default()

    /// 웹뷰를 하나도 만들지 않으면 WebKit 네트워크 프로세스가 디스크의 쿠키를 아직 읽지 않아서
    /// `allCookies()`가 빈 목록을 준다(재시작하면 로그아웃된 것처럼 보이던 원인).
    /// 보이지 않는 웹뷰를 하나 만들어 저장소를 깨워 둔다.
    private var warmUpWebView: WKWebView?

    func refresh() async {
        if warmUpWebView == nil {
            let configuration = WKWebViewConfiguration()
            configuration.websiteDataStore = dataStore
            warmUpWebView = WKWebView(frame: .zero, configuration: configuration)
            _ = await dataStore.dataRecords(ofTypes: [WKWebsiteDataTypeCookies])
        }
        let cookies = await dataStore.httpCookieStore.allCookies()
        credentials = Self.credentials(from: cookies)
        didLoad = true
        await loadAccount()
    }

    /// 계정 이름·사진을 받아 온다. 실패해도 로그인 상태는 그대로 두고 이름 없이 보여 준다.
    func loadAccount() async {
        guard let credentials else { account = nil; return }
        let info = try? await InnerTubeClient(credentials: credentials).accountInfo()
        guard self.credentials == credentials else { return }
        account = info
        avatar = nil
        guard let url = resized(info?.photoURL, to: 176) else { return }
        if let (data, _) = try? await URLSession.shared.data(from: url), self.account == info {
            avatar = NSImage(data: data)
        }
    }

    func signOut() async {
        await dataStore.removeData(
            ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(),
            modifiedSince: .distantPast
        )
        credentials = nil
        account = nil
        avatar = nil
    }

    /// music.youtube.com에 보낼 쿠키만 골라 Cookie 헤더를 만들고, SAPISID 값을 꺼낸다.
    static func credentials(from cookies: [HTTPCookie]) -> Credentials? {
        let host = "music.youtube.com"
        let relevant = cookies.filter { cookie in
            let domain = cookie.domain.hasPrefix(".") ? String(cookie.domain.dropFirst()) : cookie.domain
            return host == domain || host.hasSuffix("." + domain)
        }
        // ytmusicapi는 __Secure-3PAPISID를 읽는다. 값은 보통 SAPISID와 같다.
        guard let sapisid = relevant.first(where: { $0.name == "__Secure-3PAPISID" })?.value
            ?? relevant.first(where: { $0.name == "SAPISID" })?.value
        else { return nil }

        let header = HTTPCookie.requestHeaderFields(with: relevant)["Cookie"] ?? ""
        return Credentials(cookieHeader: header, sapisid: sapisid)
    }
}
