---
name: Music Proto
description: A native macOS YouTube Music client; YouTube's desktop layout rebuilt in SwiftUI with Spotify-style floating panels and hover craft.
colors:
  ground: "#030303"
  panel: "#121212"
  raised: "rgba(255,255,255,0.07)"
  text-primary: "#FFFFFF"
  text-secondary: "rgba(255,255,255,0.7)"
  text-tertiary: "rgba(255,255,255,0.5)"
  fill: "rgba(255,255,255,0.1)"
  fill-hover: "rgba(255,255,255,0.16)"
  hover: "rgba(255,255,255,0.06)"
  hairline: "rgba(255,255,255,0.2)"
  divider: "rgba(255,255,255,0.08)"
  accent: "#FF0033"
  on-light: "#000000"
typography:
  greeting:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "40px"
    fontWeight: 800
    letterSpacing: "-0.8px"
  page-title:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "34px"
    fontWeight: 800
    letterSpacing: "-0.8px"
  shelf-title:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "28px"
    fontWeight: 700
    letterSpacing: "-0.4px"
  shelf-strapline:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "14px"
    fontWeight: 500
  card-title:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "15px"
    fontWeight: 600
  card-subtitle:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "13px"
    fontWeight: 400
  row-title:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "14px"
    fontWeight: 600
  row-subtitle:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "13px"
    fontWeight: 400
  nav:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "15px"
    fontWeight: 600
  chip:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "14px"
    fontWeight: 500
  pill:
    fontFamily: "SF Pro (system), -apple-system, sans-serif"
    fontSize: "13px"
    fontWeight: 600
rounded:
  thumb: "4px"
  art: "6px"
  control: "8px"
  surface: "10px"
  panel: "12px"
  capsule: "9999px"
spacing:
  hairline-gap: "2px"
  card-grid: "4px"
  gutter: "8px"
  card-inset: "10px"
  tile-gap: "12px"
  header-gap: "14px"
  content-inset: "32px"
  shelf: "44px"
components:
  panel:
    backgroundColor: "{colors.panel}"
    rounded: "{rounded.panel}"
  sidebar:
    backgroundColor: "{colors.panel}"
    rounded: "{rounded.panel}"
    width: "240px"
  nav-row:
    textColor: "{colors.text-secondary}"
    typography: "{typography.nav}"
    rounded: "{rounded.control}"
    padding: "0 14px"
    height: "44px"
  nav-row-hover:
    backgroundColor: "{colors.hover}"
    textColor: "{colors.text-primary}"
  nav-row-selected:
    backgroundColor: "{colors.fill}"
    textColor: "{colors.text-primary}"
  chip:
    backgroundColor: "{colors.fill}"
    textColor: "{colors.text-primary}"
    typography: "{typography.chip}"
    rounded: "{rounded.control}"
    padding: "0 14px"
    height: "34px"
  chip-hover:
    backgroundColor: "{colors.fill-hover}"
  chip-selected:
    backgroundColor: "{colors.text-primary}"
    textColor: "{colors.on-light}"
  pill-button:
    textColor: "{colors.text-primary}"
    typography: "{typography.pill}"
    rounded: "{rounded.capsule}"
    padding: "0 14px"
    height: "32px"
  pill-button-hover:
    backgroundColor: "{colors.fill}"
  pill-button-prominent:
    backgroundColor: "{colors.text-primary}"
    textColor: "{colors.on-light}"
    typography: "{typography.pill}"
    rounded: "{rounded.capsule}"
    padding: "0 14px"
    height: "32px"
  circle-icon-button:
    textColor: "{colors.text-primary}"
    rounded: "{rounded.capsule}"
    size: "36px"
  circle-icon-button-hover:
    backgroundColor: "{colors.fill}"
  play-button:
    backgroundColor: "{colors.accent}"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.capsule}"
    size: "42px"
  media-card:
    textColor: "{colors.text-primary}"
    typography: "{typography.card-title}"
    rounded: "{rounded.surface}"
    padding: "10px"
    width: "176px"
  media-card-hover:
    backgroundColor: "{colors.hover}"
  media-card-wide:
    width: "300px"
  song-row:
    textColor: "{colors.text-primary}"
    typography: "{typography.row-title}"
    rounded: "{rounded.control}"
    padding: "0 8px"
    height: "60px"
  song-row-hover:
    backgroundColor: "{colors.hover}"
  navigation-tile:
    backgroundColor: "{colors.fill}"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.surface}"
    padding: "0 16px"
    height: "60px"
    width: "200px"
  navigation-tile-hover:
    backgroundColor: "{colors.fill-hover}"
  notice:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.text-secondary}"
    rounded: "{rounded.surface}"
    padding: "16px"
