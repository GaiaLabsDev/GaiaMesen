"""A 32 KB SNES test ROM built in code, so ROM-free tests (and CI) can still run real emulation.

The program enables NMI and sleeps (WAI). Every NMI:

- increments the 16-bit frame counter at WRAM $0010;
- unless WRAM $0014 is non-zero ("lag switch"), reads joypad 1 serially through $4016 into WRAM $0012/$0013 (same bit
  layout as $4218/$4219; a frame where it is not read is a lag frame) and increments WRAM $0015 when A is held.

So a test can drive input (set_input, tas_step, a movie) and assert on WRAM, force lag frames by writing $0014, and
check determinism, without any commercial ROM. Nothing is committed as a binary: `build()` returns the bytes.

Expansion chip variants (`build(chip=...)`), for the coprocessor tests:

- "dsp1": the same program with a DSP-1 cartridge header. The core then wants the DSP-1B firmware (dsp1b.rom); tests
  install a fake 8 KB dump (`fake_dsp_firmware()`): eight NOPs and a jump back to 0, which the DSP runs forever.
- "sa1": an SA-1 cartridge. The reset vector points at a stub that starts the SA-1 at SA1_RESET and then jumps to the
  normal program. The SA-1 unlocks I-RAM and increments I-RAM $3000 (SA1_COUNTER) in a loop, so a test can watch it
  run, step it and break on it. The SA-1 needs no firmware.
"""
import os

FRAME_COUNTER = 0x10   # u16
PAD_LO = 0x12          # $4218: A X L R (bits 7-4)
PAD_HI = 0x13          # $4219: B Y Select Start Up Down Left Right (bits 7-0)
LAG_SWITCH = 0x14      # non-zero: the NMI handler does not read the joypad
A_COUNT = 0x15         # u8, frames with A held (counted only when the joypad was read)

# Hardware bit of each button in the 16-bit value ($4219 << 8 | $4218).
PAD_BITS = {
    "a": 0x0080, "x": 0x0040, "l": 0x0020, "r": 0x0010,
    "b": 0x8000, "y": 0x4000, "select": 0x2000, "start": 0x1000,
    "up": 0x0800, "down": 0x0400, "left": 0x0200, "right": 0x0100,
}

RESET = 0x8000
_PROGRAM = bytes([
    # reset (emulation mode -> native, 8-bit A/X/Y, stack at $01FF)
    0x78,                    # SEI
    0x18,                    # CLC
    0xFB,                    # XCE
    0xE2, 0x30,              # SEP #$30
    0xA2, 0xFF,              # LDX #$FF
    0x9A,                    # TXS
    0x9C, 0x00, 0x42,        # STZ $4200
    0xA2, 0x0F,              # LDX #$0F
    0x74, 0x10,              # clr: STZ $10,X
    0xCA,                    # DEX
    0x10, 0xFB,              # BPL clr
    0xA9, 0x80,              # LDA #$80 (NMI; the joypad is read by hand in the NMI handler)
    0x8D, 0x00, 0x42,        # STA $4200
    0xCB,                    # loop: WAI
    0x80, 0xFD,              # BRA loop
])
NMI = RESET + len(_PROGRAM)
_NMI = bytes([
    0x48,                    # PHA
    0xDA,                    # PHX
    0xAD, 0x10, 0x42,        # LDA $4210 (acknowledge NMI)
    0xE6, 0x10,              # INC $10
    0xD0, 0x02,              # BNE +2
    0xE6, 0x11,              # INC $11
    0xA5, 0x14,              # LDA $14
    0xD0, 0x1B,              # BNE done
    0xA9, 0x01,              # LDA #1
    0x8D, 0x16, 0x40,        # STA $4016 (latch)
    0x9C, 0x16, 0x40,        # STZ $4016
    0xA2, 0x10,              # LDX #16
    0xAD, 0x16, 0x40,        # rd: LDA $4016 (B Y Select Start Up Down Left Right A X L R, then 4 zeros)
    0x4A,                    # LSR A
    0x26, 0x12,              # ROL $12
    0x26, 0x13,              # ROL $13
    0xCA,                    # DEX
    0xD0, 0xF5,              # BNE rd
    0xA5, 0x12,              # LDA $12
    0x10, 0x02,              # BPL +2 (A is bit 7)
    0xE6, 0x15,              # INC $15
    0xFA,                    # done: PLX
    0x68,                    # PLA
    0x40,                    # RTI
])
RTI = NMI + len(_NMI) - 1

