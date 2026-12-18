import AVFoundation
import AudioToolbox
import CoreAudio
import Foundation
import os

/// EQ·필터를 실제 소리에 거는 곳: Core Audio 프로세스 탭 (macOS 14.2+).
///
/// 소리는 숨은 웹뷰의 YouTube 플레이어가 WebKit GPU 프로세스에서 낸다. 그 프로세스(이 앱이 책임 프로세스인 것만)를
/// 탭으로 잡아 집합 장치(탭 + 지금 출력 장치)를 만들고, IOProc에서 탭 소리를 `AudioFXChain`으로 처리해 출력에 쓴다.
///
/// 안전 장치
/// - EQ도 필터도 쓰지 않으면 탭을 만들지 않는다 (원래 경로 그대로, 권한도 묻지 않는다).
/// - 탭은 처음에 음소거하지 않고, 처리한 소리는 0으로 내보낸다. 탭에 실제 소리가 들어오는 걸 본 뒤에야
///   원래 소리를 끄고(탭 음소거) 처리한 소리를 낸다. 권한이 없거나 소리가 안 들어오면 원래 소리가 그대로 들린다.
/// - 어느 단계든 실패하면 만든 것을 모두 지운다.
/// - 출력 장치가 바뀌거나 GPU 프로세스가 바뀌면 다시 만든다.
/// - 탭을 만들고 지우는 일은 전용 큐에서 한다. 처음 켤 때 macOS가 "시스템 오디오 녹음" 권한을 묻는데
///   (Info.plist의 NSAudioCaptureUsageDescription), AudioDeviceStart는 그 창에 답할 때까지 돌아오지 않는다.
///   메인 스레드에서 부르면 그동안 앱 화면이 통째로 멈춘다.
@MainActor
final class NativeAudioFX {
    enum State: Equatable {
        case off                 // EQ·필터 안 씀
        case unsupported         // macOS 14.2 미만
        case starting            // 탭을 만드는 중 (처음이면 macOS 권한 창에 답할 때까지 여기 머문다)
        case waitingForSound     // 탭은 만들었고, 소리가 들어오길 기다리는 중 (곡이 멈춰 있음)
        case running             // 처리한 소리가 나가는 중
        case noSound             // 재생 중인데 탭에 소리가 안 들어온다 (권한이 없을 가능성)
        case failed(String)
    }

    private(set) var state: State = .off { didSet { if state != oldValue { onStateChange?(state) } } }
    var onStateChange: ((State) -> Void)?
    /// 지금 재생 중인지 (소리가 안 들어오는 게 멈춰서인지, 권한 때문인지 가리려고)
    var isPlaybackActive: () -> Bool = { false }

    private var session: AnyObject?
    private var config: AudioConfig?
    private var watchTimer: Timer?
    private var waitingSince: Date?
    private var listenerInstalled = false
    private var retryTimer: Timer?
    /// 탭을 만들고 지우는 곳 (순서대로: 지우기가 다음 만들기보다 먼저 끝난다)
    private let tapQueue = DispatchQueue(label: "dev.local.YTMusicProto.audio-tap", qos: .userInitiated)
    /// 시작할 때마다, 멈출 때마다 올린다. 만드는 사이 꺼지거나 다시 시작되면 늦게 도착한 탭은 버린다.
    private var generation = 0
    private var isStarting = false
    private var meter: LevelMeterLog?