---

# Design System: Music Proto

Platform note: PRODUCT.md records the platform as `ios` because the tooling only knows Apple's mobile platform. The real target is a native **macOS 14+ SwiftUI** app. Every value below comes from the Swift source (`Sources/YTMusicProto/Design/Theme.swift` and the views that use it), not from CSS. Sizes are SwiftUI points written as `px` (1px = 1pt). The app is dark only (`preferredColorScheme(.dark)`); there is no light theme.

## Overview

**Creative North Star: "The Native Listening Room"**

This is YouTube Music's desktop arrangement, rebuilt as a real Mac app. It keeps the familiar shelves, mood chips and sidebar sections, and it borrows Spotify's floating panels and hover craft. A near-black window ground holds two rounded panels with an 8px gutter between them. On top sits a single family of translucent whites: text at three opacities, fills for chips and selection, hairlines for outlined controls. The colour comes from the music: an ambient wash at the top of the main panel takes the page's background art and then the dominant colour of whatever artwork the pointer rests on. The one designed hue is YouTube red, and it appears only on the play affordance and the mark.

The density is a music browser's: large shelf titles, generous 44px gaps between shelves, 176px square cards in horizontal carousels that page with ‹ › arrows. The rejected look is the default SwiftUI app: no grey window toolbar, no system source-list sidebar, no plain stacked cards. Controls feel tactile. They press down slightly, hover states rise softly, and keyboard focus draws a white ring only when the keyboard is in use.

Nothing pretends. There is no playback, search or queue yet, so the system has no transport bar, scrubber or search field. Play buttons say exactly what they do: they open the item on music.youtube.com.

