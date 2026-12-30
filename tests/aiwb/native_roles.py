"""Check FM27's ARM64 in-possession role conversion without starting FM or opening saves."""
import argparse
import hashlib
from functools import lru_cache
from itertools import combinations
import os
from pathlib import Path
import re
import struct
import subprocess
import tempfile
from uuid import UUID

from unicorn import UC_HOOK_CODE, Uc, UC_ARCH_ARM64, UC_MODE_ARM, UC_PROT_READ, UC_PROT_EXEC, UC_PROT_WRITE
from unicorn.arm64_const import (UC_ARM64_REG_LR, UC_ARM64_REG_PC, UC_ARM64_REG_SP,
                                UC_ARM64_REG_X0, UC_ARM64_REG_X1, UC_ARM64_REG_X2,
                                UC_ARM64_REG_X3, UC_ARM64_REG_X4, UC_ARM64_REG_X5, UC_ARM64_REG_X9, UC_ARM64_REG_X10, UC_ARM64_REG_X20,
                                UC_ARM64_REG_X19, UC_ARM64_REG_X21, UC_ARM64_REG_X22, UC_ARM64_REG_X23, UC_ARM64_REG_X24,
                                UC_ARM64_REG_X25, UC_ARM64_REG_X26, UC_ARM64_REG_X27,
                                UC_ARM64_REG_X28, UC_ARM64_REG_X29)


GAME = Path(os.environ.get("FM27_GAME", Path.home() /
    "Library/Application Support/Steam/steamapps/common/Football Manager 27"))
PLUGIN = GAME / "fm.app/Contents/PlugIns/game_plugin.bundle/Contents/MacOS/game_plugin"
# Addresses below are relative to the ARM64 slice of this specific build only.
BUILD = UUID("82818D44-7C55-3BFB-A26A-8A1DCE7805C9")
# Test key shared with the private RolesData in RegistryProbe.cs.
UI_TEST_KEY = 1 << 58


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def arm64_offset(file):
    magic, count = struct.unpack(">II", file.read(8))
    require(magic == 0xcafebabe and count <= 16, "Expected a universal Mach-O")
    for _ in range(count):
        cpu, _, offset, _, _ = struct.unpack(">5I", file.read(20))
        if cpu != 0x100000c:
            continue
        file.seek(offset)
        header = struct.unpack("<8I", file.read(32))
        require(header[0] == 0xfeedfacf and header[1] == cpu, "Invalid ARM64 slice")
        for _ in range(header[4]):
            command, size = struct.unpack("<II", file.read(8))
            require(8 <= size <= header[5], "Invalid Mach-O command")
            if command == 0x1b:
                require(size == 24 and UUID(bytes=file.read(16)) == BUILD, "Unverified game_plugin version")
                return offset
            file.seek(size - 8, 1)
        break
    raise ValueError("Missing ARM64 UUID")


def check_entries():
    source = Path(__file__).resolve().parents[2] / "tools/aiwb-trace/NativeTeam.cs"
    entries = re.findall(r'\((0x[0-9a-f]+),\s*"([0-9A-F]{16})"\)', source.read_text())
    require(len(entries) >= 36 and len(dict(entries)) == len(entries), "Missing or duplicate image checks")
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for address, expected in entries:
            file.seek(base + int(address, 16))
            require(hashlib.sha256(file.read(32)).hexdigest()[:16].upper() == expected,
                    f"Unexpected installed game code at {address}")
    print(f"PASS {len(entries)} FM27 native entry and call site checks")


def check_unpack():
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for start, size in ((0x4989000, 0x5000), (0x5532000, 0x2000)):
            cpu.mem_map(start, size, UC_PROT_READ | UC_PROT_EXEC)
            file.seek(base + start)
            cpu.mem_write(start, file.read(size))
    xi, packed, end = 0x10000, 0x12000, 0x14000
    cpu.mem_map(xi, 0x5000, UC_PROT_READ | UC_PROT_WRITE)
    for pos, slot in ((51, 4), (55, 8), (56, 32), (60, 64)):
        cpu.mem_write(packed, struct.pack("<H", pos | (20 << 6)) * 11)
        for reg, value in ((UC_ARM64_REG_X0, xi), (UC_ARM64_REG_X1, packed), (UC_ARM64_REG_X2, 0),
                           (UC_ARM64_REG_X3, 0), (UC_ARM64_REG_SP, end), (UC_ARM64_REG_LR, end)):
            cpu.reg_write(reg, value)
        cpu.emu_start(0x4989a98, end, count=10000)
        require(cpu.reg_read(UC_ARM64_REG_PC) == end, "Unpack did not return")
        for i in range(11):
            position, word = struct.unpack("<I60xQ", cpu.mem_read(xi + 0x120 + i * 72, 72))
            require(position == slot and word == 0x200000, "Unexpected packed formation fallback")
    print("PASS reproduced loss of compact AIWB index 51 in 44 native formation reads")


def check_change_formation():
    """Check the editor's phase dispatch and the arguments to the IP reader."""
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for start in (0x529000, 0x4989000):
            cpu.mem_map(start, 4096, UC_PROT_READ | UC_PROT_EXEC)
            file.seek(base + start)
            cpu.mem_write(start, file.read(4096))
    sp, preset = 0x18000, 0x14000
    cpu.mem_map(0x10000, 0x10000, UC_PROT_READ | UC_PROT_WRITE)

    def run(start, stop):
        cpu.emu_start(start, stop, count=100)
        require(cpu.reg_read(UC_ARM64_REG_PC) == stop, "Unexpected Change Formation branch")

    for phase in (0, 1):
        cpu.reg_write(UC_ARM64_REG_SP, sp)
        cpu.reg_write(UC_ARM64_REG_X23, phase)
        run(0x529800, 0x529808 if phase else 0x52982c)
        # The UI supplies the chosen preset number. Stop at the preset
        # lookup and substitute a detached 24-byte result.
        cpu.reg_write(UC_ARM64_REG_X0, 3)
        if not phase:
            run(0x529830, 0x529838)
            require(cpu.reg_read(UC_ARM64_REG_X0) == sp + 0x68, "OOP tactic copy")
            continue
        run(0x52980c, 0x49898fc)
        require(cpu.reg_read(UC_ARM64_REG_X0) == 3, "IP preset number")
        cpu.reg_write(UC_ARM64_REG_X0, preset)
        run(0x4989900, 0x4989924)
        run(0x4989928, 0x4989a98)
        args = [cpu.reg_read(reg) for reg in (UC_ARM64_REG_X0, UC_ARM64_REG_X1,
                                               UC_ARM64_REG_X2, UC_ARM64_REG_X3)]
        require(args == [sp + 0x68, sp - 0x60, 1, 0], "IP formation reader signature")
    print("PASS Change Formation dispatch and IP tactic copy")


def check_tactic_reset():
    """Reproduce FM's unmodified IP fallback on detached XIs up to instruction reset."""
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    cpu.mem_map(0x4b29000, 0x3000, UC_PROT_READ | UC_PROT_EXEC)
    with PLUGIN.open("rb") as file:
        file.seek(arm64_offset(file) + 0x4b29000)
        cpu.mem_write(0x4b29000, file.read(0x3000))
    lineup = 0x10000
    cpu.mem_map(lineup, 0x5000, UC_PROT_READ | UC_PROT_WRITE)
    for slot in (4, 8, 32, 64):
        for index in range(11):
            row = lineup + index * 72
            cpu.mem_write(lineup, bytes(11 * 72))
            cpu.mem_write(row, struct.pack("<I60xQ", slot, UI_TEST_KEY | 0x200000))
            cpu.reg_write(UC_ARM64_REG_X0, lineup)
            cpu.reg_write(UC_ARM64_REG_X1, index)
            cpu.reg_write(UC_ARM64_REG_SP, 0x14000)
            cpu.reg_write(UC_ARM64_REG_LR, 0x13000)
            cpu.emu_start(0x4b2a77c, 0x4b2aa98, count=20000)
            fallback, = struct.unpack("<Q", cpu.mem_read(row + 64, 8))
            require(cpu.reg_read(UC_ARM64_REG_PC) == 0x4b2aa98 and fallback == (4 if slot in (4, 8) else 8),
                    f"Unexpected FM tactic fallback {slot=} {index=} {fallback=}")
    print("PASS reproduced stock AIWB reset across all 44 XI rows and back positions")


def check_back_lists():
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    pc, row, end = 0x10000, 0x20000, 0x30000
    cpu.mem_map(pc, 4096, UC_PROT_READ | UC_PROT_EXEC)
    cpu.mem_map(row, 4096, UC_PROT_READ | UC_PROT_WRITE)
    with PLUGIN.open("rb") as file:
        file.seek(arm64_offset(file) + 0x4aae94c)
        cpu.mem_write(pc, file.read(0x4aaea34 - 0x4aae94c))
    for i in range(32):
        slot = 1 << i
        cpu.mem_write(row, struct.pack("<I", slot))
        cpu.reg_write(UC_ARM64_REG_X0, row)
        cpu.reg_write(UC_ARM64_REG_LR, end)
        cpu.emu_start(pc, end, count=80)
        full, wing = 0x9010000000000c, 0x80104000000008
        menu = cpu.reg_read(UC_ARM64_REG_X0)
        require(cpu.reg_read(UC_ARM64_REG_PC) == end and
                (menu == full) == (slot in (4, 8)) and (menu == wing) == (slot in (32, 64)),
                f"Unexpected native back menu at {slot=}")
    print("PASS native menu masks for 32 single-bit positions")


