import AppKit
import SwiftUI

/// 설정 › 소리: 10밴드 이퀄라이저(기본 프리셋 + 내 프리셋), 필터(콘서트홀 등), 재생 속도.
/// 값은 UserDefaults에 두고, 바뀔 때마다 플레이어가 웹 플레이어 안의 소리 처리기에 다시 건다.
struct SoundSettings: View {
    @Environment(PlayerModel.self) private var player

    @AppStorage(AudioKeys.eqEnabled) private var eqEnabled = false
    @AppStorage(AudioKeys.eqGains) private var gainsText = ""
    @AppStorage(AudioKeys.eqPreamp) private var preamp = 0.0
    @AppStorage(AudioKeys.eqPreset) private var presetID = "flat"
    @AppStorage(AudioKeys.userPresets) private var userPresetsJSON = "[]"
    @AppStorage(AudioKeys.effect) private var effect = SoundEffect.none.rawValue
    @AppStorage(AudioKeys.effectAmount) private var amount = 1.0
    @AppStorage(AudioKeys.rate) private var rate = 1.0
    @AppStorage(AudioKeys.preservesPitch) private var preservesPitch = true

    @State private var namingPreset = false
    @State private var newPresetName = ""
    @State private var confirmsDelete = false

    private static let customID = "custom"

    private var gains: [Double] { AudioKeys.gains(from: gainsText) }
    private var userPresets: [EQPreset] { AudioKeys.userPresets(from: userPresetsJSON) }
    private var allPresets: [EQPreset] { EQ.builtIns + userPresets }
    private var selectedPreset: EQPreset? { allPresets.first { $0.id == presetID } }
    private var selectedEffect: SoundEffect { SoundEffect(rawValue: effect) ?? .none }

    var body: some View {
        Form {
            Section {
                Toggle("이퀄라이저 켜기", isOn: $eqEnabled)
                Picker("프리셋", selection: presetBinding) {
                    if presetID == Self.customID {
                        Text("직접 조절").tag(Self.customID)
                        Divider()
                    }
                    Section("기본 프리셋") {
                        ForEach(EQ.builtIns) { Text($0.name).tag($0.id) }
                    }
                    if !userPresets.isEmpty {
                        Section("내 프리셋") {
                            ForEach(userPresets) { Text($0.name).tag($0.id) }
                        }
                    }
                }
                EQBandsView(gains: gainsBinding, preamp: preampBinding)
                    .disabled(!eqEnabled)
                    .opacity(eqEnabled ? 1 : 0.45)
                HStack {
                    Button("내 프리셋으로 저장…") {
                        newPresetName = ""
                        namingPreset = true
                    }
                    if selectedPreset?.isUserPreset == true {
                        Button("이 프리셋 삭제…") { confirmsDelete = true }
                    }
                    Spacer()
                    Button("평탄하게") { choosePreset("flat") }
                        .disabled(gains == EQ.flat && preamp == 0)
                }
            } header: {
                Text("이퀄라이저")
            } footer: {
                Text("슬라이더는 −12~+12dB, 0.5dB씩 움직여요. 왼쪽 ‘프리앰프’는 전체 크기예요. 많이 올려서 소리가 깨지면 프리앰프를 낮추세요. 큰 소리가 찢어지지 않게 마지막에 리미터가 걸려 있어요.")
            }

            Section {
                Picker("필터", selection: $effect) {
                    Label(SoundEffect.none.title, systemImage: SoundEffect.none.symbol).tag(SoundEffect.none.rawValue)
                    ForEach(SoundEffect.groups, id: \.title) { group in
                        Section(group.title) {
                            ForEach(group.effects) { item in
                                Label(item.title, systemImage: item.symbol).tag(item.rawValue)
                            }
                        }
                    }
                }
                Slider(value: $amount, in: 0...1) {
                    Text("세기")
                } minimumValueLabel: {
                    Text("약하게")
                } maximumValueLabel: {
                    Text("강하게")
                }
                .disabled(selectedEffect == .none)
            } header: {
                Text("필터")
            } footer: {
                Text(selectedEffect.detail)
            }

            Section {
                Picker("재생 속도", selection: $rate) {
                    ForEach(AudioKeys.rates, id: \.self) { Text(AudioKeys.rateTitle($0)).tag($0) }
                }
                Toggle("음높이 유지", isOn: $preservesPitch)
            } header: {
                Text("재생 속도")
            } footer: {
                Text("음높이 유지를 끄고 빠르게 하면 나이트코어처럼, 느리게 하면 슬로우 버전처럼 들려요. 가사는 노래 위치를 따라가서 속도를 바꿔도 맞아요.")
            }

            Section {
                LabeledContent("소리 처리") {
                    Text(stateText)
                        .foregroundStyle(.secondary)
                }
                if player.audioState == .noSound {
                    Button("개인정보 보호 설정 열기…") {
                        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_AudioCapture")!)
                    }
                }
            } footer: {
                Text("이퀄라이저와 필터는 이 앱의 재생 소리만 macOS 오디오 탭으로 받아 처리해요. 처음 켤 때 macOS가 ‘시스템 오디오 녹음’ 권한을 물어요. 허용하기 전이나 소리가 안 들어올 때는 원래 소리가 그대로 나와요. 둘 다 꺼져 있으면 탭을 만들지 않아요.")
            }
        }
        .formStyle(.grouped)
        // 맥북 화면에도 들어가게 높이를 정하고 나머지는 스크롤 (전부 펼치면 936pt)
        .frame(height: 620)
        .onChange(of: eqEnabled) { _, _ in player.applyAudioSettings() }
        .onChange(of: effect) { _, _ in player.applyAudioSettings() }
        .onChange(of: amount) { _, _ in player.applyAudioSettings() }
        .onChange(of: rate) { _, _ in player.applyAudioSettings() }
        .onChange(of: preservesPitch) { _, _ in player.applyAudioSettings() }
        .alert("내 프리셋 이름", isPresented: $namingPreset) {
            TextField("예: 출근길", text: $newPresetName)
            Button("저장") { saveUserPreset() }
                .disabled(newPresetName.trimmingCharacters(in: .whitespaces).isEmpty)
            Button("취소", role: .cancel) {}
        } message: {
            Text("지금 이퀄라이저 값(프리앰프 포함)을 저장해요.")
        }
        .confirmationDialog("‘\(selectedPreset?.name ?? "")’ 프리셋을 삭제할까요?", isPresented: $confirmsDelete) {
            Button("삭제", role: .destructive) { deleteSelectedPreset() }
        } message: {
            Text("이퀄라이저 값은 지금 그대로 남아요.")
        }
    }

