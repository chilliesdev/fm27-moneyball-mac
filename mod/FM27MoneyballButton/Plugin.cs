using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace FM27MoneyballButton;

[BepInPlugin("com.fm27.moneyball.button", "FM27 Moneyball", "5.10.3")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource Logger;
    public override void Load()
    {
        Logger = Log;
        ClassInjector.RegisterTypeInIl2Cpp<MoneyballButtonBehaviour>();
        var host = new GameObject("FM27MoneyballButtonHost");
        UnityEngine.Object.DontDestroyOnLoad(host);
        host.hideFlags = HideFlags.HideAndDontSave;
        host.AddComponent<MoneyballButtonBehaviour>();
        Logger.LogInfo("FM27 Moneyball plugin loaded.");
    }

    internal static string DirectoryPath => Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
}

public class MoneyballButtonBehaviour : MonoBehaviour
{
    private const string IconResourceName = "FM27MoneyballButton.moneyball-icon.png";
    private static Texture2D _cachedIconTexture;
    private static bool _iconLoadAttempted;
    private static readonly GameTabs Tabs = new();

    public MoneyballButtonBehaviour(IntPtr ptr) : base(ptr) { }

    internal static Texture2D GetOrLoadIconTexture()
    {
        if (_cachedIconTexture != null)
            return _cachedIconTexture;
        if (_iconLoadAttempted)
            return null;
        _iconLoadAttempted = true;

        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream(IconResourceName);
            if (stream == null)
            {
                Plugin.Logger.LogWarning($"Embedded icon resource not found: {IconResourceName}");
                return null;
            }

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
            };

            if (!ImageConversion.LoadImage(tex, new Il2CppStructArray<byte>(bytes), false))
            {
                Plugin.Logger.LogWarning($"ImageConversion.LoadImage failed for {IconResourceName}.");
                UnityEngine.Object.Destroy(tex);
                return null;
            }

            _cachedIconTexture = tex;
            return _cachedIconTexture;
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogWarning($"Failed to load Moneyball icon texture: {ex.Message}");
            return null;
        }
    }

    private void Update() => Tabs.Update();
    private void OnApplicationQuit() => Tabs.Dispose();
}
