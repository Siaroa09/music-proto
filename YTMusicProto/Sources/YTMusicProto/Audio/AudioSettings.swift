import Foundation

/// 10밴드 이퀄라이저 프리셋 (dB, 32Hz…16kHz)
struct EQPreset: Codable, Identifiable, Equatable, Hashable {
    var id: String
    var name: String
    var gains: [Double]
    var preamp: Double = 0

    var isUserPreset: Bool { id.hasPrefix("user.") }
}

/// 이퀄라이저: 밴드와 기본 프리셋 (값은 macOS 음악 앱의 프리셋과 비슷하게 잡았다)
enum EQ {
    static let frequencies: [Double] = [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000]
    static let bandLabels = ["32", "64", "125", "250", "500", "1K", "2K", "4K", "8K", "16K"]
    static let range: ClosedRange<Double> = -12...12
    static let flat = Array(repeating: 0.0, count: 10)

    static let builtIns: [EQPreset] = [
        EQPreset(id: "flat", name: "평탄 (그대로)", gains: flat),
        EQPreset(id: "acoustic", name: "어쿠스틱", gains: [5, 4.9, 4, 1, 1.8, 1.8, 3.5, 4.1, 3.6, 2.2]),
        EQPreset(id: "bassBoost", name: "베이스 부스트", gains: [5.5, 4.3, 3.4, 2.4, 1.3, 0, 0, 0, 0, 0]),
        EQPreset(id: "bassReduce", name: "베이스 줄이기", gains: [-5.5, -4.3, -3.4, -2.4, -1.3, 0, 0, 0, 0, 0]),
        EQPreset(id: "classical", name: "클래식", gains: [4.8, 3.8, 3, 2.5, -1.5, -1.5, 0, 2.3, 3.3, 3.8]),
        EQPreset(id: "dance", name: "댄스", gains: [3.6, 6.6, 5, 0, 1.9, 3.7, 5.2, 4.5, 3.6, 0]),
        EQPreset(id: "deep", name: "딥", gains: [5, 3.6, 1.8, 1, 2.9, 2.5, 1.5, -2.2, -3.6, -4.6]),
        EQPreset(id: "electronic", name: "일렉트로닉", gains: [4.3, 3.8, 1.2, 0, -2.2, 2.2, 0.9, 1.3, 4, 4.8]),
        EQPreset(id: "hiphop", name: "힙합", gains: [5, 4.3, 1.5, 3, -1, -1, 1.5, -0.5, 2, 3]),
        EQPreset(id: "jazz", name: "재즈", gains: [4, 3, 1.5, 2.3, -1.5, -1.5, 0, 1.5, 3, 3.8]),
        EQPreset(id: "latin", name: "라틴", gains: [4.5, 3, 0, 0, -1.5, -1.5, -1.5, 0, 3, 4.5]),
        EQPreset(id: "loudness", name: "라우드니스", gains: [6, 4, 0, 0, -2, 0, -1, -5, 5, 1]),
        EQPreset(id: "lounge", name: "라운지", gains: [-3, -1.5, -0.5, 1.5, 4, 2.5, 0, -1.5, 2, 1]),
        EQPreset(id: "piano", name: "피아노", gains: [3, 2, 0, 2.5, 3, 1.5, 3.5, 4.5, 3, 3.5]),
        EQPreset(id: "pop", name: "팝", gains: [-1.5, -1, 0, 2, 4, 4, 2, 0, -1, -1.5]),
        EQPreset(id: "rnb", name: "R&B", gains: [2.6, 6.9, 5.7, 1.3, -2.3, -1.5, 2.3, 2.6, 3, 3.8]),
        EQPreset(id: "rock", name: "록", gains: [5, 4, 3, 1.5, -0.5, -1, 0.5, 2.5, 3.5, 4.5]),
        EQPreset(id: "lateNight", name: "늦은 밤 (작게 들을 때)", gains: [4.5, 4, 2.3, -1, -2.4, -2.4, -1, 2.3, 4.5, 4]),
        EQPreset(id: "smallSpeakers", name: "작은 스피커", gains: [5.5, 4.3, 3.5, 2.5, 1.3, 0, -1.3, -2.3, -3.5, -4.3]),
        EQPreset(id: "vocal", name: "보컬 강조", gains: [-1.5, -3, -3, 1.5, 3.5, 3.5, 3, 1.5, 0, -1.5]),
        EQPreset(id: "trebleBoost", name: "고음 부스트", gains: [0, 0, 0, 0, 0, 1.3, 2.5, 3.4, 4.3, 5.5]),
        EQPreset(id: "trebleReduce", name: "고음 줄이기", gains: [0, 0, 0, 0, 0, -1.3, -2.5, -3.4, -4.3, -5.5]),
    ]
}

/// 소리 필터 (공간·질감 효과). 실제 처리는 웹 플레이어 안의 Web Audio 그래프(AudioFXScript)가 한다.
enum SoundEffect: String, CaseIterable, Identifiable {
    case none
    case concertHall, arena, jazzClub, studio, cathedral
    case radio, telephone, vinyl
    case nextRoom, underwater
    case eightD, karaoke

    var id: String { rawValue }

