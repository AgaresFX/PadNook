import AppKit
import UniformTypeIdentifiers
import WebKit

/// The editor as a Mac window: the webapp editor in a WKWebView, signed in with the server's per-process key
/// (no pairing, no PIN). A small bridge gives the page what the Windows WebView2 host gives it: the
/// `window.chrome.webview` messages, used for the Finder "Open" panel.
final class EditorWindowController: NSWindowController, NSWindowDelegate, WKNavigationDelegate, WKUIDelegate, WKScriptMessageHandler {
    var onClose: (() -> Void)?

    private var port: Int
    private var key: String
    private var webView: WKWebView!
    private var origin: String { "http://localhost:\(port)" }

    init(port: Int, key: String) {
        self.port = port
        self.key = key
        let screen = NSScreen.main?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let size = NSSize(width: min(1480, screen.width * 0.9), height: min(940, screen.height * 0.9))
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: size),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: false)
        window.title = "PadNook – Editor"
        window.minSize = NSSize(width: 900, height: 600)
        window.appearance = NSAppearance(named: .darkAqua)
        window.backgroundColor = NSColor(red: 14 / 255, green: 15 / 255, blue: 19 / 255, alpha: 1)
        window.isReleasedWhenClosed = false
        window.setFrameAutosaveName("PadNookEditor")
        if !window.setFrameUsingName("PadNookEditor") { window.center() }
        super.init(window: window)
        window.delegate = self
        buildWebView()
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    private func buildWebView() {
        let config = WKWebViewConfiguration()
        let content = WKUserContentController()
        content.addUserScript(WKUserScript(source: bridgeScript(), injectionTime: .atDocumentStart, forMainFrameOnly: true))
        content.add(self, name: "padnook")
        config.userContentController = content
        config.websiteDataStore = .default()

        webView = WKWebView(frame: window!.contentView!.bounds, configuration: config)
        webView.autoresizingMask = [.width, .height]
        webView.navigationDelegate = self
        webView.uiDelegate = self
        webView.setValue(false, forKey: "drawsBackground")
        window!.contentView!.addSubview(webView)
        load()
    }

    private func load() {
        if let url = URL(string: "\(origin)/?desktop=1") { webView.load(URLRequest(url: url)) }
    }

    /// The server was restarted: new key (and maybe port), so the page is set up again.
    func serverRestarted(port: Int, key: String) {
        guard port != self.port || key != self.key else { return }
        self.port = port
        self.key = key
        webView.configuration.userContentController.removeAllUserScripts()
        webView.configuration.userContentController.addUserScript(WKUserScript(source: bridgeScript(), injectionTime: .atDocumentStart, forMainFrameOnly: true))
        load()
    }

    /// Same contract as the WebView2 host: window.__padnookDesktop = { key } and chrome.webview messages.
    private func bridgeScript() -> String {
        """
        if (location.origin === '\(origin)') {
          window.__padnookDesktop = { key: '\(key)' };
          (function () {
            const listeners = [];
            window.chrome = window.chrome || {};
            window.chrome.webview = {
              postMessage: (m) => window.webkit.messageHandlers.padnook.postMessage(m),
              addEventListener: (type, fn) => { if (type === 'message') listeners.push(fn); },
              removeEventListener: (type, fn) => { const i = listeners.indexOf(fn); if (i >= 0) listeners.splice(i, 1); },
            };
            window.__padnookDeliver = (data) => listeners.forEach((fn) => fn({ data }));
          })();
        }
        """
    }

    // MARK: Bridge: { id, cmd, ... } -> { id, result }

    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.frameInfo.request.url?.absoluteString.hasPrefix(origin) == true,
              let body = message.body as? [String: Any],
              let id = body["id"] as? Int else { return }
        switch body["cmd"] as? String {
        case "browse":
            browse(kind: body["kind"] as? String ?? "file", current: body["current"] as? String ?? "") { [weak self] path in
                self?.reply(id: id, result: path)
            }
        default:
            reply(id: id, result: nil)
        }
    }

    private func reply(id: Int, result: Any?) {
        let payload: [String: Any] = ["id": id, "result": result ?? NSNull()]
        guard let data = try? JSONSerialization.data(withJSONObject: payload),
              let json = String(data: data, encoding: .utf8) else { return }
        webView.evaluateJavaScript("window.__padnookDeliver && window.__padnookDeliver(\(json))")
    }

    private func browse(kind: String, current: String, done: @escaping (String?) -> Void) {
        let panel = NSOpenPanel()
        panel.canChooseFiles = kind != "folder"
        panel.canChooseDirectories = kind == "folder"
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = kind == "folder"
        switch kind {
        case "program":
            panel.message = t("Scegli un'app o un file", "Choose an app or a file")
            panel.directoryURL = URL(fileURLWithPath: "/Applications")
        case "sound":
            panel.message = t("Scegli un suono", "Choose a sound")
            panel.allowedContentTypes = [.audio]
        case "plugin":
            panel.message = t("Scegli un plugin da installare", "Choose a plugin to install")
            if let pdk = UTType(filenameExtension: "pdk") { panel.allowedContentTypes = [pdk] }
        case "folder":
            panel.message = t("Scegli una cartella", "Choose a folder")
        default:
            panel.message = t("Scegli un file", "Choose a file")
        }
        let expanded = (current.trimmingCharacters(in: .whitespaces) as NSString).expandingTildeInPath
        var isDir: ObjCBool = false
        if !expanded.isEmpty, FileManager.default.fileExists(atPath: expanded, isDirectory: &isDir) {
            panel.directoryURL = URL(fileURLWithPath: isDir.boolValue && !expanded.hasSuffix(".app") ? expanded : (expanded as NSString).deletingLastPathComponent)
        }
        panel.beginSheetModal(for: window!) { response in
            done(response == .OK ? panel.url?.path : nil)
        }
    }

    // MARK: Navigation: only PadNook's own pages stay in the window

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard let url = action.request.url else { return decisionHandler(.cancel) }
        if url.absoluteString == origin || url.absoluteString.hasPrefix(origin + "/") || url.scheme == "about" || url.scheme == "blob" || url.scheme == "data" {
            decisionHandler(.allow)
            return
        }
        decisionHandler(.cancel)
        openExternal(url)
    }

    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if let url = action.request.url { openExternal(url) }
        return nil
    }

    private func openExternal(_ url: URL) {
        guard url.scheme == "http" || url.scheme == "https" else { return }
        NSWorkspace.shared.open(url)
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        // The server may still be starting: try again shortly.
        DispatchQueue.main.asyncAfter(deadline: .now() + 1) { [weak self] in self?.load() }
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) { load() }

    // MARK: File inputs and dialogs of the page

    func webView(_ webView: WKWebView, runOpenPanelWith parameters: WKOpenPanelParameters, initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping ([URL]?) -> Void) {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = parameters.allowsDirectories
        panel.allowsMultipleSelection = parameters.allowsMultipleSelection
        panel.beginSheetModal(for: window!) { response in
            completionHandler(response == .OK ? panel.urls : nil)
        }
    }

    func webView(_ webView: WKWebView, runJavaScriptAlertPanelWithMessage message: String, initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping () -> Void) {
        let alert = NSAlert()
        alert.messageText = message
        alert.beginSheetModal(for: window!) { _ in completionHandler() }
    }

    func webView(_ webView: WKWebView, runJavaScriptConfirmPanelWithMessage message: String, initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping (Bool) -> Void) {
        let alert = NSAlert()
        alert.messageText = message
        alert.addButton(withTitle: "OK")
        alert.addButton(withTitle: t("Annulla", "Cancel"))
        alert.beginSheetModal(for: window!) { completionHandler($0 == .alertFirstButtonReturn) }
    }

    func webView(_ webView: WKWebView, runJavaScriptTextInputPanelWithPrompt prompt: String, defaultText: String?, initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping (String?) -> Void) {
        let alert = NSAlert()
        alert.messageText = prompt
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 280, height: 24))
        field.stringValue = defaultText ?? ""
        alert.accessoryView = field
        alert.addButton(withTitle: "OK")
        alert.addButton(withTitle: t("Annulla", "Cancel"))
        alert.beginSheetModal(for: window!) { completionHandler($0 == .alertFirstButtonReturn ? field.stringValue : nil) }
    }

    func windowWillClose(_ notification: Notification) {
        webView.configuration.userContentController.removeScriptMessageHandler(forName: "padnook")
        onClose?()
    }
}
