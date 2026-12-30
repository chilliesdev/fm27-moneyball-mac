"""Omit the Android-only initialization request in the disposable macOS copy."""
import json
from pathlib import Path
import sys


def configure(app, interop):
    path = app / "Contents/Resources/Data/StreamingAssets/aa/settings.json"
    if path.resolve() != path or (interop / "Unity.Addressables.Android.dll").exists():
        return
    settings = json.loads(path.read_text())
    if settings.get("m_buildTarget") != "StandaloneOSX":
        return
    entries = settings.get("m_ExtraInitializationData", [])
    keep = [item for item in entries if not (
        item.get("m_Id") == "PlayAssetDeliveryInitialization" and
        item.get("m_ObjectType", {}).get("m_ClassName") ==
        "UnityEngine.AddressableAssets.Android.PlayAssetDeliveryInitialization" and
        item.get("m_ObjectType", {}).get("m_AssemblyName", "").split(",")[0] == "Unity.Addressables.Android"
    )]
    if len(keep) != len(entries):
        settings["m_ExtraInitializationData"] = keep
        tmp = path.with_suffix(".aiwb")
        with tmp.open("x") as stream:
            json.dump(settings, stream, separators=(",", ":"))
        tmp.replace(path)
        print("Auto 44 skipped Android asset delivery on macOS.")


if __name__ == "__main__":
    root = Path("/private/tmp/mb-prep-9e6f/auto44")
    if Path(sys.argv[1]) != root / "shadow/FMAuto44.app" or Path(sys.argv[2]) != root / "BepInEx/interop":
        raise SystemExit("Expected isolated Auto 44 paths")
    configure(Path(sys.argv[1]), Path(sys.argv[2]))
