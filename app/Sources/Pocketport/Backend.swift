import Foundation

/// Runs the Pocketport command line (python3 -m pocketport) and turns its output into app state.
/// The command line lives next to the app (Resources/pocketport in a release, or the repository when
/// the app runs from a checkout); builds go to ~/Library/Application Support/Pocketport.
enum Backend {
    static let supportDir: URL = {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        let dir = base.appendingPathComponent("Pocketport", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }()

    static var buildDir: URL { supportDir.appendingPathComponent("build", isDirectory: true) }
    static var outputDir: URL { buildDir.appendingPathComponent("output", isDirectory: true) }

    /// The folder that holds the pocketport package and engine.
    static let root: URL? = {
        let fm = FileManager.default
        var candidates: [URL] = []
        if let res = Bundle.main.resourceURL { candidates.append(res.appendingPathComponent("pocketport")) }
        if let env = ProcessInfo.processInfo.environment["POCKETPORT_ROOT"] { candidates.append(URL(fileURLWithPath: env)) }
        // Running from a checkout: walk up from the executable to the folder with pocketport/__main__.py.
        var dir = Bundle.main.executableURL?.deletingLastPathComponent()
        for _ in 0..<8 {
            guard let d = dir else { break }
            candidates.append(d)
            dir = d.deletingLastPathComponent()
        }
        return candidates.first { fm.fileExists(atPath: $0.appendingPathComponent("pocketport/__main__.py").path) }
    }()

    static let python: String = {
        let fm = FileManager.default
        let env = ProcessInfo.processInfo.environment
        let options = [env["POCKETPORT_PYTHON"], "/opt/homebrew/bin/python3", "/usr/local/bin/python3", "/usr/bin/python3"]
        return options.compactMap { $0 }.first { fm.isExecutableFile(atPath: $0) } ?? "/usr/bin/python3"
    }()

    /// A GUI app starts with a minimal PATH; the engine needs Homebrew, dotnet and Xcode's tools.
    static var environment: [String: String] {
        var env = ProcessInfo.processInfo.environment
        let home = NSHomeDirectory()
        let extra = ["/opt/homebrew/bin", "/usr/local/bin", "/usr/local/share/dotnet", "\(home)/.dotnet", "/usr/bin", "/bin", "/usr/sbin", "/sbin"]
        env["PATH"] = (extra + [env["PATH"] ?? ""]).joined(separator: ":")
        env["POCKETPORT_BUILD"] = buildDir.path
        env["PYTHONUNBUFFERED"] = "1"
        return env
    }

    enum Failure: LocalizedError {
        case missingRoot, failed(String)
        var errorDescription: String? {
            switch self {
            case .missingRoot: return "The Pocketport files were not found next to the app."
            case .failed(let s): return s
            }
        }
    }

    static func process(_ args: [String]) throws -> Process {
        guard let root else { throw Failure.missingRoot }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: python)
        p.arguments = ["-m", "pocketport"] + args
        p.currentDirectoryURL = root
        p.environment = environment
        return p
    }

    /// Runs a short command and decodes its JSON output.
    static func json<T: Decodable>(_ type: T.Type, _ args: [String]) async throws -> T {
        try await Task.detached {
            let p = try process(args)
            let out = Pipe(), err = Pipe()
            p.standardOutput = out
            p.standardError = err
            try p.run()
            let data = out.fileHandleForReading.readDataToEndOfFile()
            let errData = err.fileHandleForReading.readDataToEndOfFile()
            p.waitUntilExit()
            guard p.terminationStatus == 0 else {
                throw Failure.failed(String(data: errData, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "exit \(p.terminationStatus)")
            }
            return try JSONDecoder().decode(T.self, from: data)
        }.value
    }

    static func scan(folders: [String]) async throws -> [Game] {
        try await json([Game].self, ["scan", "--json"] + folders.flatMap { ["--folder", $0] })
    }

    static func doctor() async throws -> Doctor {
        try await json(Doctor.self, ["doctor", "--json"])
    }
}

/// One port in progress: starts `build --events`, reads its JSON lines and publishes them.
@MainActor
final class BuildSession: ObservableObject {
    @Published var steps: [StepState] = []
    @Published var current = -1
    @Published var stepFraction: Double? = nil
    @Published var detail = ""
    @Published var log: [LogLine] = []
    @Published var finished = false
    @Published var error: String? = nil
    @Published var outputs: [String] = []
    @Published var started = Date()