def check_role_titles():
    """Exercise FM's concept lookup with an isolated, sorted dictionary."""
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    pc, data, end = 0x10000, 0x20000, 0x30000
    cpu.mem_map(pc, 0x1000, UC_PROT_READ | UC_PROT_EXEC)
    cpu.mem_map(data, 0x2000, UC_PROT_READ | UC_PROT_WRITE)
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for start, stop, offset in [(0x4ab59a8, 0x4ab5ea4, 0), (0x10e4af4, 0x10e4c20, 0x600)]:
            file.seek(base + start)
            cpu.mem_write(pc + offset, file.read(stop - start))
    cpu.reg_write(UC_ARM64_REG_SP, data + 0x1f00)

    def invoke(offset, value):
        cpu.reg_write(UC_ARM64_REG_X0, data)
        cpu.reg_write(UC_ARM64_REG_X1, value)
        cpu.reg_write(UC_ARM64_REG_LR, end)
        cpu.emu_start(pc + offset, end, count=120)
        require(cpu.reg_read(UC_ARM64_REG_PC) == end, "Concept lookup failed")
        return cpu.reg_read(UC_ARM64_REG_X0)

    cpu.mem_write(data + 0x88, struct.pack("<Q", data + 0x100))
    cpu.mem_write(data + 0x100, struct.pack("<QQ", data + 0x200, data + 0x210))
    cpu.mem_write(data + 0x200, struct.pack("<QQ", data + 0x300, data + 0x400))
    for mask, expected_id, record in ((8, 0x70b, 0x400), (UI_TEST_KEY, 15, 0x300)):
        cpu.mem_write(data, struct.pack("<Q", mask))
        cpu.mem_write(data + record + 12, struct.pack("<I", expected_id))
        require(invoke(0, 0) == expected_id and invoke(0x600, expected_id) == data + record,
                "Unexpected tactical role concept")
    require(invoke(0x600, 0x80000000) == 0, "Title did not reach native formatter fallback")
    print("PASS native wing-back and generic title IDs, isolated dictionary miss")


def check_profile_lists():
    """Run the installed position masks and the three native role-loop predicates."""
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    pc, end = 0x10000, 0x20000
    cpu.mem_map(pc, 0x1000, UC_PROT_READ | UC_PROT_EXEC)
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for address, offset, length in [(0x4ab8640, 0, 0xe8), (0x1550884, 0x200, 16),
                                        (0x15508f0, 0x300, 24), (0x268e0c, 0x500, 12),
                                        (0x65996c, 0x600, 12)]:
            file.seek(base + address)
            cpu.mem_write(pc + offset, file.read(length))
    cpu.emu_start(pc + 0x200, pc + 0x210, count=4)
    excluded = cpu.reg_read(UC_ARM64_REG_X21)
    require(excluded == 0xfc0484b656f02100, "Profile role mask changed")
    for slot in (4, 8, 32, 64):
        cpu.reg_write(UC_ARM64_REG_X0, slot)
        cpu.reg_write(UC_ARM64_REG_LR, end)
        cpu.emu_start(pc, end, count=40)
        stock = cpu.reg_read(UC_ARM64_REG_X0)
        require(stock == (0x9010000000000c if slot <= 8 else 0x80104000000008), "Position cache changed")
        for offset in (0x300, 0x500, 0x600):
            for extra in (0, 1 << 57, UI_TEST_KEY):
                cpu.reg_write(UC_ARM64_REG_X20, stock | extra)
                cpu.reg_write(UC_ARM64_REG_X21, excluded if offset == 0x300 else stock | extra)
                cpu.reg_write(UC_ARM64_REG_X24, 1)
                cpu.reg_write(UC_ARM64_REG_X27, 1)
                found = 0
                for bit in range(64):
                    cpu.reg_write(UC_ARM64_REG_X23, bit)
                    count = 6 if offset == 0x300 else 3
                    cpu.emu_start(pc + offset, end, count=count)
                    if cpu.reg_read(UC_ARM64_REG_PC) == pc + offset + count * 4:
                        found |= 1 << bit
                expected = stock if offset == 0x300 and extra == UI_TEST_KEY else stock | extra
                require(found == expected, f"Menu mismatch {slot=} {offset=:x} {extra=:x} {found=:x}")
    # The Player Database inlines position masks rather than reading the cache.
    start = pc + 0x800
    with PLUGIN.open("rb") as file:
        file.seek(arm64_offset(file) + 0x123f1b4)
        cpu.mem_write(start, file.read(0x123f418 - 0x123f1b4))
    for index in range(15):
        if index == 1:
            continue
        slot = 1 << index
        cpu.reg_write(UC_ARM64_REG_X0, slot)
        cpu.reg_write(UC_ARM64_REG_LR, end)
        cpu.emu_start(pc, end, count=40)
        native = cpu.reg_read(UC_ARM64_REG_X0)
        cpu.emu_start(start, start + 24)
        cpu.reg_write(UC_ARM64_REG_X27, slot)
        cpu.emu_start(start + 0x70, start + 0x190, count=50)
        require(cpu.reg_read(UC_ARM64_REG_PC) == start + 0x190 and
                cpu.reg_read(UC_ARM64_REG_X19) == native and
                bool(native & (1 << 55)) == (slot in (4, 8, 32, 64)), f"Database filter changed {slot=}")
    print("PASS profile and recruitment role loops, plus 14 native Player Database positions")


def check_search_results():
    """Execute both loops of the IP rank comparator with installed tables."""
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    entry, end = 0x128168c, 0x12817a8
    tables = (entry & ~4095) + 16961 * 4096
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for addr, access in ((entry & ~4095, UC_PROT_READ | UC_PROT_EXEC), (tables, UC_PROT_READ)):
            cpu.mem_map(addr, 4096, access)
            file.seek(base + addr)
            cpu.mem_write(addr, file.read(4096))
    masks = struct.unpack("<51Q", cpu.mem_read(tables + 0x970, 51 * 8))
    data = 0x10000
    cpu.mem_map(data, 4096, UC_PROT_READ | UC_PROT_WRITE)
    cpu.mem_write(data, struct.pack("<QQ", data + 32, data + 48))
    cpu.mem_write(data + 32, struct.pack("<QQ", data + 64, data + 128))
    cpu.mem_write(data + 80, struct.pack("<H", 0x2000))
    for slot, packed in ((4, 51), (8, 55), (32, 56), (64, 60)):
        for key, index in ((8, masks.index(8)), (UI_TEST_KEY, 51)):
            cpu.mem_write(data + 144, struct.pack("<H", packed | (((index - 31) & 127) << 6)))
            for requested, tied in ((1, 1), (1, 2), (3, 1)):
                for pos in (0, 4, 8, 32, 64):
                    for reg, value in ((UC_ARM64_REG_X0, key), (UC_ARM64_REG_X19, pos),
                                       (UC_ARM64_REG_X20, tied), (UC_ARM64_REG_X21, data),
                                       (UC_ARM64_REG_X22, requested)):
                        cpu.reg_write(reg, value)
                    cpu.emu_start(entry, end, count=150)
                    expected = key == 8 and max(requested, tied) >= 2 and pos in (0, slot)
                    require(cpu.reg_read(UC_ARM64_REG_PC) == end and cpu.reg_read(UC_ARM64_REG_X0) == expected,
                            f"Native rank comparison changed {slot=} {key=} {pos=} {requested=} {tied=}")
    print("PASS 120 native rank and position comparisons, stock rejection of index 51")


def converters():
    # Two leaf fragments only. No game code runs on the host. Only the scratch
    # page is writable. Stop before the decoder calls any other function.
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    encoder, decoder, table, scratch = 0x10000, 0x20000, 0x30000, 0x40000
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for address, start, size, access in (
            (encoder, 0x4ac71e8, 0x33c, UC_PROT_READ | UC_PROT_EXEC),
            (decoder, 0xd542e0, 0x34, UC_PROT_READ | UC_PROT_EXEC),
            (table, 0x54b9c40, 51 * 8, UC_PROT_READ),
        ):
            file.seek(base + start)
            data = file.read(size)
            require(len(data) == size, "Truncated game_plugin")
            if address == table:
                # Count identical lookup arrays, without assuming every copy is in use.
                file.seek(base)
                require(file.read().count(data) == 35, "Recheck compact role table copies")
            cpu.mem_map(address, 4096, access)
            cpu.mem_write(address, data)
    cpu.mem_map(scratch, 4096, UC_PROT_READ | UC_PROT_WRITE)

    def convert(mask):
        cpu.reg_write(UC_ARM64_REG_X0, scratch)
        cpu.reg_write(UC_ARM64_REG_X1, mask)
        cpu.reg_write(UC_ARM64_REG_LR, encoder + 0x400)
        cpu.mem_write(scratch, b"\xff\xff")
        cpu.emu_start(encoder, encoder + 0x400, count=200)
        require(cpu.reg_read(UC_ARM64_REG_PC) == encoder + 0x400, "Encoder did not return")
        packed = int.from_bytes(cpu.mem_read(scratch, 2), "little")
        require(packed & 0xc03f == 0xc03f and not packed & 0x2000, "Invalid IP record")
        cpu.reg_write(UC_ARM64_REG_X28, packed)
        cpu.reg_write(UC_ARM64_REG_X24, table)
        cpu.reg_write(UC_ARM64_REG_X1, 0xffffffffffffffff)
        cpu.emu_start(decoder, decoder + 0x34, count=16)
        require(cpu.reg_read(UC_ARM64_REG_PC) == decoder + 0x34, "Decoder did not finish")
        return cpu.reg_read(UC_ARM64_REG_X1)
    return convert


