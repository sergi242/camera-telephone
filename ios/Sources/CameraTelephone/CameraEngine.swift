import AVFoundation
import CoreImage
import ImageIO
import UIKit

/// Capture la caméra et produit des JPEG. L'état de la session vit sur `queue`.
final class CameraEngine: NSObject, AVCaptureVideoDataOutputSampleBufferDelegate, @unchecked Sendable {
    let session = AVCaptureSession()
    var onFrame: ((UInt8, Data) -> Void)?
    var onState: ((CameraState) -> Void)?
    var onError: ((String?) -> Void)?

    private let queue = DispatchQueue(label: "camera")
    private let frames = DispatchQueue(label: "images", qos: .userInteractive)
    private let output = AVCaptureVideoDataOutput()
    private let context = CIContext(options: [.cacheIntermediates: false])
    private let colors = CGColorSpace(name: CGColorSpace.sRGB)!
    private var device: AVCaptureDevice?
    private var state = CameraState()
    private var coordinator: NSObject?
    private var angleObservation: NSKeyValueObservation?
    private var orientationObserver: NSObjectProtocol?

    private let lock = NSLock()
    private var turns: UInt8 = 1
    private var streaming = false

    override init() {
        super.init()
        output.alwaysDiscardsLateVideoFrames = true
        output.videoSettings = [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarFullRange]
        output.setSampleBufferDelegate(self, queue: frames)
    }

    func setStreaming(_ on: Bool) { lock.withLock { streaming = on } }

    func start() {
        queue.async {
            if self.device == nil { self.configure() }
            if !self.session.isRunning { self.session.startRunning() }
        }
    }

    func stop() {
        queue.async {
            self.session.stopRunning()
            self.state.torch = false
            self.onState?(self.state)
        }
    }

    func apply(_ control: Control) {
        queue.async {
            var changed = false
            if let facing = control.facing, ["front", "back"].contains(facing), facing != self.state.facing {
                self.state.facing = facing
                changed = true
            }
            if let height = control.height, [720, 1080].contains(height), height != self.state.height {
                self.state.height = height
                changed = true
            }
            if changed { self.configure() }
            if let torch = control.torch { self.setTorch(torch) }
        }
    }

    func flip() { queue.async { self.apply(Control(facing: self.state.facing == "front" ? "back" : "front")) } }
    func toggleTorch() { queue.async { self.setTorch(!self.state.torch) } }

    private func setTorch(_ on: Bool) {
        guard let device, device.hasTorch, (try? device.lockForConfiguration()) != nil else { return }
        device.torchMode = on ? .on : .off
        device.unlockForConfiguration()
        state.torch = on
        onState?(state)
    }

    private func configure() {
        let position: AVCaptureDevice.Position = state.facing == "front" ? .front : .back
        guard let device = AVCaptureDevice.default(.builtInWideAngleCamera, for: .video, position: position),
              let input = try? AVCaptureDeviceInput(device: device) else {
            onError?("Caméra indisponible.")
            return
        }
        session.beginConfiguration()
        session.inputs.forEach(session.removeInput)
        session.sessionPreset = .inputPriority
        if session.canAddInput(input) { session.addInput(input) }
        if !session.outputs.contains(output), session.canAddOutput(output) { session.addOutput(output) }
        let preset: AVCaptureSession.Preset = state.height == 1080 ? .hd1920x1080 : .hd1280x720
        session.sessionPreset = session.canSetSessionPreset(preset) ? preset : .high
        if let connection = output.connection(with: .video), connection.isVideoMirroringSupported {
            connection.automaticallyAdjustsVideoMirroring = false
            connection.isVideoMirrored = false
        }
        session.commitConfiguration()

        self.device = device
        state.torch = false
        state.hasTorch = device.hasTorch
        followRotation(of: device)
        onError?(nil)
        onState?(state)
    }

    /// Angle horaire à appliquer à l'image du capteur pour garder l'horizon droit.
    private func followRotation(of device: AVCaptureDevice) {
        if #available(iOS 17.0, *) {
            let coordinator = AVCaptureDevice.RotationCoordinator(device: device, previewLayer: nil)
            angleObservation = coordinator.observe(\.videoRotationAngleForHorizonLevelCapture, options: [.initial, .new]) { [weak self] coordinator, _ in
                self?.setAngle(coordinator.videoRotationAngleForHorizonLevelCapture)
            }
            self.coordinator = coordinator
        } else {
            let front = device.position == .front
            DispatchQueue.main.async {
                if let previous = self.orientationObserver { NotificationCenter.default.removeObserver(previous) }
                UIDevice.current.beginGeneratingDeviceOrientationNotifications()
                let update = { [weak self] in
                    switch UIDevice.current.orientation {
                    case .portrait: self?.setAngle(90)
                    case .portraitUpsideDown: self?.setAngle(270)
                    case .landscapeLeft: self?.setAngle(front ? 180 : 0)
                    case .landscapeRight: self?.setAngle(front ? 0 : 180)
                    default: break // à plat : garder la dernière position
                    }
                }
                self.setAngle(90)
                update()
                self.orientationObserver = NotificationCenter.default.addObserver(
                    forName: UIDevice.orientationDidChangeNotification, object: nil, queue: .main) { _ in update() }
            }
        }
    }

    private func setAngle(_ angle: CGFloat) {
        lock.withLock { turns = UInt8((Int(angle.rounded()) / 90) & 3) }
    }

    func captureOutput(_ output: AVCaptureOutput, didOutput sampleBuffer: CMSampleBuffer, from connection: AVCaptureConnection) {
        let (send, turns) = lock.withLock { (streaming, self.turns) }
        guard send, let pixels = sampleBuffer.imageBuffer else { return }
        let quality = CIImageRepresentationOption(rawValue: kCGImageDestinationLossyCompressionQuality as String)
        guard let jpeg = context.jpegRepresentation(of: CIImage(cvPixelBuffer: pixels), colorSpace: colors, options: [quality: 0.7]) else { return }
        onFrame?(turns, jpeg)
    }
}
