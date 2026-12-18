import Foundation
import CryptoKit

struct InstallError: LocalizedError {
    let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}

struct Installation {
    static let version = "5.8.3"
    static let plugin = "FM27MoneyballButton.dll"
    static let gameID = "com.SportsInteractive.FootballManager27"
    let game: URL
    let support: URL
    let resources: URL
    private var files: FileManager { .default }
    private var loader: URL { game.appendingPathComponent("FM27-BepInEx") }
    private var launcher: URL { loader.appendingPathComponent("run_fm27_bepinex.sh") }
    private var plugins: URL { loader.appendingPathComponent("BepInEx/plugins") }
    var launchOption: String { "\"\(launcher.path)\" %command%" }

    var hasGame: Bool {
        let info = game.appendingPathComponent("fm.app/Contents/Info.plist")
        return (NSDictionary(contentsOf: info)?["CFBundleIdentifier"] as? String) == Self.gameID
    }

    static let packageName = "FM27-BepInEx-macOS-arm64-20261202.zip"
    static let packageSHA256 = "3e51b8a93d66991c13af2fe2d411b5cf6b7b4f43253fca0d9885b134d420d879"
    static let packageSize = 32161142
    var loaderExists: Bool { files.fileExists(atPath: loader.path) }

    func package(in downloads: URL) -> URL? {
        for location in [resources, downloads] {
            let file = location.appendingPathComponent(Self.packageName)
            if let info = try? file.resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey]),
               info.isRegularFile == true, info.fileSize == Self.packageSize { return file }
        }
        return nil
    }

    var hasLoader: Bool {
        ["run_fm27_bepinex.sh", "fm27_doorstop.dylib", "BepInEx/core/BepInEx.Unity.IL2CPP.dll",
         "BepInEx/patchers/FM27HookFix.dll", "dotnet/libcoreclr.dylib"].allSatisfy {
            files.isReadableFile(atPath: loader.appendingPathComponent($0).path)
        }
    }

    private func run(_ executable: URL, _ arguments: [String], failure: String) throws {
        let process = Process()
        process.executableURL = executable
        process.arguments = arguments
        process.standardInput = FileHandle.nullDevice
        process.environment = ["PATH": "/usr/bin:/bin", "HOME": NSHomeDirectory(), "PYTHONNOUSERSITE": "1"]
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw InstallError(failure) }
    }

    // Keep the interpreter and scripts together. A new build never changes
    // the previous runtime. All builds share one writable season archive.
    private func runtime() throws -> URL {
        let archive = resources.appendingPathComponent("runtime.tar.gz")
        let digest = SHA256.hash(data: try Data(contentsOf: archive, options: .mappedIfSafe))
        let key = digest.prefix(10).map { String(format: "%02x", $0) }.joined()
        let target = support.appendingPathComponent("\(Self.version)-\(key)")
        let seasons = support.appendingPathComponent("seasons")
        try files.createDirectory(at: seasons, withIntermediateDirectories: true)
        if files.fileExists(atPath: target.path) {
            try checkWorker(in: target)
        } else {
            let stage = support.appendingPathComponent(UUID().uuidString)
            try files.createDirectory(at: stage, withIntermediateDirectories: false)
            defer { try? files.removeItem(at: stage) }
            try run(URL(fileURLWithPath: "/usr/bin/tar"), ["-xzf", archive.path, "-C", stage.path],
                    failure: "Cannot unpack Moneyball. Check available space and download the installer again.")
            try files.createSymbolicLink(at: stage.appendingPathComponent("scouting/seasons"),
                                         withDestinationURL: seasons)
            try checkWorker(in: stage)
            try files.moveItem(at: stage, to: target)
        }
        return target
    }

    private func checkWorker(in runtime: URL) throws {
        let python = runtime.appendingPathComponent("python/bin/python3.14")
        let worker = runtime.appendingPathComponent("scouting/live_scout.py")
        // Verify native extensions, dependencies and worker startup before
        // touching the game. The worker exits on EOF without opening a save.
        let failure = "The bundled Python worker could not start. Check macOS permissions and available disk space."
        try run(python, ["-I", "-c", "import fmsave, compression.zstd, PIL.Image"], failure: failure)
        try run(python, ["-u", worker.path], failure: failure)
    }

    func install(package: URL? = nil) throws {
        guard hasGame else { throw InstallError("Select the FM27 folder containing fm.app.") }
        guard game.path.rangeOfCharacter(from: CharacterSet(charactersIn: "\"$`\\").union(.newlines)) == nil,
              support.path.rangeOfCharacter(from: .newlines) == nil else {
            throw InstallError("Choose a Steam folder without double quotes, dollar signs, backticks, backslashes or line breaks.")
        }
        if hasLoader {
            try installPlugin()
            return
        }
        guard !loaderExists else {
            throw InstallError("FM27-BepInEx is incomplete. Back it up and move it out of the game folder first.")
        }
        guard let package else { throw InstallError("Choose the FM27 BepInEx ZIP.") }

        // Verify a private copy before extraction. Publish the entire folder in
        // one move, only after both the loader and the worker pass their checks.
        let stage = game.appendingPathComponent(".moneyball-\(UUID().uuidString)")
        try files.createDirectory(at: stage, withIntermediateDirectories: false,
                                  attributes: [.posixPermissions: 0o700])
        defer { try? files.removeItem(at: stage) }
        let archive = stage.appendingPathComponent(Self.packageName)
        let metadata = try package.resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey, .isSymbolicLinkKey])
        guard metadata.isRegularFile == true, metadata.isSymbolicLink != true,
              metadata.fileSize == Self.packageSize else { throw InstallError(Self.invalidPackage) }
        try files.copyItem(at: package, to: archive)
        let digest = SHA256.hash(data: try Data(contentsOf: archive, options: .mappedIfSafe))
        guard digest.map({ String(format: "%02x", $0) }).joined() == Self.packageSHA256 else {
            throw InstallError(Self.invalidPackage)
        }
        try run(URL(fileURLWithPath: "/usr/bin/ditto"), ["-x", "-k", archive.path, stage.path],
                failure: "Cannot unpack BepInEx. Check free space and download the ZIP again.")
        let prepared = Installation(game: stage, support: support, resources: resources)
        guard prepared.hasLoader else { throw InstallError(Self.invalidPackage) }
        try prepared.installPlugin()
        try files.moveItem(at: prepared.loader, to: loader)
    }

    private static let invalidPackage = "Use the original \(packageName) from Sortitoutsi. The selected file does not match the tested package."

    private func installPlugin() throws {
        let launcherType = try launcher.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
        guard launcherType.isRegularFile == true, launcherType.isSymbolicLink != true else {
            throw InstallError("Use the original FM27 BepInEx launcher.")
        }
        let binary = try Data(contentsOf: resources.appendingPathComponent(Self.plugin))
        guard binary.starts(with: [0x4d, 0x5a]) else { throw InstallError("Invalid Moneyball plugin.") }
        let runtime = try runtime()
        let python = runtime.appendingPathComponent("python/bin/python3.14")
        let worker = runtime.appendingPathComponent("scouting/live_scout.py")
        if !files.isExecutableFile(atPath: launcher.path) {
            let mode = try files.attributesOfItem(atPath: launcher.path)[.posixPermissions] as? Int ?? 0o644
            try files.setAttributes([.posixPermissions: mode | 0o100], ofItemAtPath: launcher.path)
        }
        try files.createDirectory(at: plugins, withIntermediateDirectories: true)
        let config = plugins.appendingPathComponent("moneyball.config.txt")
        let previous = files.fileExists(atPath: config.path) ? try Data(contentsOf: config) : nil
        let settings = "python=\(python.path)\nworker=\(worker.path)\n"
        try Data(settings.utf8).write(to: config, options: .atomic)
        do {
            try binary.write(to: plugins.appendingPathComponent(Self.plugin), options: .atomic)
        } catch {
            if let previous {
                try previous.write(to: config, options: .atomic)
            } else {
                try files.removeItem(at: config)
            }
            throw error
        }
    }
}
