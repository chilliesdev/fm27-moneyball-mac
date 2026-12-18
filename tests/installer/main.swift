// Use the same engine as the app, but only inside a new temporary game folder.
import Foundation

let fm = FileManager.default
let root = fm.temporaryDirectory.appendingPathComponent("Moneyball test " + UUID().uuidString)
let game = root.appendingPathComponent("External Steam/Football Manager 27")
let support = root.appendingPathComponent("Application Support/FM27 Moneyball")
let assets = URL(fileURLWithPath: CommandLine.arguments[1])
let setup = Installation(game: game, support: support, resources: assets)
let loader = game.appendingPathComponent("FM27-BepInEx")
let plugins = loader.appendingPathComponent("BepInEx/plugins")
let launcher = loader.appendingPathComponent("run_fm27_bepinex.sh")
let config = plugins.appendingPathComponent("moneyball.config.txt")
let dll = plugins.appendingPathComponent(Installation.plugin)
let preferences = plugins.appendingPathComponent("moneyball.preferences.json")

func write(_ destination: URL, _ contents: Data) throws {
    try fm.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
    try contents.write(to: destination)
}

func reject() {
    do { try setup.install(); fatalError("Unexpected successful install") } catch {}
}

func verify(_ a: URL, _ b: URL) throws {
    let same = try Data(contentsOf: a) == Data(contentsOf: b)
    precondition(same, "Mismatch in \(a.lastPathComponent)")
}

defer { try? fm.removeItem(at: root) }
reject()
let info = try PropertyListSerialization.data(fromPropertyList: ["CFBundleIdentifier": Installation.gameID],
                                             format: .binary, options: 0)
try write(game.appendingPathComponent("fm.app/Contents/Info.plist"), info)
precondition(setup.hasGame && !setup.hasLoader)
reject()
precondition(!fm.fileExists(atPath: support.path))
print("PASS invalid game and missing BepInEx")
for path in ["run_fm27_bepinex.sh", "fm27_doorstop.dylib", "BepInEx/core/BepInEx.Unity.IL2CPP.dll",
             "BepInEx/patchers/FM27HookFix.dll", "dotnet/libcoreclr.dylib"] {
    try write(loader.appendingPathComponent(path), Data("fixture".utf8))
}
precondition(setup.launchOption == "\"\(launcher.path)\" %command%")
try fm.removeItem(at: launcher)
let other = root.appendingPathComponent("Other file")
try write(other, Data("other".utf8))
try fm.createSymbolicLink(at: launcher, withDestinationURL: other)
reject()
precondition(!fm.isExecutableFile(atPath: other.path) && !fm.fileExists(atPath: support.path))
try fm.removeItem(at: launcher)
try write(launcher, Data("fixture".utf8))
print("PASS symbolic link rejected before permission changes")

try setup.install()
precondition(fm.isExecutableFile(atPath: launcher.path))
try verify(dll, assets.appendingPathComponent(Installation.plugin))
let savedConfig = try Data(contentsOf: config)
let entries = String(decoding: savedConfig, as: UTF8.self).split(separator: "\n")
let python = String(entries[0].dropFirst("python=".count))
let worker = String(entries[1].dropFirst("worker=".count))
precondition(python.hasPrefix(support.path) && worker.hasPrefix(support.path))
print("PASS first install, bundled runtime, launcher permissions and paths with spaces")

let sentinel = Data("keep this".utf8)
let seasons = support.appendingPathComponent("seasons/existing")
let cache = plugins.appendingPathComponent("moneyball.world.gz")
for url in [preferences, cache, seasons] { try write(url, sentinel) }
try setup.install()
let again = try Data(contentsOf: config)
precondition(again == savedConfig)
for url in [preferences, cache, seasons] {
    let after = try Data(contentsOf: url)
    precondition(after == sentinel)
}
try verify(URL(fileURLWithPath: worker).deletingLastPathComponent().appendingPathComponent("seasons/existing"), seasons)
print("PASS repeat install preserves settings, cache and archive")

let child = Process()
child.executableURL = URL(fileURLWithPath: python)
child.arguments = ["-u", worker]
child.environment = ["PATH": "/usr/bin:/bin", "HOME": root.path, "PYTHONUTF8": "1"]
let input = Pipe(), output = Pipe()
child.standardInput = input
child.standardOutput = output
try child.run()
let request = #"{"date":"2031-11-26","club":"665","squad":["1"],"view":"Rankings","changes":{"1":{"Name":"Player","BestPositionShortString":"ST","Minutes":900,"OverallGoals":0}},"image":"","position":"","group":"Squad","options":{"percentiles":true},"page":0}"#
input.fileHandleForWriting.write(Data((request+"\n").utf8))
input.fileHandleForWriting.closeFile()
let bytes = output.fileHandleForReading.readDataToEndOfFile()
child.waitUntilExit()
let response = try JSONSerialization.jsonObject(with: bytes) as! [String:Any]
let rows = response["rows"] as? [[String:Any]]
precondition(child.terminationStatus == 0 && rows?.count == 1 && rows?[0]["goals"] as? Int == 0)
print("PASS worker returns live results without Homebrew or a system Python")

try sentinel.write(to: config)
try fm.removeItem(at: dll)
try fm.createDirectory(at: dll, withIntermediateDirectories: false)
reject()
let restored = try Data(contentsOf: config)
precondition(restored == sentinel)
print("PASS previous configuration restored after blocked DLL replacement")