    func apply(_ config: AudioConfig) {
        self.config = config
        let needed = config.effect != SoundEffect.none.rawValue
            || (config.eqEnabled && (abs(config.preamp) > 0.01 || config.gains.contains { abs($0) > 0.01 }))
        guard needed else {
            stop()
            state = .off
            return
        }
        guard #available(macOS 14.2, *) else {
            state = .unsupported
            return
        }
        if let session = session as? TapSession {
            session.chain.apply(config)
            return
        }
        // 만드는 중이면 기다린다: 도착하면 그때의 최신 설정을 건다
        guard !isStarting else { return }
        start()
    }

    // MARK: Lifecycle

    @available(macOS 14.2, *)
    private func start() {
        guard let config else { return }
        // 곡을 틀기 전에는 WebKit이 아직 소리 프로세스를 만들지 않았을 수 있다: 1초마다 다시 찾는다
        guard !TapSession.ourAudioProcesses().isEmpty else {
            state = .waitingForSound
            retryTimer?.invalidate()
            retryTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
                MainActor.assumeIsolated { self?.retryStart() }
            }
            return
        }
        retryTimer?.invalidate()
        retryTimer = nil
        generation += 1
        let ticket = generation
        isStarting = true
        state = .starting
        tapQueue.async { [weak self] in
            let result = Result { try TapSession(config: config) }
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    guard let self else {
                        if case let .success(orphan) = result { orphan.tearDown() }
                        return
                    }
                    self.finishStart(result, ticket: ticket)
                }
            }
        }
    }

    @available(macOS 14.2, *)
    private func finishStart(_ result: Result<TapSession, any Error>, ticket: Int) {
        guard ticket == generation else {
            // 만드는 사이 꺼졌거나 다시 시작됐다
            if case let .success(stale) = result { discard(stale) }
            return
        }
        isStarting = false
        switch result {
        case let .success(session):
            if let config { session.chain.apply(config) }      // 만드는 사이 바뀐 설정
            self.session = session
            waitingSince = .now
            state = .waitingForSound
            installDeviceListener()
            meter = LevelMeterLog.startIfRequested(previous: meter)
            meter?.note("탭을 만듦 (\(session.bufferDescription))")
            watchTimer?.invalidate()
            watchTimer = Timer.scheduledTimer(withTimeInterval: 0.25, repeats: true) { [weak self] _ in
                MainActor.assumeIsolated { self?.watch() }
            }
        case let .failure(error):
            state = .failed(error.localizedDescription)
        }
    }

    @available(macOS 14.2, *)
    private func retryStart() {
        guard session == nil, !isStarting, config != nil else {
            retryTimer?.invalidate()
            retryTimer = nil
            return
        }
        guard !TapSession.ourAudioProcesses().isEmpty else { return }
        retryTimer?.invalidate()
        retryTimer = nil
        start()
    }

    private func stop() {
        watchTimer?.invalidate()
        watchTimer = nil
        retryTimer?.invalidate()
        retryTimer = nil
        generation += 1
        isStarting = false
        if #available(macOS 14.2, *), let session = session as? TapSession { discard(session) }
        session = nil
        waitingSince = nil
    }

    /// 지우는 것도 큐에서 (장치를 멈추는 동안 메인 스레드를 잡지 않게)
    @available(macOS 14.2, *)
    private func discard(_ session: TapSession) {
        tapQueue.async { session.tearDown() }
    }

    /// 0.25초마다: 소리가 들어오면 원래 소리를 끄고 처리한 소리를 낸다. GPU 프로세스가 바뀌면 다시 만든다.
    private func watch() {
        guard #available(macOS 14.2, *), let session = session as? TapSession else { return }
        if session.isStale() {
            meter?.note("소리 프로세스가 바뀌어 탭을 다시 만듦")
            stop()
            start()
            return
        }
        meter?.record(session.takeLevels(), state: state, config: config)
        switch state {
        case .waitingForSound, .noSound:
            if session.hasSeenSound {
                if session.engage() {
                    state = .running
                } else {
                    stop()
                    state = .failed("원래 소리를 끄지 못했어요")
                }
            } else if isPlaybackActive(), let since = waitingSince, Date.now.timeIntervalSince(since) > 6 {
                state = .noSound
            } else if !isPlaybackActive() {
                waitingSince = .now
                if state == .noSound { state = .waitingForSound }
            }
        default:
            break
        }
    }

    private func installDeviceListener() {
        guard !listenerInstalled else { return }
        listenerInstalled = true
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &address, .main) { [weak self] _, _ in
            MainActor.assumeIsolated {
                guard let self, self.session != nil else { return }
                self.meter?.note("출력 장치가 바뀌어 탭을 다시 만듦")
                // 출력 장치가 바뀌면 집합 장치를 새 장치로 다시 만든다
                self.stop()
                if let config = self.config { self.apply(config) }
            }
        }
    }
}

// MARK: - 탭 한 벌

@available(macOS 14.2, *)
final class TapSession: @unchecked Sendable {
    let chain: AudioFXChain
    private var tapID = AudioObjectID(kAudioObjectUnknown)
    private var aggregateID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    private let tapDescription: CATapDescription
    private let processObjects: [AudioObjectID]
    private let io: IOState

    var hasSeenSound: Bool { io.sawSound.withLock { $0 } }

    /// 시험용: 지난번 이후 모인 대역별 세기를 가져가고 비운다 (YTM_FX_METER가 없으면 늘 비어 있다)
    func takeLevels() -> BandLevels {
        var taken = io.levels.withLock { levels in
            defer { levels = BandLevels() }
            return levels
        }
        taken.io.overloads = io.overloads.withLock { count in
            defer { count = 0 }
            return count
        }
        return taken
    }

    /// 시험용: 집합 장치의 IO 버퍼 크기(프레임)와 샘플레이트
    var bufferDescription: String {
        let frames: UInt32? = Self.scalarProperty(aggregateID, kAudioDevicePropertyBufferFrameSize)
        let rate = chain.format.sampleRate
        return "버퍼 \(frames.map(String.init) ?? "?")프레임 @ \(Int(rate))Hz"
    }