**Key Characteristics:**
- Two floating panels (#121212, 12px corners) on a #030303 ground, 8px apart.
- One translucent-white tonal family for text, fills and lines; no grey hex ramp.
- One accent (YouTube red), used only on the play button and the mark.
- Colour from artwork: the ambient wash, and genre tiles filled with YouTube's own stripe colour.
- SF Pro and SF Symbols throughout; heavy, tightly tracked display sizes.
- Hover lifts, press shrinks, keyboard-only focus rings; Reduce Motion turns movement into crossfades.

## Colors

A near-black ground, one dark panel tone, a ladder of translucent whites, and a single red.

### Primary
- **YouTube Red** (accent): fill of the circular play button on cards, and the `waveform` glyph in the sidebar mark. Nowhere else: not on selection, links, chips or focus.

### Neutral
- **Window Black** (ground): the window behind the panels. It shows only in the 8px gutters and the outer margin.
- **Panel Charcoal** (panel): both floating panels, the colour the wash fades into, and the base of the scrolled top bar.
- **Raised Veil** (raised): one step up from the panel. Used for empty thumbnail placeholders, loading skeletons and notice cards.
- **White** (text-primary): titles, card titles, selected or hovered nav labels, icon glyphs. Also the fill of selected chips and prominent pills.
- **White 70** (text-secondary): subtitles, straplines, unselected nav labels, notice text.
- **White 50** (text-tertiary): the quietest text, such as sidebar playlist subtitles, the "Proto" half of the mark and empty-state hints.
- **Veil Fill** (fill): resting chips, the selected nav row, pill and circle-button hover, colourless navigation tiles.
- **Veil Fill Hover** (fill-hover): chips and colourless tiles under the pointer.
- **Hover Wash** (hover): the soft lift behind a hovered card, song row, nav row or playlist row.
- **Hairline** (hairline): 1px outlines of the "더보기" pill, ‹ › arrows and colourless tiles.
- **Divider** (divider): the 1px rules in the sidebar, under the nav and above the account row.
- **Ink** (on-light): text on white surfaces (selected chip, prominent pill).

### Artwork-derived colour
These colours are not tokens. They come from the data at runtime.
- **Ambient wash:** the dominant colour of the page background image, or of the artwork under the pointer. The extractor weights saturated pixels, raises saturation by 1.5×, and clamps the brightest channel into 0.38–0.55. The result is drawn as a top-to-bottom gradient at 85% opacity. With no art, it falls back to white at 12%.
- **Genre stripe colour:** the `0xAARRGGBB` colour YouTube attaches to each genre/mood button.

### Named Rules
**The One Red Rule.** Accent red appears only on the play affordance and the mark. Selection is white, focus is white, links are white.

**The Veil Rule.** Every neutral above the panel is pure white at an opacity (6, 7, 8, 10, 16, 20, 50, 70%). Never introduce an opaque grey hex for a fill, line or secondary text.

**The Music Paints Rule.** Colour beyond the neutrals comes from the content, not the palette: the wash from artwork, tiles from YouTube's stripe colour.

## Typography

**Display Font:** SF Pro (system font, `Font.system`)
**Body Font:** SF Pro (system font)
**Icons:** SF Symbols

**Character:** One family at many weights. Display sizes are heavy and tightly tracked, like YouTube Music's headings with a Mac finish. Body text stays small and medium-weight so the artwork leads.

### Hierarchy
- **Greeting** (heavy 800, 40px, −0.8 tracking): the home page's time-of-day greeting ("좋은 저녁이에요"), replaced by the selected chip's name.
- **Page title** (heavy 800, 34px, −0.8 tracking): titles of Explore, Library, History and pushed pages.
- **Shelf title** (bold 700, 28px, −0.4 tracking): one line, truncated.
- **Shelf strapline** (medium 500, 14px, White 70): the shelf's API strapline, directly **below** the title.
- **Card title** (semibold 600, 15px): up to two lines. **Card subtitle** (regular, 13px, White 70): up to two lines.
- **Row title** (semibold 600, 14px) / **Row subtitle** (regular, 13px, White 70): song rows, one line each.
- **Nav** (semibold 600, 15px): sidebar sections.
- **Chip** (medium 500, 14px) and **Pill** (semibold 600, 13px): control labels.

The code sets no line heights; SwiftUI's defaults apply.

### Named Rules
**The Strapline-Below Rule.** A shelf's strapline sits under its title in White 70, never above it as a small label. YouTube's web app puts it above; this build deliberately moves it below, so a shelf header is read title-first.

**The Heavy Head Rule.** Only page-level headings (greeting, page title) use heavy weight with −0.8 tracking. Shelf titles are bold with −0.4. Nothing smaller is tracked.

## Layout

- **Window:** hidden title bar (`.hiddenTitleBar`), default 1320×860, minimum 960×600. A 36px drag strip at the top of the sidebar holds the traffic lights. The top bar of the main panel is also a window drag area.
- **Shell:** an HStack of two panels with an 8px gutter, inset 8px from the window edge. Sidebar is fixed at 240px; the main panel fills the rest.
- **Main panel:** a vertical scroll. Content inset is 32px left and right. The page header has 64px top padding, 22px between title and chip row, and 30px bottom padding. Shelves are separated by 44px; header to content is 14px.
- **Ambient wash:** 340px tall behind the top of the page. It has three layers: the page background image, pre-blurred (Gaussian σ10) at 50% opacity; the ambient colour gradient; and a fade from the middle to Panel Charcoal.
- **Top bar:** 56px, overlaid. It holds only back (when pushed) and refresh, 32px circle buttons. As the page scrolls past 40px, it fills over the next 60px: ambient colour at 50% plus panel at 75%. The page title (17px bold) fades in. Progress is stepped in tenths.
- **Shelf layouts:**
  - Carousel: 176px cards (16:9 videos 300px wide), 4px between columns, snap-paged.
  - Row carousel: columns of song rows 360px wide, or navigation tiles 200px wide, 16px between columns.
  - List: full-width song rows, 2px apart.
  - Grid: adaptive columns of cards, minimum 196px, or tiles, minimum 200px with 12px gaps.
- **Paging:** ‹ › arrows page by the number of fully visible columns, with a spring. They show only when the shelf overflows, and dim to 30% at either end.
- **Sidebar:** mark, then 4 nav rows (44px, 2px apart), a divider, the scrolling playlist list (bottom 10% fades out), and an account row with a top divider.

**The Full-Bleed Inset Rule.** Scrolling content runs to the panel edge and starts at the 32px content inset. Cards carry their own 10px hover inset, so their carousel is inset 22px; song rows carry 8px, so theirs is inset 24px. Art and text always line up with the 32px title edge.

## Elevation & Depth

Depth comes from tone, not shadows. The ground is darkest, the panels sit one step lighter, and anything raised above a panel is a white veil (6–10%). The panels have no shadow; the gutter alone separates them. The ambient wash adds atmosphere, not elevation.

### Shadow Vocabulary
- **Play lift** (black 45%, blur radius 10, y +6): only under the red play button, which floats over artwork. This is the system's single shadow.

### Named Rules
**The Tone-Not-Shadow Rule.** Surfaces separate by tone. The only shadow belongs to the play button, because it sits on top of artwork.

## Shapes

Gently rounded, with radius growing with the size of the surface:
- **Thumb** (4px): song-row thumbnails and skeleton text bars.
- **Art** (6px): square card artwork and playlist rows.
- **Control** (8px): chips, nav rows, song rows.
- **Surface** (10px): the card hover plate, navigation tiles, notices.
- **Panel** (12px): the two floating panels.
- **Capsule:** pills. **Circle:** icon buttons, the play button and artist art.

Artwork shape follows the content type. Albums, playlists and mixes are square. Artists are circular, and their title and subtitle are centred. Videos are 16:9 at 300px, but cropped square inside grids so rows align.

Outlines are 1px Hairline and appear only on transparent controls (the "더보기" pill and arrows). Filled controls have no border.

## Components

All components are SwiftUI views; there is no web component library. Shared behaviour: every tappable view uses **PressableStyle**, which scales down on press (0.97 default; 0.92 for circle buttons, 0.95 for pills and chips, 0.9 for play) with a 0.25s spring. Each one also gets the keyboard-only focus ring.

### Buttons
- **Pill button** ("더보기", "로그아웃", "다시 시도"): a capsule 32px tall with 14px side padding and 13px semibold label. At rest it is transparent with a Hairline outline; on hover it fills with Veil Fill.
- **Prominent pill** ("로그인", "Google 계정으로 로그인"): solid white with Ink text, no outline, 88% white on hover. It is used only for sign-in.
- **Circle icon button**: 36px by default, with an SF Symbol at 38% of the size, bold. In shelf headers it is outlined (Hairline, Veil Fill on hover). In the top bar it is 32px and filled (black 50%, 70% on hover) so it reads over the wash. Disabled is 30% opacity.
- **Play button**: a red circle (42px; 44px on wide cards) with a white `play.fill` glyph nudged 3% right for optical centring. It grows to 1.06× on hover and carries the Play lift shadow. It opens the item on music.youtube.com.

### Chips
- **Style:** 8px-rounded rectangles (not capsules), 34px tall, 14px padding, 14px medium label. Resting: Veil Fill with white text. Hover: Veil Fill Hover.
- **Selected:** solid white with Ink text. Selecting a chip also replaces the home greeting with the chip's name.

### Cards / Containers
- **Media card:** art (176px square, 6px corners), then title and subtitle with 10px spacing, all on a 10px-inset plate with 10px corners. When hovered or keyboard-focused, the plate fills with Hover Wash, the art dims under black 22%, and the play button rises 8px into place at the art's lower right (top centre for circular artists). The movement is a 0.32s spring. The play button sits outside the card's own button so Tab reaches it separately. Context menu: 열기 / YouTube Music에서 재생 or 열기 / 링크 복사.
- **Notice:** a Raised Veil block with 10px corners and 16px padding. It holds an SF Symbol, 14px White 70 text, and an optional pill action. It is used for errors, API messages and empty pages.
- **Skeleton:** Raised Veil blocks in the shape of the coming content (two card shelves, or eight song rows). They pulse between 100% and 55% opacity over 0.9s, and stay static under Reduce Motion.

### Song row
A 60px row: 48px thumbnail (4px corners, or a circle for artists), 14px gap, title over subtitle. On hover the row fills with Hover Wash and, for playable songs, a black 50% veil with a white play glyph covers the thumbnail.

### Navigation tile (signature)
Explore's genre and mood buttons: 60px tall, 10px corners, 16px padding, 15px bold white label.
- **With a YouTube stripe colour:** the colour fills the whole tile as a diagonal gradient, 60% to 32% opacity (75% to 45% on hover), with a white 8% border (18% on hover).
- **Without one** (최신 음악 / 차트 / 분위기 및 장르): Veil Fill with a Hairline border, plus an SF Symbol mapped from YouTube's icon type (`sparkles`, `chart.line.uptrend.xyaxis`, `face.smiling`).

**The Stripe-As-Fill Rule.** YouTube draws genre colour as a thin left stripe; this build uses it as the tile's whole fill, like Spotify's browse tiles. Keep the stripe colour as the fill, and keep it translucent so the white label stays legible.

### Navigation (sidebar)
- **Mark:** red `waveform` glyph (17px black weight), "Music" (19px heavy, −0.5 tracking) and "Proto" (19px regular, White 50). This is provisional, and YouTube and Spotify marks are not allowed. The app icon (`scripts/make-icon.swift`) uses its own drawn bars, not the SF Symbol: five red (#FF0033, lighter at the top left) capsules that shrink left to right into a dot, on an 824px dark-wine plate in a 1024 canvas; 4 bars at 32px, 3 at 16px.
- **Nav rows:** 홈 / 둘러보기 / 보관함 / 기록, mapped to ⌘1–4. Each row has a 24px-wide SF Symbol (filled variant when selected) and a 15px semibold label, 44px tall with 8px corners. Unselected rows are White 70. Hover gives white text on Hover Wash. Selected gives white text on Veil Fill.
- **Playlist rows:** 13px semibold title over a 12px White 50 subtitle, 6px corners, Hover Wash on hover. They open on the web.
- **Account row:** signed-in status and a 로그아웃 pill, or a prominent 로그인 pill.

### Focus
**The Keyboard-Only Ring Rule.** The system blue focus ring is turned off everywhere. In its place is a 2px white ring at 90%, drawn in the control's own shape (capsule, circle, 8px or 10px rectangle). It shows only after Tab or an arrow key, and a mouse click hides it again. This works like the web's `:focus-visible`. A keyboard-focused card shows the same lifted state as hover.

### Absent by design
There is no transport bar, scrubber, volume, queue or search field, because playback and search do not exist yet. Do not add placeholder or disabled versions of them.

### Motion
- **Ambient wash:** eases to the new colour over 0.6s. It starts after the pointer rests 120ms, and returns to the base colour 200ms after the pointer leaves.
- **Card lift:** the 0.32s spring described above. Hover states use 0.12–0.18s ease-out.
- **Images:** fade in over 0.25s; the wash image fades over 0.4s.
- **Pages:** crossfade with a 6px rise when pushed.
- **Reduce Motion:** the wash becomes a 0.2s linear crossfade, the play button fades without rising, page pushes lose their rise, and skeletons stop pulsing.

## Do's and Don'ts

### Do:
- **Do** build every new surface on Panel Charcoal with 12px corners, inside the 8px gutter on Window Black.
- **Do** take neutrals from the white-opacity ladder (Hover Wash, Raised Veil, Divider, Veil Fill, Veil Fill Hover, Hairline, White 50, White 70, White).
- **Do** keep accent red to the play button and the mark.
- **Do** put a shelf's strapline below its title in 14px medium White 70.
- **Do** fill genre and mood tiles with YouTube's stripe colour as a translucent diagonal gradient.
- **Do** give every interactive view PressableStyle and the keyboard-only white focus ring, and turn off the system focus effect.
- **Do** derive ambient colour from artwork and fade it in, with a crossfade fallback for Reduce Motion.
- **Do** use SF Symbols for icons and SF Pro for text.

### Don't:
- **Don't** use accent red for selection, focus, links or chips; selection is white.
- **Don't** show the system blue focus ring, or a focus ring during mouse use.
- **Don't** add controls for features that do not exist (playback transport, search, queue), even disabled.
- **Don't** add a small label above a shelf title; the strapline goes below.
- **Don't** add shadows to panels, cards or tiles; the play button's lift is the only shadow.
- **Don't** use the default SwiftUI look: grey window toolbar, system list sidebar, plain stacked cards.
- **Don't** use YouTube's or Spotify's logos or wordmarks.
