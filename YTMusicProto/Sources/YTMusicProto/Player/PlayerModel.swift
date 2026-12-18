import Foundation
import SwiftUI
import Observation
import WebKit
import YTMCore

/// 반복: 끄기 → 재생목록 반복 → 한 곡 반복 (YouTube Music·Spotify와 같은 순서)
enum RepeatMode: String {
    case off, all, one

    var next: RepeatMode {
        switch self {
        case .off: .all
        case .all: .one
        case .one: .off
        }
    }
}

/// 오른쪽 패널의 탭
enum PanelTab: String, CaseIterable {
    case queue, lyrics

    var title: String {
        switch self {
        case .queue: "다음 트랙"
        case .lyrics: "가사"
        }
    }
}

/// 곡 하나의 가사 상태
enum LyricsState: Equatable {
    case idle
    case loading
    case loaded(Lyrics)
    case unavailable
    case failed(String)
}

/// 재생 상태와 큐. 큐는 `next` 응답이고, 같은 재생목록 ID로 웹 플레이어를 열어 YouTube 쪽 큐와 맞춘다.
/// 그래서 곡이 끝나 YouTube가 스스로 다음 곡으로 넘어가도(미디어 키 포함) 우리 큐 위치만 따라가면 된다.
@MainActor
@Observable
final class PlayerModel {
    private(set) var queue: [QueueTrack] = []
    private(set) var currentIndex: Int?
    private(set) var queueTitle: String?
    private(set) var isPlaying = false
    private(set) var isBuffering = false
    private(set) var currentTime: Double = 0
    private(set) var duration: Double = 0
    private(set) var errorText: String?
    /// 재생을 시작한 대상 (카드의 "지금 재생 중" 표시에 쓴다)
    private(set) var source: PlayTarget?

    var isQueueOpen = false
    /// 영상 보기 화면이 열려 있는지 (열고 닫기는 setVideoOpen으로: 노래 ↔ 뮤직비디오 버전을 바꿔 튼다)
    private(set) var isVideoOpen = false
    /// 웹 플레이어에 실제로 올라가 있는 videoId (노래 대신 짝꿍 뮤직비디오를 틀고 있을 수 있다)
    private(set) var playingVideoId: String?

    /// 지금 영상(뮤직비디오)이 화면에 나올 수 있는 버전이 재생 중인지
    var isShowingVideoVersion: Bool {
        guard let current, let playingVideoId else { return false }
        return playingVideoId == current.videoVersionId
    }

    /// 지금 보여 줄 아트와 비율: 노래 대신 짝꿍 뮤직비디오를 틀고 있으면 그 영상의 16:9 썸네일
    var displayArt: (url: URL?, aspect: Double) {
        guard let current else { return (nil, 1) }
        if let alternate = current.alternate, playingVideoId == alternate.videoId {
            return (alternate.thumbnailURL, alternate.thumbnailAspect)
        }
        return (current.thumbnailURL, current.thumbnailAspect)
    }

    /// 짝꿍 버전을 틀고 있으면 그 시간 차이 (가사는 원래 버전 기준이라 이만큼 빼서 맞춘다)
    private var playingOffset: Double {
        guard let current, let alternate = current.alternate, playingVideoId == alternate.videoId else { return 0 }
        return alternate.offset
    }
    var panelTab: PanelTab = .queue

    var repeatMode: RepeatMode {
        didSet { UserDefaults.standard.set(repeatMode.rawValue, forKey: "repeatMode") }
    }

    /// 지금 곡의 가사 (패널이 가사 탭일 때 불러온다)
    private(set) var lyrics: LyricsState = .idle

    var volume: Double {
        didSet {
            UserDefaults.standard.set(volume, forKey: "volume")
            web.setVolume(volume)
        }
    }

    var current: QueueTrack? {
        guard let currentIndex, queue.indices.contains(currentIndex) else { return nil }
        return queue[currentIndex]
    }

    var upcoming: ArraySlice<QueueTrack> {
        guard let currentIndex, currentIndex + 1 < queue.count else { return [] }
        return queue[(currentIndex + 1)...]
    }

    // MARK: 잠자기 타이머·소리