    /// 시험용: Core Audio가 이 장치의 IO 주기를 제때 못 끝냈다고 알릴 때마다 센다
    private static func watchOverloads(_ device: AudioObjectID, io: IOState) {
        var address = AudioObjectPropertyAddress(mSelector: kAudioDeviceProcessorOverload,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        AudioObjectAddPropertyListenerBlock(device, &address, DispatchQueue.global(qos: .utility)) { _, _ in
            io.overloads.withLock { $0 += 1 }
        }
    }

    init(config: AudioConfig) throws {
        let processes = Self.ourAudioProcesses()
        guard !processes.isEmpty else { throw TapError("소리를 내는 WebKit 프로세스를 찾지 못했어요") }

        let description = CATapDescription(stereoMixdownOfProcesses: processes)
        description.uuid = UUID()
        description.name = "Music Proto EQ"
        description.isPrivate = true
        description.muteBehavior = .unmuted          // 소리가 들어오는 걸 보기 전까지는 원래 소리를 그대로 둔다

        var tap = AudioObjectID(kAudioObjectUnknown)
        try check(AudioHardwareCreateProcessTap(description, &tap), "탭을 만들지 못했어요")

        let io = IOState()
        var device = AudioObjectID(kAudioObjectUnknown)
        var proc: AudioDeviceIOProcID?
        let chain: AudioFXChain
        do {
            let outputDevice = try Self.defaultOutputDevice()
            let outputUID = try Self.stringProperty(outputDevice, kAudioDevicePropertyDeviceUID)
            let aggregate: [String: Any] = [
                kAudioAggregateDeviceNameKey: "Music Proto EQ",
                kAudioAggregateDeviceUIDKey: UUID().uuidString,
                kAudioAggregateDeviceMainSubDeviceKey: outputUID,
                kAudioAggregateDeviceIsPrivateKey: true,
                kAudioAggregateDeviceIsStackedKey: false,
                kAudioAggregateDeviceTapAutoStartKey: true,
                kAudioAggregateDeviceSubDeviceListKey: [[kAudioSubDeviceUIDKey: outputUID]],
                kAudioAggregateDeviceTapListKey: [[kAudioSubTapDriftCompensationKey: true,
                                                   kAudioSubTapUIDKey: description.uuid.uuidString]],
            ]
            try check(AudioHardwareCreateAggregateDevice(aggregate as CFDictionary, &device), "집합 장치를 만들지 못했어요")

            let sampleRate = try Self.nominalSampleRate(device)
            chain = try AudioFXChain(sampleRate: sampleRate, manualMode: .realtime, maximumFrameCount: 4096)
            chain.apply(config)
            // 입력이 탭 하나뿐인지: 출력 장치에 마이크 입력이 있으면 집합 장치 입력에 섞여 들어올 수 있다.
            // 버퍼 순서를 믿고 골라 읽지 않고, 탭과 모양이 다르면 아예 시작하지 않는다.
            guard let tapFormat: AudioStreamBasicDescription = Self.scalarProperty(tap, kAudioTapPropertyFormat) else {
                throw TapError("탭 형식을 읽지 못했어요")
            }
            let inputChannels = Self.channelCount(device, scope: kAudioObjectPropertyScopeInput)
            guard inputChannels == Int(tapFormat.mChannelsPerFrame) else {
                throw TapError("출력 장치에 입력(마이크 등)이 있어서 소리를 가려 받을 수 없어요. 다른 출력 장치로 바꿔 보세요")
            }
            let inputFormat = try Self.streamFormat(device, scope: kAudioObjectPropertyScopeInput)
            let outputFormat = try Self.streamFormat(device, scope: kAudioObjectPropertyScopeOutput)
            guard inputFormat.mFormatID == kAudioFormatLinearPCM, inputFormat.mFormatFlags & kAudioFormatFlagIsFloat != 0,
                  outputFormat.mFormatID == kAudioFormatLinearPCM, outputFormat.mFormatFlags & kAudioFormatFlagIsFloat != 0 else {
                throw TapError("지원하지 않는 소리 형식이에요")
            }
            io.prepare(chain: chain)
            try check(AudioDeviceCreateIOProcIDWithBlock(&proc, device, nil) { _, input, _, output, outputTime in
                io.process(input: input, output: output, outputTime: outputTime)
            }, "소리 처리를 시작하지 못했어요")
            if io.metering { Self.watchOverloads(device, io: io) }
            try check(AudioDeviceStart(device, proc), "소리 처리를 시작하지 못했어요")
        } catch {
            Self.destroy(tap: tap, aggregate: device, proc: proc)
            throw error
        }
        self.chain = chain
        self.tapID = tap
        self.aggregateID = device
        self.procID = proc
        self.tapDescription = description
        self.processObjects = processes
        self.io = io
    }

    static func destroy(tap: AudioObjectID, aggregate: AudioObjectID, proc: AudioDeviceIOProcID?) {
        if aggregate != kAudioObjectUnknown {
            if let proc {
                AudioDeviceStop(aggregate, proc)
                AudioDeviceDestroyIOProcID(aggregate, proc)
            }
            AudioHardwareDestroyAggregateDevice(aggregate)
        }
        if tap != kAudioObjectUnknown { AudioHardwareDestroyProcessTap(tap) }
    }

    /// 소리가 들어오는 걸 확인한 뒤: 원래 소리를 끄고(탭 음소거) 처리한 소리를 낸다.
    func engage() -> Bool {
        guard setMuted(true) else { return false }
        io.gate.withLock { $0 = 1 }
        return true
    }

    private func setMuted(_ muted: Bool) -> Bool {
        tapDescription.muteBehavior = muted ? .muted : .unmuted
        var address = AudioObjectPropertyAddress(mSelector: kAudioTapPropertyDescription,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        var object: CATapDescription = tapDescription
        let status = withUnsafeMutablePointer(to: &object) { pointer in
            AudioObjectSetPropertyData(tapID, &address, 0, nil, UInt32(MemoryLayout<CATapDescription>.size), pointer)
        }
        return status == noErr
    }

    /// 탭으로 잡은 프로세스가 사라졌거나 바뀌었는지
    func isStale() -> Bool {
        Set(Self.ourAudioProcesses()) != Set(processObjects)
    }

    /// 지운다. 처리한 소리를 내던 중이면 먼저 원래 소리를 되살리고 처리한 소리를 짧게 줄인 뒤 지운다.
    /// (예전엔 처리한 소리를 바로 0으로 하고 장치를 지운 뒤에야 탭이 사라져 원래 소리가 돌아왔다.
    /// 그 사이 수백 ms 동안 소리가 비었다: EQ를 끄거나 평탄으로 돌릴 때 "뚝" 끊김.)
    /// 전용 큐에서 부른다 (잠깐 기다린다).
    func tearDown() {
        let engaged = io.gate.withLock { gate in
            defer { gate = 0 }
            return gate > 0
        }
        if engaged, tapID != kAudioObjectUnknown, setMuted(false) {
            usleep(40_000)          // 줄이는 동안(버퍼 한두 개) 기다렸다가 장치를 멈춘다
        }
        Self.destroy(tap: tapID, aggregate: aggregateID, proc: procID)
        aggregateID = AudioObjectID(kAudioObjectUnknown)
        tapID = AudioObjectID(kAudioObjectUnknown)
        procID = nil
    }

    deinit { tearDown() }

    // MARK: Core Audio helpers

    /// 이 앱이 책임 프로세스인 오디오 프로세스 (WebKit GPU 등). 이 앱 자신은 뺀다(처리한 소리를 다시 잡지 않게).
    static func ourAudioProcesses() -> [AudioObjectID] {
        let me = getpid()
        guard let responsible = responsiblePID else { return [] }
        let objects: [AudioObjectID] = arrayProperty(AudioObjectID(kAudioObjectSystemObject), kAudioHardwarePropertyProcessObjectList)
        return objects.filter { object in
            guard let pid: pid_t = scalarProperty(object, kAudioProcessPropertyPID), pid != me else { return false }
            return responsible(pid) == me
        }
    }

    private typealias ResponsibleFn = @convention(c) (pid_t) -> pid_t
    private static let responsiblePID: ResponsibleFn? = {
        guard let symbol = dlsym(dlopen(nil, RTLD_NOW), "responsibility_get_pid_responsible_for_pid") else { return nil }
        return unsafeBitCast(symbol, to: ResponsibleFn.self)
    }()

    static func defaultOutputDevice() throws -> AudioObjectID {
        guard let device: AudioObjectID = scalarProperty(AudioObjectID(kAudioObjectSystemObject), kAudioHardwarePropertyDefaultOutputDevice),
              device != kAudioObjectUnknown else { throw TapError("출력 장치를 찾지 못했어요") }
        return device
    }

    static func nominalSampleRate(_ device: AudioObjectID) throws -> Double {
        guard let rate: Float64 = scalarProperty(device, kAudioDevicePropertyNominalSampleRate), rate > 0 else {
            throw TapError("샘플레이트를 읽지 못했어요")
        }
        return rate
    }

    static func streamFormat(_ device: AudioObjectID, scope: AudioObjectPropertyScope) throws -> AudioStreamBasicDescription {
        guard let format: AudioStreamBasicDescription = scalarProperty(device, kAudioDevicePropertyStreamFormat, scope: scope) else {
            throw TapError("소리 형식을 읽지 못했어요")
        }
        return format
    }

    /// 장치의 한 방향(입력/출력) 채널 수 합
    static func channelCount(_ device: AudioObjectID, scope: AudioObjectPropertyScope) -> Int {
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyStreamConfiguration, mScope: scope,
                                                 mElement: kAudioObjectPropertyElementMain)
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(device, &address, 0, nil, &size) == noErr, size > 0 else { return 0 }
        let raw = UnsafeMutableRawPointer.allocate(byteCount: Int(size), alignment: MemoryLayout<AudioBufferList>.alignment)
        defer { raw.deallocate() }
        guard AudioObjectGetPropertyData(device, &address, 0, nil, &size, raw) == noErr else { return 0 }
        let list = UnsafeMutableAudioBufferListPointer(raw.assumingMemoryBound(to: AudioBufferList.self))
        return list.reduce(0) { $0 + Int($1.mNumberChannels) }
    }

    static func stringProperty(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector) throws -> String {
        var address = AudioObjectPropertyAddress(mSelector: selector, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        var value: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        let status = AudioObjectGetPropertyData(object, &address, 0, nil, &size, &value)
        guard status == noErr, let string = value?.takeRetainedValue() else { throw TapError("장치 이름을 읽지 못했어요") }
        return string as String
    }

    static func scalarProperty<T>(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector,
                                  scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal) -> T? {
        var address = AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: kAudioObjectPropertyElementMain)
        var size = UInt32(MemoryLayout<T>.size)
        let pointer = UnsafeMutableRawPointer.allocate(byteCount: Int(size), alignment: MemoryLayout<T>.alignment)
        defer { pointer.deallocate() }
        guard AudioObjectGetPropertyData(object, &address, 0, nil, &size, pointer) == noErr else { return nil }
        return pointer.load(as: T.self)
    }

    static func arrayProperty<T>(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector) -> [T] {
        var address = AudioObjectPropertyAddress(mSelector: selector, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(object, &address, 0, nil, &size) == noErr, size > 0 else { return [] }
        let count = Int(size) / MemoryLayout<T>.stride
        let pointer = UnsafeMutablePointer<T>.allocate(capacity: count)
        defer { pointer.deallocate() }
        guard AudioObjectGetPropertyData(object, &address, 0, nil, &size, pointer) == noErr else { return [] }
        return Array(UnsafeBufferPointer(start: pointer, count: count))
    }
}

// MARK: - IOProc 쪽 상태 (실시간 스레드)

/// IOProc 안에서 쓰는 것들. 탭 소리를 비인터리브 2채널로 옮겨 처리 사슬에 넣고, 결과를 출력 버퍼에 쓴다.
private final class IOState: @unchecked Sendable {
    /// 처리한 소리를 낼지 (0: 원래 소리만 들리게 0을 쓴다, 1: 처리한 소리)
    let gate = OSAllocatedUnfairLock(initialState: Float(0))
    let sawSound = OSAllocatedUnfairLock(initialState: false)
    /// 시험용 대역별 세기: 환경 변수 YTM_FX_METER가 있을 때만 잰다
    let metering = ProcessInfo.processInfo.environment["YTM_FX_METER"] != nil
    let levels = OSAllocatedUnfairLock(initialState: BandLevels())
    let overloads = OSAllocatedUnfairLock(initialState: 0)
    // 끊김 진단 (렌더 스레드만 쓴다)
    private var lastOutputSample = -1.0
    private var silentFrames = 0
    private var hadSound = false
    private var sampleRate = 48_000.0
    /// 지금 내보내는 이득 (gate를 버퍼 하나 동안 따라간다)
    private var currentGain: Float = 0
    private var inputBands = BandSplitter(sampleRate: 48_000)
    private var outputBands = BandSplitter(sampleRate: 48_000)

    private var chain: AudioFXChain?
    private var scratch: AVAudioPCMBuffer?
    private var pendingInput: UnsafePointer<AudioBufferList>?

    func prepare(chain: AudioFXChain) {
        self.chain = chain
        scratch = AVAudioPCMBuffer(pcmFormat: chain.format, frameCapacity: 4096)
        sampleRate = chain.format.sampleRate
        inputBands = BandSplitter(sampleRate: chain.format.sampleRate)
        outputBands = BandSplitter(sampleRate: chain.format.sampleRate)
        chain.inputProvider = { [unowned self] buffers, frames in
            self.copyInput(into: buffers, frames: frames)
        }
    }

    func process(input: UnsafePointer<AudioBufferList>, output: UnsafeMutablePointer<AudioBufferList>,
                 outputTime: UnsafePointer<AudioTimeStamp>) {
        render(input: input, output: output)
        guard metering else { return }
        // 실제로 내보낸 버퍼를 탭 입력과 견준다
        var measured = BandLevels()
        countDropouts(input: input, output: output, outputTime: outputTime.pointee, into: &measured.io)
        Self.forEachMono(UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: input))) {
            inputBands.feed($0, into: &measured.input)
        }
        Self.forEachMono(UnsafeMutableAudioBufferListPointer(output)) {
            outputBands.feed($0, into: &measured.output)
        }
        let result = measured
        levels.withLock { $0.add(result) }
    }

