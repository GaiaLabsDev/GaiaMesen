"""Static disassembly, code tracing, assembly and the GaiaLabs map link (server 0.9.0), on the generated test ROM.

The test ROM is LoROM: ROM offset 0 is $00:8000 (the reset code), the NMI handler follows it (gaiatest.testrom).
The gaia tests build a small fake gaia-games folder (game.json with the ROM's sha1, names, mnemonics, comments,
overrides and one extracted .asm file), so they need neither gaia-games nor a commercial ROM.
"""
import hashlib
import json

import pytest

from gaiatest import testrom as T
from gaiatest.client import McpError

NMI_OFFSET = T.NMI - T.RESET            # ROM offset of the NMI handler
NMI_END = NMI_OFFSET + len(T._NMI)


def texts(rows):
    return [r["text"] for r in rows]


# -- disassemble -------------------------------------------------------------------------------------------------------

def test_disassemble_reset_code_by_rom_offset(test_game):
    r = test_game.call("disassemble", prgOffset=0, count=6, m=True, x=True)
    assert texts(r["rows"]) == ["SEI", "CLC", "XCE", "SEP #$30", "LDX #$FF", "TXS"]
    assert r["rows"][0]["address"] == "00:8000"
    assert r["rows"][3]["prgOffset"] == 3
    assert r["rows"][3]["bytes"] == "E2 30"


def test_disassemble_index_width_follows_x(test_game):
    # LDX #$FF at offset 5 is 8-bit; read with 16-bit index registers it swallows the TXS.
    r8 = test_game.call("disassemble", prgOffset=5, count=1, x=True, useRunState=False)
    r16 = test_game.call("disassemble", prgOffset=5, count=1, x=False, useRunState=False)
    assert r8["rows"][0]["bytes"] == "A2 FF"
    assert r16["rows"][0]["bytes"] == "A2 FF 9A"
    assert r16["rows"][0]["x8"] is False


def test_disassemble_tracks_rep_and_sep(test_game):
    code = "REP #$30\nLDA #$1234\nLDX #$5678\nSEP #$20\nLDA #$12\nRTS"
    test_game.call("assemble", address="7E:1000", code=code, write=True)
    r = test_game.call("disassemble", address="7E:1000", m=True, x=True, stopAtEnd=True)
    assert texts(r["rows"]) == ["REP #$30", "LDA #$1234", "LDX #$5678", "SEP #$20", "LDA #$12", "RTS"]
    assert r["stopReason"] == "end of routine"
    assert r["rows"][-1]["ends"] is True


def test_disassemble_uses_the_state_code_ran_with(test_game):
    test_game.call("advance_frame", frames=3)
    # The NMI handler ran 8-bit; asking for 16-bit does not change the rows that ran.
    r = test_game.call("disassemble", prgOffset=NMI_OFFSET, count=3, m=False, x=False)
    assert r["rows"][0]["stateFromRun"] is True
    assert texts(r["rows"])[:3] == ["PHA", "PHX", "LDA $4210"]


def test_disassemble_text_and_end(test_game):
    text = test_game.call("disassemble", prgOffset=0, end=7, format="text", m=True, x=True)
    assert "00:8000 [000000]  78" in text
    assert "SEP #$30" in text and "TXS" not in text  # end is exclusive (TXS is at offset 7)


# -- trace_code --------------------------------------------------------------------------------------------------------

def test_trace_nmi_handler(test_game):
    r = test_game.call("trace_code", prgOffset=NMI_OFFSET, m=True, x=True, useRunState=False)
    assert r["ranges"] == [{"start": NMI_OFFSET, "end": NMI_END, "hex": f"{NMI_OFFSET:06X}-{NMI_END - 1:06X}"}]
    assert r["conflicts"] == []
    assert texts(r["rows"])[-1] == "RTI"
    assert r["instructionCount"] == 24
    assert any(label["name"].startswith("code_") for label in r["labels"])


