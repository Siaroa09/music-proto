import SwiftUI
import WebKit
import YTMCore

/// Google 로그인 시트. 로그인이 끝나 music.youtube.com에 도착하고
/// 세션 쿠키가 생기면 자동으로 닫힌다.
struct LoginSheet: View {
    @Environment(AuthStore.self) private var auth
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Text("Google 계정으로 로그인")
                    .font(.headline)
                Spacer()
                Button("취소", role: .cancel) { dismiss() }
                Button("완료") { Task { await finishIfSignedIn() } }
                    .keyboardShortcut(.defaultAction)
                    .help("로그인을 마쳤는데 창이 안 닫히면 누르세요")
            }
            .padding(12)

            Divider()

            LoginWebView(dataStore: auth.dataStore) {
                Task { await finishIfSignedIn() }
            }
        }
        .frame(width: 520, height: 700)
    }

    private func finishIfSignedIn() async {
        await auth.refresh()
        if auth.isSignedIn { dismiss() }
    }
}

private struct LoginWebView: NSViewRepresentable {
    let dataStore: WKWebsiteDataStore
    let onReachedMusic: @MainActor () -> Void

    /// music.youtube.com의 "로그인" 버튼과 같은 경로:
    /// Google 로그인 → youtube.com 세션 쿠키 설정 → music.youtube.com으로 복귀
    static let loginURL = URL(string:
        "https://accounts.google.com/ServiceLogin?service=youtube&passive=true"
        + "&continue=https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Ddesktop"
        + "%26next%3Dhttps%253A%252F%252Fmusic.youtube.com%252F"
    )!

    func makeCoordinator() -> Coordinator { Coordinator(onReachedMusic: onReachedMusic) }

    func makeNSView(context: Context) -> WKWebView {
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = dataStore
        let webView = WKWebView(frame: .zero, configuration: configuration)
        // WKWebView 기본 UA에는 "Version/… Safari/…"가 없어서 Google이 막는 경우가 있다.
        webView.customUserAgent = InnerTubeClient.userAgent
        webView.navigationDelegate = context.coordinator
        webView.uiDelegate = context.coordinator
        webView.load(URLRequest(url: Self.loginURL))
        return webView
    }

    func updateNSView(_ webView: WKWebView, context: Context) {}

    @MainActor
    final class Coordinator: NSObject, WKNavigationDelegate, WKUIDelegate {
        let onReachedMusic: @MainActor () -> Void

        init(onReachedMusic: @escaping @MainActor () -> Void) {
            self.onReachedMusic = onReachedMusic
        }

        func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
            if webView.url?.host == "music.youtube.com" {
                onReachedMusic()
            }
        }

        /// 새 창(target=_blank, 팝업)으로 열리는 링크는 같은 웹뷰에서 연다.
        func webView(
            _ webView: WKWebView,
            createWebViewWith configuration: WKWebViewConfiguration,
            for navigationAction: WKNavigationAction,
            windowFeatures: WKWindowFeatures
        ) -> WKWebView? {
            if navigationAction.targetFrame == nil {
                webView.load(navigationAction.request)
            }
            return nil
        }
    }
}
