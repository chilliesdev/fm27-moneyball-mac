"""Detached FM27 ARM64 match-player assignment and inversion tests."""

from pathlib import Path
import struct
import subprocess
import tempfile

from unicorn import UC_HOOK_CODE, UC_ARCH_ARM64, UC_MODE_ARM, UC_PROT_EXEC, UC_PROT_READ, UC_PROT_WRITE, Uc
from unicorn.arm64_const import UC_ARM64_REG_LR, UC_ARM64_REG_PC, UC_ARM64_REG_SP, UC_ARM64_REG_X0, UC_ARM64_REG_X1


def bridge_code(require):
    source = Path(__file__).resolve().parents[2] / "tools/aiwb-trace/RoleScore.S"
    with tempfile.TemporaryDirectory() as tmp:
        library = Path(tmp) / "libAiwbScore.dylib"
        subprocess.run(["xcrun", "clang", "-arch", "arm64", "-dynamiclib", source, "-o", library], check=True)
        dump = subprocess.check_output(["xcrun", "otool", "-s", "__TEXT", "__text", library], text=True)
        words = [int(word, 16) for line in dump.splitlines()[2:] for word in line.split()[1:]]
        require(len(words) == 9, "Unexpected score and timing bridge size")
        return struct.pack("<9I", *words)


