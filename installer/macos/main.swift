import AppKit
import UniformTypeIdentifiers

let app = NSApplication.shared
app.setActivationPolicy(.regular)
app.finishLaunching()
app.activate(ignoringOtherApps: true)
let resources = Bundle.main.resourceURL!
let icon = NSImage(contentsOf: resources.appendingPathComponent("moneyball-icon.png"))
app.applicationIconImage = icon
let workspace = NSWorkspace.shared
let version = Installation.version

func prompt(_ title: String, _ detail: String, _ buttons: [String]) -> Int {
    let alert = NSAlert()
    alert.messageText = title
    alert.informativeText = detail
    if let icon { alert.icon = icon }
    for label in buttons {
        let button = alert.addButton(withTitle: label)
        if label == "Cancel" { button.keyEquivalent = "\u{1b}" }
    }
    return alert.runModal().rawValue - NSApplication.ModalResponse.alertFirstButtonReturn.rawValue
}

func chooseGame() -> URL? {
    let panel = NSOpenPanel()
    panel.title = "Choose the Football Manager 27 folder containing fm.app"
    panel.prompt = "Use folder"
    panel.canChooseDirectories = true
    panel.canChooseFiles = false
    panel.allowsMultipleSelection = false
    return panel.runModal() == .OK ? panel.url : nil
}

func getPackage(_ setup: Installation) -> URL? {
    let downloads = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
    if let found = setup.package(in: downloads) { return found }
    let alert = NSAlert()
    alert.messageText = "Get FM27 BepInEx"
    alert.informativeText = "Select Download BepInEx, then select Slow Download on Sortitoutsi. Leave the ZIP in Downloads. Moneyball will find it and install both parts together.\n\nIf your browser unzips files, keep the original ZIP or download it with automatic extraction off."
    alert.addButton(withTitle: "Download BepInEx")
    alert.addButton(withTitle: "Choose ZIP…")
    alert.addButton(withTitle: "Cancel").keyEquivalent = "\u{1b}"
    while true {
        let timer = Timer(timeInterval: 1, repeats: true) { _ in
            if app.modalWindow == alert.window, setup.package(in: downloads) != nil {
                app.stopModal(withCode: .OK)
            }
        }
        RunLoop.main.add(timer, forMode: .modalPanel)
        let action = alert.runModal()
        timer.invalidate()
        switch action {
        case .OK: return setup.package(in: downloads)
        case .alertFirstButtonReturn:
            workspace.open(URL(string: "https://sortitoutsi.net/media/3998550/download")!)
            alert.messageText = "Waiting for the BepInEx ZIP"
            alert.buttons[0].title = "Open Download Page"
        case .alertSecondButtonReturn:
            let panel = NSOpenPanel()
            panel.directoryURL = downloads
            panel.allowedContentTypes = [.zip]
            panel.title = "Select \(Installation.packageName)"
            if panel.runModal() == .OK { return panel.url }
        default: return nil
        }
    }
}

func steamRunning() -> Bool {
    workspace.runningApplications.contains {
        $0.bundleIdentifier == "com.valvesoftware.steam" || $0.executableURL?.lastPathComponent == "steam_osx"
    }
}

func copyOption(_ option: String) {
    NSPasteboard.general.clearContents()
    NSPasteboard.general.setString(option, forType: .string)
}

