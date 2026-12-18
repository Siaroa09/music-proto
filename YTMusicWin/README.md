# Music Proto for Windows

Mac 버전(`YTMusicProto`, SwiftUI)과 같은 YouTube Music 클라이언트의 Windows 버전이에요. C# + WinUI 3 + WebView2로 만들어요.

- 화면은 XAML 없이 C# 코드로만 짜요. XAML 컴파일러는 Windows에서만 돌아서, 이렇게 해야 Mac에서도 컴파일 검사를 할 수 있어요.
- 개인화 데이터는 Mac 버전과 같은 비공식 InnerTube API(`music.youtube.com/youtubei/v1/…`)로 받아요. 로그인 쿠키로 SAPISIDHASH를 만들어요.
- 소리는 숨은 WebView2에 띄운 music.youtube.com 플레이어가 내요. 앱은 곡 싣기·재생·일시정지·이동만 시켜요.

## 지금 단계: Mac 기능 옮김 (2026-12-18), Windows에서 켜짐 확인 (2026-12-19)

**v0.2.0은 Windows에서 켜자마자 꺼졌어요.** GitHub Actions의 Windows 컴퓨터(Windows Server 2025)에서 직접 켜 보고 원인 두 가지를 찾아 고쳤어요(v0.2.1).
- 리소스 색인 `MusicProto.pri`가 빌드 결과에 빠져서 WinUI가 기본 컨트롤 모양(`themeresources.xaml`)을 못 찾았어요 → csproj에 `EnableMsixTooling`.
- 직접 그리는 아이콘의 경로 문자열을 `PathGeometry.Figures`에 넣어 읽었는데 WinUI는 그걸 못 읽어요 → `PathIcon.Data`로 읽어요.
- 그 Windows 컴퓨터에서 확인한 것: 설치 파일을 켜면 바탕화면·시작 메뉴에 "Music Proto" 바로 가기가 생기고 앱이 저절로 켜져요. 비로그인 홈(선반·카드·사진)이 그려지고, v0.2.0이 깔린 PC에서도 새 설치 파일로 업데이트돼요. 로그인·소리·작업 표시줄 플레이어는 아직 실제 PC에서 확인해야 해요.
- 시작하다 문제가 생기면 이제 알림 상자로 이유를 보여 주고 `%APPDATA%\MusicProto\logs\error.log`에 자세히 남겨요(예전에는 아무 말 없이 꺼졌어요).

그 전까지 이 Mac에서 한 확인은 이랬어요.
- `YTMusic.Core`(요청·파싱·가사 찾기)는 Mac에서 실제로 돌려 Swift 버전과 결과를 한 글자까지 비교했어요(아래 "핵심 로직 검증").
- 화면(`YTMusic.App`)은 컴파일 검사만 했어요.
- 따로 돌려 본 조각: 페이지에 심는 스크립트(가짜 플레이어로 볼륨·속도 되돌리기, 미디어 키, 영상 모드), 설정 파일 저장→다시 읽기(이 Mac에서 `AppSettings.cs`만 콘솔로 돌림), 선반 ‹ › 넘김 계산, 아이콘 16~48px 모양.
- 글리프(Segoe 아이콘) 중 일부는 Windows 버전에 따라 빈 네모로 보일 수 있어요: 가사 E8BD, 소리 탭 E767, 집중 모드 볼륨 E992–E995.

### Windows PC에서 확인할 순서

앞 단계가 안 되면 뒤 단계도 안 되니 순서대로 봐 주세요.

