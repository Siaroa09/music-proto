---
version: 1
slug: "sources-ytmusicproto-contentview-swift"
primary_target: "Sources/YTMusicProto/ContentView.swift"
related_targets: ["Sources/YTMusicProto"]
---

# App shell + browse screens (Home, Explore, Library, History, "more" pages)

Mode: Operate. Audience: the owner, at their Mac, choosing what to listen to (see PRODUCT.md). Task: scan their own YouTube Music recommendations, switch mood chips, move between Home / Explore / Library / History, open an item. Constraints: native SwiftUI, no playback or search controls (they do not exist yet), data exactly as the InnerTube API returns it.

## Direction contract

THESIS: YouTube Music's desktop layout rebuilt natively, finished with Spotify's layered panels and hover craft. It refuses the default SwiftUI look: grey window toolbar, system list sidebar, plain stacked cards.

OWN-WORLD: #030303 window ground under two floating panels (#121212, 12pt corners, 8pt gutters). Text white, white 70%, white 50%. Translucent white 10% fills (chips, selected nav, pills), white 20% hairlines (arrow and "더보기" outlines). One accent, YouTube red #FF0033, only on the play affordance and the mark. SF Pro throughout: greeting 40 heavy, shelf titles 28 bold with tight tracking, card titles 15 semibold, subtitles 13. Square art 6pt corners, artists round, videos 16:9.

STORY: The owner opens the app and finds their own recommendations in the arrangement they already know from YouTube Music. They try a mood chip, page a shelf with the arrows, open "더보기" or an Explore genre inside the app, and send an item to music.youtube.com. Nothing pretends to play.

FIRST VIEWPORT: Left panel 240pt: mark, 홈 / 둘러보기 / 보관함 / 기록 with SF Symbols (selected = white-10% pill), hairline, the owner's library playlists (title + subtitle), account row at the bottom. Main panel: an ambient wash behind the top ~320pt (the page's own background image, blurred and dimmed); time-of-day greeting at 40pt; chip row; first shelf with avatar, title, strapline beneath it, "더보기" pill and ‹ › arrows on the right; 176pt cards.

FORM: pinned by the owner, seed: none (pinned). "유튜브 뮤직이랑 비슷하게 스타일을 좀 해줘, 그리고 뭔가 스포티파이같은 세련됌도 추가해줘". Signature move: the wash takes the dominant colour of whichever artwork the pointer rests on and eases to it (0.6s); on card hover the art dims slightly and a red play button rises 8pt into place. Reduce Motion turns both into crossfades.

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance

## Extension: playback (player bar + queue panel)

Added at the owner's request ("재생 기능 … 재생목록은 진짜 개쩌는 애니메이션으로 오른쪽에 … 다른 기능에도 애니메이션"). Inherits the world above; no new palette.

- Player bar on the #030303 ground under the panels (no panel of its own): art, title/artist, prev / white play circle / next, scrub bar (white → YouTube red on hover/drag), queue toggle, volume.
- Queue panel: a third floating panel on the right (360pt). Focal moment of the app: panel springs in from the trailing edge, the bar's artwork flies to the hero slot (matchedGeometryEffect), an aurora built from the artwork's colour blooms behind it (Core Animation radial-gradient layers, drifting only while playing), rows cascade in with blur clearing (capped 12-step stagger), and the "now playing" pill slides along the list on track change.
- Motion grammar elsewhere: one spring family (response 0.38–0.6, damping 0.78–0.88). Sliding selection indicators (sidebar pill, chip pill), directional page pushes (forward from trailing, back from leading, section switch as a slight scale-in), first-batch shelf rise (6 max, 0.07s apart), skeleton light sweep, red equalizer on whatever is playing. Reduce Motion keeps opacity changes only.
- Budget: perpetual motion (equalizers, aurora) runs on Core Animation, never a SwiftUI timeline; measured app CPU while playing ≈ 2–5% with the queue open.
