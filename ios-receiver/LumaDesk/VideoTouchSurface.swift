import SwiftUI
import UIKit
import AVFoundation

/// UIView hospedeira do AVSampleBufferDisplayLayer com captura nativa de Multi-Touch e Apple Pencil.
final class VideoTouchHostView: UIView {
    private let renderer: HardwareVideoRenderer
    private weak var session: LumaReceiverSession?
    private var activeSlots: [ObjectIdentifier: Int] = [:]

    init(renderer: HardwareVideoRenderer, session: LumaReceiverSession) {
        self.renderer = renderer
        self.session = session
        super.init(frame: .zero)
        isMultipleTouchEnabled = true
        backgroundColor = .black
        layer.addSublayer(renderer.displayLayer)
    }

    required init?(coder: NSCoder) { fatalError() }

    override func layoutSubviews() {
        super.layoutSubviews()
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        renderer.displayLayer.frame = bounds
        CATransaction.commit()
    }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        handleTouches(touches, phase: "D")
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        handleTouches(touches, phase: "M")
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        handleTouches(touches, phase: "U")
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        handleTouches(touches, phase: "C")
    }

    private func handleTouches(_ touches: Set<UITouch>, phase: Character) {
        guard let session, bounds.width > 1, bounds.height > 1 else { return }
        for touch in touches {
            let pt = touch.location(in: self)
            let nx = pt.x / bounds.width
            let ny = pt.y / bounds.height

            if touch.type == .pencil {
                let pressure: CGFloat = touch.maximumPossibleForce > 0
                    ? min(1, touch.force / touch.maximumPossibleForce)
                    : 0.5
                let tiltDeg = Int(round(((.pi / 2.0) - touch.altitudeAngle) * 180.0 / .pi))
                let az = touch.azimuthAngle(in: self)
                let tiltX = Int(round(Double(tiltDeg) * cos(Double(az))))
                let tiltY = Int(round(Double(tiltDeg) * sin(Double(az))))
                session.sendPen(action: phase, normX: nx, normY: ny, pressure: pressure, tiltX: tiltX, tiltY: tiltY, flags: 0)
            } else {
                let id = ObjectIdentifier(touch)
                let slot: Int
                if let existing = activeSlots[id] {
                    slot = existing
                } else {
                    let used = Set(activeSlots.values)
                    slot = (0..<10).first { !used.contains($0) } ?? 0
                    activeSlots[id] = slot
                }
                session.sendTouch(action: phase, slot: slot, normX: nx, normY: ny)
                if phase == "U" || phase == "C" {
                    activeSlots.removeValue(forKey: id)
                }
            }
        }
    }
}

struct VideoTouchSurface: UIViewRepresentable {
    let session: LumaReceiverSession

    func makeUIView(context: Context) -> VideoTouchHostView {
        VideoTouchHostView(renderer: session.renderer, session: session)
    }

    func updateUIView(_ uiView: VideoTouchHostView, context: Context) {}
}
