import AppKit
import SwiftUI

struct GameDetail: View {
    @EnvironmentObject var model: AppModel
    let game: Game

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                header
                if !game.checks.isEmpty { checks }
                if game.isReady {
                    output
                    buildButton
                }
            }
            .padding(28)
            .frame(maxWidth: 760, alignment: .leading)
            .frame(maxWidth: .infinity)
        }
    }

    private var header: some View {
        HStack(alignment: .center, spacing: 18) {
            AppIcon(path: game.path, size: 76)
            VStack(alignment: .leading, spacing: 6) {
                Text(game.name).font(.largeTitle.weight(.semibold))
                HStack(spacing: 8) {
                    Tag(text: game.store.capitalized)
                    if let v = game.version { Tag(text: "v\(v)") }
                    if let u = game.unity { Tag(text: "Unity \(u)") }
                    Tag(text: game.isReady ? "Module: \(game.module ?? "")" : "No module", tint: game.isReady ? .accentColor : .orange)
                }
                Text(game.path).font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
            }
        }
    }

    private var checks: some View {
        Card(title: "Before you port") {
            VStack(alignment: .leading, spacing: 8) {
                ForEach(game.checks, id: \.self) { c in
                    Label {
                        Text(c.text).font(.callout).fixedSize(horizontal: false, vertical: true)
                    } icon: {
                        Image(systemName: c.level == "error" ? "xmark.octagon.fill" : c.level == "warn" ? "exclamationmark.triangle.fill" : "checkmark.seal.fill")
                            .foregroundStyle(c.level == "error" ? .red : c.level == "warn" ? .orange : .green)
                    }
                }
            }
        }
    }

    private var output: some View {
        Card(title: "Output") {
            VStack(alignment: .leading, spacing: 14) {
                Picker("", selection: $model.signing) {
                    ForEach(Signing.allCases) { Text($0.title).tag($0) }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                Text(model.signing.subtitle).font(.callout).foregroundStyle(.secondary)

                switch model.signing {
                case .none:
                    EmptyView()
                case .cert:
                    FileField(label: "Provisioning profile", path: $model.profilePath, placeholder: "Choose a .mobileprovision") {
                        model.choose(["mobileprovision"], message: "Choose the provisioning profile that matches your certificate.")
                    }
                    FileField(label: "Certificate (.p12)", path: $model.p12Path, placeholder: "Optional if it is already in your keychain") {
                        model.choose(["p12"], message: "Choose your certificate. macOS asks for its password once, in its own window.")
                    }
                case .team:
                    Picker("Team", selection: $model.teamID) {
                        if model.doctor?.teams.isEmpty ?? true { Text("Sign in to Xcode: Settings > Accounts").tag("") }
                        ForEach(model.doctor?.teams ?? []) { Text("\($0.name) (\($0.id))").tag($0.id) }
                    }
                }

                if model.signing != .none {
                    Divider()
                    Toggle("Install on a device after building", isOn: $model.installAfter)
                    if model.installAfter {
                        Picker("Device", selection: $model.deviceID) {
                            if model.doctor?.devices.isEmpty ?? true { Text("Connect and trust an iPhone or iPad").tag("") }
                            ForEach(model.doctor?.devices ?? []) { Text($0.name).tag($0.id) }
                        }
                    }
                }
            }
        }
    }

    private var buildButton: some View {
        HStack {
            Text("The first port downloads Unity \(game.unity ?? "") and takes 20 to 40 minutes. Later ports resume where they can.")
                .font(.caption).foregroundStyle(.secondary)
            Spacer()
            Button {
                model.startBuild()
            } label: {
                Label("Port to iOS", systemImage: "iphone.gen3").padding(.horizontal, 10).padding(.vertical, 4)
            }
            .buttonStyle(.borderedProminent)
            .controlSize(.large)
            .disabled(!model.canBuild)
        }
    }
}

struct Card<Content: View>: View {
    let title: String
    @ViewBuilder var content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(title).font(.headline)
            content
        }
        .padding(18)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 12).fill(.background.secondary))
        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(.separator.opacity(0.6)))
    }
}

struct Tag: View {
    let text: String
    var tint: Color = .secondary

    var body: some View {
        Text(text)
            .font(.caption.weight(.medium))
            .padding(.horizontal, 8).padding(.vertical, 3)
            .background(Capsule().fill(tint.opacity(0.14)))
            .foregroundStyle(tint == .secondary ? Color.primary : tint)
    }
}

struct FileField: View {
    let label: String
    @Binding var path: String
    let placeholder: String
    let pick: () -> String?

    var body: some View {
        LabeledContent(label) {
            HStack {
                Text(path.isEmpty ? placeholder : (path as NSString).lastPathComponent)
                    .foregroundStyle(path.isEmpty ? .secondary : .primary)
                    .lineLimit(1).truncationMode(.middle)
                    .frame(maxWidth: .infinity, alignment: .leading)
                Button("Choose...") { if let p = pick() { path = p } }
            }
        }
    }
}
