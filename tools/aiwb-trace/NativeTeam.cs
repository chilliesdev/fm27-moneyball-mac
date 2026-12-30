using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AdvancedInvertedWingBack;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.Startup;
using FM.UI;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

// Only the guarded client can load these hooks. The startup checks use
// isolated records. EnableSelector keeps the hooks for the disposable career.
internal sealed partial class NativeTeam : IDisposable
{
    private const string SystemLib = "/usr/lib/libSystem.B.dylib";
    [DllImport(SystemLib)] private static extern uint _dyld_image_count();
    [DllImport(SystemLib)] private static extern IntPtr _dyld_get_image_name(uint index);
    [DllImport(SystemLib)] private static extern IntPtr _dyld_get_image_header(uint index);
    private const ulong Key = Fm27TrialRole.Key;
    private const int Position = 0x168, Packed = 0x1000, Options = 0x1800;
    private const ulong AvailableRoles = 0x03fb7b49a90fdeffUL;
    private const int Size = 0x2000;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Compute(IntPtr team);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ValidatePosition(IntPtr lineup, int index);
    private ValidatePosition validatePositionOriginal;
    private const int PositionValidator = 0x4b2a77c, FormationReader = 0x4989a98;
    private Pack unpackOriginal;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ChangeShape(nint controller, nint value, int inPossession);
    private ChangeShape changeOriginal;
    [ThreadStatic] private static bool changingShape;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Encode(IntPtr record, ulong mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong Decode(IntPtr record);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Pack(IntPtr team, IntPtr records, int sort, int defensive);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Validate(int pi, IntPtr slot, ulong mask, IntPtr version, IntPtr reason);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Instructions(IntPtr entries, ulong mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void CheckRow(IntPtr row, IntPtr version);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Choose(IntPtr tactic, IntPtr player, ulong mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Lookup(IntPtr tactic, IntPtr player);

    private static IntPtr FindGame()
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            throw new PlatformNotSupportedException();
        string path = CareerProfile.Bundle + "/Contents/PlugIns/game_plugin.bundle/Contents/MacOS/game_plugin";
        for (uint i = 0; i < _dyld_image_count(); i++)
        {
            var file = PtrToStringUTF8(_dyld_get_image_name(i));
            if (file != path && !(path.StartsWith("/private/tmp/", StringComparison.Ordinal) && file == path.Substring(8))) continue;
            var image = _dyld_get_image_header(i);
            if (image == IntPtr.Zero || (uint)ReadInt32(image) != 0xfeedfacf || ReadInt32(image, 4) != 0x100000c)
                break;
            int count = ReadInt32(image, 16), length = ReadInt32(image, 20);
            if (count is < 1 or > 1024 || length is < 24 or > 65536) break;
            int pos = 32;
            for (int n = 0; n < count && pos + 8 <= 32 + length; n++)
            {
                int size = ReadInt32(image, pos + 4);
                if (size < 8 || size > 32 + length - pos) break;
                if (ReadInt32(image, pos) == 0x1b && size == 24)
                {
                    byte[] uuid = new byte[16];
                    Copy(image + pos + 8, uuid, 0, uuid.Length);
                    if (Convert.ToHexString(uuid) == "82818D447C553BFBA26A8A1DCE7805C9") return image;
                    break;
                }
                pos += size;
            }
        }
        throw new InvalidOperationException("No matching FM27 game_plugin loaded");
    }

    private readonly IntPtr image = FindGame();
    private readonly Compute compile;
    private readonly Pack pack;
    private readonly Decode getRole, getDefence, getPosition;
    private readonly Decode selected;
    private readonly Encode clear, add, setDuty;
    private readonly Instructions instructions;
    private readonly CheckRow checkRow;
    private readonly List<(IDetour Handle, Delegate Target)> hooks = new();
    private IntPtr team;
    private Encode encodeOriginal;
    private Decode decodeOriginal;
    private Validate validateOriginal;
    private Compute computeOriginal;
    private Choose chooseOriginal;
    private Lookup lookupOriginal;
    [ThreadStatic] private static ulong requested;
    [ThreadStatic] private static bool compiling;
    private int channels, writes, reads, runs;
    private int compileLogs;
    private bool fault;
    private readonly byte[] zero = new byte[Size];

    public NativeTeam()
    {
        // Verify every entry before calling any native function or adding hooks.
        foreach (var (offset, digest) in new (int, string)[]
        {
            (0x12814c0,"CBDA2AEFC6D64CD5"), (0x1280ad0,"7E7E2BD1F35418B8"),
            (0x1281608,"734452B8C02DC785"), (0x128168c,"339717B05540B3B8"),
            (0x12816cc,"5B64570F0C4340D6"), (0x1281758,"DB45D7F4B29D0DA9"),
            (0x1280d00,"90C59B041BB31DE9"), (0x12818e0,"E59EC48B661E2E8E"),
            (0x4496654,"2795B7611BFF181C"), (0x1281680,"93DCCE2D9B86D6C9"),
            (0x4ab59a8,"A8BE5123474253EA"), (0x4ab5e9c,"2F124A432F9C52F5"),
            (0x2ee2490,"2CE10094FD23794E"), (0x2ee25b8,"F28507585A4872DD"),
            (0x10e4af4,"272A531BB5A17E15"),
            (0x123f224,"088CF8BAB3716B01"), (0x123f344,"0233600729CB7182"),
            (0x124fe50,"F3C914A295B04E05"), (0x124fea4,"FC5B1E107D86CC85"),
            (0x124ff24,"36B11CD55CC70CEE"),
            (0x15508e4,"B9F97D96037B387E"), (0x15509e0,"35F4802C18BA272F"),
            (0x1550c60,"857BE8E16752B982"), (0x1550d8c,"73D5321B80B63BA4"),
            (0x1551ef0,"DDAAF24829698A68"), (0x1552028,"26614B96D6F3C272"),
            (0x1552344,"4FC32EC518EEB018"), (0x4ab4898,"7BBF98C63FC0C022"),
            (0x268db0,"2F16884D016C1C44"), (0x659910,"1692AFEFA3E1CEBB"),
            (0x4b024f4,"0A90373FE5377B1C"), (0x4aae94c,"13D03DF997EFF5B1"),
            (0x483e358,"77F6E32CCC790A97"), (0x484743c,"77F6E32CCC790A97"),
            (0x482a7c0,"34F78D3A181FEF9B"), (0x482a698,"A78F21C6175C5060"),
            (0x4552a04,"BA048375D51BFEB8"), (0x4552c6c,"04989C25EF27D776"),
            (0x483fd0c,"23DE8BD159F9C7B9"),
            (0x4843600,"146172E0675C973B"),
            (0x483fb88,"9A97C1777410ACFF"), (0x484096c,"98E90A527A5B20E2"),
            (0x4841734,"B366FADC898F0435"), (0x484176c,"78C9FD8536326872"),
            (0x483e4c8,"9E8193D365896593"),
            (0x4662260,"9C19770EB16FAD1A"), (0x485d1a8,"DA0198F941207904"), (0x485d698,"C699FBA49C49FF75"),
            (0x48029d8,"DBC0719E51F21150"), (0x48029ec,"0FA4B62AF3530075"),
            (0x4802b24,"9CC384B85E6C190E"), (0x4802a80,"FB7A48B5A009057F"),
            (0x4ab9c2c,"5874842226B389C5"), (0x4ab9c68,"CD69169A97ED1AF1"),
            (0x4ab8c74,"715F1FF75495CAB2"), (0x4ab8dec,"C34D92BE3A8AFAD5"),
            (0x446914,"C8797DCC811CCF98"), (0x4ab9c08,"67CF4EACF5625621"),
            (0x2d4832c,"D3DF625E53B78235"),
            (0x4b260d4,"1A6D661C0FDB1526"), (0x4b27160,"1A6D661C0FDB1526"),
            (0x2ead628,"66314C3D630DCC9F"),
            (0x4ab88ec,"9836F2E5D6539B31"), (0x4b00984,"2523A126AD872BBA"),
            (0x4419b7c,"D272EC7868FDCC1C"), (0x2eaaa44,"015DD76DCDD3B96E"),
            (0x498fcb0,"AB3D66432E17F311"), (0x498f78c,"361E817F85B49CD6"),
            (0x4ac779c,"D9946454D6ADA215"), (0x4ac7814,"C7DC966D3494BA3B"),
            (0x4ac71e8,"05343B13428D9EF6"), (0x4ac77d8,"715D2E36231D34C1"),
            (0x4b24c04,"1FD3D38EC4408D12"), (0x4b24bf4,"7048016B88C97361"),
            (0x4b2820c,"27D52A8B53A51AB4"), (0x4b260c0,"1690EDC559AD6700"),
            (0x4b28d24,"F4A5A2B64F9EE5BD"), (0x4b27fec,"B13349008041896A"),
            (0x560518,"9B0F1AD1C97511B0"), (0x5605d0,"A525AB8E708E77E7"),
            (0x4989a98,"7B46DD8D46C8A576"), (0x4989b78,"ECD1C125284EF82A"),
            (0x529724,"FF6363E68CE25DD9"), (0x5297f0,"3A31CC57ED4AD4E0"),
            (0x529810,"E540F74532708A16"), (0x4989928,"574BB81E7918617F"),
            (0x4989bd0,"F2B1408E857B1CB4"), (0x498a6d4,"58079BF2194A1BD2"),
            (0x4b29e94,"EA5CAC370144ECB7"),
            (0x4b2a77c,"5BB7D9533F237E29"), (0x4b2a96c,"3EEC58885AEC2761"),
            (0x4b2aa6c,"72B564B5221672DE"), (0x4b29d1c,"6D6D18D74FEFBA81"),
            (0x4b220c8,"4BEB9C7290304214"), (0x4991e84,"8A46C61FC3A2E2A1")
        })
        {
            byte[] head = new byte[32];
            Copy(image + offset, head, 0, head.Length);
            if (!Convert.ToHexString(SHA256.HashData(head)).StartsWith(digest, StringComparison.Ordinal))
                throw new InvalidOperationException($"Unexpected FM27 function at {offset:x}");
        }
        compile = GetDelegateForFunctionPointer<Compute>(image + 0x498fcb0);
        pack = GetDelegateForFunctionPointer<Pack>(image + 0x498f78c);
        getPosition = GetDelegateForFunctionPointer<Decode>(image + 0x4ac779c);
        getRole = GetDelegateForFunctionPointer<Decode>(image + 0x4ac77d8);
        getDefence = GetDelegateForFunctionPointer<Decode>(image + 0x4ac7814);
        selected = GetDelegateForFunctionPointer<Decode>(image + 0x4b260c0);
        clear = GetDelegateForFunctionPointer<Encode>(image + 0x4b24c04);
        add = GetDelegateForFunctionPointer<Encode>(image + 0x4b24bf4);
        setDuty = GetDelegateForFunctionPointer<Encode>(image + 0x4b2820c);
        instructions = GetDelegateForFunctionPointer<Instructions>(image + 0x4b28d24);
        checkRow = GetDelegateForFunctionPointer<CheckRow>(image + 0x4b27fec);
        team = AllocHGlobal(Size);
    }

    private void Hook<T>(int offset, T callback, out T original) where T : Delegate
    {
        var handle = Il2CppInteropRuntime.Instance.DetourProvider.Create(image + offset, callback);
        hooks.Add((handle, callback));
        // The bundled provider prepares the original entry during Apply.
        handle.Apply();
        original = handle.GenerateTrampoline<T>();
    }

    // Observation mode delegates every selection to FM. In selector mode
    // the extra role needs its own entry in FM's instruction storage.
    // Enter the actual reverse P/Invoke stubs on the startup thread.
    // First-use compilation during an edit on FM's Application thread
    // has faulted in CoreCLR's GC write barrier. Null probes return here
    // before the hooks are installed and never enter the simulation.
    public unsafe void ObserveSelection()
    {
        Lookup lookup = ObserveLookup;
        Choose choose = ObserveChoose;
        var read = (delegate* unmanaged[Cdecl]<nint, nint, nint>)GetFunctionPointerForDelegate(lookup);
        var select = (delegate* unmanaged[Cdecl]<nint, nint, ulong, int>)GetFunctionPointerForDelegate(choose);
        Require(read(0, 0) == 0 && select(0, 0, 0) == 0, "Selection callback startup");
        Hook<Lookup>(0x5605d0, lookup, out lookupOriginal);
        Hook<Choose>(0x560518, choose, out chooseOriginal);
    }

    private int ObserveChoose(IntPtr tactic, IntPtr player, ulong mask)
    {
        if (chooseOriginal == null && tactic == IntPtr.Zero && player == IntPtr.Zero) return 0;
        if (active && mask == Key)
        {
            try { return SelectTrial(tactic, player); }
            catch (Exception e) { TracePlugin.Failed(e); return 0; }
        }
        ulong previous = requested;
        requested = mask;
        try { return chooseOriginal(tactic, player, mask); }
        finally { requested = previous; }
    }

    private IntPtr ObserveLookup(IntPtr tactic, IntPtr player)
    {
        if (lookupOriginal == null && tactic == IntPtr.Zero && player == IntPtr.Zero) return IntPtr.Zero;
        var row = lookupOriginal(tactic, player);
        if (requested != 0 && row != IntPtr.Zero)
        {
            try
            {
                var slot = (Slot)ReadInt32(row);
                if (Role.Available(slot, true))
                {
                    var old = selected(row);
                    if (active && old == Key && (requested & AvailableRoles) == requested &&
                        (requested & (requested - 1)) == 0)
                        clear(row, Key);
                    TracePlugin.Menu($"native selection slot={(uint)slot} previous={old} requested={requested}");
                }
            }
            catch (Exception) { fault = true; }
        }
        return row;
    }

    private unsafe void HookTactics()
    {
        ChangeShape change = ChangeFormation;
        var edit = (delegate* unmanaged[Cdecl]<nint, nint, int, int>)GetFunctionPointerForDelegate(change);
        Require(edit(0, 0, 0) == 0, "Formation callback startup");
        Hook<ChangeShape>(0x529724, change, out changeOriginal);
        Hook<Pack>(FormationReader, ReadFormation, out unpackOriginal);
        Hook<ValidatePosition>(PositionValidator, ValidateTacticPosition, out validatePositionOriginal);
    }

    // The editor copies the current tactic, reads a preset into that
    // copy, then applies it. Tactic loads and slot switches are separate.
    private int ChangeFormation(nint controller, nint value, int inPossession)
    {
        if (changeOriginal == null && controller == 0 && value == 0) return 0;
        bool previous = changingShape;
        changingShape = active && inPossession == 1;
        try { return changeOriginal(controller, value, inPossession); }
        finally { changingShape = previous; }
    }

    // The formation loader inlines eleven compact readers. None calls
    // ReadRole. Restore the IP selection before the caller validates its XI.
    private void ReadFormation(IntPtr address, IntPtr records, int copyShape, int name)
    {
        var lineup = address + 0x120;
        var backs = changingShape && copyShape == 1 && name == 0 && address != IntPtr.Zero && records != IntPtr.Zero
            ? TacticValidation.SelectedBacks(lineup) : Slot.None;
        unpackOriginal(address, records, copyShape, name);
        if ((active || address == team) && address != IntPtr.Zero && records != IntPtr.Zero)
            TacticValidation.RestorePacked(lineup, records);
        if (backs == Slot.None) return;
        try
        {
            foreach (var slot in new[] { Slot.DefenderRight, Slot.DefenderLeft, Slot.WingBackRight, Slot.WingBackLeft })
            {
                if ((backs & slot) == 0) continue;
                var row = TacticValidation.DefaultBack(lineup, slot);
                if (row != 0 && AssignTrial(row, slot, address + 0x7b0, out var flags))
                    TracePlugin.Menu($"formation retained AIWB slot={(uint)slot} flags={flags}");
            }
        }
        catch (Exception error) { TracePlugin.Failed(error); }
    }

    // FM validates each IP row against an inline stock-only mask on tactic
    // changes. The failure branch resets the role, duty and instructions.
    // Check the incoming XI itself, never a previous tactic or player.
    private void ValidateTacticPosition(IntPtr lineup, int index)
    {
        if ((!active && lineup != team + 0x120) || lineup == IntPtr.Zero || (uint)index >= 11)
        {
            validatePositionOriginal(lineup, index);
            return;
        }
        if (TacticValidation.Selected(lineup, index)) return;

        // Repairing any other slot can OR the default role into every
        // custom back in this XI. Undo only that exact change.
        Span<ulong> before = stackalloc ulong[11];
        TacticValidation.Capture(lineup, before);
        validatePositionOriginal(lineup, index);
        TacticValidation.RestoreNeighbours(lineup, before);
    }

    private void WriteRole(IntPtr record, ulong mask)
    {
        if ((active || record == team + Packed + 2) && mask == Key &&
            Fm27TrialRole.TryEncode(mask, (ushort)ReadInt16(record), out var word))
        {
            WriteInt16(record, unchecked((short)word));
            writes++;
            return;
        }
        encodeOriginal(record, mask);
    }

    private ulong ReadRole(IntPtr record)
    {
        if ((active || record == team + Packed + 2) && Fm27TrialRole.TryDecode((ushort)ReadInt16(record), out var key))
        {
            reads++;
            return key;
        }
        return decodeOriginal(record);
    }

    private int ValidateChoice(int pi, IntPtr slot, ulong mask, IntPtr version, IntPtr reason)
    {
        if (mask == Key && (active || version == team + 0x7b0 || editing == team + Position) && slot != IntPtr.Zero && reason != IntPtr.Zero)
        {
            try
            {
                var position = (Slot)ReadInt32(slot);
                if (Role.Available(position, true))
                {
                    var id = (PlayerInstruction)pi;
                    if (Fm27TrialRole.AcceptsInstruction(position, mask, id))
                    {
                        if (pi == 27) channels++;
                        // Reason 3 marks a fixed choice on the planner. The XI
                        // compiler needs the explicit bit enabled for this role.
                        bool fixedChoice = !compiling && Role.Instructions[id].State == InstructionState.LockedOn;
                        WriteInt32(reason, fixedChoice ? 3 : 0);
                        return fixedChoice ? 0 : 1;
                    }
                    if (id is PlayerInstruction.PI_RUN_WIDE_WITH_BALL or PlayerInstruction.PI_HOLD_POSITION
                        or PlayerInstruction.PI_PLAY_NARROW or PlayerInstruction.PI_STAY_WIDER
                        or PlayerInstruction.PI_CROSS_FROM_BYLINE)
                    {
                        WriteInt32(reason, 2);
                        return 0;
                    }
                }
            }
            catch (Exception) { fault = true; }
        }
        return validateOriginal(pi, slot, mask, version, reason);
    }

    // Read existing instruction rows without invoking the game's insert-on-miss helper.
    private static bool ReadTrialFlags(IntPtr row, out long flags)
    {
        flags = 0;
        if (row == IntPtr.Zero || !Fm27TrialRole.IsMatchRole((ulong)ReadInt64(row, 64)) ||
            !Role.Available((Slot)ReadInt32(row), true)) return false;
        var start = ReadIntPtr(row, 8);
        long bytes = ReadIntPtr(row, 16).ToInt64() - start.ToInt64();
        if (start == IntPtr.Zero || bytes <= 0 || bytes > 64 * 24 || bytes % 24 != 0) return false;
        for (int i = 0; i < bytes; i += 24)
        {
            if ((ulong)ReadInt64(start, i) != Key) continue;
            flags = ReadInt64(start, i + 8);
            return true;
        }
        return false;
    }

    private void CompileChoices(IntPtr address)
    {
        bool previous = compiling;
        compiling = true;
        try { computeOriginal(address); }
        finally { compiling = previous; }
        if (address != team && !active) return;
        for (int i = 0; i < 11; ++i)
        {
            var row = address + 0x120 + 72 * i;
            if (!ReadTrialFlags(row, out long choices)) continue;
            if (address == team) runs++;
            // The back-slot branch skips the roam test. Set only the native
            // roam pair, and only when this player explicitly chose it.
            if ((choices & (1L << 24)) != 0)
            {
                long bits = ReadInt64(address, i * 16);
                WriteInt64(address, i * 16, (bits & ~(3L << 52)) | (2L << 52));
            }
            if (active && Interlocked.Increment(ref compileLogs) <= 24)
                TracePlugin.Menu($"compiled index={i} slot={ReadInt32(row)} choices={choices} bits={ReadInt64(address, i * 16):X}");
        }
    }

    private void Prepare(int slot, ulong role, ulong ip, ulong oop)
    {
        Copy(zero, 0, team, Size);
        WriteByte(team, 0x105, 4);
        WriteInt32(team, 0x7b0, 0x1b020001);
        bool right = slot is 4 or 32;
        int[] slots = { 1, slot, 16 | 1<<20, 16 | 1<<21, right ? 8 : 4, 128,
            1024 | 1<<20, 1024 | 1<<21, 2048, 4096, 16384 };
        ulong[] attack = { 1, role, 2, 2, 4, 16, 32, 32, 128, 128, 2048 };
        int[] defend = { 0, 9, 3, 3, 9, 15, 20, 20, 38, 38, 42 };
        for (int phase = 0; phase < 2; phase++)
        for (int i = 0; i < 11; ++i)
        {
            var row = team + 0x120 + phase * 0x320 + i * 72;
            bool testRow = phase == 0 && i == 1;
            var entry = testRow ? team + Options : team + 0x900 + phase * 0x200 + i * 24;
            ulong mask = phase == 0 ? attack[i] : 1UL << defend[i];
            WriteInt32(row, phase == 1 && i == 1 ? (right ? 4 : 8) : slots[i]);
            WriteIntPtr(row, 8, entry);
            WriteIntPtr(row, 16, entry + 24);
            WriteIntPtr(row, 24, entry + (testRow ? 48 : 24));
            WriteInt64(row, 64, (long)mask);
            WriteInt64(entry, (long)mask);
            WriteInt64(entry, 8, i == 1 ? (long)(phase == 0 ? ip : oop) : 0);
            WriteInt64(entry, 16, 0xff00000000);
        }
    }

    private void Select(ulong mask, ulong? choices)
    {
        var row = team + Position;
        Require(mask is Key or 4 && Role.Available((Slot)ReadInt32(row), true), "Invalid role selection");
        clear(row, AvailableRoles | Key);
        add(row, mask);
        setDuty(row, 1);
        var flags = instructions(row + 8, mask);
        Require(flags == team + Options + (mask == Key ? 32 : 8), "Unexpected instruction storage");
        if (choices.HasValue) WriteInt64(flags, (long)choices.Value);
        checkRow(row, team + 0x7b0);
        Require(selected(row) == mask && ReadIntPtr(row, 16) == team + Options + 48,
            "Selection or instruction count changed");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private byte[] Exercise(int slot, ulong key, ulong expected, ulong ip, ulong oop)
    {
        bool fresh = key == Key && expected == Key;
        if (fresh)
        {
            Prepare(slot, 4, 1UL << 7, oop);
            Select(key, ip);
            Select(4, null);
            Require(ReadInt64(team, Options + 8) == 1L << 7, "Full-Back choices changed");
            Select(key, null);
            var validate = GetDelegateForFunctionPointer<ValidatePosition>(image + PositionValidator);
            validate(team + 0x120, 1);
            Require(selected(team + Position) == Key && (ulong)ReadInt64(team, Options + 32) == ip,
                "Tactic validation changed AIWB or its instructions");
        }
        else Prepare(slot, key, ip, oop);
        compile(team);
        pack(team, team + Packed, 0, 0);
        var record = team + Packed + 2;
        Require(getPosition(record) == (uint)slot && getRole(record) == expected, $"IP readback at {slot}");
        var result = new byte[176 + 48];
        Copy(team, result, 0, 176);
        Copy(team + Packed, result, 176, 24);
        pack(team, team + Packed, 0, 1);
        Require(getDefence(record) == 512 && getPosition(record) == (slot is 4 or 32 ? 4UL : 8UL),
            "Defensive Full-Back changed");
        Copy(team + Packed, result, 200, 24);
        return result;
    }

    public void Check(ulong registryKey, Action<string> log)
    {
        Require(registryKey == Key, "Unexpected live registry ID");
        var slots = new[] { 4, 8, 32, 64 };
        var controls = new Dictionary<(int,ulong), byte[]>();
        foreach (int slot in slots)
        {
            foreach (int bit in new[] { 2, 3, 38, 44, 52, 55 })
            {
                ulong role = 1UL << bit;
                controls[(slot, role)] = Exercise(slot, role, role, 0, 0);
            }
            Exercise(slot, Key, 1, 0, 0);
        }
        log("Native XI: 24 built-in controls. Stock compact reader returned GK at all four slots.");
        var options = Role.Instructions.Where(x => x.Value.State is InstructionState.OptionalNeutral
            or InstructionState.OptionalOff).Select(x => x.Key).ToArray();
        Require(options.Length == 6, "Wrong option count");
        Hook<Encode>(0x4ac71e8, WriteRole, out encodeOriginal);
        Hook<Decode>(0x4ac77d8, ReadRole, out decodeOriginal);
        Hook<Validate>(0x4b220c8, ValidateChoice, out validateOriginal);
        Hook<Compute>(0x4991e84, CompileChoices, out computeOriginal);
        HookTactics();
        HookEditor();
        foreach (var pair in controls)
        {
            var (slot, mask) = pair.Key;
            Require(Exercise(slot, mask, mask, 0, 0).SequenceEqual(pair.Value), "Native control changed");
        }
        log("Native XI: BepInEx hooks preserved 24 IP/OOP and team instruction controls.");
        foreach (int slot in slots)
        for (int n = 0; n < 64; ++n)
        {
            var choices = options.Where((_, i) => (n & (1 << i)) != 0).ToArray();
            var runner = new Runner((Slot)slot, 105, 68, choices);
            var result = Exercise(slot, registryKey, Key, runner.InPossessionInstructions, runner.OutOfPossessionFor(0));
            ulong flags = BitConverter.ToUInt64(result, 16), selected = runner.TacticInstructions;
            foreach (var (choice, normal, active) in new[] { (16,45,44), (22,5,6), (27,48,49),
                         (7,19,20), (18,14,15), (24,52,53), (31,28,29) })
            {
                int index = (selected & (1UL << choice)) != 0 ? active : normal;
                Require((flags & ((1UL << normal) | (1UL << active))) == 1UL << index,
                    $"Instruction {choice} at {slot}, set {n}");
            }
            Require(result[26] == ((selected & (1UL << 29)) != 0 ? 14 : 9) &&
                    result[28] == ((selected & 8) != 0 ? 15 : 10), "Pressing or passing risk");
        }
        Require(!fault && channels >= 256 && writes == 256 && reads == 256 && runs == 256,
            $"Hook counts {channels}/{writes}/{reads}/{runs}");
        var unpack = GetDelegateForFunctionPointer<Pack>(image + FormationReader);
        foreach (int slot in slots)
        {
            Prepare(slot, Key, 0, 0);
            pack(team, team + Packed, 0, 0);
            WriteInt64(team, Position + 64, 4);
            unpack(team, team + Packed, 0, 0);
            Require(ReadInt32(team, Position) == slot && selected(team + Position) == Key,
                "Packed tactic lost AIWB");
        }
        log("Native XI: AIWB retained through formation load and position validation.");
        CheckEditor(slots);
        CheckAttributes(log);
        CheckMatch(log);
        log("Native XI: edited and reset four optional IP choices at all four positions.");
        log("Native XI: 256 AIWB round trips. Nine instruction fields verified on detached team records.");
        log("Native XI: FM added the instruction row. All 256 Full-Back and AIWB switches preserved both rows.");
    }

    public void Dispose()
    {
        active = false;
        for (int i = hooks.Count - 1; i >= 0; --i) hooks[i].Handle.Dispose();
        hooks.Clear();
        if (bridge != IntPtr.Zero)
        {
            SetRoute(IntPtr.Zero);
            SetAttributes(IntPtr.Zero);
            SetMenus(0, 0);
            menuRoute = null;
            profileRoute = null;
            attributeRoute = null;
            NativeLibrary.Free(bridge);
            bridge = IntPtr.Zero;
            route = null;
        }
        if (scoring != IntPtr.Zero) FreeHGlobal(scoring);
        scoring = IntPtr.Zero;
        if (team != IntPtr.Zero) FreeHGlobal(team);
        team = IntPtr.Zero;
    }
}
