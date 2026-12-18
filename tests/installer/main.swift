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

let steam = root.appendingPathComponent("Steam")
let profile = steam.appendingPathComponent("userdata/123/config/localconfig.vdf")
let vdf = """
"UserLocalConfigStore"
{
    "Software"
    {
        "Valve"
        {
            "Steam"
            {
                "apps"
                {
                    "12345"
                    {
                        "LaunchOptions"  "preserve"
                    }
                    "4530370"
                    {
                        "LastPlayed"  "1"
                        "cloud"
                        {
                            "last_sync_state" "2"
                        }
                    }
                }
            }
        }
    }
}
"""
try write(profile, Data(vdf.utf8))
let settings = SteamSettings(steam: steam, option: setup.launchOption)!
precondition(!settings.configured)
do { _ = try settings.apply { true }; fatalError("Steam running") } catch {}
let before = try Data(contentsOf: profile)
precondition(before == settings.original)
let changed = Data((vdf + "\n").utf8)
try changed.write(to: profile)
do { _ = try settings.apply { false }; fatalError("Stale Steam config") } catch {}
let onDisk = try Data(contentsOf: profile)
precondition(onDisk == changed)
try before.write(to: profile)
let backup = try settings.apply { false }
let saved = try Data(contentsOf: backup)
precondition(saved == before)
let after = SteamSettings(steam: steam, option: setup.launchOption)!
precondition(after.configured)
let text = String(decoding: after.original, as: UTF8.self)
precondition(text.contains("\"LaunchOptions\"  \"preserve\""))
let newLine = text.components(separatedBy: "\n").first { $0.contains("%command%") }!
precondition(text.replacingOccurrences(of: newLine + "\n", with: "") == vdf)
precondition(SteamSettings.edit(text, option: "different") == nil)
let empty = text.replacingOccurrences(of: newLine, with: "\"LaunchOptions\" \"\"")
precondition(SteamSettings.edit(empty, option: setup.launchOption) == text)
precondition(SteamSettings.edit(vdf.replacingOccurrences(of: "4530370", with: "0"), option: "a") == nil)
precondition(SteamSettings.edit(vdf + vdf, option: "a") == nil)
precondition(SteamSettings.edit(vdf + "\n{", option: "a") == nil)
try fm.createDirectory(at: steam.appendingPathComponent("userdata/456"), withIntermediateDirectories: true)
precondition(SteamSettings(steam: steam, option: setup.launchOption) == nil)
print("PASS Steam backup, only FM27 changed, existing options and multiple accounts protected")

let fresh = root.appendingPathComponent("New Game")
let clean = Installation(game: fresh, support: support, resources: assets)
try write(fresh.appendingPathComponent("fm.app/Contents/Info.plist"), info)
let downloads = root.appendingPathComponent("Downloads")
let package = downloads.appendingPathComponent(Installation.packageName)
try write(package, sentinel)
func rejectPackage(_ url: URL) {
    do { try clean.install(package: url); fatalError("Accepted bad package") } catch {}
    let contents = try! fm.contentsOfDirectory(atPath: fresh.path)
    precondition(contents == ["fm.app"])
}
rejectPackage(package)
let partial = fresh.appendingPathComponent("FM27-BepInEx")
let existing = partial.appendingPathComponent("BepInEx/plugins/Other.dll")
try write(existing, sentinel)
do { try clean.install(package: package); fatalError("Replaced partial loader") } catch {}
let retained = try Data(contentsOf: existing)
precondition(retained == sentinel)
try fm.removeItem(at: partial)
print("PASS bad download and partial loader leave no changes")

let source = CommandLine.arguments[2].isEmpty
    ? assets.appendingPathComponent(Installation.packageName)
    : URL(fileURLWithPath: CommandLine.arguments[2])
if fm.fileExists(atPath: source.path) {
    var data = try Data(contentsOf: source)
    data[42] ^= 1
    try data.write(to: package)
    rejectPackage(package)
    try fm.removeItem(at: package)
    try fm.copyItem(at: source, to: package)
    let found = clean.package(in: downloads)!
    let expected = assets.appendingPathComponent(Installation.packageName)
    precondition(found.path == (fm.fileExists(atPath: expected.path) ? expected.path : package.path))
    let blocked = root.appendingPathComponent("blocked")
    try write(blocked, sentinel)
    let failed = Installation(game: fresh, support: blocked, resources: assets)
    do { try failed.install(package: found); fatalError("Worker should fail") } catch {}
    let afterFailure = try fm.contentsOfDirectory(atPath: fresh.path)
    precondition(afterFailure == ["fm.app"])
    print("PASS worker setup failure leaves no partial BepInEx folder")
    try clean.install(package: found)
    precondition(clean.hasLoader && fm.isExecutableFile(atPath: partial.appendingPathComponent("run_fm27_bepinex.sh").path))
    try verify(partial.appendingPathComponent("BepInEx/plugins/" + Installation.plugin),
               assets.appendingPathComponent(Installation.plugin))
    try write(existing, sentinel)
    try clean.install(package: other)
    let kept = try Data(contentsOf: existing)
    precondition(kept == sentinel)
    print("PASS real BepInEx ZIP, tamper rejection, combined install and preservation of another mod")
}