    /// 끊김 진단: 출력 시각이 건너뛰었는지(IO 주기를 놓침), 탭 입력이 소리 중간에 잠깐 0이 됐는지(원래 소리가 끊김)
    private func countDropouts(input: UnsafePointer<AudioBufferList>, output: UnsafeMutablePointer<AudioBufferList>,
                               outputTime: AudioTimeStamp, into stats: inout IOStats) {
        let outputs = UnsafeMutableAudioBufferListPointer(output)
        let inputs = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: input))
        func frames(_ list: UnsafeMutableAudioBufferListPointer) -> Int {
            guard let first = list.first else { return 0 }
            let channels = list.count == 1 ? max(Int(first.mNumberChannels), 1) : 1
            return Int(first.mDataByteSize) / (MemoryLayout<Float>.size * channels)
        }
        let outFrames = frames(outputs), inFrames = frames(inputs)
        stats.cycles += 1
        if inFrames < outFrames { stats.shortInput += 1 }
        if outputTime.mFlags.contains(.sampleTimeValid) {
            if lastOutputSample >= 0 {
                let jump = outputTime.mSampleTime - lastOutputSample - Double(outFrames)
                if jump > 0.5 { stats.skips += 1; stats.skippedFrames += Int(jump) }
            }
            lastOutputSample = outputTime.mSampleTime
        }
        if peak(of: input) < 1e-6 {
            silentFrames += outFrames
        } else {
            // 0.6초보다 짧게 0이었다가 다시 소리가 나면 "끊김" (곡 사이·일시정지는 이보다 길다)
            if hadSound, silentFrames > 0, Double(silentFrames) < sampleRate * 0.6 {
                stats.gaps += 1
                stats.longestGapMs = max(stats.longestGapMs, Double(silentFrames) / sampleRate * 1000)
            }
            silentFrames = 0
            hadSound = true
        }
    }

    /// 버퍼 목록(인터리브든 아니든)의 앞 두 채널 평균을 한 샘플씩
    private static func forEachMono(_ list: UnsafeMutableAudioBufferListPointer, _ body: (Float) -> Void) {
        guard let first = list.first, let data = first.mData?.assumingMemoryBound(to: Float.self) else { return }
        let channels = Int(first.mNumberChannels)
        if list.count == 1 && channels > 1 {
            let frames = Int(first.mDataByteSize) / (MemoryLayout<Float>.size * channels)
            for i in 0..<frames { body((data[i * channels] + data[i * channels + 1]) * 0.5) }
        } else {
            let frames = Int(first.mDataByteSize) / MemoryLayout<Float>.size
            let right = list.count > 1 ? list[1].mData?.assumingMemoryBound(to: Float.self) : nil
            for i in 0..<frames { body((data[i] + (right?[i] ?? data[i])) * 0.5) }
        }
    }

    private func render(input: UnsafePointer<AudioBufferList>, output: UnsafeMutablePointer<AudioBufferList>) {
        let outputs = UnsafeMutableAudioBufferListPointer(output)
        guard let chain, let scratch, let first = outputs.first else { return }
        let outputChannels = Int(first.mNumberChannels)
        let interleaved = outputs.count == 1 && outputChannels > 1
        let frames = interleaved ? Int(first.mDataByteSize) / (MemoryLayout<Float>.size * max(outputChannels, 1))
                                 : Int(first.mDataByteSize) / MemoryLayout<Float>.size
        guard frames > 0, frames <= Int(scratch.frameCapacity) else { zero(outputs); return }

        // 탭에 소리가 들어오는지 (한 번이라도 보면 됨)
        if !sawSound.withLock({ $0 }), peak(of: input) > 1e-5 { sawSound.withLock { $0 = true } }

        // 켜고 끌 때 딸깍 소리가 나지 않게 버퍼 하나 동안 이득을 옮긴다
        let target = gate.withLock { $0 }
        let startGain = currentGain
        currentGain = target
        guard startGain > 0 || target > 0 else { zero(outputs); return }

        pendingInput = input
        scratch.frameLength = AVAudioFrameCount(frames)
        let status = chain.render(frames: frames, into: scratch.mutableAudioBufferList)
        pendingInput = nil
        guard status == .success, let channels = scratch.floatChannelData else { zero(outputs); return }

        let step = (target - startGain) / Float(frames)
        @inline(__always) func gain(_ frame: Int) -> Float { startGain + step * Float(frame + 1) }
        if interleaved {
            guard let data = first.mData?.assumingMemoryBound(to: Float.self) else { return }
            for frame in 0..<frames {
                let g = gain(frame)
                for channel in 0..<outputChannels {
                    data[frame * outputChannels + channel] = channel < 2 ? channels[channel][frame] * g : 0
                }
            }
        } else {
            for (index, buffer) in outputs.enumerated() {
                guard let data = buffer.mData?.assumingMemoryBound(to: Float.self) else { continue }
                let source = channels[min(index, 1)]
                for frame in 0..<frames { data[frame] = index < 2 ? source[frame] * gain(frame) : 0 }
            }
        }
    }

    /// 처리 사슬이 입력을 달라고 할 때: 탭 소리(인터리브든 아니든)를 비인터리브 L/R로 옮긴다.
    private func copyInput(into buffers: UnsafeMutableAudioBufferListPointer, frames: Int) {
        guard let left = buffers[0].mData?.assumingMemoryBound(to: Float.self),
              let right = buffers[1].mData?.assumingMemoryBound(to: Float.self) else { return }
        guard let pendingInput else {
            for i in 0..<frames { left[i] = 0; right[i] = 0 }
            return
        }
        let inputs = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: pendingInput))
        guard let first = inputs.first, let data = first.mData?.assumingMemoryBound(to: Float.self) else {
            for i in 0..<frames { left[i] = 0; right[i] = 0 }
            return
        }
        let channels = Int(first.mNumberChannels)
        if inputs.count == 1 && channels > 1 {
            let available = Int(first.mDataByteSize) / (MemoryLayout<Float>.size * channels)
            for i in 0..<frames {
                let j = min(i, available - 1)
                left[i] = data[j * channels]
                right[i] = data[j * channels + 1]
            }
        } else {
            let rightData = inputs.count > 1 ? inputs[1].mData?.assumingMemoryBound(to: Float.self) : data
            let available = Int(first.mDataByteSize) / MemoryLayout<Float>.size
            for i in 0..<frames {
                let j = min(i, available - 1)
                left[i] = data[j]
                right[i] = rightData?[j] ?? data[j]
            }
        }
    }

    private func peak(of input: UnsafePointer<AudioBufferList>) -> Float {
        let inputs = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: input))
        var peak: Float = 0
        for buffer in inputs {
            guard let data = buffer.mData?.assumingMemoryBound(to: Float.self) else { continue }
            let count = Int(buffer.mDataByteSize) / MemoryLayout<Float>.size
            var i = 0
            while i < count { peak = max(peak, abs(data[i])); i += 8 }
        }
        return peak
    }

    private func zero(_ outputs: UnsafeMutableAudioBufferListPointer) {
        for buffer in outputs {
            if let data = buffer.mData { memset(data, 0, Int(buffer.mDataByteSize)) }
        }
    }
}

