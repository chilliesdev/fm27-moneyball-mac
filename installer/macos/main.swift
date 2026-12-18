import AppKit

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

func install(_ setup: Installation) -> Bool {
    let progress = NSAlert()
    progress.messageText = "Installing Moneyball \(version)"
    progress.informativeText = "Preparing the private Python runtime and checking the scouting worker…"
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
        let result = Result { try setup.install() }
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
        if !setup.hasLoader {
            let choice = prompt("Set up FM27 BepInEx",
                "Download the Apple silicon ZIP and select Slow Download for free access. Unzip it and put the FM27-BepInEx folder beside fm.app. Then select Check Again.",
                ["Check Again", "Download BepInEx", "Show Game Folder", "Choose Folder…", "Cancel"])
            switch choice {
            case 1: workspace.open(URL(string: "https://sortitoutsi.net/media/3998550/download")!)
            case 2: workspace.open(game)
            case 3: if let selected = chooseGame() { game = selected }
            case 0: break
            default: return
            }
            continue
        }
        let action = prompt("Install Moneyball \(version)",
            "Install the plugin and its private Python runtime for this Mac user. Existing Moneyball settings and saves stay in place.\n\n\(game.path)",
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
        guard install(setup) else { return }
        if prompt("Moneyball \(version) installed",
            "If you already use BepInEx, start FM27 through Steam and select MONEYBALL in a career.\n\nFor a new BepInEx setup, copy the launch option below. Paste it in Steam → Football Manager 27 → Properties → General → Launch Options before starting the game.\n\n\(setup.launchOption)",
            ["Done", "Copy Launch Option"]) == 1 {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(setup.launchOption, forType: .string)
        }
        return
    }
}

start()