# SA-1 variant only: the SA-1 program and the main-CPU stub that starts it, right after the NMI handler.
SA1_COUNTER = 0x3000       # I-RAM, seen at $3000 by both CPUs (memory type sa1InternalRam offset 0)
SA1_RESET = RTI + 1
_SA1 = bytes([
    0x78,                    # SEI
    0xA9, 0xFF,              # LDA #$FF
    0x8D, 0x2A, 0x22,        # STA $222A (CIWP: let the SA-1 write all of I-RAM)
    0xEE, 0x00, 0x30,        # loop: INC $3000
    0x80, 0xFB,              # BRA loop
])
SA1_LOOP = SA1_RESET + 6
SA1_STUB = SA1_RESET + len(_SA1)
_SA1_STUB = bytes([
    0xA9, SA1_RESET & 0xFF,  # LDA #<SA1_RESET
    0x8D, 0x03, 0x22,        # STA $2203 (CRV: SA-1 reset vector)
    0xA9, SA1_RESET >> 8,    # LDA #>SA1_RESET
    0x8D, 0x04, 0x22,        # STA $2204
    0x9C, 0x00, 0x22,        # STZ $2200 (CCNT: release the SA-1 from reset)
    0x4C, RESET & 0xFF, RESET >> 8,   # JMP RESET
])

CHIPS = {
    # chip: (title, map mode, cartridge type)
    None: (b"GAIAMESEN TEST ROM", 0x20, 0x00),
    "dsp1": (b"GAIAMESEN DSP1 TEST", 0x20, 0x03),   # LoROM + DSP (the core picks DSP-1B for any title but Pilotwings)
    "sa1": (b"GAIAMESEN SA1 TEST", 0x23, 0x33),     # SA-1
}


DSP_LOOP_WORDS = 9         # the fake DSP program: words 0-7 NOP, word 8 JMP 0


def fake_dsp_firmware():
    """An 8 KB DSP-1/1B dump (program ROM 6 KB + data ROM 2 KB) of the right size, but not a real dump.

    The program is eight NOPs (OP, all fields 0) and JMP 0 (JP format: 10, BRCH $100, NA 0 = $A00000), stored as
    24-bit little-endian words. In the debugger a DSP program address is the word index * 3 (a byte offset).
    """
    fw = bytearray(0x2000)
    fw[8 * 3:8 * 3 + 3] = (0xA00000).to_bytes(3, "little")
    return bytes(fw)


def build(chip=None):
    if chip not in CHIPS:
        raise ValueError(f"unknown chip {chip!r}; use one of {sorted(c for c in CHIPS if c)}")
    title_text, map_mode, cart_type = CHIPS[chip]
    rom = bytearray(b"\xFF" * 0x8000)
    code = _PROGRAM + _NMI
    if chip == "sa1":
        code += _SA1 + _SA1_STUB
    rom[0:len(code)] = code

    header = 0x7FC0
    title = title_text.ljust(21, b" ")
    rom[header:header + 21] = title
    rom[0x7FD5] = map_mode
    rom[0x7FD6] = cart_type
    rom[0x7FD7] = 0x05       # 32 KB
    rom[0x7FD8] = 0x00       # no SRAM
    rom[0x7FD9] = 0x01       # North America
    rom[0x7FDA] = 0x00
    rom[0x7FDB] = 0x00

    def vec(addr, target):
        rom[addr - 0x8000] = target & 0xFF
        rom[addr - 0x8000 + 1] = target >> 8

    for native in (0xFFE4, 0xFFE6, 0xFFE8, 0xFFEE):   # COP, BRK, ABORT, IRQ
        vec(native, RTI)
    vec(0xFFEA, NMI)
    for emu in (0xFFF4, 0xFFF8, 0xFFFA, 0xFFFE):      # emulation COP, ABORT, NMI, IRQ/BRK
        vec(emu, RTI)
    vec(0xFFFC, SA1_STUB if chip == "sa1" else RESET)

    rom[0x7FDC:0x7FE0] = b"\xFF\xFF\x00\x00"
    checksum = sum(rom) & 0xFFFF
    rom[0x7FDC] = (checksum ^ 0xFFFF) & 0xFF
    rom[0x7FDD] = (checksum ^ 0xFFFF) >> 8
    rom[0x7FDE] = checksum & 0xFF
    rom[0x7FDF] = checksum >> 8
    return bytes(rom)


def write(path, chip=None):
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    with open(path, "wb") as f:
        f.write(build(chip))
    return path


def pad_value(buttons):
    """16-bit value the program stores at $0012 for a set of buttons."""
    v = 0
    for b in buttons:
        v |= PAD_BITS[b.lower()]
    return v


# -- playthrough mapping variant ------------------------------------------------------------------------------------
# build_mapping(): a test ROM for the mapping recorder. Every NMI it counts frames at $0010, sets a "scene" at $0020
# (frame counter bits 6-7: a new scene every 64 frames), calls one of four routines through a pointer table
# (JSR (MAP_TABLE,X), X = scene * 2; routine n increments $0030 + n) and DMAs 32 bytes of ROM data to VRAM word $1000.
MAP_SCENE = 0x20
MAP_COUNTERS = 0x30
MAP_DMA_SIZE = 0x20
MAP_VRAM_WORD = 0x1000


