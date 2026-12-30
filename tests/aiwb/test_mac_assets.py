import importlib.util
import json
import os
from pathlib import Path
import tempfile
import unittest


spec = importlib.util.spec_from_file_location(
    "mac_assets", Path(__file__).resolve().parents[2] / "tools/aiwb-trace/mac_assets.py")
assets = importlib.util.module_from_spec(spec)
spec.loader.exec_module(assets)


class AssetTest(unittest.TestCase):
    def test_only_missing_android_initializer_on_mac(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            path = root / "Contents/Resources/Data/StreamingAssets/aa/settings.json"
            path.parent.mkdir(parents=True)
            android = {"m_Id": "PlayAssetDeliveryInitialization", "m_ObjectType": {
                "m_AssemblyName": "Unity.Addressables.Android, Version=0.0.0.0",
                "m_ClassName": "UnityEngine.AddressableAssets.Android.PlayAssetDeliveryInitialization"}}
            other = {"m_Id": "Other"}
            config = {"m_buildTarget": "Android", "m_ExtraInitializationData": [other, android]}
            original = root / "original"
            for os_name, present in (("Android", False), ("StandaloneOSX", True), ("StandaloneOSX", False)):
                config["m_buildTarget"] = os_name
                original.write_text(json.dumps(config))
                if path.exists():
                    path.unlink()
                os.link(original, path)
                dll = root / "Unity.Addressables.Android.dll"
                if present:
                    dll.touch()
                else:
                    dll.unlink(missing_ok=True)
                assets.configure(root, root)
                assets.configure(root, root)
                self.assertEqual(json.loads(original.read_text()), config)
                expected = [other] if os_name == "StandaloneOSX" and not present else [other, android]
                self.assertEqual(json.loads(path.read_text())["m_ExtraInitializationData"], expected)