def selection_path(*, extended=False):
    """Run only the part after player lookup and before tactic notification.

    Both IP menu actions reach this path. Keep the original relative distances
    between fragments for direct branch instructions and PC-relative constants.
    """
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for start, size, executable in (
            (0x2ead000, 0x1000, True),     # instruction editor
            (0x560000, 0x1000, True),      # role selection
            (0x4b21000, 0x9000, True),     # role and instruction helpers
            (0x553a000, 0x1000, False),    # instruction constants
        ):
            file.seek(base + start)
            data = file.read(size)
            require(len(data) == size, "Truncated selection code")
            cpu.mem_map(start, size, UC_PROT_READ | (UC_PROT_EXEC if executable else 0))
            cpu.mem_write(start, data)

    if extended:
        emulate_extension(cpu, selection=True)
    slot = 0x70000
    entries = slot + 0x100
    cpu.mem_map(slot, 0x4000, UC_PROT_READ | UC_PROT_WRITE)

    def select(position, requested, instructions=0, *, extra=0, old=None):
        # Synthetic position and two 24-byte instruction rows. Include the
        # zero-key row to avoid a heap allocation when the role is discarded.
        cpu.mem_write(slot, bytes(0x4000))
        cpu.mem_write(slot, struct.pack("<4Q", position, entries, entries + 48, entries + 48))
        if old is None:
            old = 8 if requested == 4 else 4
        cpu.mem_write(slot + 0x40, struct.pack("<Q", old))
        cpu.mem_write(entries, struct.pack("<6Q", 0, 0, 0xff00000000,
                                           requested, instructions, 0xff00000000))
        cpu.reg_write(UC_ARM64_REG_X20, slot)
        # Additional bits on the incoming event do not change the stored
        # instruction row for the original role.
        cpu.reg_write(UC_ARM64_REG_X21, requested | extra)
        cpu.reg_write(UC_ARM64_REG_SP, slot + 0x3000)
        cpu.emu_start(0x560564, 0x5605b0, count=50000)
        require(cpu.reg_read(UC_ARM64_REG_PC) == 0x5605b0, "Selection did not finish")
        # Read the role through the native getter so duty flags are excluded.
        cpu.reg_write(UC_ARM64_REG_X0, slot)
        cpu.reg_write(UC_ARM64_REG_LR, 0x560000)
        cpu.emu_start(0x4b260c0, 0x560000, count=8)
        require(cpu.reg_read(UC_ARM64_REG_PC) == 0x560000, "Role read did not finish")
        role = cpu.reg_read(UC_ARM64_REG_X0)
        kept = int.from_bytes(cpu.mem_read(entries + 32, 8), "little") if role == requested else None
        return role, kept
    if extended:
        def use_key(c, pc, size, data):
            target = UC_ARM64_REG_X4 if pc == 0x4b260d4 else UC_ARM64_REG_X2
            require(c.reg_read(UC_ARM64_REG_X0) == slot and not c.reg_read(target), "Editor argument mismatch")
            c.reg_write(target, UI_TEST_KEY)

        for addr in (0x4b260d4, 0x4b27160):
            cpu.hook_add(UC_HOOK_CODE, use_key, begin=addr, end=addr)
        locked = (1 << 16) | (1 << 22) | (1 << 27)
        group = slot + 0x200
        for position in BACKS:
            select(position, UI_TEST_KEY, locked)
            cpu.mem_write(entries, struct.pack("<QQ", 4, 128))
            expected = locked
            for pi in (24, 18, 7, 3):
                cpu.mem_write(group, struct.pack("<I", pi))
                for value in (pi, 0):
                    expected ^= 1 << pi
                    for n, arg in enumerate((slot + 0x300, slot, value, group, 1)):
                        cpu.reg_write(UC_ARM64_REG_X0 + n, arg)
                    cpu.reg_write(UC_ARM64_REG_LR, 0x2ead848)
                    cpu.emu_start(0x2ead628, 0x2ead848, count=10000)
                    require(cpu.reg_read(UC_ARM64_REG_PC) == 0x2ead848 and cpu.reg_read(UC_ARM64_REG_X0) == 1,
                            "Editor did not finish")
                    require(struct.unpack("<6Q", cpu.mem_read(entries, 48)) ==
                            (4, 128, 0xff00000000, UI_TEST_KEY, expected, 0xff00000000), "Wrong row edited")
        print("PASS native editor: 32 optional instruction changes preserved all locks and the Full-Back row")
    return select


def check_selection(roles):
    select = selection_path()
    unused = {"NNFB", "BWM", "A", "EG", "REG", "MEZ", "VOL", "DW", "WTF", "CF"}
    accepted = {bit for bit, code in roles.items() if code not in unused}
    require(len(accepted) == 40, "Recheck role selection coverage")
    for bit in range(64):
        role, _ = select(8, 1 << bit)
        require(role == (1 << bit if bit in accepted else 0), f"Unexpected selected role {bit=}")
    print("PASS native IP selection: 40 single bits retained, 24 cleared before notification")

    # Test each option alone to distinguish a slot restriction from a conflict
    # with another selected instruction. Then test the locked set together.
    core = (1 << 16) | (1 << 22)  # cut inside, make more runs
    channels, late = 1 << 27, 1 << 42
    backs = {bit for bit, code in roles.items() if code in {"FB", "WB", "AWB", "IWB", "IFB", "PWB"}}
    require(len(backs) == 6, "Missing back role")
    for pos in (4, 8, 32, 64):
        require(select(pos, UI_TEST_KEY, core | channels)[0] == 0,
                f"Recheck private registry key at {pos=}")
        for bit in backs:
            for options in (channels, late, core | channels, core | channels | late):
                result = select(pos, 1 << bit, options)
                require(result == (1 << bit, options & core), f"Instruction change {pos=} {bit=} {options=}")
    # Positive control at AMC. This does not assert that the UI offers any
    # particular assignment or that flags reproduce movement in a match.
    require(select(8192, 1 << 56, channels | late) == (1 << 56, channels | late),
            "Channel Midfielder control failed")
    print("PASS 96 back-slot checks: channels and late arrival removed. AMC control kept both.")
    # Synthetic rows only. Most of these roles are not selectable at a
    # wide defensive position. Check the validator independently of the UI.
    for pos in (4, 8, 32, 64):
        for bit in accepted:
            code = roles[bit]
            expected = channels if code in {"AM", "CHM"} else late if code in {"W", "PW", "IW"} else 0
            require(select(pos, 1 << bit, channels | late) == (1 << bit, expected),
                    f"Unexpected back-slot instruction pair {pos=} {code=}")
            require(select(pos, 1 << bit, channels | late, extra=UI_TEST_KEY) == (1 << bit, expected),
                    f"Private UI key changed selection {pos=} {code=}")
    print("PASS 160 role and slot combinations: none preserved both instructions")
    return {1 << bit for bit in accepted}


def read_trace(path, accepted):
    prefix = ":AIWB role trace] "
    messages = [line.split(prefix, 1)[1] for line in path.read_text(errors="replace").splitlines()
                if prefix in line]
    require(sum(line.startswith("AIWB trace active.") for line in messages) == 1, "Missing or mixed sessions")
    require(not any("failed" in line for line in messages), "Failed read in trace")
    require([s for s in messages if s.startswith("Setup ")] == ["Setup IP=40 OOP=39"], "Unexpected setup")
    assets = {}
    for line in messages:
        if line.startswith("IP asset "):
            match = re.fullmatch(r"IP asset (\d+) (\w+) mask=(\d+)", line)
            require(match and int(match[1]) == len(assets) and match[2] not in assets, "Invalid asset list")
            assets[match[2]] = int(match[3])
    require(len(assets) == 40 and set(assets.values()) == accepted, "UI and native IP masks differ")
    return messages, assets


def check_registry(path, accepted):
    messages, _ = read_trace(path, accepted)
    require([m for m in messages if m.startswith("Private registry:")] == [
        "Private registry: AIWB IP=41 OOP=39. Two rebuilds preserved all 79 originals.",
        "Private registry: AIWB removed. Source IP=40 OOP=39 unchanged.",
        "Private registry: FM formatter preserved AIWB name, code and description.",
    ], "Incomplete private registry test")
    require(not any(m.startswith(("Tactic event", "Planner after")) for m in messages),
            "Unexpected tactic activity in registry-only run")
    print("PASS private UI registry trace: distinct IP entry, two rebuilds, cleanup and text formatting")


def check_native_client(path, accepted, *, editor=False):
    """Require a complete BepInEx run, separate from all emulated checks."""
    messages, _ = read_trace(path, accepted)
    observed = [line for line in messages if line.startswith(("Live registry:", "Native XI:"))]
    edit = "Native XI: edited and reset four optional IP choices at all four positions."
    if editor or edit in observed:
        require(len(observed) >= 4 and observed.pop(3) == edit, "Missing editor trial")
        print("PASS recorded native editor: four attacking options changed and reset at four positions")
    require(observed == [
        "Live registry: AIWB resolved IP only. IP=41 OOP=39. Original entries preserved.",
        "Native XI: 24 built-in controls. Stock compact reader returned GK at all four slots.",
        "Native XI: BepInEx hooks preserved 24 IP/OOP and team instruction controls.",
        "Native XI: 256 AIWB round trips. Nine instruction fields verified on detached team records.",
        "Native XI: FM added the instruction row. All 256 Full-Back and AIWB switches preserved both rows.",
        "Live registry: restored IP=40 OOP=39. No tactic submitted.",
    ], "Missing or out-of-order FM27 live registry and native team results")
    require(not any(m.startswith(("Tactic event", "Planner after")) for m in messages[:messages.index(observed[-1])]),
            "Unexpected tactic event during detached test")
    print("PASS recorded FM27 client: live UI lookup and 256 detached XI trials via native hooks")


