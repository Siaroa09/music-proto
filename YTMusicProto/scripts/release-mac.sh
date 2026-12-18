#!/bin/bash
# Mac판 새 버전 릴리스 (이 Mac에서): 버전 올리기 → 개발 인증서로 빌드·서명 → zip → Sparkle 서명 → GitHub 릴리스 → appcast.xml
# 실행: ./scripts/release-mac.sh 0.2.1 [릴리스 설명 파일]
# - 서명이 늘 이 Mac의 개발 인증서라서, 업데이트 뒤에도 "시스템 오디오 녹음" 권한을 다시 묻지 않는다.
# - 릴리스(태그 vX.Y.Z)가 이미 있으면 Mac 묶음만 더하고, 없으면 새로 만든다. 새로 만들면 GitHub Actions가
#   같은 버전의 Windows판을 빌드해 이 릴리스에 붙인다 (.github/workflows/windows.yml).
# - 설치된 Mac 앱은 하루에 한 번 appcast.xml을 보고 새 버전을 받는다 (Sparkle). 앱 메뉴 › 업데이트 확인…으로 바로 확인.
# 준비물: gh(로그인), 키체인의 업데이트 서명 키(swift scripts/sparkle-sign.swift keygen)
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION="${1:?사용: ./scripts/release-mac.sh 0.2.1 [설명 파일]}"
NOTES="${2:-}"
REPO="Siaroa09/music-proto"
TAG="v$VERSION"
ZIP_NAME="MusicProto-mac-$VERSION.zip"
DIST="build/dist"

[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]] || { echo "버전은 0.2.1 같은 형식이어야 해요"; exit 1; }
if [ -n "$(git status --porcelain -- Sources Support Package.swift Package.resolved scripts)" ]; then
  echo "Mac 코드에 커밋하지 않은 변경이 있어요. 먼저 커밋해 주세요."; exit 1
fi

echo "== 버전 $VERSION"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $VERSION" -c "Set :CFBundleVersion $VERSION" Support/Info.plist

echo "== 빌드·서명"
./scripts/build-app.sh
codesign --verify --deep --strict build/YTMusicProto.app

echo "== zip·Sparkle 서명"
mkdir -p "$DIST"
rm -f "$DIST/$ZIP_NAME"
ditto -c -k --sequesterRsrc --keepParent build/YTMusicProto.app "$DIST/$ZIP_NAME"
SIGNATURE=$(swift scripts/sparkle-sign.swift sign "$DIST/$ZIP_NAME")

echo "== GitHub 릴리스 $TAG"
if gh release view "$TAG" --repo "$REPO" >/dev/null 2>&1; then
  gh release upload "$TAG" "$DIST/$ZIP_NAME" --repo "$REPO" --clobber
else
  NOTES_FILE=$(mktemp)
  if [ -n "$NOTES" ]; then cat "$NOTES" > "$NOTES_FILE"; else
    printf '## Music Proto %s\n\n- Mac: `%s` (설치돼 있으면 앱이 스스로 업데이트해요)\n- Windows: GitHub Actions가 빌드해서 곧 붙여요 (`MusicProto-win-Setup.exe`, 설치돼 있으면 스스로 업데이트)\n' "$VERSION" "$ZIP_NAME" > "$NOTES_FILE"
  fi
  gh release create "$TAG" "$DIST/$ZIP_NAME" --repo "$REPO" --target main --title "Music Proto $VERSION" --notes-file "$NOTES_FILE"
  rm -f "$NOTES_FILE"
fi

echo "== appcast.xml"
URL="https://github.com/$REPO/releases/download/$TAG/$ZIP_NAME"
DATE=$(LC_ALL=C date -u "+%a, %d %b %Y %H:%M:%S +0000")
cat > appcast.xml <<XML
<?xml version="1.0" encoding="utf-8"?>
<!-- Mac판 자동 업데이트 목록 (Sparkle). scripts/release-mac.sh가 쓴다. 앱의 SUFeedURL이 이 파일을 본다. -->
<rss version="2.0" xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle">
  <channel>
    <title>Music Proto</title>
    <item>
      <title>Music Proto $VERSION</title>
      <pubDate>$DATE</pubDate>
      <sparkle:version>$VERSION</sparkle:version>
      <sparkle:shortVersionString>$VERSION</sparkle:shortVersionString>
      <sparkle:minimumSystemVersion>14.0</sparkle:minimumSystemVersion>
      <sparkle:releaseNotesLink>https://github.com/$REPO/releases/tag/$TAG</sparkle:releaseNotesLink>
      <enclosure url="$URL" $SIGNATURE type="application/octet-stream"/>
    </item>
  </channel>
</rss>
XML

git add Support/Info.plist appcast.xml
git commit -q -m "Mac $VERSION 릴리스 (appcast)" -m "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
git push -q
echo "끝: https://github.com/$REPO/releases/tag/$TAG"
