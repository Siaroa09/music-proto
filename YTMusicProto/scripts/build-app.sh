#!/bin/bash
# 릴리스로 빌드해서 build/YTMusicProto.app 으로 묶는다 (ad-hoc 서명).
# 번들로 실행해야 번들 ID 기준으로 WKWebView 쿠키(로그인)가 저장·유지된다.
set -euo pipefail
cd "$(dirname "$0")/.."

swift build -c release --product YTMusicProto
BIN_DIR="$(swift build -c release --show-bin-path)"

APP="build/YTMusicProto.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"
cp "$BIN_DIR/YTMusicProto" "$APP/Contents/MacOS/YTMusicProto"
cp Support/Info.plist "$APP/Contents/Info.plist"
# 아이콘 (scripts/make-icon.swift가 그린 것). 서명보다 먼저 넣어야 서명이 깨지지 않는다.
mkdir -p "$APP/Contents/Resources"
cp Support/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
# 자동 업데이트(Sparkle): 프레임워크를 Contents/Frameworks에 (실행 파일의 rpath가 @executable_path/../Frameworks)
mkdir -p "$APP/Contents/Frameworks"
ditto "$BIN_DIR/Sparkle.framework" "$APP/Contents/Frameworks/Sparkle.framework"
# 서명: 이 Mac에 Apple Development 인증서가 있으면 그걸로 한다. 그래야 다시 빌드해도 macOS가 같은 앱으로 보고
# '시스템 오디오 녹음' 권한(EQ·필터)을 다시 묻지 않는다. 없으면 임시(ad-hoc) 서명. SIGN_IDENTITY로 직접 고를 수 있다.
IDENTITY="${SIGN_IDENTITY:-$(security find-identity -v -p codesigning 2>/dev/null | awk '/"Apple Development/ { print $2; exit }')}"
if [ -n "$IDENTITY" ] && [ "$IDENTITY" != "-" ]; then
  # 안쪽부터: Sparkle(XPC 서비스·Autoupdate 포함) → 앱
  codesign --force --deep --sign "$IDENTITY" "$APP/Contents/Frameworks/Sparkle.framework" >/dev/null
  codesign --force --sign "$IDENTITY" "$APP" >/dev/null
  echo "서명:     개발 인증서 (권한이 빌드 사이에 유지돼요)"
else
  codesign --force --deep --sign - "$APP/Contents/Frameworks/Sparkle.framework" >/dev/null
  codesign --force --sign - "$APP" >/dev/null
  echo "서명:     임시(ad-hoc) — 빌드할 때마다 오디오 권한을 다시 물을 수 있어요"
fi

echo "만들어짐: $APP"
echo "실행:     open $APP"
