import AVFoundation
import AudioToolbox

/// EQ·필터 처리 사슬 (AVAudioEngine 수동 렌더링).
///
/// 입력(스테레오) → 샘플 단위 처리(모노·노래방·8D 회전·LP 잡음) → 10밴드 EQ(+ 프리앰프)
/// → 디스토션 → 음색(하이패스·로우패스) → 잔향 → 피크 리미터 → 출력
/// (음색 필터는 디스토션 뒤: 디스토션이 만든 저음·고음까지 깎아야 전화·라디오처럼 들린다)
///
/// - 실시간: 프로세스 탭의 IOProc 안에서 `render`를 부른다 (`NativeAudioFX`).
/// - 오프라인: 시험 신호를 넣어 프리셋·필터가 실제로 소리를 바꾸는지 잰다.
/// 렌더 스레드와 메인 스레드가 같이 보는 값은 32비트 숫자뿐이라 잠금 없이 쓴다.
final class AudioFXChain: @unchecked Sendable {
    let format: AVAudioFormat
    let engine = AVAudioEngine()

    /// 렌더 직전에 채워 주는 입력: (비인터리브 2채널 버퍼, 프레임 수)
    var inputProvider: ((UnsafeMutableAudioBufferListPointer, Int) -> Void)?

    private let eq = AVAudioUnitEQ(numberOfBands: 10)
    private let tone = AVAudioUnitEQ(numberOfBands: 2)
    private let distortion = AVAudioUnitDistortion()
    private let reverb = AVAudioUnitReverb()
    private let limiter: AVAudioUnitEffect
    private var source: AVAudioSourceNode!
    private var renderBlock: AVAudioEngineManualRenderingBlock!

    // 렌더 스레드가 읽는 값
    private var mode: Int32 = 0              // 0 그대로, 1 모노, 2 노래방
    private var panDepth: Float = 0
    private var panRate: Float = 0.11
    private var crackle: Float = 0
    // 렌더 스레드 상태
    private var panPhase: Float = 0
    private var bassState: Float = 0
    private var noiseSeed: UInt32 = 0x9E37_79B9
    // 마지막으로 불러온 공장 프리셋 (같은 걸 다시 부르면 잔향이 초기화돼 소리가 튄다: 세기 슬라이더를 끌 때 등)
    private var loadedReverb: AVAudioUnitReverbPreset?
    private var loadedDistortion: AVAudioUnitDistortionPreset?

    private static let shelfLow = 0, shelfHigh = 9

    init(sampleRate: Double, manualMode: AVAudioEngineManualRenderingMode, maximumFrameCount: AVAudioFrameCount = 4096) throws {
        guard let format = AVAudioFormat(standardFormatWithSampleRate: sampleRate, channels: 2) else {
            throw NSError(domain: "AudioFXChain", code: 1)
        }
        self.format = format
        let limiterDescription = AudioComponentDescription(componentType: kAudioUnitType_Effect,
                                                           componentSubType: kAudioUnitSubType_PeakLimiter,
                                                           componentManufacturer: kAudioUnitManufacturer_Apple,
                                                           componentFlags: 0, componentFlagsMask: 0)
        limiter = AVAudioUnitEffect(audioComponentDescription: limiterDescription)

        source = AVAudioSourceNode(format: format) { [unowned self] isSilence, _, frameCount, bufferList in
            self.fill(frameCount: Int(frameCount), bufferList: bufferList, isSilence: isSilence)
        }

        for (index, band) in eq.bands.enumerated() {
            switch index {
            case Self.shelfLow:
                band.filterType = .lowShelf
                band.frequency = Float(EQ.frequencies[index])
            case Self.shelfHigh:
                band.filterType = .highShelf
                band.frequency = Float(EQ.frequencies[index])
            default:
                band.filterType = .parametric
                band.frequency = Float(EQ.frequencies[index])
                band.bandwidth = 1.0
            }
            band.gain = 0
            band.bypass = true
        }
        tone.bands[0].filterType = .highPass
        tone.bands[0].frequency = 20
        tone.bands[0].bypass = true
        tone.bands[1].filterType = .lowPass
        tone.bands[1].frequency = 20000
        tone.bands[1].bypass = true
        distortion.bypass = true
        reverb.bypass = true

        try engine.enableManualRenderingMode(manualMode, format: format, maximumFrameCount: maximumFrameCount)
        for node in [source!, eq, distortion, tone, reverb, limiter] as [AVAudioNode] { engine.attach(node) }
        engine.connect(source, to: eq, format: format)
        engine.connect(eq, to: distortion, format: format)
        engine.connect(distortion, to: tone, format: format)
        engine.connect(tone, to: reverb, format: format)
        engine.connect(reverb, to: limiter, format: format)
        engine.connect(limiter, to: engine.mainMixerNode, format: format)
        engine.prepare()
        try engine.start()
        renderBlock = engine.manualRenderingBlock
    }