def check_bridge(require):
    # Test our own dispatcher without loading the game into the Python process.
    project = Path(__file__).resolve().parent
    source = project.parents[1] / "tools/aiwb-trace"
    with tempfile.TemporaryDirectory() as tmp:
        library = Path(tmp) / "libAiwbRoute.dylib"
        subprocess.run(["xcrun", "clang", "-arch", "arm64", "-dynamiclib", "-O2", source / "Inversion.c",
                        source / "RoleScore.S", project / "bridge/StandIn.c", "-o", library], check=True)
        result = subprocess.run(["dotnet", "run", "--project", project, "-c", "Release",
                                 "--no-build", "--", "--bridge", library],
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        require(result.returncode == 0 and "PASS 160,000 calls" in result.stdout,
                f"Native bridge failed: {result.stdout[-1200:]}")
        print("PASS 160,000 calls through native stand-ins, Dobby and C# on two attach/detach cycles")


def check_match(plugin, arm64_offset, key, require):
    check_bridge(require)
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    with plugin.open("rb") as file:
        base = arm64_offset(file)
        for addr, size in ((0x482a000, 4096), (0x483e000, 0x7000), (0x4854000, 4096),
                           (0x485d000, 4096), (0x4802000, 4096), (0x4662000, 4096),
                           (0x29b000, 8192), (0x54c0000, 0x30000), (0x552e000, 4096), (0x4b26000, 4096)):
            cpu.mem_map(addr, size, UC_PROT_EXEC | UC_PROT_READ)
            file.seek(base + addr)
            cpu.mem_write(addr, file.read(size))
    timing = 0x80000
    cpu.mem_map(timing, 4096, UC_PROT_EXEC | UC_PROT_READ)
    cpu.mem_write(timing, bridge_code(require)[8:])
    player, club, side, match, pitch = 0x10000, 0x14000, 0x18000, 0x22000, 0x3b000
    state, point, context, end = 0x40000, 0x42000, 0x44000, 0x70000
    cpu.mem_map(player, end - player, UC_PROT_READ | UC_PROT_WRITE)

    def call(entry, *args):
        for reg, value in enumerate(args):
            cpu.reg_write(UC_ARM64_REG_X0 + reg, value)
        cpu.reg_write(UC_ARM64_REG_SP, end - 4096)
        cpu.reg_write(UC_ARM64_REG_LR, end)
        cpu.emu_start(entry, end, count=10000)
        require(cpu.reg_read(UC_ARM64_REG_PC) == end, f"Match routine failed at {entry:x}")
        return cpu.reg_read(UC_ARM64_REG_X0)

    def put(addr, fmt, *values):
        cpu.mem_write(addr, struct.pack("<" + fmt, *values))

    def read(addr, fmt):
        return struct.unpack("<" + fmt, cpu.mem_read(addr, struct.calcsize("<" + fmt)))

    # Follow each branch of the real formation dispatcher to the detour
    # boundary. Exercise the return loads and the caller's stores separately.
    # This omits the calculation and stack cleanup inside each callee.
    for attacking in (True, False):
        stack = end - 4096
        source, detail = point - 0x170, point - 0x400
        entry, leave, result, caller = ((0x483e358, 0x4843600, 0xb0, 0x482a7c4) if attacking
                                       else (0x484743c, 0x4854098, 0xe0, 0x482a69c))
        cpu.reg_write(UC_ARM64_REG_SP, stack)
        for reg, value in ((19, player), (20, context), (21, source), (22, state),
                           (23, point), (25, detail), (26, 1)):
            cpu.reg_write(UC_ARM64_REG_X0 + reg, value)
        cpu.emu_start(0x482a7a0 if attacking else 0x482a674, entry, count=20)
        args = [player, state, source, detail, point, stack + 0x40]
        args.extend([context] if attacking else [1, context])
        require(cpu.reg_read(UC_ARM64_REG_PC) == entry and cpu.reg_read(UC_ARM64_REG_LR) == caller and
                [cpu.reg_read(UC_ARM64_REG_X0 + i) for i in range(len(args))] == args, "Target arguments changed")
        put(stack + result, "4f", -12.75, 34.5, 3.25, -99)
        cpu.emu_start(leave, leave + 4, count=1)
        cpu.emu_start(caller, 0x482a6a4, count=4)
        require(read(stack + 0x40, "3f") == (-12.75, 34.5, 3.25), "Target vector lost at caller")
    print("PASS emulated formation dispatcher: both argument lists and 3-coordinate returns")

    ip = [call(0x485d1a8, 1 << bit) for bit in range(64)]
    oop = [call(0x485d698, 1 << bit) for bit in range(64)]
    require(17 not in ip + oop and set(range(1, 97)) - set(ip + oop) == {17}, "Match ID collision")
    require(call(0x485d1a8, key) == 0 and ip[44] == 44 and ip[55] == 51, "Match IDs changed")
    for bit in range(64):
        word = key | (1 << bit)
        put(player + 0x40, "Q", word)
        expected = key if bit in (21, 22, 23, 25, 26, 34) else word
        require(call(0x4b260c0, player) == expected, f"Native role/duty mask mismatch at {bit}")
    print("PASS 64 native role and duty flag checks")
    def invert_entry(c, pc, size, data):
        if read(player + 0x22c8, "I")[0] == 17 and read(player + 0x12a8, "Q")[0] == key:
            c.reg_write(UC_ARM64_REG_PC, 0x48029ec)

    def attack(depth, position, channel, direction, bit):
        # The first caller consumes bit 7 as a boolean. Feed its unmodified
        # flags to the second call site, which consumes the target position.
        stack = end - 4096
        cpu.reg_write(UC_ARM64_REG_SP, stack)
        for reg, value in ((19, player), (20, 0), (25, club), (27, context)):
            cpu.reg_write(UC_ARM64_REG_X0 + reg, value)
        put(stack + 0x58, "Q", context)
        put(stack + 0x80, "Q", state)
        put(stack + 0xc0, "ff", 0, direction * depth)
        put(stack + 0x114, "I", position)
        put(club + (0x3458 if position in (8, 64) else 0x3470), "Q", player)
        cpu.emu_start(0x483f180, 0x483f1a0, count=2000)
        flags, = read(stack + 0x120, "H")
        expected = bit in (44, 55, 58) and depth > -19.5
        require(cpu.reg_read(UC_ARM64_REG_PC) == 0x483f1a0 and bool(flags & 8) == expected,
                f"Inversion probe failed {flags=} {expected=} {bit=} {position=} {depth=}")
        if not expected:
            return
        cpu.reg_write(UC_ARM64_REG_X1, state)
        cpu.reg_write(UC_ARM64_REG_X0 + 21, flags)
        # Do not reuse a translated block that starts at the stop address.
        cpu.ctl_remove_cache(0x4840970, 0x4840980)
        cpu.emu_start(0x4840204, 0x4840970, count=2000)
        require(cpu.reg_read(UC_ARM64_REG_PC) == 0x4840970 and cpu.reg_read(UC_ARM64_REG_X0) == channel | 128,
                "Target lookup missed the native rotation")
        if bit == 58 and depth >= -17.5:
            cpu.reg_write(UC_ARM64_REG_X0, channel | (8192 if depth >= 17.5 else 1024))
        cpu.emu_start(0x4840970, 0x484097c, count=10)
        target = (8192 if depth >= 17.5 else 1024) if bit == 58 and depth >= -17.5 else 128
        require(read(stack + 0x114, "I") == (channel | target,), "Tactical position not consumed")

    checks = 0
    progression = []
    for position in (4, 8, 32, 64):
        left = position in (8, 64)
        channel = 1 << (20 if left else 21)
        for direction in (1, -1):
            for bit in (2, 44, 55, 58):
                cpu.mem_write(player, bytes(end - player))
                put(player + 0x280, "QQ8xQ", match, side, club)
                put(player + 0x12b0, "I60xQ", position, 1 << bit)
                put(player + 0x1388, "I60xQ", 8 if left else 4, 512)
                put(side + 0x630, "Q", match)
                put(side + 0x648, "Q", club)
                put(match + 0x153f8, "Q", pitch)
                put(match + 0x15428, "Q", side if direction > 0 else side + 4096)
                put(match + 0x154ec, "I", 100)
                put(pitch + 0x278, "ff", 34, 52.5)
                put(side + 0x6b8, "f", -34 * direction)
                call(0x4662260, player, player + 0x12b0, player + 0x1388)
                require(read(player + 0x1268, "I60xQ") == (position, 1 << bit) and
                        read(player + 0x1340, "I60xQ") == (8 if left else 4, 512), "Match rows changed")
                require(read(player + 0x22c8, "4I") == (ip[bit], 0, 61, 0), "Match conversion mismatch")
                args = player, state, point - 0x170, point, context
                if 1 << bit == key:
                    put(player + 0x22c8, "I", 17)
                    require(call(0x48029d8, *args) == 0, "Recheck the native inversion ID filter")
                # Enter the real routine after its two ID checks only for AIWB.
                entry = 0x48029ec if 1 << bit == key else 0x48029d8
                for depth in (-35, -19.5, -19, 0, 17.5, 35):
                    put(point, "ff", 0, depth * direction)
                    native = call(entry, *args)
                    expected = 0 if bit == 2 or depth <= -19.5 else channel | 128
                    require(native == expected, f"Native inversion mismatch {position=} {bit=} {depth=}")
                    if bit == 58:
                        phase = call(timing, player, side, match, point, context, position, 0x4802b24)
                        require(phase == expected and cpu.reg_read(UC_ARM64_REG_SP) == end - 4096,
                                "Native timing branch or stack restoration mismatch")
                    checks += 1
                if bit == 58:
                    # Pass the actual FM inversion decisions into the managed
                    # adapter. The ball travels 1 m per tick in both directions.
                    for tick in range(81):
                        depth = 20.5 - abs(40 - tick)
                        put(point, "ff", 0, depth * direction)
                        put(match + 0x154ec, "I", 100 + tick)
                        native = call(entry, *args)
                        progression.append(f"{position} {direction} {tick} {depth} {native}")
                put(side + 0x730, "I", 1)
                require(call(entry, *args) == 0, "Inversion remained active in defence")
                checks += 1
                put(side + 0x730, "I", 0)
                cpu.ctl_flush_tb()
                hook = cpu.hook_add(UC_HOOK_CODE, invert_entry, begin=0x48029d8, end=0x48029d8)
                for depth in (-35, -19.5, -19, 0, 17.5, 35):
                    attack(depth, position, channel, direction, bit)
                cpu.hook_del(hook)
                # Reproduce the extra team data used by the startup check.
                # The normal inversion query must still accept this shape.
                teammate = player + 0x38000
                put(teammate + 0x288, "Q", side)
                put(side + 0x140, "QQ", player, teammate)
                put(side + 0x746, "B", 2)
                put(match + 0x154ec, "I", 1000 + position * 100 + bit)
                put(point, "ff", 0, 35 * direction)
                require(call(entry, *args) == (0 if bit == 2 else channel | 128),
                        "Detached target inputs no longer yield the native pivot")
    project = Path(__file__).resolve().parent
    sweep = subprocess.run(["dotnet", "run", "--project", project, "-c", "Release",
                            "--no-build", "--", "--progression"],
                           input="\n".join(progression), text=True, stdout=subprocess.PIPE, check=True)
    print(sweep.stdout.strip())
    print("PASS emulated inversion with 32 detached target inputs")
    print("PASS native dispatcher and 192 emulated attacking probes, including 96 target lookups")
    print(f"PASS emulated match: 128 ID conversions, 32 assignments and {checks} native inversion checks")
