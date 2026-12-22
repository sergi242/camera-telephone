import AVFoundation
import SwiftUI
import UIKit

@main
struct CameraTelephoneApp: App {
    @StateObject private var model = Model()
    @Environment(\.scenePhase) private var phase

    var body: some Scene {
        WindowGroup {
            MainView(model: model)
                .preferredColorScheme(.dark)
                .task { await model.start() }
        }
        .onChange(of: phase) { phase in
            // iOS coupe la caméra d'une app cachée : fermer aussi la liaison.
            if phase == .active { Task { await model.start() } }
            if phase == .background { model.stop() }
        }
    }
}

@MainActor
final class Model: ObservableObject {
    @Published var allowed = true
    @Published var peer: String?
    @Published var cameraError: String?
    @Published var networkError: String?
    @Published var state = CameraState()
    @Published var code: String
    @Published var address: String?

    let camera = CameraEngine()
    private let server: PhoneServer
    private var running = false

    init() {
        let store = UserDefaults.standard
        let id = store.string(forKey: "id") ?? UUID().uuidString
        store.set(id, forKey: "id")
        let code = store.string(forKey: "code") ?? Self.newCode()
        store.set(code, forKey: "code")
        self.code = code
        server = PhoneServer(id: id, name: UIDevice.current.name, code: code)

        let camera = camera, server = server
        camera.onFrame = { server.sendFrame(turns: $0, jpeg: $1) }
        camera.onState = { [weak self] state in
            server.publish(state)
            Task { @MainActor in self?.state = state }
        }
        camera.onError = { [weak self] message in Task { @MainActor in self?.cameraError = message } }
        server.onError = { [weak self] message in Task { @MainActor in self?.networkError = message } }
        server.onControl = { camera.apply($0) }
        server.onPeer = { [weak self] name in
            camera.setStreaming(name != nil)
            Task { @MainActor in self?.peer = name }
        }
    }

    func start() async {
        guard !running else { return }
        running = true
        allowed = await AVCaptureDevice.requestAccess(for: .video)
        guard running else { return }
        guard allowed else { running = false; return }
        UIApplication.shared.isIdleTimerDisabled = true
        address = Self.wifiAddress()
        camera.start()
        server.start()
    }

    func stop() {
        running = false
        UIApplication.shared.isIdleTimerDisabled = false
        server.stop()
        camera.stop()
    }

    func renewCode() {
        code = Self.newCode()
        UserDefaults.standard.set(code, forKey: "code")
        server.setCode(code)
    }

    private static func newCode() -> String { String(format: "%06d", Int.random(in: 0..<1_000_000)) }

    private static func wifiAddress() -> String? {
        var first: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&first) == 0 else { return nil }
        defer { freeifaddrs(first) }
        var next = first
        while let item = next?.pointee {
            defer { next = item.ifa_next }
            guard let address = item.ifa_addr, address.pointee.sa_family == UInt8(AF_INET),
                  String(cString: item.ifa_name) == "en0" else { continue }
            var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
            getnameinfo(address, socklen_t(address.pointee.sa_len), &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST)
            return String(cString: host)
        }
        return nil
    }
}

struct MainView: View {
    @ObservedObject var model: Model

    var body: some View {
        VStack(spacing: 0) {
            VStack(alignment: .leading, spacing: 4) {
                Text(status).font(.headline)
                Text("Code : \(String(model.code.prefix(3))) \(String(model.code.suffix(3)))")
                    .monospacedDigit()
                    .textSelection(.enabled)
                Text("Adresse : \(model.address ?? "pas de Wi-Fi, utilisez le câble")")
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding()

            if model.allowed {
                CameraPreview(session: model.camera.session)
            } else {
                Spacer()
                Button("Autoriser la caméra dans Réglages") {
                    UIApplication.shared.open(URL(string: UIApplication.openSettingsURLString)!)
                }
                .buttonStyle(.borderedProminent)
                Spacer()
            }

            HStack {
                Button("Retourner") { model.camera.flip() }.frame(maxWidth: .infinity)
                Button(model.state.torch ? "Éteindre" : "Lampe") { model.camera.toggleTorch() }
                    .disabled(!model.state.hasTorch)
                    .frame(maxWidth: .infinity)
                Button("Nouveau code") { model.renewCode() }.frame(maxWidth: .infinity)
            }
            .controlSize(.large)
            .padding(.vertical, 16)
        }
        .background(.black)
    }

    private var status: String {
        if !model.allowed { return "Caméra non autorisée." }
        if let error = model.cameraError ?? model.networkError { return error }
        if let peer = model.peer { return "En direct sur \(peer)" }
        return "Prêt. Ouvrez Caméra Téléphone sur le PC."
    }
}

struct CameraPreview: UIViewRepresentable {
    let session: AVCaptureSession

    final class PreviewView: UIView {
        override class var layerClass: AnyClass { AVCaptureVideoPreviewLayer.self }
    }

    func makeUIView(context: Context) -> PreviewView {
        let view = PreviewView()
        let layer = view.layer as! AVCaptureVideoPreviewLayer
        layer.session = session
        layer.videoGravity = .resizeAspect
        return view
    }

    func updateUIView(_ view: PreviewView, context: Context) {}
}
