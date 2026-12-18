# Music Proto

YouTube Music의 개인 추천을 웹뷰가 아닌 네이티브 화면으로 보여 주고 재생하는 개인용 데스크톱 앱 프로토타입이에요.

| 폴더 | 내용 |
|---|---|
| [`YTMusicProto/`](YTMusicProto/README.md) | macOS 앱 (SwiftUI, macOS 14+) |
| [`YTMusicWin/`](YTMusicWin/README.md) | Windows 앱 (C# + WinUI 3 + WebView2) |

- 데이터는 music.youtube.com 웹앱이 쓰는 비공식 InnerTube API로 받아요. 공식 API가 아니어서 YouTube가 응답 형식을 바꾸면 깨질 수 있어요.
- 소리는 보이지 않는 웹뷰 안의 YouTube Music 웹 플레이어가 내요. 로그인은 각자 Google 계정으로 해요.
- 시간 가사는 LRCLIB(lrclib.net)와 지니(genie.co.kr)에서 찾아요. 지니는 공개 API가 아니라 웹 페이지를 읽는 방식이에요.
- 개인 학습·사용 목적의 프로토타입이에요. YouTube, YouTube Music, Google, 지니와 관련이 없고, 그 서비스들의 이용약관을 따르는 책임은 쓰는 사람에게 있어요.
