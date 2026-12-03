import AppKit
import ApplicationServices
import ServiceManagement
import UserNotifications

/// Italian or English, following the language chosen in PadNook (sent by the server).
var english = !(Locale.preferredLanguages.first ?? "").hasPrefix("it")
func t(_ it: String, _ en: String) -> String { english ? en : it }

@main
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    static func main() {
        let app = NSApplication.shared
        let delegate = AppDelegate()
        app.delegate = delegate
        app.run()
    }

    private let server = ServerProcess()
    private var statusItem: NSStatusItem!
    private let menu = NSMenu()

    private(set) var port = 0
    private(set) var editorKey = ""
    private var version = ""
    private var dataFolder = ""
    private var startError: String?
    private var ready = false
    private var restarts: [Date] = []
    private var quitting = false
    /// Whether the server (the process that presses keys) may control the Mac.
    private var serverTrusted = true
    private var settingsShown = false

    private var editor: EditorWindowController?
    private var pairing: PairingWindowController?

    // MARK: Startup

    func applicationDidFinishLaunching(_ notification: Notification) {
        // One PadNook per user.
        let others = NSRunningApplication.runningApplications(withBundleIdentifier: Bundle.main.bundleIdentifier ?? "")
            .filter { $0 != NSRunningApplication.current }
        if let other = others.first {
            other.activate(options: [])
            NSApp.terminate(nil)
            return
        }

        NSApp.setActivationPolicy(.accessory)
        NSApp.mainMenu = makeMainMenu()

        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if let button = statusItem.button {
            let image = NSImage(systemSymbolName: "square.grid.2x2", accessibilityDescription: "PadNook")
            image?.isTemplate = true
            button.image = image
        }
        menu.delegate = self
        statusItem.menu = menu
        rebuildMenu()

        server.onEvent = { [weak self] ev in self?.handle(ev) }
        server.onExit = { [weak self] code in self?.serverExited(code) }
        startServer()

        let ws = NSWorkspace.shared.notificationCenter
        ws.addObserver(self, selector: #selector(appActivated(_:)), name: NSWorkspace.didActivateApplicationNotification, object: nil)

        UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound]) { _, _ in }
    }

    func applicationWillTerminate(_ notification: Notification) {
        quitting = true
        server.stop()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }

    private func startServer() {
        ready = false
        do {
            try server.start()
        } catch {
            startError = t("Impossibile avviare il server: ", "Unable to start the server: ") + error.localizedDescription
            rebuildMenu()
        }
    }

    private func serverExited(_ code: Int32) {
        guard !quitting else { return }
        ready = false
        if code == 2 {
            // Another PadNook server is running for this user (e.g. started by hand).
            startError = t("Un altro PadNook è già in esecuzione", "Another PadNook is already running")
            rebuildMenu()
            return
        }
        // Restart after a crash, but not in a loop.
        let now = Date()
        restarts = restarts.filter { now.timeIntervalSince($0) < 600 } + [now]
        if restarts.count > 5 {
            startError = t("Il server si è chiuso più volte: guarda i log nella cartella dei dati", "The server keeps closing: check the logs in the data folder")
            rebuildMenu()
            return
        }
        let delay = [1.0, 5.0, 30.0][min(restarts.count - 1, 2)]
        DispatchQueue.main.asyncAfter(deadline: .now() + delay) { [weak self] in self?.startServer() }
        rebuildMenu()
    }

    // MARK: Events from the server

    private func handle(_ ev: [String: Any]) {
        switch ev["ev"] as? String {
        case "ready":
            port = ev["port"] as? Int ?? 0
            editorKey = ev["key"] as? String ?? ""
            version = ev["version"] as? String ?? ""
            dataFolder = ev["data"] as? String ?? ""
            english = ev["english"] as? Bool ?? english
            startError = ev["error"] as? String
            serverTrusted = ev["accessibility"] as? Bool ?? true
            ready = true
            NSApp.mainMenu = makeMainMenu()
            rebuildMenu()
            sendFrontApp(NSWorkspace.shared.frontmostApplication)
            editor?.serverRestarted(port: port, key: editorKey)
            if ev["firstRun"] as? Bool == true { showPairing() }
            if ev["accessibility"] as? Bool == false && ev["firstRun"] as? Bool == true { askAccessibility() }
        case "pair":
            pairing?.update(with: ev)
        case "timer":
            notify(title: ev["title"] as? String ?? "Timer", body: t("Tempo scaduto", "Time is up"))
        case "accessibility":
            serverTrusted = ev["trusted"] as? Bool ?? false
            rebuildMenu()
            if !serverTrusted && !settingsShown {
                settingsShown = true
                openAccessibilitySettings()
            }
        default:
            break
        }
    }

    func sendToServer(_ message: [String: Any]) { server.send(message) }

    // MARK: Frontmost app (auto profiles)

    @objc private func appActivated(_ note: Notification) {
        sendFrontApp(note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication)
    }

    private func sendFrontApp(_ app: NSRunningApplication?) {
        guard let app, app != NSRunningApplication.current else { return }
        server.send([
            "cmd": "front",
            "pid": Int(app.processIdentifier),
            "path": app.bundleURL?.path ?? app.executableURL?.path ?? "",
            "name": app.localizedName ?? "",
        ])
    }

    // MARK: Menu

    func menuNeedsUpdate(_ menu: NSMenu) { rebuildMenu() }

    private func rebuildMenu() {
        menu.removeAllItems()
        let status: String
        if let startError { status = startError }
        else if ready { status = "PadNook \(version) · " + t("porta \(port)", "port \(port)") }
        else { status = t("PadNook si sta avviando…", "PadNook is starting…") }
        let head = NSMenuItem(title: status, action: nil, keyEquivalent: "")
        head.isEnabled = false
        menu.addItem(head)
        menu.addItem(.separator())

        let open = item(t("Apri editor", "Open editor"), #selector(openEditor), "e")
        open.isEnabled = ready
        menu.addItem(open)
        let pair = item(t("Collega un dispositivo…", "Connect a device…"), #selector(showPairing), "")
        pair.isEnabled = ready
        menu.addItem(pair)

        if !serverTrusted || !AXIsProcessTrusted() {
            menu.addItem(.separator())
            menu.addItem(item(t("Consenti il controllo del Mac…", "Allow control of the Mac…"), #selector(askAccessibility), ""))
        }

        menu.addItem(.separator())
        let login = item(t("Apri all'accesso", "Open at login"), #selector(toggleLogin), "")
        login.state = SMAppService.mainApp.status == .enabled ? .on : .off
        menu.addItem(login)
        let folder = item(t("Mostra la cartella dei dati", "Show the data folder"), #selector(openDataFolder), "")
        folder.isEnabled = !dataFolder.isEmpty
        menu.addItem(folder)
        menu.addItem(.separator())
        menu.addItem(item(t("Esci da PadNook", "Quit PadNook"), #selector(quit), "q"))
    }

    private func item(_ title: String, _ action: Selector, _ key: String) -> NSMenuItem {
        let i = NSMenuItem(title: title, action: action, keyEquivalent: key)
        i.target = self
        return i
    }

    /// The app menu bar shown while the editor is open; it also makes ⌘C/⌘V/⌘Z work in the editor.
    private func makeMainMenu() -> NSMenu {
        let main = NSMenu()
        let appItem = NSMenuItem()
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: t("Informazioni su PadNook", "About PadNook"), action: #selector(NSApplication.orderFrontStandardAboutPanel(_:)), keyEquivalent: "")
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: t("Nascondi PadNook", "Hide PadNook"), action: #selector(NSApplication.hide(_:)), keyEquivalent: "h")
        appMenu.addItem(.separator())
        let q = NSMenuItem(title: t("Esci da PadNook", "Quit PadNook"), action: #selector(quit), keyEquivalent: "q")
        q.target = self
        appMenu.addItem(q)
        appItem.submenu = appMenu
        main.addItem(appItem)

        let editItem = NSMenuItem()
        let edit = NSMenu(title: t("Modifica", "Edit"))
        edit.addItem(withTitle: t("Annulla", "Undo"), action: Selector(("undo:")), keyEquivalent: "z")
        let redo = NSMenuItem(title: t("Ripeti", "Redo"), action: Selector(("redo:")), keyEquivalent: "z")
        redo.keyEquivalentModifierMask = [.command, .shift]
        edit.addItem(redo)
        edit.addItem(.separator())
        edit.addItem(withTitle: t("Taglia", "Cut"), action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        edit.addItem(withTitle: t("Copia", "Copy"), action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: t("Incolla", "Paste"), action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        edit.addItem(withTitle: t("Seleziona tutto", "Select All"), action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        editItem.submenu = edit
        main.addItem(editItem)

        let windowItem = NSMenuItem()
        let window = NSMenu(title: t("Finestra", "Window"))
        window.addItem(withTitle: t("Riduci nel Dock", "Minimize"), action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        window.addItem(withTitle: t("Chiudi", "Close"), action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        windowItem.submenu = window
        main.addItem(windowItem)
        NSApp.windowsMenu = window
        return main
    }

    // MARK: Actions

    @objc func openEditor() {
        guard ready else { return }
        if editor == nil {
            editor = EditorWindowController(port: port, key: editorKey)
            editor?.onClose = { [weak self] in
                self?.editor = nil
                self?.updateDockPresence()
            }
        }
        showWindow(editor!.window)
    }

    @objc func showPairing() {
        guard ready else { return }
        if pairing == nil {
            pairing = PairingWindowController(request: { [weak self] fresh in
                self?.server.send(["cmd": fresh ? "pairNew" : "pair"])
            })
            pairing?.onOpenEditor = { [weak self] in self?.openEditor() }
            pairing?.onClose = { [weak self] in
                self?.pairing = nil
                self?.updateDockPresence()
            }
        }
        showWindow(pairing!.window)
        pairing?.refresh()
    }

    private func showWindow(_ window: NSWindow?) {
        guard let window else { return }
        // With a window open PadNook shows in the Dock and has its menu bar, like a normal app.
        NSApp.setActivationPolicy(.regular)
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    private func updateDockPresence() {
        if editor == nil && pairing == nil { NSApp.setActivationPolicy(.accessory) }
    }

    @objc func askAccessibility() {
        // The server asks for itself: the entry macOS adds to the list is the process that presses the keys.
        if ready { server.send(["cmd": "askAccessibility"]) }
        let options = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
        let shellTrusted = AXIsProcessTrustedWithOptions(options)
        if shellTrusted && serverTrusted { return }
        openAccessibilitySettings()
    }

    private func openAccessibilitySettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    @objc private func toggleLogin() {
        do {
            if SMAppService.mainApp.status == .enabled { try SMAppService.mainApp.unregister() }
            else { try SMAppService.mainApp.register() }
        } catch {
            let alert = NSAlert()
            alert.messageText = t("Impossibile cambiare l'apertura all'accesso", "Unable to change Open at login")
            alert.informativeText = error.localizedDescription
            alert.runModal()
        }
        rebuildMenu()
    }

    @objc private func openDataFolder() {
        NSWorkspace.shared.open(URL(fileURLWithPath: dataFolder))
    }

    @objc private func quit() {
        NSApp.terminate(nil)
    }

    private func notify(title: String, body: String) {
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        content.sound = .default
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil))
    }
}