def test_trace_reports_mx_conflicts_and_calls(test_game):
    # $1000: REP #$20 / LDA $10 / BEQ $1008 / SEP #$20 / $1008: LDA #imm / JSR $8000 / RTS
    # $1008 is reached 16-bit by the branch and 8-bit by the fall-through.
    data = [0xC2, 0x20, 0xA5, 0x10, 0xF0, 0x02, 0xE2, 0x20, 0xA9, 0x01, 0x20, 0x00, 0x80, 0x60]
    test_game.call("write_memory", address=0x1000, data=data, type="workRam")
    r = test_game.call("trace_code", address="7E:1000", m=True, x=True)
    assert len(r["conflicts"]) == 1
    assert r["conflicts"][0]["address"] == "7E:1008"
    assert {c["target"] for c in r["calls"]} == {"7E:8000"}


def test_trace_follows_calls(test_game):
    # JSR into the ROM's reset code is followed only with followCalls (it reaches the WAI/BRA loop).
    data = [0x22, 0x00, 0x80, 0x00, 0x60]  # JSL $008000 / RTS
    test_game.call("write_memory", address=0x1100, data=data, type="workRam")
    without = test_game.call("trace_code", address="7E:1100", m=True, x=True)
    with_calls = test_game.call("trace_code", address="7E:1100", m=True, x=True, followCalls=True)
    assert without["instructionCount"] == 2
    assert with_calls["instructionCount"] > 10
    assert with_calls["ranges"][0]["start"] == 0


def test_trace_rejects_other_cpus(test_game):
    with pytest.raises(McpError):
        test_game.call("trace_code", address=0x200, cpuType="Spc")


def test_gaialabs_format(test_game):
    asm = test_game.call("trace_code", prgOffset=NMI_OFFSET, m=True, x=True, format="gaialabs", useRunState=False)
    assert f"code_{NMI_OFFSET:06X} {{" in asm
    assert f"; {{{NMI_OFFSET}}}" in asm           # the gaia {offset} tag, decimal ROM offset
    assert "    LDA $4210" in asm
    assert "STA $4016" in asm
    assert "BNE code_" in asm                      # branches name their target, no sigil
    assert asm.rstrip().endswith("}")


# -- assemble ----------------------------------------------------------------------------------------------------------

def test_assemble_without_writing(test_game):
    r = test_game.call("assemble", address="00:8000", code="LDA #$12\nSTA $0010, X\nBNE $8000")
    assert r["bytes"] == "A9 12 9D 10 00 D0 F9"
    assert r["errors"] == []
    assert r["written"] is False
    assert test_game.call("disassemble", prgOffset=0, count=1, m=True, x=True)["rows"][0]["text"] == "SEI"


def test_assemble_errors(test_game):
    with pytest.raises(McpError) as e:
        test_game.call("assemble", address="7E:1200", code="LDA #$12\nFOO $12", write=True)
    payload = e.value.payload
    assert payload["errors"][0]["line"] == 2
    assert payload["written"] is False


def test_assemble_write_pads_with_nops_and_refuses_overflow(test_game):
    r = test_game.call("assemble", address="7E:1300", code="INX", write=True, replaceBytes=3)
    assert r["writtenBytes"] == "E8 EA EA"
    assert r["verified"] is True
    assert r["undo"]["tool"] == "write_memory"
    with pytest.raises(McpError):
        test_game.call("assemble", address="7E:1300", code="LDA $123456", write=True, replaceBytes=3)


# -- the gaia map link -------------------------------------------------------------------------------------------------