1. **실행·로그인:** 릴리스의 `MusicProto-win-Setup.exe`로 설치해서(또는 `dotnet run`) 창이 뜨는지, WebView2 로그인 창에서 Google이 막지 않는지("안전하지 않은 브라우저"), 로그인 뒤 홈 추천과 사이드바 프로필(사진·이름)이 뜨는지
2. **숨은 재생:** 곡을 누르면 소리가 나는지, 재생 막대 시간이 흐르는지, 곡이 끝나면 다음 곡으로 넘어가는지
3. **볼륨:** 볼륨을 많이 줄이고 앱을 껐다 켠 뒤 곡을 틀어도 줄인 크기로 나오는지
4. **다음/이전·미디어 키:** 재생 막대 버튼, Ctrl+←/→, 키보드 미디어 키가 앱의 큐대로 넘어가는지
5. **가사:** Ctrl+Shift+L → 노래에 맞춰 줄이 넘어가는지(예: NewJeans "OMG"는 LRCLIB, 려진 "Favorite Boy"는 지니), 줄을 누르면 그 자리로 가는지, 간주 점이 차오르는지
6. **검색:** Ctrl+F → 추천어가 뜨는지, Enter로 결과 페이지가 열리는지, 필터 칩이 되는지
7. **재생목록 페이지:** "재생목록에서 찾기", "재생 중인 곡" 버튼, 스크롤하면 내려오는 작은 막대
8. **오른쪽 패널·좁은 창:** 다음 트랙 목록에서 곡을 누르면 그 곡으로 가는지, 창을 좁히면 패널이 본문 위에 뜨는지
9. **선반 ‹ ›:** 다시 듣기처럼 정사각형·영상 카드가 섞인 선반에서 넘겨도 카드를 건너뛰지 않는지
10. **영상 보기:** Ctrl+Shift+V → 뮤직비디오가 가운데 16:9로 보이는지, 소리가 끊기지 않는지, Esc로 닫히는지
11. **집중 모드:** Ctrl+Shift+F → 새 창, F11 전체화면, 가사 세 줄, 재생목록
12. **설정(Ctrl+,)·계정 메뉴:** 가사 스위치·타이밍, 재생 속도, 잠자기 타이머, 로그아웃
13. **아이콘:** 작업 표시줄·창 제목 막대에 Music Proto 아이콘, 가사·볼륨·필터 아이콘이 빈 네모 없이 보이는지
14. **이퀄라이저·필터:** 설정 › 소리에서 이퀄라이저를 켜고 "베이스 부스트"를 고르면 저음이 커지는지, 필터 "전화"·"성당"·"노래방"이 들리게 바뀌는지, 설정 › 소리 맨 아래 상태가 "켜짐"인지. 소리가 끊기면 상태가 "원래 소리로 돌렸어요"로 바뀌고 소리가 돌아와야 해요.
15. **작업 표시줄 플레이어:** 곡을 틀면 작업 표시줄 알림 영역 왼쪽에 작은 플레이어가 붙는지, 작업 표시줄을 눌러도 가려지지 않는지, 전체화면 영상을 볼 때는 숨는지
16. **트레이 아이콘:** 알림 영역의 Music Proto 아이콘을 누르면 작은 플레이어, 오른쪽 클릭하면 메뉴(재생·다음·이전·집중 모드·앱 열기·설정·종료)
17. **자동 업데이트:** Setup.exe로 설치한 뒤 설정 › 일반 › 버전에 0.2.1이 보이는지, "업데이트 확인"이 "최신 버전이에요"라고 하는지 (다음 버전이 나오면 켤 때 받아 두는지)

### 들어 있는 것