// MARK: - 시험용 세기 재기 (YTM_FX_METER)

/// 60Hz·1kHz·8kHz 부근(대역 통과, Q 1.4)과 전체의 에너지 합
struct BandEnergy {
    var low = 0.0, mid = 0.0, high = 0.0, total = 0.0
    var frames = 0

    mutating func add(_ other: BandEnergy) {
        low += other.low; mid += other.mid; high += other.high; total += other.total; frames += other.frames
    }

    /// 대역별 평균 세기 (dB). 소리가 없으면 nil
    func decibels(_ energy: Double) -> Double? {
        guard frames > 0, energy > 0 else { return nil }
        let level = 10 * log10(energy / Double(frames))
        return level > -150 ? level : nil      // 필터에 남은 아주 작은 값은 "소리 없음"으로
    }
}

struct BandLevels {
    var input = BandEnergy()
    var output = BandEnergy()
    var io = IOStats()

    mutating func add(_ other: BandLevels) {
        input.add(other.input)
        output.add(other.output)
        io.add(other.io)
    }
}

/// 끊김 진단 값
struct IOStats {
    var cycles = 0              // IO 주기 수
    var skips = 0               // 출력 시각이 건너뛴 횟수 (IO 주기를 놓침)
    var skippedFrames = 0
    var shortInput = 0          // 탭 입력이 출력보다 짧았던 주기
    var gaps = 0                // 탭 입력이 소리 중간에 잠깐 0이 된 횟수
    var longestGapMs = 0.0
    var overloads = 0           // Core Audio가 알린 과부하