def check_registration(path, accepted):
    check_native_client(path, accepted, editor=True)
    messages, _ = read_trace(path, accepted)
    stages = [
        "Native attributes: 69 highlight checks, 15 eligible training attributes, 276 weighted scores and familiarity on separate inputs.",
        "Native targets: 48 stock controls, 8 AIWB pocket targets and 8 unchanged recovery targets.",
        "Native match: 32 detached assignments, 192 inversion probes and 224 position checks in both directions.",
        "Live registry: restored IP=40 OOP=39. No tactic submitted.",
        "Role menu Role description, movement tooltip and three instruction strings resolved.",
        "Role menu Stored list and lookup IP=41 OOP=39. All 79 originals verified.",
        "AIWB selector active in isolated client.",
    ]
    require([line for line in messages if line in stages] == stages, "Incomplete activation checks")
    print("PASS recorded startup: native scoring, training eligibility, match probes, text and extended registry")


def check_preview(path):
    expected = {(slot, depth) for slot in (4, 8) for depth in (-33.19, 0, 33.19)}
    for line in path.read_text().splitlines():
        match = re.search(r"preview slot=(\d+) depth=([-\d.]+) original=([-\d.]+),([-\d.]+) target=([-\d.]+),([-\d.]+)$", line)
        require(match, "Malformed preview")
        slot = int(match[1])
        depth, x, y, tx, ty = map(float, match.groups()[1:])
        require((slot, depth) in expected, "Unexpected or duplicate phase")
        expected.remove((slot, depth))
        sign = 1 if slot == 4 else -1
        target = (sign * 27, -27.74) if depth < 0 else (sign * 15, 8.98 if depth == 0 else 32.29)
        require((tx, ty) == target and (depth >= 0 or (x, y) == target), "Wrong preview coordinates")
    require(not expected, "Missing projected AIWB position")
    print("PASS recorded FM27 visualiser: both full-backs in all three phases")


def check_match_selection(path, accepted):
    """The first full fixture proved selection and compilation only."""
    messages, _ = read_trace(path, accepted)
    key = UI_TEST_KEY
    planner = f"Planner after event 2: slot=4 IP={key}, slot=8 IP={key}"
    require("Role menu AIWB raw attribute lookup" in messages and planner in messages, "Missing both AIWBs")
    locked = (1 << 16) | (1 << 22) | (1 << 27)
    after = messages[messages.index(planner) + 1:]
    for index, slot in [(1, 4), (4, 8)]:
        compiled = f"Role menu compiled index={index} slot={slot} choices={locked} bits=165008104A2949"
        assigned = f"Role menu match assignment slot={slot} id=17"
        require(compiled in after and assigned in after and after.index(compiled) < after.index(assigned),
                f"Missing compiled instructions or match ID at {slot}")
    require("Tactic event 4 EventFmxConfirmTacticalChanges" in after, "Missing tactical confirmation")
    print("PASS recorded fixture session: both back slots, locked choices and match ID 17. Movement unverified.")


def check_selector(path, accepted):
    """Use native assignment and two stable FM planner reads per event."""
    messages, assets = read_trace(path, accepted)
    key = UI_TEST_KEY
    require("AIWB selector active in isolated client." in messages and
            "Role menu native label Advanced Inverted Wing-Back" in messages and
            "Role menu native label AIWB" in messages, "Inactive AIWB selector or missing label")
    fb = sum(assets[n] for n in ("FullBack", "WingBack", "InsideWingBack", "InsideFullBack", "PlaymakingWingBack"))
    wb = fb - assets["FullBack"] - assets["InsideFullBack"] + assets["AdvancedWingBack"]
    for slot, original in ((4, fb), (8, fb), (32, wb), (64, wb)):
        require(f"Role menu options slot={slot} original={original} added={key}" in messages,
                f"Missing native position choices for {slot}")
    events = [m for m in messages if m.startswith("Tactic event ")]
    assignments = [m for m in messages if m.startswith("Role menu native selection ")]
    replies = [m for m in messages if m.startswith("Planner after ")]
    require(len(events) == len(assignments) == len(replies) >= 6, "Incomplete native selection trace")
    state = {4: assets["InsideWingBack"], 8: assets["InsideFullBack"]}
    assigned, restored = set(), set()
    locked = (1 << 16) | (1 << 22) | (1 << 27)
    for n, (event, selection, result) in enumerate(zip(events, assignments, replies), 1):
        require(event == f"Tactic event {n} EventFmxSelectRole", f"Unexpected event {n}")
        match = re.fullmatch(r"Role menu native selection slot=(\d+) previous=(\d+) requested=(\d+)(?: flags=(\d+))?", selection)
        require(match, f"Invalid assignment at {n}")
        slot, old, new = map(int, match.groups()[:3])
        if slot in (32, 64) and 4 in state:
            require(restored >= {4, 8}, "Back roles not restored before formation change")
            state = {32: assets["WingBack"], 64: assets["WingBack"]}
        require(state.get(slot) == old and new != old, f"Wrong previous role at {n}")
        if new == key:
            require(match[4] and int(match[4]) == locked, f"Unexpected defaults at event {n}")
            assigned.add(slot)
        else:
            require(old == key and new in accepted and not match[4], f"Invalid switch at {n}")
            restored.add(slot)
        state[slot] = new
        expected = ", ".join(f"slot={pos} IP={role}" for pos, role in state.items())
        require(result == f"Planner after event {n}: {expected}", f"Planner mismatch at {n}")
    require(assigned == restored == {4, 8, 32, 64}, "Missing AIWB assignment or switch back")
    print(f"PASS recorded native AIWB selector: {len(events)} planner changes, four slots, three defaults")


def check_reselection(path, accepted):
    messages, assets = read_trace(path, accepted)
    key, original, right = UI_TEST_KEY, assets["InsideFullBack"], assets["InsideWingBack"]
    locked = (1 << 16) | (1 << 22) | (1 << 27)
    roam = locked | (1 << 24)
    both = roam | (1 << 18)
    expected = ["AIWB selector active in isolated client."]
    for event, old, new, flags in ((1, original, key, f" flags={locked}"),
                                    (2, key, original, ""), (3, original, key, f" flags={both}")):
        expected += [f"Tactic event {event} EventFmxSelectRole",
                     f"Role menu native selection slot=8 previous={old} requested={new}{flags}",
                     f"Planner after event {event}: slot=4 IP={right}, slot=8 IP={new}"]
        if event == 1:
            expected += [f"Role menu instruction slot=8 id=24 result=1 before={locked} after={roam}",
                         f"Role menu instruction slot=8 id=18 result=1 before={roam} after={both}"]
    relevant = ("AIWB selector active", "Tactic event", "Role menu native selection",
                "Planner after", "Role menu instruction")
    require([m for m in messages if m.startswith(relevant)] == expected, "AIWB reselection lost edits")
    print("PASS recorded D(L) career edits: Roam and Shoot More survived AIWB to IFB to AIWB")


def check_trace(path, accepted):
    """Compare the six native menu selections described in the AIWB README."""
    messages, assets = read_trace(path, accepted)
    first = next(iter(assets.values()))
    misses = 0
    hits = set()
    for line in messages:
        if line.startswith("IP lookup "):
            match = re.fullmatch(r"IP lookup \d+ requested=(\d+) returned=(\d+)", line)
            require(match, "Missing lookup result")
            requested, actual = map(int, match.groups())
            require(actual == (requested if requested in accepted else first), "Unexpected IP lookup")
            if requested == actual:
                hits.add(requested)
            else:
                misses += 1
    iwb, awb = assets["InsideWingBack"], assets["AdvancedWingBack"]
    ifb, pwb = assets["InsideFullBack"], assets["PlaymakingWingBack"]
    require({iwb, awb, pwb} <= hits, "Missing wing-back lookup")
    states = [(4, 8, iwb, iwb), (4, 8, pwb, iwb), (4, 8, pwb, ifb), (4, 8, iwb, ifb),
              (32, 64, awb, assets["WingBack"]), (32, 64, awb, iwb)]
    expected = []
    for event, (r, l, right, left) in enumerate(states, 1):
        expected.extend([f"Tactic event {event} EventFmxSelectRole",
                         f"Planner after event {event}: slot={r} IP={right}, slot={l} IP={left}"])
    require([s for s in messages if s.startswith(("Tactic event", "Planner after"))] == expected,
            "Incomplete or unexpected planner sequence")
    print(f"PASS trace: 40 IP masks match selection, {misses} fallback lookups, 6 planner changes at 4 slots")


BACKS = (4, 8, 32, 64)
DUTIES = 0x406e00000


@lru_cache(maxsize=1)
def trial_policy():
    output = subprocess.check_output([
        "dotnet", "run", "--project", str(Path(__file__).resolve().parent), "-c", "Release",
        "--no-build", "--", "--fm27-trial"], text=True)
    lines = [tuple(map(int, line.split())) for line in output.splitlines()]
    choices = dict(lines[:4])
    words = {p: w for p, w, k in lines[4:] if k == UI_TEST_KEY}
    require(choices == {s: sum(1 << i for i in (3, 7, 16, 18, 22, 24, 27)) for s in BACKS},
            "Unexpected AIWB instruction policy")
    require(words == {p: p | 20 << 6 for p in (51, 55, 56, 60)}, "Unexpected trial compact field")
    return choices, words


