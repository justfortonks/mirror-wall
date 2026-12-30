import MirrorCore
import SwiftUI

struct StagePresenterToggle: View {
    @ObservedObject var stage: StageController
    @ObservedObject var store: SlotStore

    var body: some View {
        Toggle("Presenter View", isOn: Binding(
            get: { store.isStageOpen && stage.controlsPoppedOut },
            set: { store.setPresenterView($0) }
        ))
    }
}

struct StagePresenterScenes: View {
    @ObservedObject var stage: StageController
    @CurrentTheme private var theme

    var body: some View {
        let next = nextStageScene(in: stage.savedLayouts, currentID: stage.currentLayoutID)
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                card(stage.isOnStandby ? "STANDBY" : "NOW", scene: stage.currentLayout,
                     outline: stage.isOnStandby ? .orange : .green)
                Button {
                    if let next { stage.apply(next) }
                } label: {
                    card("NEXT", scene: next, outline: nil)
                }
                .disabled(next == nil)
            }
            Text("SCENES")
                .font(theme.font(10, .bold))
                .tracking(0.6)
                .foregroundStyle(.white.opacity(0.5))
            if !stage.savedLayouts.isEmpty {
                ScrollView {
                    VStack(spacing: 4) {
                        ForEach(stage.savedLayouts) { scene in
                            row(scene)
                        }
                    }
                }
                .frame(height: min(CGFloat(stage.savedLayouts.count) * 32 - 4, 252))
                .scrollBounceBehavior(.basedOnSize)
            }
        }
    }

    private func card(_ title: String, scene: SavedStageLayout?, outline: Color?) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title)
                .font(theme.font(10, .bold))
                .tracking(0.6)
                .foregroundStyle(outline ?? .white.opacity(0.55))
            Text(scene?.name ?? "None")
                .font(theme.font(14, .semibold))
                .foregroundStyle(scene == nil ? .white.opacity(0.55) : .white)
                .lineLimit(1)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(9)
        .background(.white.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
        .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(outline ?? .clear))
        .contentShape(Rectangle())
    }

    private func row(_ scene: SavedStageLayout) -> some View {
        let current = scene.id == stage.currentLayoutID
        let name = StageSceneLabel(scene: scene, current: current, changed: current && stage.differsFromLockedScene)
        return Button { stage.apply(scene) } label: {
            HStack(spacing: 8) {
                name
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .hoverLabel(name.tooltip)
                StagePresenterStatus(readiness: stage.readiness(for: scene), highlighted: current)
            }
            .font(theme.font(12, .semibold))
            .foregroundStyle(current ? Color.black : .white.opacity(0.85))
            .padding(.horizontal, 10)
            .frame(height: 28)
            .background(current ? Color.white : .white.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
            .contentShape(Rectangle())
        }
    }
}

struct StageSceneLabel: View {
    let scene: SavedStageLayout
    let current: Bool
    let changed: Bool

    var tooltip: String {
        if changed { return "Changed for now. Click to put the scene back as you kept it." }
        if !current { return "Switch to this scene" }
        return scene.isLocked ? "Showing this scene. Its arrangement is kept until you press Edit."
            : "Showing this scene. Changes you make are kept in it."
    }

    var body: some View {
        HStack(spacing: 4) {
            Text(scene.name).lineLimit(1)
            if changed {
                Image(systemName: "arrow.uturn.backward").font(.system(size: 9, weight: .bold))
            } else if scene.isLocked {
                Image(systemName: "lock.fill").font(.system(size: 8))
            }
        }
    }
}

private struct StagePresenterStatus: View {
    let readiness: StageReadiness
    let highlighted: Bool

    var body: some View {
        switch readiness {
        case .empty:
            Text("Empty").foregroundStyle(.gray)
        case .ready:
            Circle()
                .fill(highlighted ? Color(red: 0.13, green: 0.49, blue: 0.25) : .green)
                .frame(width: 7, height: 7)
                .accessibilityLabel("Ready")
        case .waiting(let issues):
            HStack(spacing: 4) {
                Image(systemName: "exclamationmark.triangle.fill")
                    .foregroundStyle(highlighted ? Color(red: 0.65, green: 0.29, blue: 0.03) : .orange)
                Text(issues.map(\.name).joined(separator: ", "))
                    .lineLimit(1)
            }
            .frame(maxWidth: 130, alignment: .trailing)
            .hoverLabel(issues.map { "\($0.name): \($0.reason.rawValue)" }.joined(separator: "\n"))
        }
    }
}