    let game: Game
    private var process: Process?
    private var buffer = Data()
    private var nextLine = 0

    init(game: Game) { self.game = game }

    var overall: Double {
        let total = max(steps.reduce(0) { $0 + $1.weight }, 0.0001)
        var done = 0.0
        for s in steps where s.phase == .done { done += s.weight }
        if current >= 0 && current < steps.count && steps[current].phase == .running {
            done += steps[current].weight * (stepFraction ?? 0)
        }
        return finished ? 1 : min(done / total, 0.999)
    }

    var logText: String { log.map(\.text).joined(separator: "\n") }

    func start(args: [String]) {
        do {
            let p = try Backend.process(["build", game.name, "--events"] + args)
            let out = Pipe()
            p.standardOutput = out
            p.standardError = out
            out.fileHandleForReading.readabilityHandler = { [weak self] h in
                let data = h.availableData
                Task { @MainActor in self?.receive(data) }
            }
            p.terminationHandler = { [weak self] p in
                Task { @MainActor in self?.ended(status: p.terminationStatus) }
            }
            started = Date()
            try p.run()
            process = p
            append("Pocketport \(game.name): \(args.joined(separator: " "))", level: "info")
        } catch {
            self.error = error.localizedDescription
            finished = true
        }
    }

    func cancel() {
        process?.terminate()
        append("Cancelled.", level: "warn")
    }

    private func receive(_ data: Data) {
        if data.isEmpty { return }
        buffer.append(data)
        while let nl = buffer.firstIndex(of: 0x0A) {
            let lineData = buffer.subdata(in: buffer.startIndex..<nl)
            buffer.removeSubrange(buffer.startIndex...nl)
            handle(String(decoding: lineData, as: UTF8.self))
        }
    }

    private func handle(_ line: String) {
        guard let data = line.data(using: .utf8),
              let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let type = obj["type"] as? String else {
            if !line.isEmpty { append(line, level: "info") }
            return
        }
        switch type {
        case "plan":
            let list = obj["steps"] as? [[String: Any]] ?? []
            steps = list.enumerated().map { i, s in
                StepState(id: i, title: s["title"] as? String ?? "", weight: s["weight"] as? Double ?? 0.01)
            }
        case "step":
            let i = obj["index"] as? Int ?? 0
            for k in 0..<steps.count where k < i && steps[k].phase != .done { steps[k].phase = .done }
            if i < steps.count { steps[i].phase = .running }
            current = i
            stepFraction = nil
            detail = obj["title"] as? String ?? ""
        case "progress":
            stepFraction = obj["fraction"] as? Double
            if let d = obj["detail"] as? String, !d.isEmpty { detail = d }
        case "log":
            append(obj["line"] as? String ?? "", level: obj["level"] as? String ?? "info")
        case "done":
            outputs = obj["outputs"] as? [String] ?? []
            for k in 0..<steps.count { steps[k].phase = .done }
            finished = true
        case "error":
            error = obj["message"] as? String ?? "The port failed."
            if current >= 0 && current < steps.count { steps[current].phase = .failed }
            finished = true
        default:
            break
        }
    }

    private func ended(status: Int32) {
        if !finished {
            finished = true
            if status != 0 && error == nil { error = "Stopped (exit \(status))." }
        }
        process = nil
    }

    private func append(_ text: String, level: String) {
        log.append(LogLine(id: nextLine, text: text, level: level))
        nextLine += 1
        if log.count > 20000 { log.removeFirst(log.count - 20000) }
    }
}