def emulate_extension(cpu, *, selection=False):
    """Apply the private C# trial policy in Unicorn only."""
    choices, words = trial_policy()

    def extend(c, pc, size, data):
        if pc == 0x560574:
            # Include the key when clearing an old AIWB or selecting a new one.
            row = c.reg_read(UC_ARM64_REG_X20)
            slot = int.from_bytes(c.mem_read(row, 4), "little")
            old = int.from_bytes(c.mem_read(row + 64, 8), "little")
            requested = c.reg_read(UC_ARM64_REG_X21)
            if slot in BACKS and (requested == UI_TEST_KEY or
                                  (old == UI_TEST_KEY and not requested & UI_TEST_KEY)):
                c.reg_write(UC_ARM64_REG_X22, c.reg_read(UC_ARM64_REG_X22) | UI_TEST_KEY)
        elif pc == 0x4b220c8:
            if c.reg_read(UC_ARM64_REG_X2) != UI_TEST_KEY:
                return
            slot = int.from_bytes(c.mem_read(c.reg_read(UC_ARM64_REG_X1), 4), "little")
            instruction = c.reg_read(UC_ARM64_REG_X0)
            if instruction < 64 and choices.get(slot, 0) & (1 << instruction):
                fixed = selection and instruction in (16, 22, 27)
                c.mem_write(c.reg_read(UC_ARM64_REG_X4), struct.pack("<I", 3 if fixed else 0))
                c.reg_write(UC_ARM64_REG_X0, int(not fixed))
                c.reg_write(UC_ARM64_REG_PC, c.reg_read(UC_ARM64_REG_LR))
            elif slot in BACKS and instruction in (8, 15, 23, 25, 26):
                c.mem_write(c.reg_read(UC_ARM64_REG_X4), struct.pack("<I", 2))
                c.reg_write(UC_ARM64_REG_X0, 0)
                c.reg_write(UC_ARM64_REG_PC, c.reg_read(UC_ARM64_REG_LR))
        elif pc == 0x4994c9c and c.reg_read(UC_ARM64_REG_X25) == UI_TEST_KEY:
            # Route AIWB through the existing optional roam check.
            if choices.get(c.reg_read(UC_ARM64_REG_X9), 0) & (1 << 24):
                c.reg_write(UC_ARM64_REG_PC, pc + 4)
        elif pc == 0x4ac71e8 and c.reg_read(UC_ARM64_REG_X1) == UI_TEST_KEY:
            address = c.reg_read(UC_ARM64_REG_X0)
            word = int.from_bytes(c.mem_read(address, 2), "little")
            if word & 63 in words and not word & 0x2000:
                c.mem_write(address, struct.pack("<H", (word & 0xc000) | words[word & 63]))
                c.reg_write(UC_ARM64_REG_PC, c.reg_read(UC_ARM64_REG_LR))
        elif pc == 0x4ac77d8:
            word = int.from_bytes(c.mem_read(c.reg_read(UC_ARM64_REG_X0), 2), "little")
            if word & 0x3fff in words.values():
                c.reg_write(UC_ARM64_REG_X0, UI_TEST_KEY)
                c.reg_write(UC_ARM64_REG_PC, c.reg_read(UC_ARM64_REG_LR))

    addresses = (0x4b220c8, 0x560574) if selection else (0x4b220c8, 0x4994c9c, 0x4ac71e8, 0x4ac77d8)
    for address in addresses:
        cpu.hook_add(UC_HOOK_CODE, extend, begin=address, end=address)


def compiler(*, extended):
    """Compile one synthetic XI. Read the second player's instruction word."""
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for start, size in ((0x4b21000, 0xb000), (0x498f000, 0x8000), (0x49ac000, 0x2000),
                            (0x5533000, 0x9000), (0x4ac6000, 0x2000),
                            (0x492a000, 0x2000), (0x48ee000, 0x2000)):
            file.seek(base + start)
            cpu.mem_map(start, size, UC_PROT_READ | (0 if start == 0x5533000 else UC_PROT_EXEC))
            cpu.mem_write(start, file.read(size))
    if extended:
        emulate_extension(cpu)
    team = 0x10000
    cpu.mem_map(team, 0x10000, UC_PROT_READ | UC_PROT_WRITE)

    def compile_team(slot, role, flags, defensive):
        cpu.mem_write(team, bytes(0x10000))
        cpu.mem_write(team + 0x105, bytes([4]))  # Balanced
        cpu.mem_write(team + 0x7b0, struct.pack("<I", 0x1b020001))
        right = slot in (4, 32)
        slots = (1, slot, 16 | 1 << 20, 16 | 1 << 21, 8 if right else 4, 128,
                 1024 | 1 << 20, 1024 | 1 << 21, 2048, 4096, 16384)
        attack = (1, role, 2, 2, 4, 16, 32, 32, 128, 128, 2048)
        defend = tuple(1 << i for i in (0, 9, 3, 3, 9, 15, 20, 20, 38, 38, 42))
        for phase, roles in enumerate((attack, defend)):
            for index, mask in enumerate(roles):
                entry = team + 0x900 + phase * 0x200 + index * 24
                row = team + 0x120 + phase * 0x320 + index * 72
                position = (4 if right else 8) if phase and index == 1 else slots[index]
                options = (defensive if phase else flags) if index == 1 else 0
                cpu.mem_write(row, struct.pack("<I4x3Q32xQ", position, entry, entry+24, entry+24, mask))
                cpu.mem_write(entry, struct.pack("<3Q", mask if phase else mask & ~DUTIES,
                                                 options, 0xff00000000))
        cpu.reg_write(UC_ARM64_REG_X0, team)
        cpu.reg_write(UC_ARM64_REG_SP, 0x1f000)
        cpu.reg_write(UC_ARM64_REG_LR, 0x20000)
        cpu.emu_start(0x498fcb0, 0x20000, count=500000)
        require(cpu.reg_read(UC_ARM64_REG_PC) == 0x20000, "Team compiler stalled")
        return bytes(cpu.mem_read(team, 176))

    def read_box(flags):
        # Start with the selected player's IP row and a transient copy of its choices.
        # Restore the original flags before the next decision.
        row = team + 0x120 + 72
        address = team + 0x900 + 24 + 8
        original = bytes(cpu.mem_read(address, 8))
        cpu.mem_write(address, struct.pack("<Q", flags))
        for register, value in ((UC_ARM64_REG_SP, 0x1e000), (UC_ARM64_REG_X29, 0x1e300),
                                (UC_ARM64_REG_X20, row), (UC_ARM64_REG_X26, 0xaaaaaaaaaaaaaaab),
                                (UC_ARM64_REG_X24, 24), (UC_ARM64_REG_X23, ~DUTIES & ((1 << 64)-1))):
            cpu.reg_write(register, value)
        cpu.mem_write(0x1e240, struct.pack("<I", 0x1b020001))
        cpu.emu_start(0x48eee08, 0x48ef2a0, count=20000)
        require(cpu.reg_read(UC_ARM64_REG_PC) == 0x48ef2a0, "Box reader stalled")
        cpu.mem_write(address, original)
        return cpu.reg_read(UC_ARM64_REG_X27), cpu.reg_read(UC_ARM64_REG_X26)

    def compact_xi(oop=False, *, incoming=None):
        # Ask FM to pack all eleven positions and read the second player's
        # position and role through the ordinary standalone getters.
        def call(pc, *args):
            for reg, value in zip((UC_ARM64_REG_X0, UC_ARM64_REG_X1, UC_ARM64_REG_X2, UC_ARM64_REG_X3), args):
                cpu.reg_write(reg, value)
            cpu.reg_write(UC_ARM64_REG_SP, 0x1f000)
            cpu.reg_write(UC_ARM64_REG_LR, 0x20000)
            cpu.emu_start(pc, 0x20000, count=10000)
            require(cpu.reg_read(UC_ARM64_REG_PC) == 0x20000, "Compact XI stalled")
            return cpu.reg_read(UC_ARM64_REG_X0)

        dest = 0x18000
        cpu.mem_write(dest, incoming if incoming is not None else bytes(24))
        if incoming is None:
            call(0x498f78c, team, dest, 0, int(oop))
        slot = call(0x4ac779c, dest + 2)
        require(call(0x4ac7808, dest + 2) == oop, "Wrong compact phase")
        role = call(0x4ac7814 if oop else 0x4ac77d8, dest + 2)
        return slot, role, bytes(cpu.mem_read(dest, 24))

    return compile_team, read_box, compact_xi


def check_compilation(rows, accepted):
    stock_select = selection_path()
    select = selection_path(extended=True)
    stock, _, pack = compiler(extended=False)
    compile_team, box, extended_pack = compiler(extended=True)
    for slot in BACKS:
        locked = (1 << 16) | (1 << 22) | (1 << 27)
        blocked = sum(1 << i for i in (8, 15, 23, 25, 26))
        require(select(slot, UI_TEST_KEY, locked | blocked) == (UI_TEST_KEY, locked),
                f"Locks or exclusions changed {slot=}")
        neutral = stock(slot, UI_TEST_KEY, 0, 0)
        require(stock(slot, UI_TEST_KEY, (1 << 24) | (1 << 27), 0) == neutral,
                "Recheck native back-slot restrictions")
        packed = pack()
        require(packed[:2] == (slot, 1), "Unexpected compact AIWB result")
        require(pack(True)[:2] == (4 if slot in (4, 32) else 8, 512), "OOP changed")
        compile_team(slot, UI_TEST_KEY, 0, 0)
        trial = extended_pack()
        require(trial[:2] == (slot, UI_TEST_KEY) and extended_pack(True) == pack(True),
                "Trial compact role lost or OOP changed")
        require(pack(incoming=trial[2])[:2] == (slot, 0), "Stock reader should report missing trial index")
        require(trial[2][:2] == packed[2][:2] and trial[2][4:] == packed[2][4:], "Other player changed")
        stock(slot, 1, 0, 0)
        require(pack() == packed, "Recheck compact key collision with GK")
        for mask in accepted:
            flags = (1 << 27) | (1 << 24) | (1 << 22)
            expected = stock_select(slot, mask, flags)
            require(select(slot, mask, flags) == expected == select(slot, mask, flags, old=UI_TEST_KEY),
                    f"Switching to native role changed {slot=} {mask=}")
            require(stock(slot, mask, flags, 0) == compile_team(slot, mask, flags, 0),
                    f"Native team instructions changed {slot=} {mask=}")
            require(pack()[:2] == (slot, mask) and pack() == extended_pack(), "Native compact XI changed")
    for slot in (1, 16, 128, 1024, 8192, 16384, 12):
        require(select(slot, UI_TEST_KEY)[0] == 0, f"Unexpected AIWB position {slot=}")
    print("PASS emulated extension: 160 native selection, switch-back and XI controls, 7 excluded slots")
    print("PASS stock compact XI reproduced the GK collision at all 4 slots. OOP remained Full-Back.")
    print("PASS trial XI codec: 4 IP slots round-tripped. Stock reader returned no role for the trial index.")
    for slot, role, ip, oop, cutback, far, reset in rows:
        result = compile_team(slot, role, ip, oop)
        player = int.from_bytes(result[16:32], "little")
        require(result[16+10] == (14 if oop & (1 << 29) else 9), "Pressing intensity mismatch")
        require(result[16+12] == (15 if ip & (1 << 3) else 10), "Passing risk mismatch")
        # Observed pairs of mutually exclusive bits on this build at Balanced.
        for choice, normal, active in ((16, 45, 44), (22, 5, 6), (27, 48, 49),
                                        (7, 19, 20), (18, 14, 15), (24, 52, 53), (31, 28, 29)):
            expected = active if (ip | oop) & (1 << choice) else normal
            require(player & (1 << normal | 1 << active) == 1 << expected,
                    f"Compiler mismatch {slot=} {ip=} {oop=} {choice=} {player=:x}")
        require(box(ip) == (0, 0) and box(cutback) == (37 if slot in (8, 64) else 38, 42)
                and box(far) == (40, 42) and box(reset) == (0, 0), f"Box instruction mismatch {slot=}")
    print("PASS emulated extension: 256 XI compilations, 9 instruction fields, 1024 box decisions")


