using AiwbTrace;
using static System.Runtime.InteropServices.Marshal;

static class MenuChecks
{
    public static void Run(Action<bool,string> check)
    {
        for (ulong bit = 1; bit != 0; bit <<= 1)
        {
            check(RoleMenu.IncludeInSearch(0x70526f49, bit) == (bit == 1UL << 55) &&
                !RoleMenu.IncludeInSearch(0x70526f4f, bit), "IP player database filter only");
        }
        nint names = AllocHGlobal(256), keys = names + 128;
        try
        {
            WriteIntPtr(names, names + 32);
            WriteIntPtr(names, 8, names + 48);
            WriteIntPtr(names, 32, keys);
            WriteIntPtr(names, 40, keys + 32);
            WriteInt16(keys, 16, 0x33);
            foreach (var (slot, id) in new (uint, int)[] { (4, 51), (8, 55), (32, 56), (64, 60) })
            {
                WriteInt16(keys, 48, (short)(0x500 | id));
                check(!RoleMenu.InResults(names, slot, 1, 1), "Exclude lower-ranked AIWB");
                check(RoleMenu.InResults(names, slot, 1, 2), "Include tied AIWB");
                check(RoleMenu.InResults(names, 0, 3, 1), "Any position search");
                check(!RoleMenu.InResults(names, slot == 4 ? 8u : 4u, 2, 1), "Different position");
                WriteInt16(keys, 48, (short)(0x2500 | id));
                check(!RoleMenu.InResults(names, 0, 3, 1), "OOP never included");
            }
            WriteIntPtr(names, 8, names + 31);
            check(!RoleMenu.InResults(names, 0, 3, 1), "Reject invalid results range");
            foreach (var mask in new[] { RoleMenu.FullBack, RoleMenu.WingBack })
            {
                for (int i = 0; i < 32; i++)
                {
                    bool valid = mask == RoleMenu.FullBack ? i is 2 or 3 : i is 5 or 6;
                    ulong key = AdvancedInvertedWingBack.Fm27TrialRole.Key;
                    const ulong excluded = 0xfc0484b656f02100;
                    var profile = RoleMenu.Choices((ulong)i, mask, 0x15508e8) & ~excluded;
                    check(profile == (valid ? mask | RoleMenu.IterationBit : mask), "profile filter");
                    check(RoleMenu.Choices((ulong)i, mask, 0x268db4) == (valid ? mask | key : mask) &&
                        RoleMenu.Choices((ulong)i, mask, 0x659914) == (valid ? mask | key : mask), "search filter");
                    check(RoleMenu.Choices((ulong)i, mask, 0) == mask &&
                        RoleMenu.Choices((ulong)i, mask | 1, 0x15508e8) == (mask | 1), "other position callers");
                    for (ulong role = 1; role != 0; role <<= 1)
                    {
                        if ((role & profile) == 0) continue;
                        check(RoleMenu.ProfileEntry(1u << i, role, 0x15509e4) == (valid && role == RoleMenu.IterationBit)
                            && !RoleMenu.ProfileEntry(1u << i, role, 0x21438b8), "isolated profile iteration");
                    }
                }
                int end = 32;
                for (ulong bit = 1; bit != 0; bit <<= 1)
                    if ((mask & bit) != 0)
                    {
                        WriteIntPtr(names, end, names + end);
                        WriteInt64(keys, end, (long)bit);
                        end += 8;
                    }
                foreach (var vector in new[] { names, keys })
                {
                    WriteIntPtr(vector, vector + 32);
                    WriteIntPtr(vector, 8, vector + end);
                    WriteIntPtr(vector, 16, vector + end + 8);
                }
                bool Accept(ulong m) => RoleMenu.CanAppend(m, names, keys, out var n, out var k)
                    && n == names + end && k == keys + end;
                check(Accept(mask), "complete back menu");
                check(!Accept(mask | 1), "unrelated menu");
                WriteIntPtr(names, 16, names + end);
                check(!Accept(mask), "no spare name");
                WriteIntPtr(names, 16, names + end + 8);
                WriteIntPtr(keys, 8, keys + end - 8);
                check(!Accept(mask), "short key list");
                WriteIntPtr(keys, 8, keys + end);
                WriteInt64(keys, 32, ReadInt64(keys, 40));
                check(!Accept(mask), "duplicate key");
            }
        }
        finally { FreeHGlobal(names); }
    }
}
