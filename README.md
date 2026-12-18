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

## 설치와 자동 업데이트

[릴리스](https://github.com/Siaroa09/music-proto/releases/latest)에서 받아요. 한 번 설치하면 그 뒤로는 앱이 스스로 업데이트해요.

| | 받을 파일 | 업데이트 |
|---|---|---|
| Windows (x64) | `MusicProto-win-Setup.exe` | Velopack: 켤 때 새 버전을 확인해 뒤에서 받아 두고, 다음에 켤 때 바뀌어요 |
| Mac (Apple Silicon) | `MusicProto-mac-버전.zip` | Sparkle: 하루에 한 번 확인해서 알려 줘요 (앱 메뉴 › 업데이트 확인…) |

- Windows판은 릴리스가 나오면 GitHub Actions가 Windows에서 빌드해 붙여요 (`.github/workflows/windows.yml`).
- Mac판은 개발용 인증서로 서명해서, 그 인증서가 있는 Mac(만든 Mac)에서 바로 열려요. 새 버전은 그 Mac에서 `YTMusicProto/scripts/release-mac.sh 0.x.y`로 내요. 이 스크립트가 릴리스를 만들면 Windows판도 같은 버전으로 자동으로 빌드돼요.