def check_tactic_records(accepted):
    """Round-trip one tactical position. The external stream is an in-memory buffer."""
    output = subprocess.check_output([
        "dotnet", "run", "--project", str(Path(__file__).resolve().parent), "-c", "Release",
        "--no-build", "--", "--fm27-instructions"], text=True)
    scenarios = [tuple(map(int, line.split())) for line in output.splitlines()]
    instructions = {row[1] for row in scenarios}
    require(len(scenarios) == 256 and {(s, f) for s, f, *_ in scenarios} ==
            {(s, f) for s in BACKS for f in instructions}, "Missing AIWB scenarios")
    locked = (1 << 16) | (1 << 22) | (1 << 27)
    optional = sum(1 << i for i in (3, 7, 18, 24, 29, 31))
    require(len(instructions) == 64 and all(flags & ~optional == locked for flags in instructions),
            "Unexpected persistent instructions")
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for start, size, permissions in ((0x4b21000, 0x9000, UC_PROT_READ | UC_PROT_EXEC),
                                         (0x5538000, 0x4000, UC_PROT_READ)):
            cpu.mem_map(start, size, permissions)
            file.seek(base + start)
            cpu.mem_write(start, file.read(size))

    # The virtual stream callback and final return both stop the emulator.
    # Only the synthetic row, stack and input stream buffers are writable.
    cpu.mem_map(0x10000, 0x4000, UC_PROT_READ | UC_PROT_WRITE)
    stop, stream = 0x20000, 0x10010
    cpu.mem_map(stop, 4096, UC_PROT_READ | UC_PROT_EXEC)
    cpu.mem_write(stream, struct.pack("<Q", 0x10040))
    cpu.mem_write(0x10040, struct.pack("<Q", 0x10080))
    cpu.mem_write(0x100b0, struct.pack("<Q", stop))

    def transfer(pc, row, incoming=None):
        cpu.reg_write(UC_ARM64_REG_X0, row)
        cpu.reg_write(UC_ARM64_REG_X1, stream)
        cpu.reg_write(UC_ARM64_REG_SP, 0x13000)
        cpu.reg_write(UC_ARM64_REG_LR, stop)
        result = bytearray()
        offset = 0
        for _ in range(64):
            cpu.emu_start(pc, stop, count=2000)
            require(cpu.reg_read(UC_ARM64_REG_PC) == stop, "Tactic stream stalled")
            pc = cpu.reg_read(UC_ARM64_REG_LR)
            if pc == stop:
                require(cpu.reg_read(UC_ARM64_REG_X0) == 1, "Tactic stream failed")
                require(incoming is None or offset == len(incoming), "Trailing bytes in tactic")
                return bytes(result)
            address = cpu.reg_read(UC_ARM64_REG_X1)
            size = cpu.reg_read(UC_ARM64_REG_X2)
            require(cpu.reg_read(UC_ARM64_REG_X0) == 0x10040 and size in (1, 2, 4, 8),
                    "Unexpected stream operation")
            if incoming is None:
                result.extend(cpu.mem_read(address, size))
            else:
                require(offset + size <= len(incoming), "Truncated tactic")
                cpu.mem_write(address, incoming[offset:offset + size])
                offset += size
        raise ValueError("Too many tactic fields")

    source, target, entries, restored = 0x10200, 0x10300, 0x10400, 0x10500
    select = selection_path(extended=True)
    def round_trip(slot, role, flags):
        cpu.mem_write(source, struct.pack("<I4x3Q32xQ", slot, entries, entries+24, entries+24, role))
        cpu.mem_write(entries, struct.pack("<3Q", role, flags, 0xff00000000))
        payload = transfer(0x4b241a8, source)
        require(payload[:2] == b"\x44\x00", "Unexpected tactic row version")
        # Supply capacity for a single instruction entry. No allocator or file I/O.
        cpu.mem_write(restored, bytes(24))
        cpu.mem_write(target, struct.pack("<8x3Q40x", restored, restored, restored+24))
        transfer(0x4b24440, target, payload)
        actual = struct.unpack("<I4x3Q32xQ", cpu.mem_read(target, 72))
        require(actual == (slot, restored, restored+24, restored+24, role), "Tactic position changed")
        require(cpu.mem_read(restored, 24) == cpu.mem_read(entries, 24), "Instruction row changed")
        require(transfer(0x4b241a8, target) == payload, "Tactic re-encoding changed")
        key, restored_flags, _ = struct.unpack("<3Q", cpu.mem_read(restored, 24))
        require(key == actual[-1], "Role and instruction key differ")
        return actual[0], key, restored_flags

    for slot in BACKS:
        round_trip(slot, 1 << 44, 0)
        round_trip(slot, 1 << 38, 1 << 22)
    rows = []
    for slot, combined, ip, oop, cutback, far, reset in scenarios:
        require(oop == combined & ((1 << 29) | (1 << 31)) and ip == combined ^ oop and reset == ip,
                "Mixed attacking and defensive instructions")
        role, kept = select(slot, UI_TEST_KEY, ip)
        require((role, kept) == (UI_TEST_KEY, ip), f"Emulated role selection failed {slot=} {ip=}")
        position, key, restored_ip = round_trip(slot, role, kept)
        _, _, restored_oop = round_trip(4 if slot in (4, 32) else 8, 512, oop)
        rows.append((position, key, restored_ip, restored_oop, cutback, far, reset))
    print("PASS full-width position stream: 256 IP/OOP pairs and 8 native controls round-tripped")
    check_compilation(rows, accepted)


def check_attributes(known):
    """Check the record layout and run FM's classification after the table lookup."""
    project = Path(__file__).resolve().parent
    output = subprocess.check_output([
        "dotnet", "run", "--project", str(project), "-c", "Release",
        "--no-build", "--", "--fm27-attributes"], text=True)
    record, scoring = map(bytes.fromhex, output.splitlines())
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        file.seek(base + 0x57dda18)
        # Read the unslid targets of this build's chained pointers.
        addresses = [ptr for ptr, in struct.iter_unpack("<I4x", file.read(58 * 8))]
        require({i for i, p in enumerate(addresses) if p} == set(known), "Unexpected attribute table")
        records = {}
        for bit, name in known.items():
            file.seek(base + addresses[bit])
            records[name] = file.read(142)
        file.seek(base + 0x4ab8ce0)
        fragment = file.read(0x58)

    # Key attribute order observed in the native D(L) role dialog.
    require(records["IWB"][69:77] == bytes([22, 24, 32, 33, 35, 43, 49, 67]), "IWB key order")
    require(records["IFB"][69:75] == bytes([18, 20, 24, 32, 35, 51]), "IFB key order")
    records["AIWB"] = record
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    code, data, stack = 0x10000, 0x20000, 0x30000
    cpu.mem_map(code, 4096, UC_PROT_READ | UC_PROT_EXEC)
    cpu.mem_write(code, fragment)
    cpu.mem_map(data, 4096, UC_PROT_READ)
    cpu.mem_map(stack, 4096, UC_PROT_READ | UC_PROT_WRITE)
    for name, row in records.items():
        require(len(row) == 142 and set(row[:69]) <= {0, 1, 2, 255}, f"Invalid tiers for {name}")
        ordered = bytes(i for tier in range(3) for i, value in enumerate(row[:69]) if value == tier)
        limits = bytes(sum(value <= tier for value in row[:69]) for tier in range(3))
        require(row[69:139] == ordered.ljust(70, b"\0") and row[139:] == limits, f"Invalid order for {name}")
        cpu.mem_write(data, row)
        for attr, tier in enumerate(row[:69]):
            # Enter with a resolved record. No role ID is forged or assigned.
            cpu.reg_write(UC_ARM64_REG_X9, data)
            cpu.reg_write(UC_ARM64_REG_X0, attr)
            cpu.reg_write(UC_ARM64_REG_X2, stack)
            cpu.reg_write(UC_ARM64_REG_SP, stack + 0x100)
            cpu.mem_write(stack, b"\0")
            cpu.mem_write(stack + 0x110, struct.pack("<QQ", 0, code + 0x100))
            cpu.emu_start(code, code + 0x100, count=40)
            require(cpu.reg_read(UC_ARM64_REG_PC) == code + 0x100, "Attribute reader did not return")
            result = (cpu.reg_read(UC_ARM64_REG_X0), cpu.mem_read(stack, 1)[0])
            require(result == (tier < 2, tier == 0), f"Classification failed {name=} {attr=}")
    require(record[139:] == bytes([7, 15, 15]), "AIWB highlight tier counts")
    print("PASS native attribute reader: 50 built-ins and detached AIWB. 7 key, 8 other highlighted.")
    check_score_direction(records, scoring, addresses)


