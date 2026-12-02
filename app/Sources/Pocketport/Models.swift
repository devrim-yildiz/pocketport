import Foundation

struct Check: Codable, Hashable {
    let level: String
    let text: String
}

struct Game: Codable, Identifiable, Hashable {
    let id: String
    let name: String
    let store: String
    let path: String
    let version: String?
    let unity: String?
    let engine: String?
    let module: String?
    let status: String
    let notes: String?
    let checks: [Check]

    var isReady: Bool { status == "ready" }
}

struct Team: Codable, Hashable, Identifiable {
    let id: String
    let name: String
}

struct Device: Codable, Hashable, Identifiable {
    let id: String
    let name: String
    let model: String?
}

struct Doctor: Codable {
    struct Xcode: Codable { let ok: Bool; let version: String }
    let xcode: Xcode
    let python: String
    let dotnet: String
    let teams: [Team]
    let devices: [Device]
}

enum Signing: String, CaseIterable, Identifiable {
    case none, cert, team
    var id: String { rawValue }
    var title: String {
        switch self {
        case .none: return "Unsigned IPA"
        case .cert: return "My certificate"
        case .team: return "Apple ID"
        }
    }
    var subtitle: String {
        switch self {
        case .none: return "An .ipa for the signing tool you already use."
        case .cert: return "Your .p12 and provisioning profile. Signed and optionally installed here."
        case .team: return "Xcode signs with your Apple ID's team. Free accounts work, with a 7-day limit."
        }
    }
}

struct StepState: Identifiable {
    enum Phase { case waiting, running, done, failed }
    let id: Int
    let title: String
    let weight: Double
    var phase: Phase = .waiting
}

struct LogLine: Identifiable {
    let id: Int
    let text: String
    let level: String
}