func finish(_ setup: Installation, steam: URL) {
    let title = "Moneyball \(version) installed"
    let play = "Start FM27 through Steam. The first BepInEx launch can take several minutes. Load a career and select MONEYBALL."
    var reason = "If BepInEx already works, select Done. Otherwise keep a copy of any existing options, then paste this option into Steam → Football Manager 27 → Properties → General → Launch Options."
    if let settings = SteamSettings(steam: steam, option: setup.launchOption) {
        if settings.configured {
            _ = prompt(title, play, ["Done"])
            return
        }
        let choice = prompt(title,
            "Set the FM27 launch option automatically? Quit Steam first. Moneyball will back up your Steam settings and add this command to FM27 only.\n\n\(setup.launchOption)",
            ["Set Launch Option", "Copy Instead", "Done"])
        if choice == 1 {
            copyOption(setup.launchOption)
            _ = prompt("Launch option copied", "Paste it into Steam → Football Manager 27 → Properties → General → Launch Options.", ["Done"])
            return
        }
        if choice != 0 { return }
        do {
            let backup = try settings.apply(steamRunning: steamRunning)
            _ = prompt("Steam is set up", "\(play)\n\nBackup saved in \(backup.path)", ["Done"])
            return
        } catch {
            reason = "\(error.localizedDescription)\n\nCopy the option into Steam → Football Manager 27 → Properties → General → Launch Options."
        }
    }
    if prompt(title, "\(reason)\n\n\(setup.launchOption)", ["Done", "Copy Launch Option"]) == 1 {
        copyOption(setup.launchOption)
    }
}

func install(_ setup: Installation, package: URL?) -> Bool {
    let progress = NSAlert()
    progress.messageText = "Installing Moneyball \(version)"
    progress.informativeText = "Checking BepInEx, the private Python runtime and the scouting worker…"
    if let icon { progress.icon = icon }
    let bar = NSProgressIndicator(frame: NSRect(x: 0, y: 0, width: 260, height: 14))
    bar.isIndeterminate = true
    bar.startAnimation(nil)
    progress.accessoryView = bar
    progress.addButton(withTitle: "Installing…").isEnabled = false
    let window = progress.window
    window.standardWindowButton(.closeButton)?.isEnabled = false
    let failure = NSAlert()
    failure.messageText = "Installation failed"
    DispatchQueue.global(qos: .userInitiated).async {
        let result = Result { try setup.install(package: package) }
        DispatchQueue.main.async {
            switch result {
            case .success: app.stopModal(withCode: .OK)
            case .failure(let error):
                failure.informativeText = error.localizedDescription
                app.stopModal(withCode: .abort)
            }
        }
    }
    if progress.runModal() == .OK { return true }
    failure.runModal()
    return false
}

func start() {
    let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
    var game = support.appendingPathComponent("Steam/steamapps/common/Football Manager 27")
    while true {
        let setup = Installation(game: game, support: support.appendingPathComponent("FM27 Moneyball"),
                                 resources: resources)
        if !setup.hasGame {
            guard prompt("Where is Football Manager 27?",
                         "In Steam, choose Manage → Browse local files. Select the folder containing fm.app.",
                         ["Choose Folder…", "Cancel"]) == 0, let selected = chooseGame() else { return }
            game = selected
            continue
        }
        if !setup.hasLoader && setup.loaderExists {
            if prompt("Incomplete FM27-BepInEx folder",
                "Moneyball will not replace this folder. Back it up and move it out of the game folder before trying again.\n\n\(game.path)",
                ["Show Game Folder", "Cancel"]) == 0 { workspace.open(game) }
            return
        }
        let components = setup.hasLoader ? "Keep your existing BepInEx installation." : "Set up FM27 BepInEx from the author’s ZIP."
        let action = prompt("Install Moneyball \(version)",
            "\(components) Install the plugin and its private Python runtime. For automatic launch setup, quit Steam first.\n\n\(game.path)",
            ["Install", "Choose Folder…", "Cancel"])
        if action == 1 {
            if let selected = chooseGame() { game = selected }
            continue
        }
        guard action == 0 else { return }
        if !NSRunningApplication.runningApplications(withBundleIdentifier: Installation.gameID).isEmpty {
            guard prompt("Quit FM27 first", "Save your progress and quit the game before installing Moneyball.",
                         ["Try Again", "Cancel"]) == 0 else { return }
            continue
        }
        var package: URL?
        if !setup.hasLoader {
            guard let selected = getPackage(setup) else { return }
            package = selected
            if !NSRunningApplication.runningApplications(withBundleIdentifier: Installation.gameID).isEmpty {
                continue
            }
        }
        guard install(setup, package: package) else { return }
        finish(setup, steam: support.appendingPathComponent("Steam"))
        return
    }
}

start()
