import AppKit
import CoreImage.CIFilterBuiltins

/// "Connect a device": QR code, address and pairing code, like the Windows tray window.
/// The server owns the code; this window asks for it ("pair" / "pairNew") and shows what comes back.
final class PairingWindowController: NSWindowController, NSWindowDelegate {
    var onClose: (() -> Void)?
    var onOpenEditor: (() -> Void)?

    private let request: (Bool) -> Void
    private var addresses: [(url: String, name: String)] = []
    private var code = ""
    private var expires = Date.distantPast
    private var timer: Timer?
    private var waiting = false

    // Palette mirrored from webapp/src/styles.css
    private static let bg = NSColor(hex: 0x0f1012)
    private static let text = NSColor(hex: 0xecedf0)
    private static let text2 = NSColor(hex: 0xa9abb2)
    private static let muted = NSColor(hex: 0x7d7f87)
    private static let ok = NSColor(hex: 0x3fbf72)
    private static let width: CGFloat = 340

    private let qr = NSImageView()
    private let network = NSPopUpButton()
    private let address = NSButton()
    private let codeLabel = NSTextField(labelWithString: "––– –––")
    private let expiry = NSTextField(labelWithString: "")
    private let status = NSTextField(wrappingLabelWithString: "")

    init(request: @escaping (Bool) -> Void) {
        self.request = request
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: Self.width + 40, height: 600),
                              styleMask: [.titled, .closable, .miniaturizable],
                              backing: .buffered, defer: false)
        window.title = t("PadNook – Collega un dispositivo", "PadNook – Connect a device")
        window.appearance = NSAppearance(named: .darkAqua)
        window.backgroundColor = Self.bg
        window.isReleasedWhenClosed = false
        super.init(window: window)
        window.delegate = self
        build()
        window.center()
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    private func build() {
        let title = NSTextField(labelWithString: t("Collega un dispositivo", "Connect a device"))
        title.font = .systemFont(ofSize: 18, weight: .medium)
        title.textColor = Self.text

        let intro = NSTextField(wrappingLabelWithString: t(
            "Inquadra il QR code con la fotocamera di iPhone o iPad. Il dispositivo deve essere sulla stessa rete Wi-Fi del Mac.",
            "Scan the QR code with the camera of your iPhone or iPad. The device must be on the same Wi-Fi network as the Mac."))
        intro.textColor = Self.text2
        intro.preferredMaxLayoutWidth = Self.width

        // QR on a white card: the quiet zone must stay light for scanning.
        let card = NSView()
        card.wantsLayer = true
        card.layer?.backgroundColor = NSColor.white.cgColor
        card.layer?.cornerRadius = 12
        qr.imageScaling = .scaleProportionallyUpOrDown
        qr.translatesAutoresizingMaskIntoConstraints = false
        card.addSubview(qr)
        card.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            card.widthAnchor.constraint(equalToConstant: Self.width),
            card.heightAnchor.constraint(equalToConstant: 292),
            qr.widthAnchor.constraint(equalToConstant: 264),
            qr.heightAnchor.constraint(equalToConstant: 264),
            qr.centerXAnchor.constraint(equalTo: card.centerXAnchor),
            qr.centerYAnchor.constraint(equalTo: card.centerYAnchor),
        ])

        network.target = self
        network.action = #selector(networkChanged)
        network.translatesAutoresizingMaskIntoConstraints = false
        network.widthAnchor.constraint(equalToConstant: Self.width).isActive = true

        address.isBordered = false
        address.target = self
        address.action = #selector(copyAddress)
        address.toolTip = t("Copia l'indirizzo", "Copy the address")
        address.contentTintColor = NSColor(hex: 0x4a7dff)
        address.font = .monospacedSystemFont(ofSize: 13, weight: .regular)

        let codeHint = NSTextField(labelWithString: t("Per l'app aggiunta alla schermata Home", "For the app added to the Home Screen"))
        codeHint.textColor = Self.muted
        codeLabel.font = .monospacedDigitSystemFont(ofSize: 34, weight: .medium)
        codeLabel.textColor = Self.text
        expiry.textColor = Self.muted
        expiry.font = .monospacedDigitSystemFont(ofSize: 12, weight: .regular)
        status.textColor = Self.ok
        status.preferredMaxLayoutWidth = Self.width

        let newCode = NSButton(title: t("Nuovo codice", "New code"), target: self, action: #selector(newCodeTapped))
        let copy = NSButton(title: t("Copia indirizzo", "Copy address"), target: self, action: #selector(copyAddress))
        let editor = NSButton(title: t("Apri editor", "Open editor"), target: self, action: #selector(openEditor))
        editor.keyEquivalent = "\r"
        for b in [newCode, copy, editor] { b.bezelStyle = .rounded; b.controlSize = .large }
        let buttons = NSStackView(views: [newCode, copy, editor])
        buttons.spacing = 8
        buttons.distribution = .fillEqually
        buttons.translatesAutoresizingMaskIntoConstraints = false
        buttons.widthAnchor.constraint(equalToConstant: Self.width).isActive = true

        let stack = NSStackView(views: [
            title, intro, card,
            caption(t("Rete", "Network")), network,
            caption(t("Indirizzo", "Address")), address,
            caption(t("Codice di accoppiamento", "Pairing code")), codeHint, codeLabel, expiry, status,
            buttons,
        ])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 4
        stack.edgeInsets = NSEdgeInsets(top: 20, left: 20, bottom: 20, right: 20)
        stack.setCustomSpacing(16, after: intro)
        stack.setCustomSpacing(16, after: card)
        stack.setCustomSpacing(12, after: network)
        stack.setCustomSpacing(12, after: address)
        stack.setCustomSpacing(20, after: status)
        stack.translatesAutoresizingMaskIntoConstraints = false

        let content = NSView()
        content.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            stack.trailingAnchor.constraint(equalTo: content.trailingAnchor),
            stack.topAnchor.constraint(equalTo: content.topAnchor),
            stack.bottomAnchor.constraint(equalTo: content.bottomAnchor),
        ])
        window!.contentView = content
        render()
    }

    private func caption(_ s: String) -> NSTextField {
        let l = NSTextField(labelWithString: s)
        l.font = .systemFont(ofSize: 12, weight: .medium)
        l.textColor = Self.muted
        return l
    }

    // MARK: Data from the server

    /// Asks the server for the current code (it stays the same until it expires or is used).
    func refresh() {
        request(false)
        startTimer()
    }

    /// The server's "pair" event: { urls: [{url, name}], code, expiresInSec, paired? }.
    func update(with ev: [String: Any]) {
        waiting = false
        if let list = ev["urls"] as? [[String: Any]] {
            let fresh = list.compactMap { d -> (url: String, name: String)? in
                guard let u = d["url"] as? String else { return nil }
                return (u, d["name"] as? String ?? "")
            }
            if fresh.map(\.url) != addresses.map(\.url) {
                let previous = selectedURL
                addresses = fresh
                network.removeAllItems()
                if addresses.isEmpty {
                    network.addItem(withTitle: t("Nessuna rete locale trovata", "No local network found"))
                } else {
                    for a in addresses {
                        let host = URL(string: a.url)?.host ?? a.url
                        network.addItem(withTitle: a.name.isEmpty ? host : "\(host)  (\(a.name))")
                    }
                    if let previous, let i = addresses.firstIndex(where: { $0.url == previous }) { network.selectItem(at: i) }
                }
            }
        }
        if let c = ev["code"] as? String { code = c }
        if let s = ev["expiresInSec"] as? Double { expires = Date().addingTimeInterval(s) }
        else if let s = ev["expiresInSec"] as? Int { expires = Date().addingTimeInterval(Double(s)) }
        if ev["paired"] as? Bool == true {
            status.stringValue = t("Dispositivo associato. Nuovo codice generato.", "Device paired. New code generated.")
        }
        render()
    }

    private var selectedURL: String? {
        let i = network.indexOfSelectedItem
        return addresses.indices.contains(i) ? addresses[i].url : addresses.first?.url
    }

    private func render() {
        let base = selectedURL ?? ""
        address.title = base.isEmpty ? "–" : base
        if code.count == 6 {
            codeLabel.stringValue = "\(code.prefix(3)) \(code.suffix(3))"
            qr.image = base.isEmpty ? nil : Self.qrImage("\(base)/#pair=\(code)")
        } else {
            codeLabel.stringValue = "––– –––"
            qr.image = nil
        }
        tick()
    }

    private func startTimer() {
        guard timer == nil else { return }
        let t = Timer(timeInterval: 1, repeats: true) { [weak self] _ in self?.tick() }
        RunLoop.main.add(t, forMode: .common)
        timer = t
    }

    private func tick() {
        guard !code.isEmpty else { expiry.stringValue = ""; return }
        let left = Int(expires.timeIntervalSinceNow.rounded(.down))
        if left <= 0 {
            expiry.stringValue = ""
            if !waiting { waiting = true; request(true) }
            return
        }
        expiry.stringValue = String(format: t("Valido ancora %d:%02d · si usa una sola volta", "Valid for %d:%02d · single use"), left / 60, left % 60)
    }

    private static func qrImage(_ text: String) -> NSImage? {
        let filter = CIFilter.qrCodeGenerator()
        filter.message = Data(text.utf8)
        filter.correctionLevel = "M"
        guard let output = filter.outputImage else { return nil }
        // Integer scale with no smoothing keeps the modules sharp.
        let scaled = output.transformed(by: CGAffineTransform(scaleX: 12, y: 12))
        let rep = NSCIImageRep(ciImage: scaled)
        let image = NSImage(size: rep.size)
        image.addRepresentation(rep)
        return image
    }

    // MARK: Actions

    @objc private func networkChanged() { render() }

    @objc private func newCodeTapped() {
        status.stringValue = ""
        waiting = true
        request(true)
    }

    @objc private func copyAddress() {
        guard let url = selectedURL else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(url, forType: .string)
        status.stringValue = t("Indirizzo copiato negli appunti.", "Address copied to the clipboard.")
    }

    @objc private func openEditor() { onOpenEditor?() }

    func windowWillClose(_ notification: Notification) {
        timer?.invalidate()
        timer = nil
        onClose?()
    }
}

extension NSColor {
    convenience init(hex: UInt32) {
        self.init(srgbRed: CGFloat((hex >> 16) & 0xff) / 255, green: CGFloat((hex >> 8) & 0xff) / 255, blue: CGFloat(hex & 0xff) / 255, alpha: 1)
    }
}