@pytest.fixture
def gaia_root(tmp_path, test_rom):
    sha1 = hashlib.sha1(open(test_rom, "rb").read()).hexdigest()
    game = tmp_path / "games" / "testgame"
    (game / "regions" / "us" / "names").mkdir(parents=True)
    (game / "notes" / "us" / "comments").mkdir(parents=True)
    (game / "notes" / "us" / "partNotes").mkdir(parents=True)
    (game / "game.json").write_text(json.dumps({"format": 1, "id": "testgame", "regions": {"us": {"sha1": sha1}}}))
    (game / "regions" / "us" / "names" / "bank00.json").write_text(json.dumps({"0": "ResetVector", str(NMI_OFFSET): "NmiHandler"}))
    (game / "regions" / "us" / "mnemonics.json").write_text(json.dumps({"16": "frameCounter", "16912": "RDNMI"}))
    (game / "regions" / "us" / "overrides.json").write_text(json.dumps({str(NMI_OFFSET): {"M": 1, "X": 1}, "3": {"M": 0}, "40000": {"M": 1}}))
    (game / "notes" / "us" / "comments" / "bank00.json").write_text(json.dumps({str(NMI_OFFSET + 2): "Acknowledge the NMI"}))
    (game / "notes" / "us" / "partNotes" / "bank00.json").write_text(json.dumps({"NmiHandler": "Counts frames and reads the joypad."}))
    extract = tmp_path / "local" / "testgame" / "extracted" / "us" / "system"
    extract.mkdir(parents=True)
    (extract / "nmi.asm").write_text(
        "; The NMI handler.\n---------------------------------------------\n\n!frameCounter 0010\n\n"
        "---------------------------------------------\n\n"
        "NmiHandler {\n"
        f"    PHA                   ; {{{NMI_OFFSET}}}\n"
        f"    PHX                   ; {{{NMI_OFFSET + 1}}}\n"
        f"    LDA $4210             ; {{{NMI_OFFSET + 2}}} Acknowledge the NMI\n"
        f"    INC $frameCounter     ; {{{NMI_OFFSET + 5}}}\n"
        "}\n")
    return tmp_path


def test_load_gaia_db_matches_the_rom_and_names_things(test_game, gaia_root):
    r = test_game.call("load_gaia_db", root=str(gaia_root), notes=True)
    assert (r["game"], r["region"]) == ("testgame", "us")
    assert r["names"] == 2 and r["ramAndRegisterNames"] == 2 and r["comments"] == 1 and r["partNotes"] == 1
    assert test_game.call("resolve_address", label="NmiHandler")["prgOffset"] == NMI_OFFSET
    rows = test_game.call("disassemble", label="NmiHandler", count=3, m=True, x=True)["rows"]
    assert rows[0]["label"] == "NmiHandler"
    assert rows[2]["comment"] == "Acknowledge the NMI"
    asm = test_game.call("disassemble", label="NmiHandler", count=12, m=True, x=True, format="gaialabs")
    assert "NmiHandler {" in asm
    assert "LDA $RDNMI" in asm and "!RDNMI" in asm   # a register name becomes a define, as gaia writes them
    assert "Acknowledge the NMI" in asm


def test_get_gaia_asm_reads_the_extract(test_game, gaia_root):
    test_game.call("load_gaia_db", root=str(gaia_root))
    r = test_game.call("get_gaia_asm", prgOffset=NMI_OFFSET + 2)
    assert r["found"] is True and r["exact"] is True
    assert r["file"] == "system/nmi.asm"
    assert r["asm"].startswith("NmiHandler {")
    assert "INC $frameCounter" in r["asm"]
    assert "!frameCounter 0010" in r["defines"]
    missing = test_game.call("get_gaia_asm", prgOffset=0)
    assert missing["found"] is False


def test_get_run_facts(test_game, gaia_root):
    test_game.call("load_gaia_db", root=str(gaia_root))
    test_game.call("advance_frame", frames=5)
    r = test_game.call("get_run_facts", start=0, end=0x100)
    assert r["executedInstructions"] > 20
    o = r["overrides"]
    assert o["agree"] == 1                    # NMI_OFFSET: ran 8-bit, the override says M=1 X=1
    assert o["differ"] == 1                   # offset 3 (SEP #$30) ran with M=1, the override says M=0
    assert o["differList"][0]["prgOffset"] == 3
    assert o["notRun"] == 0                   # 40000 is outside the range


# -- dma_census recipe -------------------------------------------------------------------------------------------------

DMA_PROGRAM = """SEP #$30
LDA #$01
STA $2105
LDA #$20
STA $2107
LDA #$01
STA $210B
LDA #$80
STA $2115
STZ $2116
LDA #$10
STA $2117
LDA #$01
STA $4300
LDA #$18
STA $4301
STZ $4302
LDA #$80
STA $4303
STZ $4304
STZ $4305
LDA #$02
STA $4306
LDA #$01
STA $420B
STZ $2116
LDA #$20
STA $2117
STZ $4302
LDA #$80
STA $4303
LDA #$40
STA $4305
STZ $4306
LDA #$01
STA $420B
STZ $2121
STZ $4300
LDA #$22
STA $4301
STZ $4302
LDA #$80
STA $4303
LDA #$20
STA $4305
LDA #$01
STA $420B
BRA $037A"""