def check_training(cpu, pairs):
    # Reuse the resolved role records. Run the SelectRole event loop through
    # the final flag write. The notification after the loop needs a live UI.
    output = subprocess.check_output(["dotnet", "run", "--project", str(Path(__file__).resolve().parent),
                                      "-c", "Release", "--no-build", "--", "--fm27-training"], text=True)
    training = list(map(int, output.split()))
    require(training == [15, 16, 21, 22, 24, 25, 32, 33, 35, 37, 44, 49, 52, 53, 61], "AIWB training list")
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for start in (0x446000, 0x4ab8000, 0x1834000, 0x1362000, 0x2d48000, 0x54d3000, 0x54c4000):
            file.seek(base + start)
            cpu.mem_map(start, 4096, UC_PROT_READ | UC_PROT_EXEC)
            cpu.mem_write(start, file.read(4096))
    state, table, stack = 0x50000, 0x51000, 0x53000
    cpu.mem_map(state, 0x4000, UC_PROT_READ | UC_PROT_WRITE)
    ids = bytes(cpu.mem_read(0x5536df2, 47))
    require(len(set(ids)) == 47 and set(training) <= set(ids), "Unexpected training table")
    eligible = set()
    for attr in ids:
        cpu.reg_write(UC_ARM64_REG_X0, attr)
        cpu.reg_write(UC_ARM64_REG_LR, 0x4469c8)
        cpu.reg_write(UC_ARM64_REG_SP, stack)
        cpu.emu_start(0x2d4832c, 0x4469c8, count=1000)
        require(cpu.reg_read(UC_ARM64_REG_PC) == 0x4469c8, "Training eligibility did not return")
        if cpu.reg_read(UC_ARM64_REG_X0):
            eligible.add(attr)
    require(set(training) <= eligible, "FM rejected a training attribute")
    seen = []

    def select(c, pc, size, data):
        attr, mask, caller = (c.reg_read(r) for r in (UC_ARM64_REG_X0, UC_ARM64_REG_X1, UC_ARM64_REG_LR))
        seen.append((attr, mask, caller))
        if mask == UI_TEST_KEY and caller == 0x44692c:
            c.reg_write(UC_ARM64_REG_X0, int(attr in training))
            c.reg_write(UC_ARM64_REG_PC, caller)

    hook = cpu.hook_add(UC_HOOK_CODE, select, begin=0x4ab8c74, end=0x4ab8c74)
    for mask, row in pairs + [(UI_TEST_KEY, None)]:
        expected = training if row is None else {i for i, t in enumerate(cpu.mem_read(row, 69)) if t < 2} & eligible
        for order in (ids, ids[::-1]):
            seen.clear()
            cpu.mem_write(state + 0x9d, b"\xab" + bytes(47) + b"\xcd")
            cpu.mem_write(table, order)
            cpu.reg_write(UC_ARM64_REG_X0, table)
            cpu.reg_write(UC_ARM64_REG_X19, state)
            cpu.reg_write(UC_ARM64_REG_X20, mask)
            cpu.reg_write(UC_ARM64_REG_SP, stack)
            cpu.emu_start(0x4468f8, 0x4469c8, count=30000)
            require(cpu.reg_read(UC_ARM64_REG_PC) == 0x4469c8 and
                    seen == [(attr, mask, 0x44692c) for attr in order], "Unexpected SelectRole dispatch")
            require(cpu.mem_read(state + 0x9d, 49) == b"\xab" + bytes(i in expected for i in order) + b"\xcd",
                    f"Wrong training flags for {mask=}")
    cpu.hook_del(hook)
    print("PASS training event loop: 15 AIWB attributes and 50 stock controls in both table orders")


