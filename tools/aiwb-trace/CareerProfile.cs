using System.Runtime.InteropServices;

namespace AiwbTrace;

// Steam and QA have different clients. Both must positively identify the
// bundle before a native entry point or helper library can be used.
internal static class CareerProfile
{
    private const string Qa = "/private/tmp/mb-prep-9e6f/auto44";
    private static readonly string Support = Path.Combine(
        Environment.GetEnvironmentVariable("FM27_AIWB_REAL_HOME") ?? "", "Library/Application Support");
    private static readonly string Mod = Path.Combine(Support,
        "Steam/steamapps/common/Football Manager 27/FM27-BepInEx");
    internal static string Bundle { get; private set; }
    internal static string Library { get; private set; }
    internal static string Data { get; private set; }
    internal static bool Integrated => Data != null;

    internal static bool Configure(string version, string dataPath)
    {
        if (version != "27.2.1.2536568" || !OperatingSystem.IsMacOS() ||
            RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return false;
        var profile = Environment.GetEnvironmentVariable("FM27_AIWB_PROFILE");
        bool test = dataPath.StartsWith(Qa + "/shadow/FMAuto44.app/", StringComparison.Ordinal);
        string root = test ? Qa : Mod;
        Bundle = root + (test ? "/shadow/FMAuto44.app" : "/shadow/fm.app");
        if (!dataPath.StartsWith(Bundle + "/", StringComparison.Ordinal)) return false;
        if (test && (Environment.GetEnvironmentVariable("CFFIXED_USER_HOME") != Qa + "/home" ||
            !File.Exists(Qa + "/guard.sb"))) return false;
        if (!test && (profile == null || !Path.IsPathFullyQualified(Support) ||
            Path.GetFullPath(Support) != Support ||
            Environment.GetEnvironmentVariable("CFFIXED_USER_HOME") != profile + "/home" ||
            Environment.GetEnvironmentVariable("HOME") != profile + "/home")) return false;
        if (profile != null)
        {
            var expected = test ? Qa + "/data" : Support + "/FM27 AIWB/Steam";
            if (profile != expected || Environment.GetEnvironmentVariable("FM27_AIWB_ROLE") != "1" ||
                Environment.GetEnvironmentVariable("FM27_AIWB_NATIVE") != "1" ||
                typeof(CareerProfile).Assembly.Location != root + "/BepInEx/plugins/AIWB/AiwbTrace.dll" ||
                !Directory.Exists(profile + "/.awaiting-aiwb") ||
                !File.Exists(profile + "/.aiwb-profile")) return false;
            Data = profile;
        }
        Library = root + (Integrated ? "/BepInEx/plugins/AIWB/" : "/staging/") + NativeTeam.Bridge;
        if (Environment.GetEnvironmentVariable("FM27_AIWB_NATIVE") == "1" && !File.Exists(Library))
            return false;
        NativeLibrary.SetDllImportResolver(typeof(CareerProfile).Assembly,
            (name, _, _) => name == NativeTeam.Bridge ? NativeLibrary.Load(Library) : IntPtr.Zero);
        return true;
    }

    // FM can create an empty games folder during boot. Keep even that
    // folder intact if it contains anything unexpected. Publish the full
    // directory in one rename only when all native and registry checks pass.
    internal static void Publish(string data)
    {
        string games = Path.Combine(data, "games"), pending = Path.Combine(data, ".awaiting-aiwb");
        if (!Directory.Exists(pending) || new DirectoryInfo(pending).LinkTarget != null ||
            new DirectoryInfo(games).LinkTarget != null)
            throw new IOException("Invalid AIWB career folder");
        if (Directory.Exists(games))
        {
            if (Directory.EnumerateFileSystemEntries(games).Any(p => Path.GetFileName(p) != "config.xml"))
                throw new IOException("Unexpected files in startup games folder");
            Directory.Move(games, Path.Combine(data, ".startup-" + Guid.NewGuid().ToString("N")));
        }
        Directory.Move(pending, games);
    }
}