    /// 잠자기 타이머가 끝나는 시각 (분 단위로 맞췄을 때)
    private(set) var sleepTimerEnd: Date?
    /// 지금 곡이 끝나면 멈추기
    private(set) var sleepsAtTrackEnd = false
    var isSleepTimerActive: Bool { sleepTimerEnd != nil || sleepsAtTrackEnd }
    /// EQ·필터 처리 상태 (설정 창에 보여 준다)
    private(set) var audioState: NativeAudioFX.State = .off
    @ObservationIgnored let nativeFX = NativeAudioFX()

    var hasPrevious: Bool { (currentIndex ?? 0) > 0 || currentTime > 3 }
    var hasNext: Bool {
        // 곡이 없으면 false (예전엔 .max + 1로 넘쳐서, 앱 시작 때 이 값을 읽는 제어 메뉴가 앱을 멈췄다)
        guard let currentIndex else { return false }
        return currentIndex + 1 < queue.count
    }

    let web: WebPlayer
    @ObservationIgnored private var client = InnerTubeClient(credentials: nil)
    @ObservationIgnored private var queuePlaylistId: String?
    @ObservationIgnored private var continuation: String?
    @ObservationIgnored private var isLoadingMore = false
    /// 우리가 막 시작시킨 곡. 웹이 아직 이전 곡 상태를 보내는 동안 위치를 되돌리지 않게 한다.
    @ObservationIgnored private var expectedVideoId: String?
    @ObservationIgnored private var expectedSince = Date.distantPast
    @ObservationIgnored private var requestGeneration = 0
    @ObservationIgnored private var adoptingVideoId: String?
    /// 가사 싱크용: 마지막으로 받은 재생 시각과 그때의 시계
    @ObservationIgnored private var anchorTime: Double = 0
    @ObservationIgnored private var anchorDate = Date.distantPast
    @ObservationIgnored private var repeatTask: Task<Void, Never>?
    @ObservationIgnored private var repeatFiredFor: String?
    @ObservationIgnored private var lyricsCache: [String: LyricsState] = [:]
    @ObservationIgnored private var lyricsTask: Task<Void, Never>?
    @ObservationIgnored private var lyricsVideoId: String?
    @ObservationIgnored private var sleepTask: Task<Void, Never>?

    init(dataStore: WKWebsiteDataStore) {
        web = WebPlayer(dataStore: dataStore)
        let saved = UserDefaults.standard.object(forKey: "volume") as? Double
        volume = saved ?? 0.8
        repeatMode = RepeatMode(rawValue: UserDefaults.standard.string(forKey: "repeatMode") ?? "") ?? .off
        web.onSnapshot = { [weak self] snapshot in self?.handle(snapshot) }
        nativeFX.isPlaybackActive = { [weak self] in self?.isPlaying ?? false }
        nativeFX.onStateChange = { [weak self] state in self?.audioState = state }
        let config = AudioConfig.current
        web.setAudio(config)
        nativeFX.apply(config)
    }

    /// 설정 창·메뉴에서 소리 설정(EQ·필터·재생 속도)을 바꾼 뒤 부른다.
    func applyAudioSettings() {
        let config = AudioConfig.current
        web.setAudio(config)        // 재생 속도·음높이 유지 (웹 플레이어)
        nativeFX.apply(config)      // EQ·필터 (Core Audio 프로세스 탭)
        audioRevision += 1
    }

    /// 소리 설정이 바뀔 때마다 1씩 오른다 (UserDefaults 값을 읽는 메뉴가 다시 그려지게)
    private(set) var audioRevision = 0

    var playbackRate: Double {
        _ = audioRevision
        return AudioConfig.current.rate
    }

    var soundEffect: SoundEffect {
        _ = audioRevision
        return SoundEffect(rawValue: AudioConfig.current.effect) ?? .none
    }

    func setPlaybackRate(_ rate: Double) {
        UserDefaults.standard.set(rate, forKey: AudioKeys.rate)
        applyAudioSettings()
    }

    func setPreservesPitch(_ preserves: Bool) {
        UserDefaults.standard.set(preserves, forKey: AudioKeys.preservesPitch)
        applyAudioSettings()
    }

    func setSoundEffect(_ effect: SoundEffect) {
        UserDefaults.standard.set(effect.rawValue, forKey: AudioKeys.effect)
        applyAudioSettings()
    }

    /// 볼륨을 조금씩 (⌘↑ / ⌘↓)
    func changeVolume(by delta: Double) {
        volume = min(max(((volume + delta) * 20).rounded() / 20, 0), 1)
    }

