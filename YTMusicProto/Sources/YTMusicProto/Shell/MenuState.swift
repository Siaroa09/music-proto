import Combine
import Foundation
import Observation

/// 메뉴 막대 메뉴(Commands)가 볼 플레이어 상태.
/// Commands 본문은 @Observable 모델의 변화를 따라 다시 그려지지 않아서(측정: 곡이 재생 중인데 "다음 곡"이 계속 꺼져 있었다),
/// 플레이어 값을 여기 @Published로 옮겨 담고 Commands는 @ObservedObject로 본다.
@MainActor
final class MenuState: ObservableObject {
    static let shared = MenuState()

    @Published private(set) var hasTrack = false
    @Published private(set) var isPlaying = false
    @Published private(set) var hasNext = false
    @Published private(set) var repeatMode: RepeatMode = .off
    @Published private(set) var playbackRate: Double = 1
    @Published private(set) var soundEffect: SoundEffect = .none
    @Published private(set) var sleepTimerEnd: Date?
    @Published private(set) var sleepsAtTrackEnd = false

    private weak var player: PlayerModel?

    func follow(_ player: PlayerModel) {
        guard self.player !== player else { return }
        self.player = player
        observe()
    }

    private func observe() {
        guard let player else { return }
        withObservationTracking {
            set(\.hasTrack, player.current != nil)
            set(\.isPlaying, player.isPlaying)
            set(\.hasNext, player.hasNext)
            set(\.repeatMode, player.repeatMode)
            set(\.playbackRate, player.playbackRate)
            set(\.soundEffect, player.soundEffect)
            set(\.sleepTimerEnd, player.sleepTimerEnd)
            set(\.sleepsAtTrackEnd, player.sleepsAtTrackEnd)
        } onChange: {
            Task { @MainActor [weak self] in self?.observe() }
        }
    }

    /// 값이 바뀔 때만 넣는다 (같은 값을 넣어도 메뉴 전체가 다시 그려지므로)
    private func set<T: Equatable>(_ keyPath: ReferenceWritableKeyPath<MenuState, T>, _ value: T) {
        if self[keyPath: keyPath] != value { self[keyPath: keyPath] = value }
    }
}