    // MARK: 설정

    func apply(_ config: AudioConfig) {
        let spec = EffectSpec.of(SoundEffect(rawValue: config.effect) ?? .none)
        let amount = Float(min(max(config.amount, 0), 1))

        // EQ (프리앰프는 전체 이득, 필터의 레벨 보정도 여기에 더한다)
        for index in 0..<10 {
            let band = eq.bands[index]
            band.gain = config.eqEnabled ? Float(config.gains[index]) : 0
            band.bypass = !config.eqEnabled || abs(band.gain) < 0.01
        }
        eq.globalGain = (config.eqEnabled ? Float(config.preamp) : 0) + spec.gainDB * amount

        // 음색: 하이패스·로우패스 (세기에 따라 원래 값에서 로그로 옮긴다)
        let highPass = tone.bands[0], lowPass = tone.bands[1]
        if let hp = spec.highPass {
            highPass.frequency = Self.logLerp(20, hp, amount)
            highPass.bypass = false
        } else { highPass.bypass = true }
        if let lp = spec.lowPass {
            lowPass.frequency = Self.logLerp(20000, lp, amount)
            lowPass.bypass = false
        } else { lowPass.bypass = true }

        if let preset = spec.distortion {
            if loadedDistortion != preset {
                distortion.loadFactoryPreset(preset)
                loadedDistortion = preset
            }
            distortion.wetDryMix = spec.drive * amount
            distortion.bypass = false
        } else { distortion.bypass = true }

        if let preset = spec.reverb {
            if loadedReverb != preset {
                reverb.loadFactoryPreset(preset)
                loadedReverb = preset
            }
            reverb.wetDryMix = spec.wet * amount
            reverb.bypass = false
        } else { reverb.bypass = true }

        mode = spec.mode
        panRate = spec.panRate
        panDepth = spec.panDepth * amount
        crackle = spec.crackle * amount
    }

    private static func logLerp(_ from: Float, _ to: Float, _ t: Float) -> Float {
        exp(log(from) + (log(to) - log(from)) * t)
    }

    // MARK: 렌더

    /// `frames`만큼 처리해 비인터리브 2채널 `output`에 쓴다 (manualRenderingBlock).
    func render(frames: Int, into output: UnsafeMutablePointer<AudioBufferList>) -> AVAudioEngineManualRenderingStatus {
        var error: OSStatus = noErr
        return renderBlock(AVAudioFrameCount(frames), output, &error)
    }