    // MARK: Sleep timer

    /// 몇 분 뒤에 소리를 천천히 줄이며 멈춘다.
    func setSleepTimer(minutes: Int) {
        cancelSleepTimer()
        let end = Date.now.addingTimeInterval(TimeInterval(minutes * 60))
        sleepTimerEnd = end
        sleepTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(max(end.timeIntervalSinceNow, 0)))
            guard !Task.isCancelled else { return }
            await self?.fallAsleep()
        }
    }

    /// 지금 곡이 끝나면 멈춘다 (다음 곡으로 넘기지 않는다).
    func setSleepAtTrackEnd() {
        cancelSleepTimer()
        sleepsAtTrackEnd = true
        updateRepeatWatch()
    }

    func cancelSleepTimer() {
        sleepTask?.cancel()
        sleepTask = nil
        sleepTimerEnd = nil
        sleepsAtTrackEnd = false
    }

    /// 4초 동안 소리를 줄이고 멈춘 뒤 볼륨을 되돌린다.
    private func fallAsleep() async {
        sleepTimerEnd = nil
        sleepsAtTrackEnd = false
        sleepTask = nil
        guard isPlaying else { return }
        let start = volume
        for step in 1...16 {
            web.setVolume(start * (1 - Double(step) / 16))
            try? await Task.sleep(for: .milliseconds(250))
        }
        isPlaying = false
        web.setPlaying(false)
        try? await Task.sleep(for: .milliseconds(300))
        web.setVolume(volume)
    }

    func use(credentials: Credentials?) {
        client = InnerTubeClient(credentials: credentials, language: Locale.preferredLanguages.first.map { String($0.prefix(2)) } ?? "ko")
        if credentials == nil {
            reset()
        } else {
            Task {
                try? await Task.sleep(for: .seconds(1))
                web.preload()
            }
        }
    }

    // MARK: Starting playback

    /// 카드·곡을 눌렀을 때: 큐를 받아 오고 첫 곡(또는 누른 곡)부터 재생한다.
    func play(_ target: PlayTarget) async {
        requestGeneration += 1
        let generation = requestGeneration
        errorText = nil
        isBuffering = true
        source = target
        do {
            let result = try await client.next(target)
            guard generation == requestGeneration else { return }
            guard !result.tracks.isEmpty else {
                errorText = "재생할 곡을 찾지 못했어요."
                isBuffering = false
                return
            }
            queue = result.tracks
            queueTitle = result.title
            queuePlaylistId = result.playlistId ?? target.playlistId
            continuation = result.continuation
            let index = result.selectedIndex
                ?? target.videoId.flatMap { id in result.tracks.firstIndex { $0.videoId == id } }
                ?? 0
            start(at: index)
        } catch {
            guard generation == requestGeneration else { return }
            errorText = error.localizedDescription
            isBuffering = false
        }
    }

    /// 큐의 다른 곡으로 건너뛰기
    func start(at index: Int) {
        guard queue.indices.contains(index) else { return }
        let track = queue[index]
        currentIndex = index
        // 영상 보기 중이면 뮤직비디오 버전이 있는 곡은 그 버전으로 이어서 튼다.
        let id = isVideoOpen ? (track.videoVersionId ?? track.videoId) : track.videoId
        switchVersion(to: id, playlistId: track.playlistId ?? queuePlaylistId, at: 0)
        currentTime = 0
        duration = Self.seconds(from: track.length) ?? 0
        loadMoreIfNeeded()
    }

    private func switchVersion(to id: String, playlistId: String?, at time: Double) {
        playingVideoId = id
        expectedVideoId = id
        expectedSince = .now
        isBuffering = true
        web.play(videoId: id, playlistId: playlistId, startAt: time)
        web.setVolume(volume)
    }

    /// 영상 보기 열기/닫기. 노래(1:1)에 짝꿍 뮤직비디오가 있으면 같은 지점의 뮤직비디오로 바꿔 틀고,
    /// 닫으면 다시 노래로 돌아온다.
    func setVideoOpen(_ open: Bool) {
        isVideoOpen = open
        guard let current, let alternate = current.alternate, !current.isVideo else { return }
        let now = estimatedTime()
        if open, alternate.isVideo, playingVideoId != alternate.videoId {
            switchVersion(to: alternate.videoId, playlistId: current.playlistId ?? queuePlaylistId,
                          at: max(0, now + alternate.offset))
        } else if !open, playingVideoId == alternate.videoId {
            switchVersion(to: current.videoId, playlistId: current.playlistId ?? queuePlaylistId,
                          at: max(0, now - alternate.offset))
        }
    }

    /// 가사 기준 시간 (짝꿍 뮤직비디오를 틀고 있으면 그 시간 차이를 뺀다)
    func songTime(at date: Date = .now) -> Double {
        estimatedTime(at: date) - playingOffset
    }

    /// 가사 기준 시각으로 이동
    func seekSong(to seconds: Double) {
        seek(to: seconds + playingOffset)
    }

    /// 가사 시계: 노래 위치에서 설정의 가사 타이밍(+면 늦게)을 뺀 값. 가사 줄·간주 점은 이 시계를 본다.
    func lyricsClock(at date: Date = .now) -> Double {
        songTime(at: date) - AppSettings.lyricsOffsetSeconds
    }

    /// 가사 줄을 눌렀을 때: 그 줄이 화면에서 켜지는 시각(가사 타이밍 반영)으로 이동
    func seekLyrics(to start: Double) {
        seekSong(to: max(start + AppSettings.lyricsOffsetSeconds, 0))
    }

    // MARK: Transport

    func togglePlayPause() {
        guard current != nil else { return }
        isPlaying.toggle()
        web.setPlaying(isPlaying)
    }

    func next() {
        guard let currentIndex, hasNext else { return }
        start(at: currentIndex + 1)
    }

    func previous() {
        if currentTime > 3 || (currentIndex ?? 0) == 0 {
            seek(to: 0)
        } else if let currentIndex {
            start(at: currentIndex - 1)
        }
    }

    func seek(to seconds: Double) {
        currentTime = min(max(seconds, 0), duration > 0 ? duration : seconds)
        anchorTime = currentTime
        anchorDate = .now
        web.seek(to: currentTime)
    }

    func clearError() { errorText = nil }

    func reset() {
        requestGeneration += 1
        web.stop()
        queue = []
        currentIndex = nil
        isPlaying = false
        isBuffering = false
        currentTime = 0
        duration = 0
        source = nil
        isQueueOpen = false
        isVideoOpen = false
        playingVideoId = nil
    }

    // MARK: Web state

    private func handle(_ snapshot: PlayerSnapshot) {
        if let expected = expectedVideoId, Date.now.timeIntervalSince(expectedSince) > 15 {
            // 15초가 지나도 안 바뀌면 기다리기를 그만두고 웹이 실제로 트는 곡을 따른다.
            _ = expected
            expectedVideoId = nil
        }
        if let expected = expectedVideoId {
            // 새 곡이 실제로 나오기 전에 오는 이전 곡 상태는 무시한다.
            guard snapshot.videoId == expected else { return }
            expectedVideoId = nil
            web.setVolume(volume)
        } else if let id = snapshot.videoId, id != playingVideoId {
            // YouTube가 스스로 넘어갔다 (곡 끝, 미디어 키). 우리 큐에서 위치를 찾는다 (짝꿍 버전 포함).
            let start = currentIndex ?? 0
            let matches: (QueueTrack) -> Bool = { $0.videoId == id || $0.alternate?.videoId == id }
            if let found = queue[start...].firstIndex(where: matches) ?? queue.firstIndex(where: matches) {
                currentIndex = found
                playingVideoId = id
                loadMoreIfNeeded()
            } else {
                // 우리 큐에 없는 곡이면 그 곡 기준으로 큐를 새로 받는다.
                Task { await adopt(videoId: id) }
            }
        }
        anchorTime = snapshot.time
        anchorDate = .now
        // @Observable은 같은 값을 넣어도 알리므로, 바뀐 것만 넣어 화면 갱신을 줄인다.
        if isPlaying != snapshot.isPlaying { isPlaying = snapshot.isPlaying }
        if isBuffering != snapshot.isBuffering { isBuffering = snapshot.isBuffering }
        if abs(currentTime - snapshot.time) >= 0.25 { currentTime = snapshot.time }
        if snapshot.duration > 0, abs(duration - snapshot.duration) >= 0.5 { duration = snapshot.duration }
        updateRepeatWatch()
        if snapshot.ended, expectedVideoId == nil, snapshot.videoId == playingVideoId {
            // 지켜보기를 놓치고 곡이 끝까지 갔으면 (창이 가려져 타이머가 늦을 때) 여기서라도 넘긴다.
            if sleepsAtTrackEnd { sleepsAtTrackEnd = false }
            else if repeatMode == .one { seek(to: 0); web.setPlaying(true) }
            else if hasNext { next() }
            else if repeatMode == .all { start(at: 0) }
        }
        if panelTab == .lyrics && isQueueOpen { loadLyricsIfNeeded() }
    }

    // MARK: Time & repeat

    /// 지금 재생 위치 추정 (웹은 0.25초 간격으로 알려 주므로 그 사이를 시계로 메운다). 가사 싱크에 쓴다.
    func estimatedTime(at date: Date = .now) -> Double {
        guard isPlaying else { return anchorTime }
        return anchorTime + max(0, date.timeIntervalSince(anchorDate))
    }

    func cycleRepeat() { repeatMode = repeatMode.next }

    /// 곡 넘김은 이 앱이 직접 한다: 곡이 끝나기 0.35초 전에
    /// - 한 곡 반복이면 처음으로, 다음 곡이 있으면 다음 곡으로, 재생목록 반복이면 첫 곡으로.
    /// 플레이어에 곡을 직접 싣기 때문에 YouTube 쪽 큐는 우리 큐를 모른다. 끝까지 두면 YouTube가 자기 큐의 엉뚱한 곡으로
    /// 넘어갈 수 있어서, 그 전에 먼저 움직인다.
    private func updateRepeatWatch() {
        let needsWatch = isPlaying && duration > 1
            && (repeatMode == .one || hasNext || repeatMode == .all || sleepsAtTrackEnd)
        guard needsWatch else {
            repeatTask?.cancel()
            repeatTask = nil
            return
        }
        guard repeatTask == nil else { return }
        repeatTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(100))
                guard let self, !Task.isCancelled else { return }
                guard self.expectedVideoId == nil else { continue } // 곡을 싣는 중엔 기다린다
                let remaining = self.duration - self.estimatedTime()
                let key = "\(self.current?.videoId ?? "")|\(Int(self.duration))"
                if remaining > 2 { self.repeatFiredFor = nil }
                guard remaining < 0.35, self.repeatFiredFor != key else { continue }
                self.repeatFiredFor = key
                if self.sleepsAtTrackEnd {
                    // 잠자기 타이머 "지금 곡이 끝나면": 넘기지 않고 멈춘다
                    self.sleepsAtTrackEnd = false
                    self.isPlaying = false
                    self.web.setPlaying(false)
                } else if self.repeatMode == .one {
                    self.seek(to: 0)
                    self.web.setPlaying(true)
                } else if self.hasNext {
                    self.next()
                } else if self.repeatMode == .all {
                    self.start(at: 0)
                }
            }
        }
    }

    // MARK: Lyrics

    /// 지금 곡의 가사를 (캐시에 없으면) 받아 온다.
    func loadLyricsIfNeeded() {
        guard let videoId = current?.videoId else { lyrics = .idle; return }
        guard videoId != lyricsVideoId else { return }
        lyricsVideoId = videoId
        lyricsTask?.cancel()
        if let cached = lyricsCache[videoId] {
            lyrics = cached
            return
        }
        lyrics = .loading
        let client = client
        let track = current
        let knownDuration = duration > 0 ? duration : Self.seconds(from: track?.length)
        let usesLRCLIB = AppSettings.usesLRCLIB
        let usesGenie = AppSettings.usesGenie
        lyricsTask = Task { [weak self] in
            // 싱크 가사(LRCLIB, 없으면 지니)와 YouTube 일반 가사를 동시에 받고, 싱크가 있으면 그걸 쓴다.
            // LRCLIB가 다른 이름으로 올라간 기록을 찾았을 때와 지니 가사는 YouTube 가사 글과 내용이 맞는지 확인한다.
            // 지니에는 LRCLIB에서 못 찾았을 때만 묻는다.
            let plainTask = Task { () -> Result<Lyrics?, Error> in
                do {
                    guard let browseId = try await client.lyricsBrowseId(videoId: videoId) else { return .success(nil) }
                    return .success(try await client.lyrics(browseId: browseId))
                } catch {
                    return .failure(error)
                }
            }
            let plainText: @Sendable () async -> String? = {
                guard case let .success(lyrics?) = await plainTask.value else { return nil }
                return lyrics.lines.map(\.text).joined(separator: "\n")
            }
            let (syncedResult, plainResult) = await withTaskCancellationHandler {
                async let synced: Lyrics? = {
                    guard let track else { return nil }
                    if usesLRCLIB, let found = try? await LRCLibClient().syncedLyrics(
                        title: track.title, artist: track.artist, album: track.album,
                        duration: knownDuration, reference: plainText) {
                        return found
                    }
                    guard usesGenie, !Task.isCancelled else { return nil }
                    return try? await GenieLyricsClient().syncedLyrics(title: track.title, artist: track.artist,
                                                                       duration: knownDuration, reference: plainText)
                }()
                return await (synced, plainTask.value)
            } onCancel: {
                plainTask.cancel()
            }

            let state: LyricsState
            if let syncedResult, !syncedResult.lines.isEmpty {
                state = .loaded(syncedResult)
            } else {
                switch plainResult {
                case let .success(lyrics?) where !lyrics.lines.isEmpty: state = .loaded(lyrics)
                case .success: state = .unavailable
                case let .failure(error): state = .failed(error.localizedDescription)
                }
            }
            guard let self, !Task.isCancelled, self.lyricsVideoId == videoId else { return }
            if case .failed = state {} else { self.lyricsCache[videoId] = state }
            withAnimation(.easeOut(duration: 0.3)) { self.lyrics = state }
        }
    }

    /// 가사 설정(LRCLIB·지니 켜고 끄기)이 바뀌었을 때: 받아 둔 가사를 버리고, 보고 있던 가사는 새 설정으로 다시 받는다.
    func reloadLyrics() {
        lyricsTask?.cancel()
        lyricsCache.removeAll()
        lyricsVideoId = nil
        if lyrics != .idle { loadLyricsIfNeeded() }
    }

    func retryLyrics() {
        lyricsVideoId = nil
        loadLyricsIfNeeded()
    }

    private func adopt(videoId: String) async {
        // 같은 곡 상태가 여러 번 와도 한 번만 받는다.
        guard adoptingVideoId != videoId else { return }
        adoptingVideoId = videoId
        defer { adoptingVideoId = nil }
        guard let result = try? await client.next(PlayTarget(videoId: videoId, playlistId: queuePlaylistId)),
              !result.tracks.isEmpty else { return }
        queue = result.tracks
        continuation = result.continuation
        currentIndex = result.selectedIndex ?? result.tracks.firstIndex { $0.videoId == videoId } ?? 0
        playingVideoId = videoId
    }

    /// 라디오 큐가 끝에 가까워지면 다음 묶음을 붙인다.
    private func loadMoreIfNeeded() {
        guard let currentIndex, queue.count - currentIndex < 6, let token = continuation, !isLoadingMore else { return }
        isLoadingMore = true
        let target = PlayTarget(videoId: queue.first?.videoId, playlistId: queuePlaylistId)
        Task {
            defer { isLoadingMore = false }
            guard let more = try? await client.nextContinuation(token, for: target) else { return }
            continuation = more.continuation
            let known = Set(queue.map(\.videoId))
            queue += more.tracks.filter { !known.contains($0.videoId) }
        }
    }

    // MARK: Helpers

    /// "3:41" / "1:02:03" → 초
    static func seconds(from text: String?) -> Double? {
        guard let text else { return nil }
        let parts = text.split(separator: ":").compactMap { Double($0) }
        guard !parts.isEmpty else { return nil }
        return parts.reduce(0) { $0 * 60 + $1 }
    }

    static func clock(_ seconds: Double) -> String {
        guard seconds.isFinite, seconds >= 0 else { return "0:00" }
        let total = Int(seconds.rounded(.down))
        let hours = total / 3600, minutes = (total % 3600) / 60, secs = total % 60
        return hours > 0 ? String(format: "%d:%02d:%02d", hours, minutes, secs) : String(format: "%d:%02d", minutes, secs)
    }

    /// 이 항목이 지금 재생 중인 것인지 (곡이면 videoId, 믹스·재생목록이면 시작한 목록)
    func isCurrent(_ item: MediaItem) -> Bool {
        if let videoId = item.videoId { return current?.videoId == videoId }
        if let play = item.play, let source { return play == source }
        return false
    }
}