def _mapping_layout():
    reset = bytes([
        0x78, 0x18, 0xFB,        # SEI, CLC, XCE
        0xE2, 0x30,              # SEP #$30
        0xA2, 0xFF, 0x9A,        # LDX #$FF, TXS
        0x9C, 0x00, 0x42,        # STZ $4200
        0xA2, 0x3F,              # LDX #$3F
        0x74, 0x10,              # clr: STZ $10,X
        0xCA, 0x10, 0xFB,        # DEX, BPL clr
        0xA9, 0x80, 0x8D, 0x00, 0x42,   # LDA #$80, STA $4200
        0xCB, 0x80, 0xFD,        # loop: WAI, BRA loop
    ])
    nmi_addr = RESET + len(reset)
    # the NMI handler's length does not depend on the addresses it holds, so lay it out with placeholders first
    def nmi(table, data):
        return bytes([
            0x48, 0xDA,              # PHA, PHX
            0xAD, 0x10, 0x42,        # LDA $4210
            0xE6, 0x10, 0xD0, 0x02, 0xE6, 0x11,   # INC $10, BNE +2, INC $11
            0xA5, 0x10,              # LDA $10
            0x4A, 0x4A, 0x4A, 0x4A, 0x4A, 0x4A,   # LSR x6
            0x29, 0x03, 0x85, MAP_SCENE,          # AND #3, STA $20
            0x0A, 0xAA,              # ASL A, TAX
            0xFC, table & 0xFF, table >> 8,       # JSR (table,X)
            0xA9, 0x80, 0x8D, 0x15, 0x21,         # LDA #$80, STA $2115
            0x9C, 0x16, 0x21,        # STZ $2116
            0xA9, MAP_VRAM_WORD >> 8, 0x8D, 0x17, 0x21,   # LDA #>vram, STA $2117
            0xA9, 0x01, 0x8D, 0x00, 0x43,         # LDA #1, STA $4300 (mode 1)
            0xA9, 0x18, 0x8D, 0x01, 0x43,         # LDA #$18, STA $4301 ($2118)
            0xA9, data & 0xFF, 0x8D, 0x02, 0x43,  # source low
            0xA9, data >> 8, 0x8D, 0x03, 0x43,    # source high
            0x9C, 0x04, 0x43,        # STZ $4304 (bank 0)
            0xA9, MAP_DMA_SIZE, 0x8D, 0x05, 0x43,  # size low
            0x9C, 0x06, 0x43,        # STZ $4306
            0xA9, 0x01, 0x8D, 0x0B, 0x42,         # LDA #1, STA $420B
            0xFA, 0x68, 0x40,        # PLX, PLA, RTI
        ])
    n = len(nmi(0, 0))
    routines_addr = nmi_addr + n
    routines = b"".join(bytes([0xE6, MAP_COUNTERS + i, 0x60]) for i in range(4))   # INC $30+i, RTS
    table_addr = routines_addr + len(routines)
    table = b"".join((routines_addr + 3 * i).to_bytes(2, "little") for i in range(4))
    data_addr = table_addr + len(table)
    data = bytes(range(0x11, 0x11 + MAP_DMA_SIZE))
    code = reset + nmi(table_addr, data_addr) + routines + table + data
    return {
        "code": code, "nmi": nmi_addr, "rti": nmi_addr + n - 1, "routines": routines_addr,
        "table": table_addr, "data": data_addr, "jsr": nmi_addr + 25,
    }


MAPPING = _mapping_layout()


def build_mapping():
    """The mapping test ROM (see MAPPING for its addresses; ROM offset = CPU address - $8000)."""
    rom = bytearray(build())
    code = MAPPING["code"]
    rom[0:len(code)] = code
    for native in (0xFFE4, 0xFFE6, 0xFFE8, 0xFFEE):
        rom[native - 0x8000:native - 0x8000 + 2] = MAPPING["rti"].to_bytes(2, "little")
    rom[0xFFEA - 0x8000:0xFFEA - 0x8000 + 2] = MAPPING["nmi"].to_bytes(2, "little")
    for emu in (0xFFF4, 0xFFF8, 0xFFFA, 0xFFFE):
        rom[emu - 0x8000:emu - 0x8000 + 2] = MAPPING["rti"].to_bytes(2, "little")
    rom[0x7FC0:0x7FC0 + 21] = b"GAIAMESEN MAPPING".ljust(21, b" ")
    rom[0x7FDC:0x7FE0] = b"\xFF\xFF\x00\x00"
    checksum = sum(rom) & 0xFFFF
    rom[0x7FDC] = (checksum ^ 0xFFFF) & 0xFF
    rom[0x7FDD] = (checksum ^ 0xFFFF) >> 8
    rom[0x7FDE] = checksum & 0xFF
    rom[0x7FDF] = checksum >> 8
    return bytes(rom)


def mapping_pack():
    """A mapping pack (format 1) for the mapping test ROM."""
    return {
        "format": 1, "game": "gaiatest", "region": "test", "version": 1, "settleFrames": 2,
        "segments": [{"id": "scene", "label": "Scene", "ram": "0x20", "size": 1,
                      "values": {"0": "zero", "1": "one", "2": "two", "3": "three"}}],
        "events": [{"id": "two-ran", "label": "Routine 2 ran", "ram": "0x32", "size": 1, "when": "increase", "cooldown": 30}],
        "watches": [{"id": "counters", "label": "Routine counters", "ram": "0x30", "length": 4}],
    }
