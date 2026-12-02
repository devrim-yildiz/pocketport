import AppKit
import SwiftUI

struct ContentView: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        NavigationSplitView {
            GameList()
                .navigationSplitViewColumnWidth(min: 240, ideal: 270)
        } detail: {
            if let session = model.session {
                BuildView(session: session)
            } else if let game = model.selected {
                GameDetail(game: game)
            } else {
                EmptyState(scanning: model.scanning, problem: model.problem)
            }
        }
        .toolbar {
            ToolbarItemGroup {
                Button { model.addFolder() } label: { Label("Add Folder", systemImage: "folder.badge.plus") }
                    .help("Add a folder that holds your copy of a game")
                Button { Task { await model.refresh() } } label: { Label("Rescan", systemImage: "arrow.clockwise") }
                    .disabled(model.scanning || model.session.map { !$0.finished } == true)
            }
        }
    }
}

struct GameList: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        List(selection: Binding(get: { model.selection }, set: { id in
            if model.session.map({ $0.finished }) ?? true { model.session = nil; model.selection = id }
        })) {
            Section("Ready to port") {
                ForEach(model.games.filter(\.isReady)) { GameRow(game: $0).tag($0.id) }
            }
            let others = model.games.filter { !$0.isReady }
            if !others.isEmpty {
                Section("Not supported yet") {
                    ForEach(others) { GameRow(game: $0).tag($0.id) }
                }
            }
        }
        .listStyle(.sidebar)
        .overlay {
            if model.scanning && model.games.isEmpty { ProgressView("Looking for games...") }
        }
        .safeAreaInset(edge: .bottom) { EnvironmentFooter() }
    }
}

struct GameRow: View {
    let game: Game

    var body: some View {
        HStack(spacing: 10) {
            AppIcon(path: game.path, size: 32)
            VStack(alignment: .leading, spacing: 2) {
                Text(game.name).font(.headline).lineLimit(1)
                Text([game.version, game.unity.map { "Unity \($0)" }, game.store.capitalized].compactMap { $0 }.joined(separator: "  ·  "))
                    .font(.caption).foregroundStyle(.secondary).lineLimit(1)
            }
        }
        .padding(.vertical, 3)
        .opacity(game.isReady ? 1 : 0.6)
    }
}

struct EnvironmentFooter: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            if let d = model.doctor {
                Requirement(ok: d.xcode.ok, text: d.xcode.ok ? d.xcode.version : "Xcode not found")
                Requirement(ok: !d.dotnet.isEmpty, text: d.dotnet.isEmpty ? ".NET SDK not found" : ".NET SDK")
                Requirement(ok: true, text: "Python \(d.python)")
                Requirement(ok: !d.devices.isEmpty, text: d.devices.isEmpty ? "No iPhone or iPad paired" : "\(d.devices.count) device(s) paired", soft: true)
            } else {
                Text("Checking tools...").font(.caption).foregroundStyle(.secondary)
            }
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(.bar)
    }
}

struct Requirement: View {
    let ok: Bool
    let text: String
    var soft = false

    var body: some View {
        Label {
            Text(text).font(.caption).lineLimit(1)
        } icon: {
            Image(systemName: ok ? "checkmark.circle.fill" : (soft ? "minus.circle" : "xmark.circle.fill"))
                .foregroundStyle(ok ? .green : (soft ? .secondary : .red))
        }
    }
}

struct EmptyState: View {
    let scanning: Bool
    let problem: String?

    var body: some View {
        ContentUnavailableView {
            Label(scanning ? "Looking for games" : "No game selected", systemImage: "gamecontroller")
        } description: {
            Text(problem ?? "Pocketport finds Unity games installed through Steam, Epic or in your Applications folder. Use Add Folder for a copy somewhere else.")
        }
    }
}

struct AppIcon: View {
    let path: String
    let size: CGFloat

    var body: some View {
        Image(nsImage: NSWorkspace.shared.icon(forFile: path))
            .resizable()
            .interpolation(.high)
            .frame(width: size, height: size)
    }
}