    private func fill(frameCount: Int, bufferList: UnsafeMutablePointer<AudioBufferList>,
                      isSilence: UnsafeMutablePointer<ObjCBool>) -> OSStatus {
        let buffers = UnsafeMutableAudioBufferListPointer(bufferList)
        guard buffers.count >= 2,
              let left = buffers[0].mData?.assumingMemoryBound(to: Float.self),
              let right = buffers[1].mData?.assumingMemoryBound(to: Float.self) else { return noErr }
        if let inputProvider {
            inputProvider(buffers, frameCount)
        } else {
            for i in 0..<frameCount { left[i] = 0; right[i] = 0 }
            isSilence.pointee = true
            return noErr
        }

        let sampleRate = Float(format.sampleRate)
        switch mode {
        case 1: // 모노
            for i in 0..<frameCount {
                let m = (left[i] + right[i]) * 0.5
                left[i] = m; right[i] = m
            }
        case 2: // 노래방: 가운데(목소리)를 빼고, 140Hz 아래 저음은 남긴다
            let a = 1 - exp(-2 * Float.pi * 140 / sampleRate)
            for i in 0..<frameCount {
                let mid = (left[i] + right[i]) * 0.5
                bassState += a * (mid - bassState)
                let side = (left[i] - right[i]) * 0.5
                left[i] = side + bassState
                right[i] = -side + bassState
            }
        default:
            break
        }

        if panDepth > 0.001 { // 8D: 좌우로 천천히 도는 균형 패닝
            let step = 2 * Float.pi * panRate / sampleRate
            for i in 0..<frameCount {
                panPhase += step
                if panPhase > 2 * Float.pi { panPhase -= 2 * Float.pi }
                let p = sin(panPhase) * panDepth                 // -1 … 1
                let angle = (p + 1) * Float.pi / 4
                left[i] *= cos(angle) * Float(2).squareRoot()
                right[i] *= sin(angle) * Float(2).squareRoot()
            }
        }

        if crackle > 0.0001 { // LP 잡음: 아주 작은 히스 + 드문 딸깍
            for i in 0..<frameCount {
                let hiss = (nextRandom() * 2 - 1) * 0.003 * crackle * 10
                let click: Float = nextRandom() < 0.00025 ? (nextRandom() * 2 - 1) * 0.5 * crackle * 10 : 0
                left[i] += hiss + click
                right[i] += hiss + click * 0.8
            }
        }
        return noErr
    }

    private func nextRandom() -> Float {
        noiseSeed ^= noiseSeed << 13
        noiseSeed ^= noiseSeed >> 17
        noiseSeed ^= noiseSeed << 5
        return Float(noiseSeed) / Float(UInt32.max)
    }
}

/// 필터 하나의 처리 값
struct EffectSpec {
    var highPass: Float?
    var lowPass: Float?
    var reverb: AVAudioUnitReverbPreset?
    var wet: Float = 0              // 잔향 wet/dry (%)
    var distortion: AVAudioUnitDistortionPreset?
    var drive: Float = 0            // 디스토션 wet/dry (%)
    var mode: Int32 = 0             // 0 그대로, 1 모노, 2 노래방
    var panRate: Float = 0.11
    var panDepth: Float = 0
    var crackle: Float = 0
    var gainDB: Float = 0

    static func of(_ effect: SoundEffect) -> EffectSpec {
        switch effect {
        case .none: EffectSpec()
        case .concertHall: EffectSpec(reverb: .largeHall, wet: 30)
        case .arena: EffectSpec(highPass: 50, reverb: .largeHall2, wet: 40)
        case .jazzClub: EffectSpec(reverb: .mediumRoom, wet: 25)
        case .studio: EffectSpec(reverb: .smallRoom, wet: 15)
        case .cathedral: EffectSpec(reverb: .cathedral, wet: 45)
        case .radio: EffectSpec(highPass: 320, lowPass: 3600, distortion: .multiDecimated2, drive: 12, mode: 1, gainDB: 2)
        case .telephone: EffectSpec(highPass: 450, lowPass: 3000, distortion: .multiDecimated4, drive: 25, mode: 1, gainDB: 3)
        case .vinyl: EffectSpec(highPass: 35, lowPass: 9000, distortion: .multiDecimated1, drive: 5, crackle: 0.02)
        case .nextRoom: EffectSpec(lowPass: 650, reverb: .mediumRoom, wet: 20, gainDB: -2)
        case .underwater: EffectSpec(lowPass: 380, reverb: .mediumChamber, wet: 40)
        case .eightD: EffectSpec(reverb: .mediumHall, wet: 18, panRate: 0.11, panDepth: 0.95)
        case .karaoke: EffectSpec(mode: 2)
        }
    }
}