    mutating func add(_ other: IOStats) {
        cycles += other.cycles; skips += other.skips; skippedFrames += other.skippedFrames
        shortInput += other.shortInput; gaps += other.gaps; overloads += other.overloads
        longestGapMs = max(longestGapMs, other.longestGapMs)
    }
}

/// 세 주파수 부근만 통과시키는 2차 대역 통과 필터 셋 (RBJ, 가운데에서 0dB). 오프라인 시험과 같은 자리에서 잰다.
private struct BandSplitter {
    private var low: Biquad
    private var mid: Biquad
    private var high: Biquad

    init(sampleRate: Double) {
        low = Biquad(bandPass: 60, q: 1.4, sampleRate: sampleRate)
        mid = Biquad(bandPass: 1_000, q: 1.4, sampleRate: sampleRate)
        high = Biquad(bandPass: 8_000, q: 1.4, sampleRate: sampleRate)
    }

    mutating func feed(_ sample: Float, into energy: inout BandEnergy) {
        let x = Double(sample)
        let l = low.process(x), m = mid.process(x), h = high.process(x)
        energy.low += l * l
        energy.mid += m * m
        energy.high += h * h
        energy.total += x * x
        energy.frames += 1
    }
}

private struct Biquad {
    private let b0, b1, b2, a1, a2: Double
    private var z1 = 0.0, z2 = 0.0

