import MirrorCore
import SwiftUI

struct StageStandby: View {
    @ObservedObject var stage: StageController
    let store: SlotStore
    let controlsVisible: Bool
    let controlsHover: (Bool) -> Void

    var body: some View {
        GeometryReader { proxy in
            ZStack(alignment: .topLeading) {
                screen(size: proxy.size)
                StageTitleBarArea()
                    .frame(width: proxy.size.width, height: 28)
                if !stage.controlsPoppedOut {
                    StageStandbyButton(stage: stage, store: store)
                        .frame(width: min(300, max(0, proxy.size.width - 24)))
                        .onHover(perform: controlsHover)
                        .offset(x: 12, y: 36)
                        .opacity(controlsVisible ? 1 : 0)
                        .allowsHitTesting(controlsVisible)
                }
            }
            .contentShape(Rectangle())
        }
    }

    private func screen(size: CGSize) -> some View {
        let scale = min(size.width, size.height)
        let name = stage.standbyPicture
        let picture = name.flatMap { stage.backgroundImage(named: $0) }
        return ZStack {
            Color.black
            if let image = picture {
                Image(nsImage: image)
                    .resizable()
                    .scaledToFill()
                    .frame(width: size.width, height: size.height)
                    .clipped()
            }
            if picture == nil || StageBuiltInBackgrounds.isBuiltIn(name) {
                Text("We'll be right back")
                    .font(.system(size: min(46, max(16, scale * 0.065)), weight: .semibold))
                    .foregroundStyle(.white)
            }
        }
        .frame(width: size.width, height: size.height)
    }
}

struct StageStandbyButton: View {
    @ObservedObject var stage: StageController
    let store: SlotStore
    @CurrentTheme private var theme

    var body: some View {
        Button {
            store.setStageStandby(!stage.isOnStandby)
        } label: {
            Text(stage.isOnStandby ? "End Standby" : "Standby")
                .font(theme.font(12, .semibold))
                .foregroundStyle(stage.isOnStandby ? Color.black : .white)
                .frame(maxWidth: .infinity, minHeight: 32)
                .background(stage.isOnStandby ? Color.orange : .white.opacity(0.10), in: RoundedRectangle(cornerRadius: 8))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

struct StageStandbyToggle: View {
    @ObservedObject var stage: StageController
    let store: SlotStore

    var body: some View {
        Toggle("Standby", isOn: Binding(get: { stage.isOnStandby }, set: { store.setStageStandby($0) }))
    }
}

struct StageStandbyScreenMenu: View {
    @ObservedObject var stage: StageController

    var body: some View {
        Menu("Standby Screen") {
            Toggle("Plain Black", isOn: Binding(
                get: { stage.standbyPicture == nil },
                set: { _ in stage.setStandbyPicture(nil) }
            ))
            StageBuiltInBackgroundMenu(current: stage.standbyPicture) { stage.setStandbyPicture($0) }
            Toggle("Picture…", isOn: Binding(
                get: { stage.standbyPicture != nil && !StageBuiltInBackgrounds.isBuiltIn(stage.standbyPicture) },
                set: { _ in
                    if let picture = stage.chooseBackgroundPicture(message: "Choose a picture for the standby screen")?.image {
                        stage.setStandbyPicture(picture)
                    }
                }
            ))
        }
    }
}