def check_score_direction(records, scoring, addresses):
    # Run the full lookup for actual role masks. Enter after lookup only for
    # detached inputs. Neither result is a star rating.
    cpu = Uc(UC_ARCH_ARM64, UC_MODE_ARM)
    lookup, code, data, player = 0x4ab9c2c, 0x4ab9c68, 0x20000, 0x30000
    direct, fallback, empty = 0x57dda18, 0x57ddc18, 0x5536e21
    with PLUGIN.open("rb") as file:
        base = arm64_offset(file)
        for start, size in ((0x4ab9000, 4096), (0x5536000, 12288), (0x57dd000, 4096)):
            file.seek(base + start)
            cpu.mem_map(start, size, UC_PROT_READ | (UC_PROT_EXEC if start <= lookup else 0))
            cpu.mem_write(start, file.read(size))
    # Resolve chained pointers at zero slide inside the emulator. Check both
    # tables independently before letting the native code follow pointers.
    pairs = list(struct.iter_unpack("<QI4x", cpu.mem_read(fallback, 50 * 16)))
    require(len(pairs) == 50 and dict(pairs) == {1 << i: p for i, p in enumerate(addresses) if p},
            "Unexpected fallback role table")
    for i, address in enumerate(addresses):
        cpu.mem_write(direct + i * 8, struct.pack("<Q", address))
    for i, (_, address) in enumerate(pairs):
        cpu.mem_write(fallback + i * 16 + 8, struct.pack("<Q", address))
    require(cpu.mem_read(empty, 142) == bytes([255] * 69 + [0] * 73), "Unexpected default attribute row")
    check_training(cpu, pairs)
    cpu.mem_map(data, 4096, UC_PROT_READ)
    cpu.mem_map(player, 4096, UC_PROT_READ)

    bridge = 0x40000
    from match_roles import bridge_code
    cpu.mem_map(bridge, 4096, UC_PROT_EXEC | UC_PROT_READ)
    cpu.mem_write(bridge, bridge_code(require)[:8])

    def raw(row=None, raised=None, *, values=None, slot=8, familiarity=20, mask=None):
        if mask is None:
            cpu.mem_write(data, row)
        if values is None:
            values = bytes(80 if tier == raised else 50 for tier in row[:69])
        cpu.mem_write(player + 8, values)
        cpu.reg_write(UC_ARM64_REG_X10, 0)
        cpu.reg_write(UC_ARM64_REG_X4, data)
        cpu.reg_write(UC_ARM64_REG_X5, code)
        cpu.reg_write(UC_ARM64_REG_X0, player)
        cpu.reg_write(UC_ARM64_REG_X1, UI_TEST_KEY if mask is None else mask)
        cpu.reg_write(UC_ARM64_REG_X2, slot)
        cpu.reg_write(UC_ARM64_REG_X3, familiarity)
        cpu.reg_write(UC_ARM64_REG_LR, 0x4ab9ff0)
        cpu.emu_start(bridge if mask is None else lookup, 0x4ab9ff0, count=1500)
        require(cpu.reg_read(UC_ARM64_REG_PC) == 0x4ab9ff0, "Attribute calculation did not return")
        return cpu.reg_read(UC_ARM64_REG_X0)

    for slot in (4, 8, 32, 64):
        for level in (30, 50, 80):
            values = bytes([level] * 69)
            require(raw(mask=UI_TEST_KEY, values=values, slot=slot) ==
                    raw(mask=0, values=values, slot=slot) == 0, "Unexpected private key score")
            for bit in (38, 44, 55):
                require(raw(mask=1 << bit, values=values, slot=slot) > 0, "Missing wing-back score")
        varied = bytes(1 + (i * 13) % 99 for i in range(69))
        for mask, _ in pairs:
            original = raw(mask=mask, values=varied, slot=slot)
            require(original > 0 and raw(mask=mask | UI_TEST_KEY, values=varied, slot=slot) == original,
                    f"Private UI key changed a built-in score {mask=} {slot=}")
    print("PASS native lookup: 3 wing-back controls scored, private UI key resolved like no role at all 4 slots")

    inverse = 0
    for name, row in records.items():
        baseline = raw(row)
        require(raw(row, 0) > raw(row, 1) > baseline == raw(row, 255), f"Positive tiers {name}")
        if 2 in row[:69]:
            inverse += 1
            require(raw(row, 2) < baseline, f"Expected inverse tier {name}")
    require(inverse == 10 and 2 not in records["AIWB"][:69], "Unexpected inverse attributes")
    print("PASS raw calculation: third tier reduces the result on all 10 roles using it.")

    # A 43-point difference makes each unit of weight worth exactly two
    # raw points. This also checks every unrelated attribute for leakage.
    weights = {i: 3 for i in (52, 44, 21, 33, 32, 49, 53)}
    weights.update({i: 2 for i in (22, 37, 67, 35, 43, 24, 16, 25)})
    weights.update({i: 1 for i in (15, 38, 17, 57, 51, 61)})
    require(len(scoring) == 142 and scoring[138:] == bytes([0, 43, 43, 43]), "Bad scoring boundaries")
    for slot in (4, 8, 32, 64):
        for attr in range(69):
            values = bytearray([50] * 69)
            values[attr] += 43
            score = raw(scoring, values=bytes(values), slot=slot)
            require(score == 100 + 2 * weights.get(attr, 0), f"Wrong weight {slot=} {attr=} {score=}")
        results = [raw(scoring, slot=slot, familiarity=f) for f in (1, 11, 14, 15, 20)]
        require(results == sorted(set(results)) and results[-1] == 100, f"Familiarity {slot=} {results=}")
    print("PASS compiled ARM64 bridge and detached AIWB raw calculation: 3:2:1 weights, 48 unrelated inputs neutral, 4 slots")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--trace", type=Path,
                        default=Path(__file__).parent / "fixtures/fm27-27.2.1.2536568.txt",
                        help="Use a new six-selection Auto 44 log instead of the recorded trace")
    parser.add_argument("--registry", type=Path,
                        default=Path(__file__).parent / "fixtures/registry-27.2.1.2536568.txt",
                        help="Use an Auto 44 startup-only log for the private registry test")
    parser.add_argument("--client", type=Path,
                        default=Path(__file__).parent / "fixtures/native-27.2.1.2536568.txt",
                        help="Check the BepInEx title-screen trial separately from ARM64 emulation")
    parser.add_argument("--editor", type=Path,
                        default=Path(__file__).parent / "fixtures/editor-27.2.1.2536568.txt",
                        help="Check the detached FM27 player instruction editor")
    parser.add_argument("--selector", type=Path,
                        default=Path(__file__).parent / "fixtures/selector-27.2.1.2536568.txt",
                        help="Check a disposable four-position AIWB dropdown trial")
    args = parser.parse_args()
    check_entries()
    check_unpack()
    check_change_formation()
    check_tactic_reset()
    check_role_titles()
    check_search_results()
    check_back_lists()
    check_profile_lists()
    labels = Path(__file__).resolve().parents[2] / "mod/FM27MoneyballButton/PreparationRoles.cs"
    ip = labels.read_text().split("Defend=new()")[0]
    known = {int(n): code for n, code in re.findall(r'\[(\d+)\]=new\("(.*?)"', ip)}
    require(known.pop(UI_TEST_KEY.bit_length() - 1, None) == "AIWB", "Missing mod IP label")
    require(len(known) == 50, "Recheck IP role coverage")
    convert = converters()
    require(convert(0) == 0, "NoRole mismatch")
    for bit in range(64):
        mask = 1 << bit
        result = convert(mask)
        require(result == (mask if bit in known else 1), f"Unexpected mapping {bit=} {result=}")
    print("PASS native IP path: 50 roles preserved, 14 other single bits mapped to GK, zero preserved")
    accepted = check_selection(known)
    require(all(convert(mask | UI_TEST_KEY) == mask for mask in accepted), "Unexpected packed test key")
    print("PASS private UI key discarded alongside each of the 40 active roles in selection and packing")
    for a, b in combinations(accepted, 2):
        require(convert(a | b) in (a, b), f"Unexpected packed role pair {a=} {b=}")
    print("PASS all 780 active IP role pairs reduced to one member after packing")
    check_trace(args.trace, accepted)
    check_registry(args.registry, accepted)
    check_native_client(args.client, accepted)
    check_native_client(args.editor, accepted, editor=True)
    check_registration(Path(__file__).parent / "fixtures/registration-27.2.1.2536568.txt", accepted)
    check_selector(args.selector, accepted)
    check_reselection(Path(__file__).parent / "fixtures/reselection-27.2.1.2536568.txt", accepted)
    check_match_selection(Path(__file__).parent / "fixtures/match-27.2.1.2536568.txt", accepted)
    check_preview(Path(__file__).parent / "fixtures/preview-27.2.1.2536568.txt")
    from observations import evidence
    samples = evidence(Path(__file__).parent / "fixtures/observed-27.2.1.2536568.txt")
    require(sum(map(len, samples.values())) == 18 and len(samples[8, "Underlap"]) == 2 and
            all(not (forward > 0 and inward > 0) for _, forward, inward in samples[8, "Underlap"]),
            "Recorded match movement or duplicate filtering changed")
    print("PASS measured 18 recorded intervals, including both incomplete underlaps")
    fourth = evidence(Path(__file__).parent / "fixtures/underlap-27.2.1.2536568.txt")
    run = fourth[8, "Underlap"]
    require(sum(map(len, fourth.values())) == 12 and len(run) == 3 and
            all(min(step) > 0 for step in run) and
            round(sum(step[1] for step in run), 2) == 22.33 and
            round(sum(step[2] for step in run), 2) == 6.83,
            "Fourth match underlap changed")
    print("PASS one recorded left underlap, three consecutive samples")
    from observations import attacking, crossings
    fifth = Path(__file__).parent / "fixtures/timing-27.2.1.2536568.txt"
    live = attacking(fifth)
    require(live == {
        (4, "Underlap"): [32, 5, 13], (8, "Underlap"): [31, 9, 13],
        (4, "OfferInPocket"): [16, 3, 6], (8, "OfferInPocket"): [19, 0, 10],
        (8, "FarPostRun"): [1, 0, 1], (8, "CutbackRun"): [1, 0, 0],
    }, "Timing replay positions changed")
    require(list(crossings(fifth)) == [
        (8, 5174, 5183, (-19.5, -3.12), 4.11, (-14.12, 2.67), 2.38)
    ], "Unexpected pivot crossing, check adjacent ticks and positions")
    require(not attacking(Path(__file__).parent / "fixtures/underlap-27.2.1.2536568.txt"),
            "Missing attack and pivot data treated as observed")
    print("PASS fifth replay underlap, pocket and late-run measurements")
    sixth = Path(__file__).parent / "fixtures/crossings-27.2.1.2536568.txt"
    require(list(crossings(sixth)) == [
        (4, 10655, 10663, (22.23, 2.19), 2.35, (15.3, 11.97), 8.37),
        (8, 14242, 14250, (-17.96, -1.44), 3.31, (-15.35, 8.61), 6.77)
    ], "Unexpected sixth replay crossing")
    require(attacking(sixth)[4, "CutbackRun"] == [1, 0, 1], "Cutback run changed")
    print("PASS sixth replay underlaps past the DM on both flanks")
    profile = (Path(__file__).parent / "fixtures/profile-27.2.1.2536568.txt").read_text()
    packed = re.findall(r"profile slot=(\d+) packed=([0-9A-F]{4}) stars=([0-9A-F]{4})", profile)
    require({(int(slot), int(word, 16)) for slot, word, stars in packed} ==
            {(4, 0x533), (8, 0x537), (32, 0x538), (64, 0x53c)} and
            all(stars in {"0E0E", "0F0F"} for slot, word, stars in packed) and
            "profile AIWB key resolved" in profile and "AIWB attribute highlight lookup" in profile and
            "caller=268DB4 index=3 mask=49010000000000C" in profile, "Profile or focus trace changed")
    print("PASS four recorded IP profile positions, highlight lookup and left-back recruitment menu")
    wings = Path(__file__).parent / "fixtures/wingbacks-27.2.1.2536568.txt"
    log = wings.read_text()
    require("Player Database AIWB option" in log and
            f"slot=32 IP={UI_TEST_KEY}, slot=64 IP={UI_TEST_KEY}" in log,
            "Missing database option or paired WB selections")
    for slot, sign in ((32, ""), (64, "-")):
        require(f"match assignment slot={slot} id=17" in log, "Missing wing-back match ID")
        for depth, target in (("-33.19", "27.00,-14.11"), ("0.00", "15.00,11.53"), ("33.19", "15.00,32.29")):
            require(any(f"preview slot={slot} depth={depth} " in line and line.endswith(f"target={sign}{target}")
                        for line in log.splitlines()), "Wing-back preview changed")
    require((32, 12340, 12348, (28.94, -0.95), 0.62, (22.12, 2.53), 1.22) in crossings(wings),
            "Missing right wing-back run beyond the DM")
    require(attacking(wings)[64, "CutbackRun"][1] >= 1, "Missing left wing-back arrival in the box")
    print("PASS wing-back preview, assignment, pivot crossing and cutback lane")
    titles = (wings.parent / "titles-27.2.1.2536568.txt").read_text()
    require(all(label in titles for label in (
        "AIWB forward and channel role labels registered", "AIWB title via native formatter",
        "native label AIWB", "native label Advanced Inverted Wing-Back", "All 79 originals verified")),
        "Missing title or movement labels")
    search = (wings.parent / "search-27.2.1.2536568.txt").read_text()
    require("AIWB search requested report rows" in search and
            re.search(r"search slot=8 limit=1 tied=\d+ matched=False", search) and
            re.search(r"search slot=8 limit=3 tied=\d+ matched=True", search),
            "Missing report comparison, match or exclusion")
    print("PASS recorded role titles and in-game search comparisons")
    replay = wings.parent / "replay-27.2.1.2536568.txt"
    log = replay.read_text()
    require(all(label in log for label in (
        "AIWB selector active in isolated client.", "All 79 originals verified.",
        "AIWB title via native formatter", "Skipped dynamic reflection probe rendering")),
        "Missing registration or render guard in the kickoff replay")
    movements = attacking(replay)
    for slot in (4, 8):
        require(f"match assignment slot={slot} id=17" in log, "Missing full-back match assignment")
        targets = [dict(re.findall(r"(\w+)=([^\s]+)", line)) for line in log.splitlines()
                   if f"Role menu aim slot={slot} " in line]
        for action in ("HoldWidth", "FollowDefensiveShape", "RecoverDiagonally"):
            rows = [r for r in targets if r["movement"] == action]
            require(rows and all(r["changed"] == "False" and r["stock"] == r["result"] for r in rows),
                    f"Missing or changed FM target for slot {slot} and {action}")
        for action in ("WaitBehindWinger", "Recycle", "FarPostRun"):
            require(any(r["movement"] == action and r["changed"] == "True" and
                        r["onBall"] == "False" and r["stock"] != r["result"] for r in targets),
                    f"No off-ball adjustment for slot {slot} and {action}")
        for action in ("Underlap", "OfferInPocket"):
            require(movements.get((slot, action), [0])[0] > 0,
                    f"No attacking interval for slot {slot} and {action}")
    print("PASS recorded kickoff replay with two AIWB assignments, underlaps and pocket targets")
    check_tactic_records(accepted)
    check_attributes(known)
    from match_roles import check_match
    check_match(PLUGIN, arm64_offset, UI_TEST_KEY, require)


if __name__ == "__main__":
    main()