    init(bandPass frequency: Double, q: Double, sampleRate: Double) {
        let w0 = 2 * Double.pi * frequency / sampleRate
        let alpha = sin(w0) / (2 * q)
        let a0 = 1 + alpha
        b0 = alpha / a0
        b1 = 0
        b2 = -alpha / a0
        a1 = -2 * cos(w0) / a0
        a2 = (1 - alpha) / a0
    }

    mutating func process(_ x: Double) -> Double {
        let y = b0 * x + z1
        z1 = b1 * x - a1 * y + z2
        z2 = b2 * x - a2 * y
        return y
    }
}

/// 1초마다 탭 입력과 실제 출력의 대역별 세기, 그 차이를 한 줄씩 적는다
@MainActor
final class LevelMeterLog {
    private let handle: FileHandle
    private var pending = BandLevels()
    private var ticks = 0
    private let clock: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm:ss"
        return formatter
    }()

    private init(handle: FileHandle) { self.handle = handle }

    static func startIfRequested(previous: LevelMeterLog?) -> LevelMeterLog? {
        if let previous { return previous }
        guard let path = ProcessInfo.processInfo.environment["YTM_FX_METER"], !path.isEmpty,
              FileManager.default.createFile(atPath: path, contents: nil),
              let handle = FileHandle(forWritingAtPath: path) else { return nil }
        let log = LevelMeterLog(handle: handle)
        log.write("time     state            setting                        | in dB  all  60Hz  1kHz  8kHz | out dB all  60Hz  1kHz  8kHz | out−in 60Hz 1kHz  8kHz | cyc skip(fr) gap(max ms) short ovl")
        return log
    }

    /// watch()가 0.25초마다 부른다. 네 번 모이면 한 줄
    func record(_ levels: BandLevels, state: NativeAudioFX.State, config: AudioConfig?) {
        pending.add(levels)
        ticks += 1
        guard ticks >= 4 else { return }
        defer { pending = BandLevels(); ticks = 0 }
        let input = pending.input, output = pending.output
        func db(_ energy: BandEnergy, _ value: Double) -> String {
            energy.decibels(value).map { String(format: "%6.1f", $0) } ?? "     -"
        }
        func diff(_ out: Double, _ inn: Double) -> String {
            guard let o = output.decibels(out), let i = input.decibels(inn) else { return "     -" }
            return String(format: "%+6.1f", o - i)
        }
        let setting: String = {
            guard let config else { return "-" }
            let eq = config.eqEnabled ? config.gains.prefix(3).map { String(format: "%g", $0) }.joined(separator: "/") : "off"
            return "eq \(eq) fx \(config.effect)"
        }()
        let stateName = String(describing: state).prefix(16)
        write("\(clock.string(from: .now)) \(stateName.padding(toLength: 16, withPad: " ", startingAt: 0)) "
              + "\(setting.padding(toLength: 30, withPad: " ", startingAt: 0)) | "
              + "\(db(input, input.total)) \(db(input, input.low)) \(db(input, input.mid)) \(db(input, input.high)) | "
              + "\(db(output, output.total)) \(db(output, output.low)) \(db(output, output.mid)) \(db(output, output.high)) | "
              + "\(diff(output.low, input.low)) \(diff(output.mid, input.mid)) \(diff(output.high, input.high)) | "
              + String(format: "%3d %d(%d) %d(%.0f) %d %d", pending.io.cycles, pending.io.skips, pending.io.skippedFrames,
                       pending.io.gaps, pending.io.longestGapMs, pending.io.shortInput, pending.io.overloads))
    }

    /// 일이 생긴 시각과 내용을 한 줄로 (탭을 다시 만들었다 등)
    func note(_ text: String) {
        write("\(clock.string(from: .now)) ** \(text)")
    }

    private func write(_ line: String) {
        handle.write(Data((line + "\n").utf8))
    }
}

private struct TapError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

private func check(_ status: OSStatus, _ message: String) throws {
    guard status == noErr else { throw TapError("\(message) (\(status))") }
}
