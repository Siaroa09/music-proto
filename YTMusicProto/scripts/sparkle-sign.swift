// Sparkle 업데이트 서명 (Ed25519). Sparkle의 generate_keys·sign_update와 같은 형식을 CryptoKit으로 만든다.
// - 개인 키: 이 Mac의 로그인 키체인에만 둔다 (서비스 "dev.local.YTMusicProto.sparkle", 32바이트 시드를 base64로).
//   잃어버리면 이미 설치된 앱은 새 업데이트를 믿지 않는다. 그때는 새 키로 Info.plist를 바꾼 앱을 손으로 한 번 설치해야 한다.
// - 공개 키: base64 32바이트 → Support/Info.plist의 SUPublicEDKey
// - 서명: 묶음(zip) 바이트 전체의 Ed25519 서명 base64 → appcast의 sparkle:edSignature
//
// 사용:
//   swift scripts/sparkle-sign.swift keygen        # 없으면 만들고, 공개 키 출력
//   swift scripts/sparkle-sign.swift public        # 공개 키 출력
//   swift scripts/sparkle-sign.swift sign FILE     # sparkle:edSignature="…" length="…"
//   swift scripts/sparkle-sign.swift verify FILE SIGNATURE   # 공개 키로 확인 (스스로 시험)
import CryptoKit
import Foundation
import Security

let service = "dev.local.YTMusicProto.sparkle"
let account = "ed25519-update-signing"

func fail(_ message: String) -> Never {
    FileHandle.standardError.write(Data((message + "\n").utf8))
    exit(1)
}

func loadKey() -> Curve25519.Signing.PrivateKey? {
    let query: [String: Any] = [
        kSecClass as String: kSecClassGenericPassword,
        kSecAttrService as String: service,
        kSecAttrAccount as String: account,
        kSecReturnData as String: true,
        kSecMatchLimit as String: kSecMatchLimitOne,
    ]
    var result: CFTypeRef?
    guard SecItemCopyMatching(query as CFDictionary, &result) == errSecSuccess,
          let data = result as? Data,
          let seed = Data(base64Encoded: data) else { return nil }
    return try? Curve25519.Signing.PrivateKey(rawRepresentation: seed)
}

func storeKey(_ key: Curve25519.Signing.PrivateKey) {
    let item: [String: Any] = [
        kSecClass as String: kSecClassGenericPassword,
        kSecAttrService as String: service,
        kSecAttrAccount as String: account,
        kSecAttrLabel as String: "Music Proto 업데이트 서명 키 (Sparkle)",
        kSecValueData as String: Data(key.rawRepresentation.base64EncodedString().utf8),
    ]
    let status = SecItemAdd(item as CFDictionary, nil)
    guard status == errSecSuccess else { fail("키체인에 저장하지 못했어요 (OSStatus \(status))") }
}

func publicKey(_ key: Curve25519.Signing.PrivateKey) -> String {
    key.publicKey.rawRepresentation.base64EncodedString()
}

let arguments = Array(CommandLine.arguments.dropFirst())
switch arguments.first {
case "keygen":
    if let key = loadKey() {
        print(publicKey(key))
    } else {
        let key = Curve25519.Signing.PrivateKey()
        storeKey(key)
        print(publicKey(key))
    }
case "public":
    guard let key = loadKey() else { fail("키가 없어요. 먼저 keygen") }
    print(publicKey(key))
case "sign":
    guard arguments.count == 2 else { fail("사용: sign FILE") }
    guard let key = loadKey() else { fail("키가 없어요. 먼저 keygen") }
    guard let data = FileManager.default.contents(atPath: arguments[1]) else { fail("파일을 못 읽었어요: \(arguments[1])") }
    let signature = try key.signature(for: data)
    print("sparkle:edSignature=\"\(signature.base64EncodedString())\" length=\"\(data.count)\"")
case "verify":
    guard arguments.count == 3 else { fail("사용: verify FILE SIGNATURE") }
    guard let key = loadKey() else { fail("키가 없어요. 먼저 keygen") }
    guard let data = FileManager.default.contents(atPath: arguments[1]),
          let signature = Data(base64Encoded: arguments[2]) else { fail("파일이나 서명을 못 읽었어요") }
    let ok = key.publicKey.isValidSignature(signature, for: data)
    print(ok ? "서명이 맞아요" : "서명이 틀려요")
    exit(ok ? 0 : 1)
default:
    fail("사용: keygen | public | sign FILE | verify FILE SIGNATURE")
}
