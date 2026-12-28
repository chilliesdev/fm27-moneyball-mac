using System;
using System.IO;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace FM27MoneyballButton;
// A separate test assembly. No Moneyball startup or archive worker.
[BepInPlugin("com.moneyball.visualiser.test", "Visualiser QA", "1.0.0")]
public sealed class SandboxPlugin : BasePlugin
{
    public override void Load()
    {
        if (!BoardQA.InSandbox())
            return;
        BoardQA.Start(Log);
        ClassInjector.RegisterTypeInIl2Cpp<SandboxTick>();
        AddComponent<SandboxTick>();
    }
}

public sealed class SandboxTick : MonoBehaviour
{
    public SandboxTick(IntPtr ptr) : base(ptr)
    {
    }

    private void Update() => BoardQA.Tick();
}
