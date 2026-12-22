import CryptoKit
import Foundation
import Network

struct Control: Decodable {
    var facing: String?
    var height: Int?
    var torch: Bool?
}

struct CameraState: Encodable {
    var facing = "back"
    var height = 720
    var torch = false
    var hasTorch = false
}

/// Côté téléphone du protocole décrit dans PROTOCOLE.md. Tout l'état vit sur `queue`.
final class PhoneServer: @unchecked Sendable {
    static let port: UInt16 = 4848

    private enum Kind: UInt8 { case hello = 1, auth, result, frame, control, state, ping }

    private struct Hello: Encodable { let v = 1; let id: String; let name: String; let os = "ios"; let nonce: String }
    private struct Auth: Decodable { let mac: String; let name: String? }
    private struct Result: Encodable { let ok: Bool; let error: String }

    private final class Client {
        let connection: NWConnection
        let nonce = SymmetricKey(size: .bits128).withUnsafeBytes { Data($0) }.hex
        var authenticated = false
        var heard = Date()
        var sending = false
        var pending: Data?
        init(_ connection: NWConnection) { self.connection = connection }
    }

    private let queue = DispatchQueue(label: "reseau")
    private let id: String
    private let name: String
    private var code: String
    private var state = CameraState()
    private var listener: NWListener?
    private var clients: [ObjectIdentifier: Client] = [:]
    private var active: Client?
    private var watchdog: DispatchSourceTimer?
    private var failures = 0
    private var lockedUntil = Date.distantPast

    var onControl: ((Control) -> Void)?
    var onPeer: ((String?) -> Void)?
    var onError: ((String?) -> Void)?

    init(id: String, name: String, code: String) {
        self.id = id
        self.name = name
        self.code = code
    }

    func start() { queue.async { self.listen() } }

    func stop() {
        queue.async {
            self.listener?.cancel()
            self.listener = nil
            self.watchdog?.cancel()
            self.watchdog = nil
            self.clients.values.forEach { self.close($0) }
        }
    }

    func setCode(_ code: String) {
        queue.async {
            self.code = code
            self.clients.values.forEach { self.close($0) }
        }
    }

    func publish(_ state: CameraState) {
        queue.async {
            self.state = state
            if let active = self.active { self.send(.state, json: state, to: active) }
        }
    }

    func sendFrame(turns: UInt8, jpeg: Data) {
        queue.async {
            guard let client = self.active else { return }
            var body = Data([turns])
            body.append(jpeg)
            client.pending = body // une image non partie est remplacée : pas de retard
            self.flush(client)
        }
    }

    private func listen() {
        guard listener == nil else { return }
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        let parameters = NWParameters(tls: nil, tcp: tcp)
        parameters.allowLocalEndpointReuse = true
        do {
            let listener = try NWListener(using: parameters, on: NWEndpoint.Port(rawValue: Self.port)!)
            listener.newConnectionHandler = { [weak self] in self?.accept($0) }
            listener.stateUpdateHandler = { [weak self, weak listener] state in
                guard let self, let listener, self.listener === listener else { return }
                switch state {
                case .ready: self.onError?(nil)
                case .failed(let error):
                    self.onError?("Réseau indisponible : \(error.localizedDescription)")
                    self.listener = nil
                    self.queue.asyncAfter(deadline: .now() + 2) { if self.watchdog != nil { self.listen() } }
                default: break
                }
            }
            self.listener = listener
            listener.start(queue: queue)
        } catch {
            onError?("Réseau indisponible : \(error.localizedDescription)")
        }
        if watchdog == nil {
            let timer = DispatchSource.makeTimerSource(queue: queue)
            timer.schedule(deadline: .now() + 1, repeating: 1)
            timer.setEventHandler { [weak self] in self?.dropSilent() }
            timer.resume()
            watchdog = timer
        }
    }

    private func dropSilent() {
        for client in clients.values {
            // Avant l'association, laisser le temps de taper le code sur le PC.
            if Date().timeIntervalSince(client.heard) > (client.authenticated ? 8 : 120) { close(client) }
        }
    }