- 홈(무드 칩), 둘러보기, 보관함, 기록, "더보기" 하위 페이지, 아티스트 페이지
- 앨범·재생목록·믹스 페이지: 곡 표(다음 100곡 이어 붙이기), **재생목록에서 찾기**(낱말이 모두 제목·부른 사람·앨범에 있는 곡만, 번호는 그대로, 찾는 동안 나머지 곡도 받음), **재생 중인 곡** 버튼(그 곡이 가운데 오게), 머리가 위로 지나가면 내려오는 **작은 막대**(재생·셔플·찾기). 제목 6 : 앨범 4이고, 표가 760보다 좁거나 앨범 있는 곡이 넷 중 하나가 안 되면 앨범 칸을 빼요.
- **가로 선반 ‹ ›:** 한 화면씩 넘기되 실제 카드 자리로 계산해서, 폭이 섞여도 건너뛰는 카드가 없어요. 맨 앞 카드는 선반 여백 안쪽에 멈춰요.
- **검색:** 위 막대 가운데 검색창(Ctrl+F), 추천어·바로가기, 결과 페이지(필터 칩·상위 결과)
- **오른쪽 패널:** "다음 트랙"(지금 곡 큰 아트 + 큐, 누르면 그 곡으로)과 "가사" 탭. 창이 좁아 본문이 560보다 좁아지면 본문 옆이 아니라 위에 떠요.
- **가사:** 시간 가사는 LRCLIB → (없으면) 지니 → (둘 다 없으면) YouTube 일반 가사. 지금 줄이 위쪽 1/3에 오게 따라가고, 직접 스크롤하면 4초 동안 멈춰요. 줄을 누르면 그 자리로, 간주 자리에는 점 세 개가 차올라요. 가사 타이밍(±2초)과 간주 표시 설정을 따라요.
- **영상 보기:** 숨은 재생 웹뷰를 본문 위 16:9 틀로 보이게 해요(웹뷰를 다른 곳으로 옮기지 않고 크기와 순서만 바꿔요). 노래에 짝꿍 뮤직비디오가 있으면 같은 지점의 영상으로 바꿔 틀고, 닫으면 노래로 돌아와요. 영상이 없는 곡은 큰 아트.
- **집중 모드(Ctrl+Shift+F):** 따로 창. 큰 아트(노래 1:1, 영상 16:9, 누르면 재생/일시정지, 멈추면 살짝 물러남), 제목·진행 막대·컨트롤, 오른쪽 위 볼륨.
  - 가사 버튼을 켜면 컨트롤 아래에 세 줄(가운데가 지금 줄, 간주 점, 줄을 누르면 그 자리로). 높이가 늘 세 줄이라 아트와 컨트롤이 들썩이지 않아요. 가사를 켰을 때만 가사를 찾아요.
  - 재생목록 버튼: 오른쪽에서 목록이 밀려 들어오고, 창이 좁으면 무대 위에 떠요.
  - F11·버튼으로 전체화면. 전체화면에서는 포인터를 멈추면 설정한 시간(기본 2.5초) 뒤 위쪽 막대가 숨어요. Esc는 전체화면이면 빠져나오고, 아니면 창을 닫아요.
  - 메인 창을 닫으면 같이 닫혀요(소리 엔진이 메인 창에 있어요).
- **설정(Ctrl+,):** 일반(작업 표시줄 플레이어·트레이 아이콘, 계정), 소리(이퀄라이저·필터·소리 처리 상태, 재생 속도·음높이 유지), 가사(LRCLIB·지니 스위치, 간주 표시, 가사 타이밍), 집중 모드
- **이퀄라이저·필터(2026-12-18):** Mac과 같은 프리셋 22개, 내 프리셋(저장·삭제), 프리앰프 + 10밴드(32Hz~16kHz, ±12dB, 0.5dB 단위, 두 번 누르면 0), 필터 12개(공간: 콘서트홀·공연장·재즈 클럽·스튜디오·성당 / 질감: 라디오·전화·LP 레코드 / 분위기: 옆방에서·물속·8D 오디오·노래방)와 세기. 계정 메뉴에도 이퀄라이저 ▸·필터 ▸가 있어요.
  - **원리:** Mac은 WebKit이 영상 소리를 Web Audio로 넘겨주지 않아 Core Audio 프로세스 탭으로 앱 밖에서 처리해요. Windows판의 소리 엔진은 Edge WebView2(Chromium)라서 `createMediaElementSource`로 YouTube 영상 소리를 받아 페이지 안에서 처리해요(`AudioFxScript.cs`). 순서는 Mac과 같아요: 앞 이득 → 채널(모노·노래방) → 10밴드 EQ → 디스토션 → 하이패스·로우패스 → 잔향(길이·감쇠로 합성한 임펄스 응답) → 8D 회전 → LP 잡음 → 리미터.
  - **안전 장치:** EQ도 필터도 안 쓰면 처리를 붙이지 않아요. 붙인 뒤 이 곡에서 소리를 한 번도 못 받은 채 6초를 재생하면, 소리 처리를 끄고 페이지를 새로 열어 원래 소리로 돌려요(설정 › 소리에 "다시 시도"). 한 번이라도 소리가 들어왔으면 곡 앞 무음이나 조용한 간주에는 걸리지 않아요.
  - **확인함(Chromium 브라우저, 시험음):** EQ 500Hz +12dB → 3.25배(리미터가 −1dB에서 막음), −12dB → 0.27배, 프리앰프 −6dB → 0.54배, 끄면 1.00배, 전화 필터: 8kHz 0.14배·1kHz 1.3배, 노래방: 가운데(좌우 같은) 소리 0.02배·좌우 다른 소리는 남음, 물속 0.08배, 영상 볼륨 0.25 → 처리 앞에서 4배 줄어듦(앱 볼륨이 그대로 먹음), 무음 감지(앞 2초 무음 곡은 그대로, 완전 무음은 6초 뒤 감지). 실제 YouTube(MSE) 소리로는 Windows에서 확인해야 해요.