    var title: String {
        switch self {
        case .none: "없음"
        case .concertHall: "콘서트홀"
        case .arena: "공연장 (아레나)"
        case .jazzClub: "재즈 클럽"
        case .studio: "스튜디오"
        case .cathedral: "성당"
        case .radio: "라디오"
        case .telephone: "전화"
        case .vinyl: "LP 레코드"
        case .nextRoom: "옆방에서"
        case .underwater: "물속"
        case .eightD: "8D 오디오"
        case .karaoke: "노래방 (목소리 줄이기)"
        }
    }

    var symbol: String {
        switch self {
        case .none: "circle.slash"
        case .concertHall: "building.columns"
        case .arena: "music.mic"
        case .jazzClub: "music.note.house"
        case .studio: "waveform"
        case .cathedral: "bell"
        case .radio: "radio"
        case .telephone: "phone"
        case .vinyl: "opticaldisc"
        case .nextRoom: "door.left.hand.closed"
        case .underwater: "drop"
        case .eightD: "headphones"
        case .karaoke: "music.microphone"
        }
    }

    var detail: String {
        switch self {
        case .none: "원래 소리 그대로예요."
        case .concertHall: "넓은 홀의 잔향을 더해요. 소리가 무대에서 퍼져 나오는 느낌이에요."
        case .arena: "큰 공연장처럼 길고 먼 잔향을 더해요."
        case .jazzClub: "작은 클럽의 짧고 따뜻한 잔향이에요."
        case .studio: "아주 짧은 방 울림만 살짝 더해요."
        case .cathedral: "높은 천장의 아주 긴 잔향이에요."
        case .radio: "AM 라디오처럼 가운데 대역만 남기고 살짝 거칠게 만들어요. 모노예요."
        case .telephone: "전화기 너머로 듣는 소리예요. 모노예요."
        case .vinyl: "고음을 살짝 깎고 LP 잡음을 아주 작게 섞어요."
        case .nextRoom: "벽 너머 옆방에서 틀어 둔 것처럼 먹먹하게 들려요."
        case .underwater: "물속에서 듣는 것처럼 아주 먹먹해요."
        case .eightD: "소리가 머리 둘레를 천천히 돌아요. 헤드폰으로 들으세요."
        case .karaoke: "가운데 있는 목소리를 줄여요. 곡에 따라 잘 안 빠지기도 해요."
        }
    }

    /// 메뉴에서 묶어 보여 줄 무리
    static let groups: [(title: String, effects: [SoundEffect])] = [
        ("공간", [.concertHall, .arena, .jazzClub, .studio, .cathedral]),
        ("질감", [.radio, .telephone, .vinyl]),
        ("분위기", [.nextRoom, .underwater, .eightD, .karaoke]),
    ]
}

/// 소리 설정 키 (설정 창은 @AppStorage로, 플레이어는 `AudioConfig.current`로 읽는다)
enum AudioKeys {
    static let eqEnabled = "eqEnabled"
    static let eqGains = "eqGains"
    static let eqPreamp = "eqPreamp"
    static let eqPreset = "eqPreset"
    static let userPresets = "eqUserPresets"
    static let effect = "soundEffect"
    static let effectAmount = "soundEffectAmount"
    static let rate = "playbackRate"
    static let preservesPitch = "preservesPitch"

    static let rates: [Double] = [0.5, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 2]

    static func rateTitle(_ rate: Double) -> String {
        rate == 1 ? "보통 (1×)" : String(format: "%g×", rate)
    }

    /// "0,1.5,-2,…" ↔ [Double] (10개가 아니면 평탄)
    static func gains(from text: String) -> [Double] {
        let values = text.split(separator: ",").compactMap { Double($0.trimmingCharacters(in: .whitespaces)) }
        return values.count == 10 ? values.map { min(max($0, EQ.range.lowerBound), EQ.range.upperBound) } : EQ.flat
    }

    static func text(from gains: [Double]) -> String {
        gains.map { String(format: "%g", ($0 * 2).rounded() / 2) }.joined(separator: ",")
    }

    static func userPresets(from json: String) -> [EQPreset] {
        (try? JSONDecoder().decode([EQPreset].self, from: Data(json.utf8))) ?? []
    }

    static func json(from presets: [EQPreset]) -> String {
        (try? String(decoding: JSONEncoder().encode(presets), as: UTF8.self)) ?? "[]"
    }
}

/// 웹 플레이어에 넘기는 소리 설정 한 벌
struct AudioConfig: Encodable, Equatable {
    var eqEnabled: Bool
    var preamp: Double
    var gains: [Double]
    var effect: String
    var amount: Double
    var rate: Double
    var preservesPitch: Bool

    static var current: AudioConfig {
        let defaults = UserDefaults.standard
        return AudioConfig(
            eqEnabled: defaults.bool(forKey: AudioKeys.eqEnabled),
            preamp: defaults.double(forKey: AudioKeys.eqPreamp),
            gains: AudioKeys.gains(from: defaults.string(forKey: AudioKeys.eqGains) ?? ""),
            effect: SoundEffect(rawValue: defaults.string(forKey: AudioKeys.effect) ?? "")?.rawValue ?? SoundEffect.none.rawValue,
            amount: defaults.object(forKey: AudioKeys.effectAmount) as? Double ?? 1,
            rate: defaults.object(forKey: AudioKeys.rate) as? Double ?? 1,
            preservesPitch: defaults.object(forKey: AudioKeys.preservesPitch) as? Bool ?? true
        )
    }

    var json: String {
        (try? String(decoding: JSONEncoder().encode(self), as: UTF8.self)) ?? "{}"
    }
}