def test_dma_census_classifies_vram_cgram_transfers(test_game):
    # BG mode 1, BG1 map at word $2000, BG1 tiles at word $1000. Three DMAs from ROM $00:8000:
    # 512 bytes to VRAM $1000 (BG1 4bpp tiles), 64 bytes to VRAM $2000 (BG1 tilemap), 32 bytes to CGRAM.
    a = test_game.call("assemble", address=0x0300, code=DMA_PROGRAM, write=True)
    assert a["errors"] == [] and a["size"] == 124       # the last BRA loops on itself at $037A
    test_game.call("set_cpu_state", state={"cpu": {"PC": 0x0300, "K": 0}})
    r = test_game.call("run_recipe", name="dma_census", frames=2)["result"]
    assert r["transfers"] == 3 and r["distinct"] == 3 and r["hdma"] == []
    by = {e["class"]: e for e in r["events"]}
    assert set(by) == {"bgTiles", "tilemap", "palette"}
    tiles = by["bgTiles"]
    assert tiles["detail"].startswith("BG1") and "4bpp" in tiles["detail"]
    assert tiles["vramWord"] == "1000" and tiles["size"] == 512 and tiles["port"] == "$2118"
    assert tiles["source"] == {"cpu": "00:8000", "prgOffset": 0}
    # OBSEL is 0, so sprite tiles also sit at word $0000-$1FFF: listed, but BG tiles wins.
    assert tiles["alsoMatches"] == ["spriteTiles: sprite tiles, 4bpp"]
    assert by["tilemap"]["vramWord"] == "2000" and by["tilemap"]["detail"] == "BG1 tilemap (mode 1)"
    assert by["palette"]["size"] == 32 and by["palette"]["count"] == 1


# -- get_addressing_stats ----------------------------------------------------------------------------------------------

RECORD_PROGRAM = """REP #$10
SEP #$20
LDY #$0002
LDA ($20),Y
INY
LDA [$22],Y
LDX #$0100
LDA $04,X
STA $0006,X
REP #$20
LDA $0008,X
STA $7E2000
BRA $811D"""


def test_get_addressing_stats(test_game, gaia_root):
    test_game.call("load_gaia_db", root=str(gaia_root))
    # Put a routine that reads a record through X and two pointers through Y at ROM offset $100, then run it.
    a = test_game.call("assemble", address=0x8100, code=RECORD_PROGRAM, write=True)
    assert a["errors"] == [] and a["memoryType"] == "SnesPrgRom"
    test_game.call("advance_frame", frames=2)
    test_game.call("set_cpu_state", state={"cpu": {"PC": 0x8100, "K": 0}})
    test_game.call("advance_frame", frames=1)
    r = test_game.call("get_addressing_stats", start=0, end=0x200)
    assert r["byMode"]["(dp),Y"] == 1 and r["byMode"]["[dp],Y"] == 1 and r["byMode"]["long"] == 1

    variables = {(v["mode"], v["operand"]): v for v in r["variables"]["list"]}
    counter = variables[("direct", "$10")]                # INC $10 in the NMI handler
    assert counter["name"] == "frameCounter" and counter["readModifyWrites"] == 1 and counter["widths"] == [1]
    assert variables[("absolute", "$4016")]["writes"] == 2 and variables[("absolute", "$4016")]["reads"] == 1
    assert variables[("long", "$7E2000")]["widths"] == [2] and variables[("long", "$7E2000")]["routines"] == ["code_000100"]

    fields = {f["offset"]: f for f in r["recordFields"][0]["fields"]}
    assert r["recordFields"][0]["index"] == "X"
    assert fields[4]["reads"] == 1 and fields[4]["widths"] == [1]          # LDA $04,X (8-bit A)
    assert fields[6]["writes"] == 1                                        # STA $0006,X
    assert fields[8]["widths"] == [2]                                      # LDA $0008,X after REP #$20
    assert fields[0x10]["routines"] == ["ResetVector"]                     # the reset code's STZ $10,X, by its map name

    pointers = {(p["mode"], p["pointer"]): p for p in r["pointers"]["list"]}
    assert [f["y"] for f in pointers[("(dp),Y", "$20")]["fields"]] == [2]   # LDY #$0002
    assert [f["y"] for f in pointers[("[dp],Y", "$22")]["fields"]] == [3]   # then INY

    only = test_game.call("get_addressing_stats", start=0, end=0x200, modes=["pointers"])
    assert "variables" not in only and only["pointers"]["count"] == 2