- **작업 표시줄 플레이어(Mac 노치 플레이어 대신):** 곡이 있을 때 작업 표시줄 알림 영역 바로 왼쪽(설정에서 왼쪽 끝으로 바꿀 수 있어요)에 아트·제목·이전·재생·다음이 든 작은 플레이어가 붙어요. 누르면 앱이 열려요. 다른 앱을 쓰는 중에 눌러도 그 앱에서 포커스를 가져오지 않아요.
  - 작업 표시줄을 누르면 작업 표시줄이 위로 올라오기 때문에, 0.5초마다 자리와 순서를 다시 맞춰요. 전체화면 앱을 쓸 때와 작업 표시줄이 자동으로 숨었을 때는 숨어요. 아래쪽 작업 표시줄만 제대로 다루고, 위·옆에 있으면 작업 영역 오른쪽 아래에 떠요.
  - 시험 안 한 것: 한 번도 활성화하지 않은 창에 화면이 그려지는지, 누르기가 먹는지, 아크릴 바탕이 작업 표시줄과 어울리는지, "왼쪽 끝"이 Windows 11의 시작·위젯 단추와 겹치는지, 열린 앱이 많을 때 작업 표시줄 단추를 가리는지.
- **알림 영역(트레이) 아이콘(Mac 메뉴 막대 플레이어 대신):** 누르면 작은 플레이어(아트·진행·이전·재생·다음·볼륨·집중 모드·앱 열기·설정), 두 번 누르면 앱, 오른쪽 클릭하면 메뉴(재생/일시정지·다음·이전·잠자기 타이머 ▸·집중 모드·앱 열기·설정…·종료). 탐색기가 다시 시작돼도 아이콘을 다시 달아요.
  - 시험 안 한 것: 누르기·두 번 누르기 순서, 작은 플레이어가 앞으로 나오는지(안 나오면 바깥을 눌러도 안 닫혀요), 숨은 아이콘 칸에 있을 때 플레이어 자리. 오른쪽 클릭 메뉴는 밝은 색이에요(어두운 메뉴는 공개되지 않은 API가 필요해서 뺐어요).
