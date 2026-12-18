import AppKit
import SwiftUI
import YTMCore

/// 메뉴 막대 미니 플레이어 (MenuBarExtra 창). 지금 곡, 진행 막대, 이전·재생·다음, 볼륨, 잠자기 타이머, 앱·집중 모드 열기.
struct MenuBarPlayerView: View {
    @Environment(PlayerModel.self) private var player

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            if let track = player.current {
                nowPlaying(track)
                progress
                controls
                volume
            } else {
                VStack(alignment: .leading, spacing: 6) {
                    Text("재생 중인 곡이 없어요")
                        .font(.system(size: 13, weight: .semibold))
                    Text("앱에서 곡을 고르면 여기서도 조절할 수 있어요.")
                        .font(.system(size: 12))
                        .foregroundStyle(Theme.textSecondary)
                }
            }
            Divider().overlay(Theme.divider)
            footer
        }
        .padding(16)
        .frame(width: 300)
        .preferredColorScheme(.dark)
        .tint(.white)
    }

    private func nowPlaying(_ track: QueueTrack) -> some View {
        HStack(spacing: 12) {
            RemoteImage(url: resized(player.displayArt.url, to: 240), pointSize: 120)
                .frame(width: 56, height: 56)
                .clipShape(RoundedRectangle(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 3) {
                Text(track.title)
                    .font(.system(size: 13, weight: .semibold))
                    .lineLimit(2)
                Text(track.artist)
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.textSecondary)
                    .lineLimit(1)
            }
            Spacer(minLength: 0)
            Equalizer(isAnimating: player.isPlaying, color: .white.opacity(0.8), barWidth: 2.5, height: 12)
                .opacity(player.isPlaying ? 1 : 0.4)
        }
    }

    private var progress: some View {
        VStack(spacing: 4) {
            GeometryReader { proxy in
                let fraction = player.duration > 0 ? min(max(player.currentTime / player.duration, 0), 1) : 0
                ZStack(alignment: .leading) {
                    Capsule().fill(Theme.fill)
                    Capsule().fill(Color.white.opacity(0.9)).frame(width: proxy.size.width * fraction)
                }
            }
            .frame(height: 4)
            HStack {
                Text(Self.clock(player.currentTime))
                Spacer()
                Text(Self.clock(player.duration))
            }
            .font(.system(size: 10, weight: .medium).monospacedDigit())
            .foregroundStyle(Theme.textTertiary)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("재생 위치")
        .accessibilityValue("\(Self.clock(player.currentTime)) / \(Self.clock(player.duration))")
    }

    private var controls: some View {
        HStack(spacing: 18) {
            Spacer()
            TransportButton(systemImage: "backward.fill", label: "이전 곡") { player.previous() }
            Button { player.togglePlayPause() } label: {
                Image(systemName: player.isPlaying ? "pause.fill" : "play.fill")
                    .font(.system(size: 17, weight: .bold))
                    .foregroundStyle(.black)
                    .offset(x: player.isPlaying ? 0 : 1.5)
                    .frame(width: 40, height: 40)
                    .background(Circle().fill(.white))
            }
            .buttonStyle(PressableStyle(scale: 0.9))
            .accessibilityLabel(player.isPlaying ? "일시정지" : "재생")
            TransportButton(systemImage: "forward.fill", label: "다음 곡") { player.next() }
                .disabled(!player.hasNext)
            Spacer()
        }
    }

    private var volume: some View {
        @Bindable var player = player
        return HStack(spacing: 8) {
            Image(systemName: "speaker.fill")
                .font(.system(size: 10))
                .foregroundStyle(Theme.textTertiary)
            Slider(value: $player.volume, in: 0...1)
                .controlSize(.mini)
            Image(systemName: "speaker.wave.3.fill")
                .font(.system(size: 10))
                .foregroundStyle(Theme.textTertiary)
        }
        .accessibilityLabel("볼륨")
    }

    private var footer: some View {
        HStack(spacing: 8) {
            Menu {
                SleepTimerMenuContent(player: player)
            } label: {
                Label(sleepLabel, systemImage: player.isSleepTimerActive ? "moon.zzz.fill" : "moon.zzz")
                    .font(.system(size: 12, weight: .medium))
            }
            .menuStyle(.borderlessButton)
            .fixedSize()
            Spacer()
            footerButton("arrow.up.left.and.arrow.down.right", "집중 모드") {
                FocusWindowController.shared.show()
            }
            .disabled(player.current == nil)
            footerButton("macwindow", "앱 열기") { IslandController.showMainWindow() }
            footerButton("gearshape", "설정") { AppLinks.openSettings() }
        }
    }

    private var sleepLabel: String {
        if let end = player.sleepTimerEnd {
            return "\(max(Int(ceil(end.timeIntervalSinceNow / 60)), 1))분 뒤 멈춤"
        }
        return player.sleepsAtTrackEnd ? "곡 끝나면 멈춤" : "잠자기 타이머"
    }

    private func footerButton(_ symbol: String, _ label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 13, weight: .medium))
                .frame(width: 28, height: 28)
                .contentShape(Rectangle())
        }
        .buttonStyle(PressableStyle(scale: 0.9))
        .help(label)
        .accessibilityLabel(label)
    }

    static func clock(_ seconds: Double) -> String {
        guard seconds.isFinite, seconds > 0 else { return "0:00" }
        let total = Int(seconds)
        return String(format: "%d:%02d", total / 60, total % 60)
    }
}

/// 잠자기 타이머 메뉴 항목 (제어 메뉴·메뉴 막대 플레이어가 같이 쓴다)
struct SleepTimerMenuContent: View {
    let player: PlayerModel

    var body: some View {
        if let end = player.sleepTimerEnd {
            Text("\(max(Int(ceil(end.timeIntervalSinceNow / 60)), 1))분 뒤에 멈춰요")
            Divider()
        } else if player.sleepsAtTrackEnd {
            Text("지금 곡이 끝나면 멈춰요")
            Divider()
        }
        Button("끄기") { player.cancelSleepTimer() }
            .disabled(!player.isSleepTimerActive)
        ForEach(SleepTimerChoice.minutes, id: \.self) { minutes in
            Button(SleepTimerChoice.title(minutes)) { player.setSleepTimer(minutes: minutes) }
        }
        Button("지금 곡이 끝나면") { player.setSleepAtTrackEnd() }
            .disabled(player.current == nil)
    }
}
