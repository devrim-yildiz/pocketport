import AppKit
import SwiftUI
import UniformTypeIdentifiers

@main
struct PocketportApp: App {
    @StateObject private var model = AppModel()

    var body: some Scene {
        WindowGroup("Pocketport") {
            ContentView()
                .environmentObject(model)
                .frame(minWidth: 960, minHeight: 640)
                .task { await model.refresh() }
        }
        .windowToolbarStyle(.unified)
        .commands {
            CommandGroup(after: .newItem) {
                Button("Add Game Folder...") { model.addFolder() }.keyboardShortcut("o")
                Button("Rescan") { Task { await model.refresh() } }.keyboardShortcut("r")
            }
        }
    }
}

@MainActor
final class AppModel: ObservableObject {
    @Published var games: [Game] = []
    @Published var doctor: Doctor?
    @Published var selection: Game.ID?
    @Published var scanning = false
    @Published var problem: String?
    @Published var session: BuildSession?

    // Output settings
    @Published var signing: Signing = .none
    @Published var profilePath = ""
    @Published var p12Path = ""
    @Published var teamID = ""
    @Published var installAfter = false
    @Published var deviceID = ""

    @AppStorage("extraFolders") private var extraFoldersRaw = ""
    var extraFolders: [String] { extraFoldersRaw.split(separator: "\n").map(String.init) }

    var selected: Game? { games.first { $0.id == selection } }

    func refresh() async {
        scanning = true
        defer { scanning = false }
        do {
            async let g = Backend.scan(folders: extraFolders)
            async let d = Backend.doctor()
            games = try await g
            doctor = try? await d
            if selection == nil || !games.contains(where: { $0.id == selection }) {
                selection = games.first(where: \.isReady)?.id ?? games.first?.id
            }
            if teamID.isEmpty, let t = doctor?.teams.first { teamID = t.id }
            if deviceID.isEmpty, let d = doctor?.devices.first { deviceID = d.id }
            problem = nil
        } catch {
            problem = error.localizedDescription
        }
    }

    func addFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.message = "Choose the folder that holds your copy of the game (.app)."
        guard panel.runModal() == .OK, let url = panel.url else { return }
        var list = extraFolders
        if !list.contains(url.path) { list.append(url.path) }
        extraFoldersRaw = list.joined(separator: "\n")
        Task { await refresh() }
    }

    func choose(_ types: [String], message: String) -> String? {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.allowsMultipleSelection = false
        panel.allowedContentTypes = types.compactMap { .init(filenameExtension: $0) }
        panel.message = message
        return panel.runModal() == .OK ? panel.url?.path : nil
    }

    var buildArgs: [String] {
        var a = extraFolders.flatMap { ["--folder", $0] } + ["--sign", signing.rawValue]
        switch signing {
        case .none: break
        case .cert:
            a += ["--profile", profilePath]
            if !p12Path.isEmpty { a += ["--p12", p12Path] }
        case .team:
            a += ["--team", teamID]
        }
        if installAfter && signing != .none && !deviceID.isEmpty { a += ["--install", "--device", deviceID] }
        return a
    }

    var canBuild: Bool {
        guard let g = selected, g.isReady else { return false }
        switch signing {
        case .none: return true
        case .cert: return !profilePath.isEmpty && (!installAfter || !deviceID.isEmpty)
        case .team: return !teamID.isEmpty && (!installAfter || !deviceID.isEmpty)
        }
    }

    func startBuild() {
        guard let g = selected else { return }
        let s = BuildSession(game: g)
        session = s
        s.start(args: buildArgs)
    }
}
