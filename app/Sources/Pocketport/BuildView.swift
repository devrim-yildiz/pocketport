import AppKit
import Combine
import SwiftUI

struct BuildView: View {
    @EnvironmentObject var model: AppModel
    @ObservedObject var session: BuildSession
    @State private var showLog = true
    @State private var now = Date()
    private let timer = Timer.publish(every: 1, on: .main, in: .common).autoconnect()

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            HSplitView {
                stepList.frame(minWidth: 260, idealWidth: 300, maxWidth: 360)
                console.frame(minWidth: 380)
            }
        }
        .onReceive(timer) { if !session.finished { now = $0 } }
    }

    private var elapsed: String {
        let s = Int((session.finished ? now : now).timeIntervalSince(session.started))
        return String(format: "%d:%02d", s / 60, s % 60)
    }

    private var header: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 14) {
                AppIcon(path: session.game.path, size: 44)
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).font(.title2.weight(.semibold))
                    Text(session.detail.isEmpty ? "Starting..." : session.detail)
                        .font(.callout).foregroundStyle(.secondary).lineLimit(1)
                }
                Spacer()
                Text(elapsed).font(.title3.monospacedDigit()).foregroundStyle(.secondary)
                actions
            }
            ProgressView(value: session.overall)
                .progressViewStyle(.linear)
                .tint(session.error != nil ? .red : (session.finished ? .green : .accentColor))
            HStack {
                Text("\(Int(session.overall * 100))%").font(.caption.monospacedDigit())
                Spacer()
                if let e = session.error { Text(e).font(.caption).foregroundStyle(.red).lineLimit(2) }
            }
        }
        .padding(20)
    }

    private var title: String {
        if let _ = session.error { return "Port stopped" }
        if session.finished { return "\(session.game.name) is ready" }
        return "Porting \(session.game.name)"
    }

    @ViewBuilder private var actions: some View {
        if session.finished {
            if let first = session.outputs.last {
                Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: first)]) }
            } else {
                Button("Open Output Folder") { NSWorkspace.shared.open(Backend.outputDir) }
            }
            Button("Done") { model.session = nil }.buttonStyle(.borderedProminent)
        } else {
            Button("Cancel", role: .cancel) { session.cancel() }
        }
    }

    private var stepList: some View {
        List {
            ForEach(session.steps) { s in
                HStack(alignment: .top, spacing: 10) {
                    StepIcon(phase: s.phase).frame(width: 18)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(s.title).font(.callout.weight(s.phase == .running ? .semibold : .regular))
                            .foregroundStyle(s.phase == .waiting ? .secondary : .primary)
                        if s.phase == .running, let f = session.stepFraction {
                            ProgressView(value: f).controlSize(.small)
                        }
                    }
                }
                .padding(.vertical, 3)
            }
        }
        .listStyle(.inset)
    }

    private var console: some View {
        VStack(spacing: 0) {
            HStack {
                Text("Log").font(.headline)
                Spacer()
                Button {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(session.logText, forType: .string)
                } label: { Label("Copy", systemImage: "doc.on.doc") }
                .buttonStyle(.borderless)
            }
            .padding(.horizontal, 12).padding(.vertical, 8)
            Divider()
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 1) {
                        ForEach(session.log) { line in
                            Text(line.text)
                                .font(.system(size: 11, design: .monospaced))
                                .foregroundStyle(line.level == "error" ? Color.red : line.level == "warn" ? Color.orange : Color.primary.opacity(0.85))
                                .textSelection(.enabled)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .id(line.id)
                        }
                    }
                    .padding(10)
                }
                .background(Color(nsColor: .textBackgroundColor))
                .onChange(of: session.log.count) {
                    if let last = session.log.last { proxy.scrollTo(last.id, anchor: .bottom) }
                }
            }
        }
    }
}

struct StepIcon: View {
    let phase: StepState.Phase

    var body: some View {
        switch phase {
        case .waiting: Image(systemName: "circle").foregroundStyle(.tertiary)
        case .running: ProgressView().controlSize(.small)
        case .done: Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
        case .failed: Image(systemName: "xmark.circle.fill").foregroundStyle(.red)
        }
    }
}