    private func accept(_ connection: NWConnection) {
        let client = Client(connection)
        clients[ObjectIdentifier(client)] = client
        connection.stateUpdateHandler = { [weak self, weak client] state in
            guard let self, let client else { return }
            switch state {
            case .ready:
                self.send(.hello, json: Hello(id: self.id, name: self.name, nonce: client.nonce), to: client)
                self.receive(client)
            case .failed: self.close(client)
            default: break
            }
        }
        connection.start(queue: queue)
    }

    private func close(_ client: Client) {
        guard clients.removeValue(forKey: ObjectIdentifier(client)) != nil else { return }
        client.connection.cancel()
        if active === client {
            active = nil
            onPeer?(nil)
        }
    }

    private func receive(_ client: Client) {
        client.connection.receive(minimumIncompleteLength: 5, maximumLength: 5) { [weak self] head, _, _, error in
            guard let self else { return }
            guard error == nil, let head, head.count == 5 else { return self.close(client) }
            let length = head.prefix(4).reduce(0) { $0 << 8 | Int($1) }
            guard (1...4096).contains(length) else { return self.close(client) }
            let kind = Kind(rawValue: head[head.startIndex + 4])
            if length == 1 {
                self.handle(kind, Data(), client)
                return
            }
            client.connection.receive(minimumIncompleteLength: length - 1, maximumLength: length - 1) { body, _, _, error in
                guard error == nil, let body, body.count == length - 1 else { return self.close(client) }
                self.handle(kind, body, client)
            }
        }
    }

    private func handle(_ kind: Kind?, _ body: Data, _ client: Client) {
        client.heard = Date()
        if !client.authenticated {
            guard kind == .auth, let auth = try? JSONDecoder().decode(Auth.self, from: body) else { return close(client) }
            if let refusal = check(auth.mac, client.nonce) {
                send(.result, json: Result(ok: false, error: refusal), to: client) { self.close(client) }
                return
            }
            client.authenticated = true
            let previous = active
            active = client
            if let previous { close(previous) }
            send(.result, json: Result(ok: true, error: ""), to: client)
            send(.state, json: state, to: client)
            onPeer?(String((auth.name ?? "PC").prefix(40)))
        } else if kind == .ping {
            send(.ping, Data(), to: client)
        } else if kind == .control, let control = try? JSONDecoder().decode(Control.self, from: body) {
            onControl?(control)
        }
        receive(client)
    }

    private func check(_ given: String, _ nonce: String) -> String? {
        if Date() < lockedUntil { return "locked" }
        let key = SymmetricKey(data: Data(code.utf8))
        if let mac = Data(hex: given), HMAC<SHA256>.isValidAuthenticationCode(mac, authenticating: Data(nonce.utf8), using: key) {
            failures = 0
            return nil
        }
        failures += 1
        if failures >= 5 {
            failures = 0
            lockedUntil = Date().addingTimeInterval(30)
        }
        return "code"
    }

    private func flush(_ client: Client) {
        guard !client.sending, let body = client.pending else { return }
        client.pending = nil
        client.sending = true
        send(.frame, body, to: client) { [weak self] in
            client.sending = false
            self?.flush(client)
        }
    }

    private func send<T: Encodable>(_ kind: Kind, json: T, to client: Client, done: (() -> Void)? = nil) {
        guard let body = try? JSONEncoder().encode(json) else { return }
        send(kind, body, to: client, done: done)
    }

    private func send(_ kind: Kind, _ body: Data, to client: Client, done: (() -> Void)? = nil) {
        var message = withUnsafeBytes(of: UInt32(body.count + 1).bigEndian) { Data($0) }
        message.append(kind.rawValue)
        message.append(body)
        client.connection.send(content: message, completion: .contentProcessed { [weak self] error in
            if error != nil { self?.close(client) } else { done?() }
        })
    }
}

extension Data {
    var hex: String { map { String(format: "%02x", $0) }.joined() }

    init?(hex: String) {
        let digits = Array(hex.utf8)
        guard digits.count % 2 == 0 else { return nil }
        var bytes = [UInt8]()
        for i in stride(from: 0, to: digits.count, by: 2) {
            guard let byte = UInt8(String(decoding: digits[i...i + 1], as: UTF8.self), radix: 16) else { return nil }
            bytes.append(byte)
        }
        self.init(bytes)
    }
}
