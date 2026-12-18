import Foundation

// Only change an empty FM27 option in a single, unambiguous Steam profile.
// Unknown formats and existing custom commands always use the manual route.
struct SteamSettings {
    let file: URL
    let original: Data
    let updated: Data
    var configured: Bool { original == updated }

    init?(steam: URL, option: String) {
        let fm = FileManager.default
        let directory = steam.appendingPathComponent("userdata")
        guard let users = try? fm.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil) else { return nil }
        let profiles = users.filter { UInt64($0.lastPathComponent) != nil }
        guard profiles.count == 1 else { return nil }
        let path = profiles[0].appendingPathComponent("config/localconfig.vdf")
        guard path.resolvingSymlinksInPath().path == path.standardizedFileURL.path,
              let data = try? Data(contentsOf: path),
              let text = String(data: data, encoding: .utf8),
              let change = Self.edit(text, option: option) else { return nil }
        file = path
        original = data
        updated = Data(change.utf8)
    }

    static func edit(_ text: String, option: String) -> String? {
        let target = ["userlocalconfigstore", "software", "valve", "steam", "apps", "4530370"]
        let newline = text.contains("\r\n") ? "\r\n" : "\n"
        var lines = text.components(separatedBy: newline)
        var path = [String]()
        var key: String?
        var end: Int?
        var field: Int?
        let value = "\"" + option.replacingOccurrences(of: "\"", with: "\\\"") + "\""
        for (i, line) in lines.enumerated() {
            let token = line.trimmingCharacters(in: .whitespaces)
            if token.isEmpty { continue }
            if token == "{" {
                guard let name = key else { return nil }
                path.append(name)
                key = nil
                continue
            }
            guard key == nil else { return nil }
            if token == "}" {
                if path == target {
                    guard end == nil else { return nil }
                    end = i
                }
                guard path.popLast() != nil else { return nil }
                continue
            }
            guard token.hasPrefix("\""), let close = token.dropFirst().firstIndex(of: "\"") else { return nil }
            let name = token[..<close].dropFirst().lowercased()
            let rest = token[token.index(after: close)...].trimmingCharacters(in: .whitespaces)
            if rest.isEmpty {
                if path == target && name == "launchoptions" { return nil }
                key = name
            } else {
                guard rest.hasPrefix("\""), rest.hasSuffix("\"") else { return nil }
                if path == target && name == "launchoptions" {
                    guard field == nil, rest == "\"\"" || rest == value else { return nil }
                    field = i
                }
            }
        }
        guard path.isEmpty, key == nil, let end else { return nil }
        let indent = lines[end].prefix(while: { $0.isWhitespace }) + "\t"
        let setting = indent + "\"LaunchOptions\"\t\t" + value
        if let field {
            if lines[field].trimmingCharacters(in: .whitespaces).hasSuffix(value) { return text }
            lines[field] = setting
        } else {
            lines.insert(setting, at: end)
        }
        return lines.joined(separator: newline)
    }

    func apply(steamRunning: () -> Bool) throws -> URL {
        guard !configured, !steamRunning() else { throw InstallError("Quit Steam first.") }
        let backup = file.deletingLastPathComponent().appendingPathComponent("localconfig.vdf.moneyball-\(UUID().uuidString).bak")
        try FileManager.default.copyItem(at: file, to: backup)
        guard try Data(contentsOf: backup) == original, try Data(contentsOf: file) == original,
              !steamRunning() else {
            throw InstallError("Steam settings changed. No launch option was written.")
        }
        try updated.write(to: file, options: .atomic)
        return backup
    }
}