- **앱이 직접 그린 아이콘:** 가사·이퀄라이저·볼륨·필터 12개 아이콘은 글꼴이 아니라 벡터 경로로 그려요(`Icons.cs`). Segoe 아이콘 글꼴은 Windows 버전에 따라 없는 글자가 빈 네모로 보일 수 있어서요.
- **사이드바:** 보관함 재생목록에 표지·부제(내 이름은 뺌), 지금 연 재생목록 칠하기, 찾기(Enter는 첫 결과, Esc는 닫기), 정렬(최근 활동 순 / 이름순, 기억함). 맨 아래 프로필(사진·이름·핸들) → 계정 메뉴(설정, 잠자기 타이머, 재생 속도, 집중 모드, 단축키, 웹에서 열기, 계정 관리, 로그아웃…)
- **잠자기 타이머:** 15분~2시간 뒤 4초 동안 소리를 줄이며 멈추거나, 지금 곡이 끝나면 멈춰요.
- **볼륨·반복·재생 속도 저장:** 다시 켜도 그대로. 페이지 스크립트가 YouTube가 되돌린 볼륨·속도를 다시 맞춰요(Mac에서 겪은 "막대는 작은데 소리가 큼" 문제).
- **미디어 키:** 페이지의 미디어 세션 다음/이전을 앱의 큐로 보내요(시험 안 함).
- **단축키:** Space, Ctrl+←/→, Ctrl+↑/↓(볼륨), Ctrl+F, Ctrl+1–4, Alt+←(뒤로), F5, Ctrl+Shift+L/U/V/F, Ctrl+,, F1(단축키 표), Esc(영상 닫기)
- **아이콘:** Mac과 같은 그림(빨간 막대가 재생 삼각형 모양). `Assets/MusicProto.ico`(16~256, 10가지 크기)는 `YTMusicProto/scripts/make-icon.swift`가 만들어요.
- **최소 창 크기:** 1040×640

### 아직 없는 것

- **Dock 메뉴, 창 왼쪽 위 버튼 정렬:** macOS에만 있는 것이에요. (노치 플레이어 → 작업 표시줄 플레이어, 메뉴 막대 플레이어 → 트레이 아이콘으로 바꿔 넣었어요)
- 집중 모드에서 포인터 숨기기(WinUI 3에 지원하는 방법이 없어요), 진짜 흐림 바탕(Win2D 없이 아트를 작게 줄였다 늘려 흐리게 보이게 했어요), 가사 위아래 흐려지는 가장자리
- Windows 미디어 컨트롤(SMTC) 직접 연동, 작업 표시줄 미리보기 버튼, Mac 수준의 일부 애니메이션(오로라, 아트가 패널로 날아가기, 스프링 크기 변화), Native AOT 배포

## 준비물 (Windows 10 1809 이상 / Windows 11)

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Microsoft Edge WebView2 런타임 (Windows 11에는 기본으로 있어요)
- Visual Studio는 없어도 돼요.

## 실행

```powershell
cd YTMusicWin\src\YTMusic.App
dotnet run
```

PC가 ARM이면 자동으로 `win-arm64`, 아니면 `win-x64`로 빌드해요.

로그인 쿠키는 `%APPDATA%\MusicProto\WebView2`에 남아서 껐다 켜도 로그인이 유지돼요. 로그아웃하면 지워져요.
설정(볼륨·반복·재생 속도·가사 스위치 등)은 `%APPDATA%\MusicProto\settings.json`에 있어요. 지우면 처음 값으로 돌아가요.
처리 못 한 오류는 `%APPDATA%\MusicProto\logs\error.log`에 남아요.
`%LOCALAPPDATA%\MusicProto`는 설치 프로그램(Velopack)이 앱을 까는 자리라 데이터를 두지 않아요. 거기에 다른 파일이 먼저 있으면 설치 프로그램이 멈췄어요.

## 설치와 자동 업데이트 (2026-12-18, 2026-12-19 고침)

