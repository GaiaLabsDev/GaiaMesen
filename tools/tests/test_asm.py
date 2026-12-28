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
