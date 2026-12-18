# Product

<!-- impeccable:product-schema 1 -->

## Platform

ios

## Users
One person: the owner, on their own Mac, signed in with their own Google account (YouTube Music Premium, Korea). Confirmed: personal use only, not distributed.

## Product Purpose
A native macOS (SwiftUI, not a web view) YouTube Music client. It shows the owner's own YouTube Music recommendations (home feed, mood chips, explore, library, history) by calling the same InnerTube API the web app uses with the owner's browser session. Success: it feels like a real desktop music app, not a wrapped website.

## Positioning
Native rendering of YouTube Music's own personalized data. The recommendations are YouTube's; the client is the owner's.

## Operating Context
- Used at the desk, often in a dark room or late evening, glanced at between other work while choosing what to listen to.
- Sign-in happens once in a sheet with an embedded web view; the session persists across launches.
- Playback: selecting a song, mix, album or playlist plays it in the app. Audio comes from a hidden 1×1 web view running the music.youtube.com player (chosen over native AVPlayer stream extraction for reliability; the UI stays native); the queue comes from the `next` endpoint and appears in a right-hand panel.

## Capabilities and Constraints
- macOS 14+, SwiftUI, Swift 6. Apple-native desktop app (recorded as `ios` above because the tooling only knows Apple's mobile platform; the real target is macOS).
- Data from the unofficial InnerTube API (`music.youtube.com/youtubei/v1/browse`, `WEB_REMIX` client). It can change without notice.
- Available data: home shelves (carousels, 4-row song lists), shelf straplines and header avatars, "more" links, mood chips, a page background image, square and 16:9 thumbnails up to 600px.
- Playback, queue, search (with suggestions and filters), repeat (all / one) and lyrics exist; shuffle, likes and playlist editing do not. Do not show controls for features that do not exist.
- Lyrics: synced lines come from LRCLIB (lrclib.net, third party; the owner approved sending the playing track's title, artist, album and duration, never account data). When LRCLIB has no match, synced lines come from Genie (genie.co.kr, unofficial web endpoints; the owner approved sending the playing track's title and artist on 2026-12-18; both sources can be switched off in Settings › Lyrics). YouTube's own lyrics are the final fallback and are unsynced, because YouTube's timed lyrics only open to the mobile app's sign-in.
- In Korea YouTube Music is Premium-only; a signed-out or non-Premium session gets a notice instead of shelves.

## Brand Commitments
- The owner asked for a look close to YouTube Music's desktop app, with Spotify-like refinement. Do not use YouTube's or Spotify's logos or wordmarks.

## Evidence on Hand
- Real responses from the owner's account (local dumps only; never committed).
- App icon: `scripts/make-icon.swift` draws red bars that shrink left to right on a dark plate, so the bars read as a sound wave and their outline as a play triangle. No other brand assets.

## Product Principles
1. Native first: real AppKit/SwiftUI behaviour (keyboard, hover, window chrome), no web view for content.
2. YouTube's data, shown faithfully: titles, straplines, and artwork as the API returns them.
3. Never fake a feature: absent playback or search stays absent rather than mocked.