    private var stateText: String {
        switch player.audioState {
        case .off: eqEnabled ? "꺼짐 (평탄이라 바꿀 게 없어요)" : "꺼짐 (원래 소리)"
        case .unsupported: "macOS 14.2 이상에서 돼요"
        case .starting: "준비하는 중… (처음이면 macOS 권한 창이 떠요)"
        case .waitingForSound: "곡을 틀면 켜져요"
        case .running: "켜짐"
        case .noSound: "소리를 받지 못하고 있어요 (권한 확인)"
        case let .failed(message): "오류: \(message)"
        }
    }

    // MARK: Bindings

    private var presetBinding: Binding<String> {
        Binding(get: { presetID }, set: { choosePreset($0) })
    }

    private var gainsBinding: Binding<[Double]> {
        Binding(get: { gains }, set: { newValue in
            gainsText = AudioKeys.text(from: newValue)
            markCustomIfNeeded()
            player.applyAudioSettings()
        })
    }

    private var preampBinding: Binding<Double> {
        Binding(get: { preamp }, set: { newValue in
            preamp = (newValue * 2).rounded() / 2
            markCustomIfNeeded()
            player.applyAudioSettings()
        })
    }

    // MARK: Presets

    private func choosePreset(_ id: String) {
        guard id != Self.customID, let preset = allPresets.first(where: { $0.id == id }) else { return }
        presetID = id
        gainsText = AudioKeys.text(from: preset.gains)
        preamp = preset.preamp
        // 평탄이 아닌 프리셋을 고르면 이퀄라이저를 켠다
        if id != "flat" { eqEnabled = true }
        player.applyAudioSettings()
    }

    /// 슬라이더를 움직여 고른 프리셋과 값이 달라지면 "직접 조절"로
    private func markCustomIfNeeded() {
        if let preset = selectedPreset, preset.gains == gains, preset.preamp == preamp { return }
        if let match = allPresets.first(where: { $0.gains == gains && $0.preamp == preamp }) {
            presetID = match.id
        } else {
            presetID = Self.customID
        }
    }