# -- open and call (the two recipes every game kit needs) ---------------------------------------------------------------

def test_open_checks_the_original_and_loads_the_map(test_game, gaia_root):
    r = test_game.call("open", root=str(gaia_root))
    assert (r["game"], r["region"]) == ("testgame", "us")
    assert r["ok"] is True and r["sha1Matches"] is True and r["rebuilt"] is False
    assert r["rom"]["action"] == "kept" and r["rom"]["isOriginal"] is True
    assert r["map"]["loaded"] is True and r["map"]["names"] == 2
    assert r["scriptsLoaded"] == [] and r["serverVersion"]
    assert test_game.call("resolve_address", label="NmiHandler")["prgOffset"] == NMI_OFFSET


def test_open_takes_the_original_from_env_local(test_game, gaia_root, test_rom):
    (gaia_root / ".env.local").write_text(f"TESTGAME_US_ROM={test_rom}\n")
    r = test_game.call("open", root=str(gaia_root), game="testgame", region="us", reload=True)
    assert r["ok"] is True and r["rom"]["action"] == "loaded"
    assert "TESTGAME_US_ROM" in r["rom"]["source"]


def test_open_refuses_a_rom_that_is_not_the_original(test_game, gaia_root, test_rom, tmp_path):
    data = bytearray(open(test_rom, "rb").read())
    data[0x7000] ^= 0xFF
    changed = tmp_path / "changed.sfc"
    changed.write_bytes(bytes(data))
    with pytest.raises(McpError) as e:
        test_game.call("open", root=str(gaia_root), game="testgame", region="us", romPath=str(changed))
    assert e.value.payload["error"]["code"] == "not_original"
    assert test_game.call("get_rom_info")["fileSha1"] == hashlib.sha1(open(test_rom, "rb").read()).hexdigest()

    r = test_game.call("open", root=str(gaia_root), game="testgame", region="us", romPath=str(changed), rebuilt=True)
    assert r["rom"]["isOriginal"] is False and r["rebuilt"] is True and r["warnings"]
    db = test_game.call("load_gaia_db", root=str(gaia_root), game="testgame", region="us")
    assert db["romIsOriginal"] is False and "not the original" in db["warning"]


def test_call_runs_a_routine_to_its_return_and_puts_the_state_back(test_game):
    test_game.call("advance_frame", frames=3)          # past CLC/XCE: native mode
    test_game.call("step_instruction", count=1)        # at an instruction boundary
    test_game.call("assemble", address="7E:1400", code="REP #$20\nLDA $10\nCLC\nADC #$0005\nSTA $12\nRTL", write=True)
    test_game.call("assemble", address="7E:1500", code="SEP #$20\nLDA #$42\nRTS", write=True)
    before = test_game.call("get_emulator_state")["cpu"]
    ram = test_game.call("read_memory", address=0x10, length=4, type="snesWorkRam")

    r = test_game.call("call", address="7E:1400", dbr=0x7E, d=0, mem={"0x7E0010": {"value": 0x1234, "size": 2}},
                       read=[{"address": "0x7E0012", "length": 2}])
    assert r["returned"] is True and r["returnKind"] == "rtl"
    assert r["instructions"] == 6
    assert r["read"][0]["value"] == 0x1239
    assert r["registers"]["a"] == "0x1239"
    assert "x" in r["leftAsItWas"] and "y" in r["leftAsItWas"] and "dbr" not in r["leftAsItWas"]
    assert r["stateRestored"] is True

    r = test_game.call("call", address="7E:1500")
    assert r["returned"] is True and r["returnKind"] == "rts" and r["instructions"] == 3
    assert int(r["registers"]["a"], 16) & 0xFF == 0x42

    r = test_game.call("call", address="7E:1400", maxInstructions=2)
    assert r["returned"] is False and r["stopReason"] == "maxInstructions"

    assert test_game.call("get_emulator_state")["cpu"] == before
    assert test_game.call("read_memory", address=0x10, length=4, type="snesWorkRam") == ram