- [릴리스](https://github.com/Siaroa09/music-proto/releases/latest)의 **`MusicProto-win-Setup.exe`**로 설치해요. GitHub Actions가 진짜 Windows에서 .NET·Windows App SDK 런타임까지 넣어 빌드한 거라 따로 설치할 게 없어요(WebView2 런타임만). 서명하지 않은 exe라서 "Windows의 PC 보호" 창이 뜨면 "추가 정보 → 실행".
- 설치 파일을 켜면 묻는 것 없이 `%LOCALAPPDATA%\MusicProto`에 깔고, **바탕화면과 시작 메뉴에 "Music Proto" 바로 가기**를 만든 뒤 **앱을 바로 켜요**.
- 이미 깔려 있으면 "Music Proto is already installed … update?" 창이 떠요 → **Update**. v0.2.0은 켜지지도 않아서 스스로 업데이트할 수 없으니, v0.2.0을 깐 PC는 새 설치 파일을 한 번 받아서 이렇게 덮어 주세요.
- **자동 업데이트(Velopack):** 설치한 앱은 켤 때 GitHub 릴리스를 확인해서 새 버전을 뒤에서 받아 두고, 다음에 켤 때 바꿔요. 받아 두면 본문 아래에 "지금 다시 시작" 알림이 떠요. 설정 › 일반 › 버전에 지금 버전과 "업데이트 확인"이 있어요. `MusicProto-win-Portable.zip`(설치 없이 풀어 쓰는 판)이나 개발 중 실행은 업데이트하지 않아요.
- **빌드 흐름(`.github/workflows/windows.yml`):** main에 Windows 코드가 올라오면 Windows에서 빌드해서, `MusicProto.pri`가 있는지와 앱을 실제로 켰을 때 "Music Proto" 창이 뜨는지(`scripts/smoke-test.ps1`) 봐요. 안 뜨면 실패하고 릴리스에도 붙이지 않아요(결과·화면 사진은 Actions 아티팩트). 릴리스가 발행되면 그 태그 버전으로 빌드해 `vpk pack`으로 설치 파일·전체/차이 패키지·`releases.win.json`을 만들어 그 릴리스에 붙여요.
- 확인함(2026-12-19, GitHub Actions의 Windows Server 2025): 릴리스 v0.2.1의 `MusicProto-win-Setup.exe`를 새 컴퓨터에 깔면 바로 가기 2개가 생기고 앱이 저절로 켜져 비로그인 홈이 그려져요. v0.2.0이 깔린 컴퓨터에서 같은 설치 파일 → Update를 누르면 0.2.1로 바뀌고 설정 파일이 남아요. **앱 안의 자동 업데이트(켤 때 새 버전 받기)는 Windows에서 아직 돌려 보지 않았어요.** 브라우저로 받은 파일에 붙는 "인터넷에서 받음" 표시가 없는 환경이라 SmartScreen·스마트 앱 컨트롤 경고도 거기서는 볼 수 없었어요.
- 예전 `v0.1.0-win-preview`(Mac에서 만든 zip)와 v0.2.0은 켜자마자 꺼지는 판이라, v0.2.1 설치 파일을 쓰면 돼요.

## exe 만들기

**Windows PC에서 (가장 확실해요):** PowerShell에서

```powershell
cd YTMusicWin
.\scripts\build-exe.ps1
```

- `dist\MusicProto-win-x64\MusicProto.exe`와 같은 이름의 zip이 생겨요. PC가 ARM이면 자동으로 arm64로 만들어요(`-Arch x64`로 고를 수 있어요).
- .NET 런타임과 Windows App SDK 런타임을 함께 넣어서, 다른 PC에 폴더째 옮겨도 따로 설치할 게 없어요(WebView2 런타임만 있으면 돼요. Windows 11에는 있어요).
- 준비물: .NET 10 SDK.

**이 Mac에서 만든 것 (2026-12-18, 쓰지 마세요):** `dist/MusicProto-win-x64-mac-build.zip` (x64, 46MB). `MusicProto.pri`가 없어서 켜자마자 꺼져요.
- .NET 런타임은 들어 있지만, Windows App SDK를 넣는 단계와 리소스 파일(`resources.pri`)을 만드는 단계는 Windows 전용 도구라 건너뛰었어요.
- 그래서 실행하려면 그 PC에 **Windows App Runtime 1.8**(x64)을 먼저 설치해야 해요(Microsoft의 Windows App SDK 다운로드 페이지).
- 그래도 시작하자마자 꺼지면 `resources.pri`가 없어서일 수 있어요. 그때는 위의 `build-exe.ps1`로 Windows에서 만들어 주세요.
- 서명하지 않은 exe라서 처음 실행할 때 "Windows의 PC 보호" 창이 뜰 수 있어요: "추가 정보 → 실행".

## Mac에서 컴파일 검사

```bash
cd YTMusicWin
~/.dotnet/dotnet build src/YTMusic.App/YTMusic.App.csproj
```

Mac에서는 Windows 전용 도구(MakePri.exe, mt.exe)를 쓰는 단계만 건너뛰고 C# 컴파일까지 해요. 실행은 Windows에서만 돼요.

## 핵심 로직 검증 (Swift 버전과 대조)

`YTMusic.Core`는 Mac 버전 `YTMCore`와 같은 결과를 내야 해요. 두 버전의 probe가 같은 응답 파일을 파싱한 결과를 전부 JSON으로 찍어 한 글자까지 비교해요.

```bash
swift run --package-path ../YTMusicProto ytm-probe --canonical browse.json > swift.txt
~/.dotnet/dotnet run --project src/YTMusic.Probe -- --canonical browse.json > cs.txt
cmp swift.txt cs.txt
```

2026-12-16 기준으로 저장해 둔 실제 응답 153개와 가사·시험용 입력 25개, 모두 178개가 같았어요. 로그인 상태의 실제 요청은 아직 C#에서 보내 보지 않았어요(SAPISIDHASH 값은 Swift와 같은지 확인했어요).

2026-12-18에 다시 맞춘 것: 계정(`account/account_menu`), 지니 시간 가사, 가사 줄 비교(지니용), 간주 표시 끄기. 예전에 저장해 둔 개인 응답 파일은 남아 있지 않아서, 개인 정보가 없는 입력 18개로 비교했고 모두 같았어요.
- 지니 검색 페이지 5개, 지니 가사 6개(없는 곡·오류 페이지 포함), 가짜 계정 응답 3개, 비로그인 홈·둘러보기·차트 3개, LRC 1개
- `--genie`를 두 probe에서 같은 8가지로 돌렸고 결과가 같았어요: 려진 "Favorite Boy" 46줄, BIGBANG "LOSER" 76줄, 이무진 "청혼하지 않을 이유를 못 찾았어" 49줄, NewJeans "OMG" 91줄, 다른 아티스트·다른 가사·짧은 곡 길이·Vaundy 일본 곡은 없음.

`ytm-probe`의 다른 옵션: `--file`(사람이 읽는 요약), `--next-file`, `--browse <id>`(비로그인으로 받아서 파싱), `--lrc <파일>`(간주 자리), `--lyrics "곡명" "아티스트" "앨범" <초> [기준가사.txt]`(LRCLIB 싱크 가사 찾기, Mac과 같은 세 단계 검색과 가사 내용 확인), `--lyrics-pick <q검색결과.json> "곡명" "아티스트" "앨범" <초> [기준가사.txt]`(다른 이름으로 올라간 같은 곡 고르기, 네트워크 없음), `--genie "곡명" "아티스트" [길이|-] [기준가사.txt]`(지니 시간 가사 찾기), `--hash <SAPISID> [시각]`. `--canonical`은 파일 이름이 `genie-search*`·`genie-lyrics*`·`account*`로 시작하면 지니 검색·지니 가사·계정 파서로 읽어요.

## 구조

| 경로 | 내용 |
|---|---|
| `src/YTMusic.Core/` | Mac `YTMCore`를 옮긴 것: InnerTube 요청, browse/next/가사·계정 파서, LRCLIB, 지니, 간주 계산 (net10.0, Windows 기능 없음) |
| `src/YTMusic.Probe/` | 저장한 응답을 파싱해 보는 명령줄 도구 `ytm-probe` (Swift 버전과 같은 옵션 + `--canonical`) |
| `src/YTMusic.App/Program.cs`, `App.cs` | XAML 없이 시작하는 진입점, 기본 컨트롤 모양 연결 |
| `src/YTMusic.App/Session.cs` | WebView2 환경(로그인 창·재생 엔진 공용), 쿠키 → 자격 증명, 로그인 창 |
| `src/YTMusic.App/WebPlayer.cs` | 숨은 재생 엔진과 다리 스크립트 |
| `src/YTMusic.App/PlayerController.cs` | 큐, 재생 상태, 다음 곡 넘김, 반복, 라디오 이어받기 |
| `src/YTMusic.App/Navigation.cs` | 페이지 모델(불러오기·이어받기·칩), 섹션·뒤로 가기·새로고침 |
| `src/YTMusic.App/MainWindow.cs` | 창 틀, 사이드바·프로필·계정 메뉴, 오른쪽 패널 자리(옆/위), 영상 무대, 단축키, 누르면 열기/재생 |
| `src/YTMusic.App/BrowseView.cs` | 페이지 화면: 머리, 칩, 선반, 카드, 곡 행, 곡 표, 아티스트 배너 |
| `src/YTMusic.App/PlayerBar.cs` | 아래 재생 막대 (영상·가사·재생목록·집중 모드 버튼, 볼륨) |
| `src/YTMusic.App/PlayerController.Extras.cs` | 가사 불러오기(LRCLIB → 지니 → YouTube), 잠자기 타이머, 오른쪽 패널·영상 보기 상태 |
| `src/YTMusic.App/AppSettings.cs` | 설정 값 (`%APPDATA%\MusicProto\settings.json`) |
| `src/YTMusic.App/CrashLog.cs` | 데이터 폴더 자리, 오류 기록(`logs\error.log`), 시작하다 죽으면 알림 상자 |
| `src/YTMusic.App/QueuePanel.cs`, `LyricsView.cs` | 오른쪽 패널: 다음 트랙, 노래에 맞춰 넘어가는 가사 |
| `src/YTMusic.App/SearchBox.cs` | 위 막대 검색창과 추천 |
| `src/YTMusic.App/PlaylistSection.cs` | 사이드바 보관함 재생목록 (찾기·정렬) |
| `src/YTMusic.App/FocusWindow.cs` | 집중 모드 창 |
| `src/YTMusic.App/SettingsWindow.cs` | 설정 창 |
| `src/YTMusic.App/Assets/MusicProto.ico` | 앱 아이콘 |
| `src/YTMusic.App/AudioFxScript.cs` | 이퀄라이저·필터 처리 (페이지 안 Web Audio 그래프, 안전 장치) |
| `src/YTMusic.App/AudioEffects.cs` | EQ 프리셋 22개·내 프리셋, 필터 12개, 페이지에 넘기는 소리 설정 |
| `src/YTMusic.App/SettingsWindow.Sound.cs` | 설정 › 소리의 이퀄라이저·필터·상태 |
| `src/YTMusic.App/Icons.cs` | 앱이 직접 그리는 벡터 아이콘 |
| `src/YTMusic.App/TaskbarPlayer.cs` | 작업 표시줄 플레이어 |
| `src/YTMusic.App/TrayIcon.cs` | 알림 영역 아이콘과 작은 플레이어·메뉴 |
| `scripts/build-exe.ps1` | Windows에서 exe·zip 만들기 (런타임 포함) |
| `scripts/smoke-test.ps1` | 앱을 켜서 창이 뜨는지 보고 화면 사진·오류 기록·이벤트 로그를 남김 (GitHub Actions에서 씀) |
| `src/YTMusic.App/AppUpdates.cs` | 자동 업데이트 (Velopack, GitHub 릴리스) |
| `../.github/workflows/windows.yml` | GitHub Actions: Windows 빌드, 릴리스 때 Velopack 묶음 |

## 주의

- 비공식 API라 YouTube가 응답 형식을 바꾸면 깨질 수 있어요.
- 개인용 프로토타입이에요. 배포하지 마세요.
