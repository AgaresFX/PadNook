import Foundation

/// The PadNook server (.NET, Contents/MacOS/PadNookServer) as a child process.
/// Both sides talk with one JSON object per line: events on its stdout, commands on its stdin.
final class ServerProcess {
    var onEvent: (([String: Any]) -> Void)?
    var onExit: ((Int32) -> Void)?

    private var process: Process?
    private var input: FileHandle?
    private var buffer = Data()

    var isRunning: Bool { process?.isRunning ?? false }

    func start() throws {
        let exe = Bundle.main.bundleURL.appendingPathComponent("Contents/MacOS/PadNookServer")
        let p = Process()
        p.executableURL = exe
        var env = ProcessInfo.processInfo.environment
        env["PADNOOK_SHELL"] = "1"
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
        p.environment = env

        let out = Pipe()
        let inp = Pipe()
        p.standardOutput = out
        p.standardInput = inp
        p.standardError = FileHandle.nullDevice

        out.fileHandleForReading.readabilityHandler = { [weak self] h in
            let chunk = h.availableData
            guard !chunk.isEmpty else {
                h.readabilityHandler = nil
                return
            }
            DispatchQueue.main.async { self?.consume(chunk) }
        }
        p.terminationHandler = { [weak self] proc in
            DispatchQueue.main.async {
                self?.process = nil
                self?.input = nil
                self?.onExit?(proc.terminationStatus)
            }
        }
        try p.run()
        process = p
        input = inp.fileHandleForWriting
    }

    private func consume(_ chunk: Data) {
        buffer.append(chunk)
        while let nl = buffer.firstIndex(of: 0x0A) {
            let line = buffer.subdata(in: buffer.startIndex..<nl)
            buffer.removeSubrange(buffer.startIndex...nl)
            guard !line.isEmpty,
                  let obj = try? JSONSerialization.jsonObject(with: line) as? [String: Any] else { continue }
            onEvent?(obj)
        }
    }

    func send(_ message: [String: Any]) {
        guard let input, let data = try? JSONSerialization.data(withJSONObject: message) else { return }
        var line = data
        line.append(0x0A)
        try? input.write(contentsOf: line)
    }

    /// Asks the server to stop and waits a little; kills it if it doesn't.
    func stop() {
        guard let p = process, p.isRunning else { return }
        p.terminationHandler = nil
        send(["cmd": "quit"])
        try? input?.close()
        let deadline = Date().addingTimeInterval(3)
        while p.isRunning && Date() < deadline { usleep(50_000) }
        if p.isRunning { p.terminate() }
        process = nil
    }
}