    private func saveUserPreset() {
        let name = newPresetName.trimmingCharacters(in: .whitespaces)
        guard !name.isEmpty else { return }
        var presets = userPresets
        let preset = EQPreset(id: "user." + UUID().uuidString, name: name, gains: gains, preamp: preamp)
        presets.append(preset)
        userPresetsJSON = AudioKeys.json(from: presets)
        presetID = preset.id
        eqEnabled = true
        player.applyAudioSettings()
    }

    private func deleteSelectedPreset() {
        guard let preset = selectedPreset, preset.isUserPreset else { return }
        userPresetsJSON = AudioKeys.json(from: userPresets.filter { $0.id != preset.id })
        presetID = Self.customID
        markCustomIfNeeded()
    }
}

// MARK: - 밴드 슬라이더

/// 프리앰프 + 10밴드. macOS 기본 세로 슬라이더(NSSlider)를 쓴다.
private struct EQBandsView: View {
    @Binding var gains: [Double]
    @Binding var preamp: Double

    var body: some View {
        HStack(alignment: .top, spacing: 0) {
            column(value: preamp, label: "프리앰프", wide: true) { preamp = $0 }
            Rectangle()
                .fill(.separator)
                .frame(width: 1, height: 150)
                .padding(.horizontal, 6)
            ForEach(0..<10, id: \.self) { index in
                column(value: gains[index], label: EQ.bandLabels[index], wide: false) { newValue in
                    var next = gains
                    next[index] = newValue
                    gains = next
                }
            }
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 4)
    }

    private func column(value: Double, label: String, wide: Bool, set: @escaping (Double) -> Void) -> some View {
        VStack(spacing: 4) {
            Text(value == 0 ? "0" : String(format: "%+g", value))
                .font(.system(size: 10, weight: .medium).monospacedDigit())
                .foregroundStyle(value == 0 ? .secondary : .primary)
                .frame(height: 12)
            VerticalSlider(value: value, range: EQ.range, onChange: set)
                .frame(width: 22, height: 120)
            Text(label)
                .font(.system(size: 10, weight: .medium))
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .fixedSize()
        }
        .frame(width: wide ? 52 : 36)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(wide ? "프리앰프" : "\(label)헤르츠")
        .accessibilityValue(String(format: "%+g 데시벨", value))
        .accessibilityAdjustableAction { direction in
            switch direction {
            case .increment: set(min(value + 0.5, EQ.range.upperBound))
            case .decrement: set(max(value - 0.5, EQ.range.lowerBound))
            @unknown default: break
            }
        }
    }
}

/// 세로 NSSlider (0dB에 눈금 하나). 0.5dB 단위로 반올림한다. 두 번 누르면 0으로.
private struct VerticalSlider: NSViewRepresentable {
    let value: Double
    let range: ClosedRange<Double>
    let onChange: (Double) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(onChange: onChange) }

    func makeNSView(context: Context) -> NSSlider {
        let slider = ZeroResettingSlider(value: value, minValue: range.lowerBound, maxValue: range.upperBound,
                                         target: context.coordinator, action: #selector(Coordinator.changed(_:)))
        slider.isVertical = true
        slider.numberOfTickMarks = 3
        slider.tickMarkPosition = .trailing
        slider.allowsTickMarkValuesOnly = false
        slider.isContinuous = true
        slider.controlSize = .small
        return slider
    }

    func updateNSView(_ slider: NSSlider, context: Context) {
        context.coordinator.onChange = onChange
        if abs(slider.doubleValue - value) > 0.001 { slider.doubleValue = value }
    }

    final class Coordinator: NSObject {
        var onChange: (Double) -> Void
        init(onChange: @escaping (Double) -> Void) { self.onChange = onChange }

        @MainActor @objc func changed(_ sender: NSSlider) {
            let rounded = (sender.doubleValue * 2).rounded() / 2
            onChange(rounded)
        }
    }
}

/// 두 번 누르면 0dB로 되돌리는 슬라이더
private final class ZeroResettingSlider: NSSlider {
    override func mouseDown(with event: NSEvent) {
        if event.clickCount == 2 {
            doubleValue = 0
            sendAction(action, to: target)
            return
        }
        super.mouseDown(with: event)
    }
}
