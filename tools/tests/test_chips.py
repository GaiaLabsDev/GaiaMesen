"""SNES expansion chips (DSP-1, SA-1) through MCP: firmware handling, chip CPU state, stepping and breakpoints.

The ROM-free tests use the generated chip variants of the test ROM (gaiatest.testrom: build("dsp1") / build("sa1"))
and a fake DSP-1B dump of the right size, so they run in CI with no commercial ROM or firmware.

The `smk` tests use a real game and the real firmware and are skipped unless both are given:
    GAIAMESEN_SMK_ROM       Super Mario Kart (USA) ROM
    GAIAMESEN_FIRMWARE_DIR  folder that holds dsp1b.rom (the DSP-1B dump, 8192 bytes)
"""
import os

import pytest

from gaiatest import testrom as T
from gaiatest.client import McpError


def error_code(e):
    payload = e.payload if isinstance(e, McpError) else None
    if isinstance(payload, dict):
        return (payload.get("error") or {}).get("code")
    return None


def error_details(e):
    return e.payload.get("error", {}) if isinstance(e.payload, dict) else {}


@pytest.fixture(scope="module")
def chip_roms(tmp_path_factory):
    d = tmp_path_factory.mktemp("chip-roms")
    fw = d / "fake_dsp1b.rom"
    fw.write_bytes(T.fake_dsp_firmware())
    return {
        "dsp1": T.write(str(d / "dsp1.sfc"), "dsp1"),
        "sa1": T.write(str(d / "sa1.sfc"), "sa1"),
        "plain": T.write(str(d / "plain.sfc")),
        "fake_fw": str(fw),
        "dir": d,
    }


@pytest.fixture
def dsp_game(mesen, chip_roms):
    mesen.call("install_firmware", type="DSP1B", sourcePath=chip_roms["fake_fw"])
    mesen.call("load_rom", path=chip_roms["dsp1"], paused=True)
    return mesen


@pytest.fixture
def sa1_game(mesen, chip_roms):
    mesen.call("load_rom", path=chip_roms["sa1"], paused=True)
    return mesen


# -- the library itself (no host) -----------------------------------------------------------------------------------

def test_chip_rom_variants():
    assert T.build() == T.build(None)
    assert T.build("dsp1")[0x7FD6] == 0x03
    sa1 = T.build("sa1")
    assert sa1[0x7FD5] == 0x23 and sa1[0x7FD6] == 0x33
    assert sa1[0x7FFC] | sa1[0x7FFD] << 8 == T.SA1_STUB
    fw = T.fake_dsp_firmware()
    assert len(fw) == 0x2000 and fw[24:27] == b"\x00\x00\xA0"


# -- firmware -------------------------------------------------------------------------------------------------------

def test_missing_firmware_fails_the_load(mesen, chip_roms):
    for _ in range(2):  # twice: stopping a game right after loading it used to hang the core
        with pytest.raises(McpError) as e:
            mesen.call("load_rom", path=chip_roms["dsp1"])
        assert error_code(e.value) == "missing_firmware", e.value
        details = error_details(e.value)
        assert details["missing"][0]["fileName"] == "dsp1b.rom"
        assert details["missing"][0]["sizeBytes"] == 8192
        assert os.path.normcase(details["firmwareDir"]) == os.path.normcase(os.path.join(mesen.instance_dir, "Firmware"))
    # the game was not left running without its chip
    with pytest.raises(McpError):
        mesen.call("get_rom_info")
    mesen.call("load_rom", path=chip_roms["plain"])
    assert mesen.call("get_rom_info")["coprocessor"] is None


def test_install_firmware_writes_only_the_instance_folder(mesen, chip_roms):
    listing = mesen.call("list_firmware")
    dsp1b = next(f for f in listing["firmware"] if f["type"] == "DSP1B")
    assert dsp1b["fileName"] == "dsp1b.rom" and not dsp1b["installed"]

    got = mesen.call("install_firmware", type="dsp-1b", sourcePath=chip_roms["fake_fw"])
    assert got["installed"] and not got["knownGoodDump"] and "warning" in got
    expected = os.path.join(mesen.instance_dir, "Firmware", "dsp1b.rom")
    assert os.path.normcase(got["path"]) == os.path.normcase(expected)
    with open(expected, "rb") as f:
        assert f.read() == T.fake_dsp_firmware()

    again = mesen.call("install_firmware", type="DSP1B", sourcePath=chip_roms["fake_fw"])
    assert again.get("unchanged") is True

    other = chip_roms["dir"] / "other_dsp1b.rom"
    other.write_bytes(bytes([1]) * 0x2000)
    with pytest.raises(McpError) as e:
        mesen.call("install_firmware", type="DSP1B", sourcePath=str(other))
    assert error_code(e.value) == "already_installed"
    assert mesen.call("install_firmware", type="DSP1B", sourcePath=str(other), overwrite=True)["replaced"] is True

    short = chip_roms["dir"] / "short.rom"
    short.write_bytes(bytes(100))
    with pytest.raises(McpError) as e:
        mesen.call("install_firmware", type="DSP1", sourcePath=str(short))
    assert error_code(e.value) == "wrong_size"
    with pytest.raises(McpError) as e:
        mesen.call("install_firmware", type="NOPE", sourcePath=chip_roms["fake_fw"])
    assert error_code(e.value) == "invalid_argument"

    listing = mesen.call("list_firmware")
    dsp1b = next(f for f in listing["firmware"] if f["type"] == "DSP1B")
    assert dsp1b["installed"] and dsp1b["knownGoodDump"] is False


# -- DSP-1 ----------------------------------------------------------------------------------------------------------

def test_dsp_chip_info_and_state(dsp_game):
    info = dsp_game.call("get_rom_info")
    assert "NecDsp" in info["cpuTypes"]
    chip = info["coprocessor"]
    assert chip["cpuType"] == "NecDsp"
    assert {m["name"] for m in chip["memoryTypes"]} >= {"dspProgramRom", "dspDataRom", "dspDataRam"}
    assert chip["firmware"]["identified"] is False  # the fake dump is not a known one

    dsp_game.call("advance_frame", frames=2)
    state = dsp_game.call("get_emulator_state")
    assert state["cpuType"] == "Snes" and "NecDsp" in state["coprocessors"] and "Spc" in state["coprocessors"]
    dsp = dsp_game.call("get_emulator_state", cpuType="dsp")
    assert dsp["cpuType"] == "NecDsp" and 0 <= dsp["cpu"]["PC"] < T.DSP_LOOP_WORDS

    dsp_game.call("set_cpu_state", cpuType="NecDsp", state={"cpu": {"A": 0x1234}})
    assert dsp_game.call("get_emulator_state", cpuType="NecDsp")["cpu"]["A"] == 0x1234


def test_dsp_step_and_breakpoints(dsp_game):
    dsp_game.call("advance_frame", frames=1)
    step = dsp_game.call("step_instruction", cpuType="NecDsp", count=T.DSP_LOOP_WORDS + 2)
    assert step["cpuType"] == "NecDsp" and step["instructionsExecuted"] == T.DSP_LOOP_WORDS + 2
    pcs = [int(p, 16) // 3 for p in step["pcs"]]  # program addresses are word index * 3
    assert all(0 <= p < T.DSP_LOOP_WORDS for p in pcs), pcs
    assert 0 in pcs, f"the fake program jumps back to 0: {pcs}"

    # halting exec breakpoint on DSP word 4 (the memory type says which CPU it is for)
    dsp_game.call("set_breakpoints", breakpoints=[{"callbackType": "exec", "startAddress": 4 * 3, "memType": "necDspMemory"}])
    got = dsp_game.call("advance_frame", frames=1)
    assert got["stopReason"] == "breakpoint", got
    assert got["break"]["memoryType"] == "NecDspMemory" and got["break"]["address"] == 12

    # count/log breakpoints record the DSP's own registers
    dsp_game.call("set_breakpoints", breakpoints=[
        {"callbackType": "exec", "startAddress": 0, "cpuType": "NecDsp", "action": "count", "name": "top"},
        {"callbackType": "exec", "startAddress": 5 * 3, "memType": "necDspMemory", "action": "log", "maxLogged": 3,
         "condition": "pc == 5"},
    ])
    first = dsp_game.call("get_breakpoint_hits").get("nextSeq", 0)
    dsp_game.call("advance_frame", frames=1)
    hits = dsp_game.call("get_breakpoint_hits", sinceSeq=first + 1)
    counts = {c["id"]: c["count"] for c in hits["counts"]}
    assert counts[0] > 100, counts  # the 9-word loop runs thousands of times a frame
    rows = [h for h in hits["hits"] if h["id"] == 1]
    assert len(rows) == 3, hits["hits"]
    assert all(r["cpuType"] == "NecDsp" and r["pc"] == 5 and r["regs"]["pc"] == 5 for r in rows), rows


# -- SA-1 -----------------------------------------------------------------------------------------------------------

def test_sa1_runs_steps_and_breaks(sa1_game):
    sa1_game.call("advance_frame", frames=3)
    chip = sa1_game.call("get_coprocessor_info")["coprocessor"]
    assert chip["cpuType"] == "Sa1" and "firmware" not in chip

    before = sa1_game.call("get_emulator_state", cpuType="Sa1")["cpu"]
    assert before["PC"] in (T.SA1_LOOP, T.SA1_LOOP + 3), before
    sa1_game.call("advance_frame", frames=1)
    after = sa1_game.call("get_emulator_state", cpuType="Sa1")["cpu"]
    assert after["CycleCount"] > before["CycleCount"], "the SA-1 did not run"

    step = sa1_game.call("step_instruction", cpuType="sa1", count=4)
    assert step["cpuType"] == "Sa1"
    assert {int(p, 16) for p in step["pcs"]} <= {T.SA1_LOOP, T.SA1_LOOP + 3}, step["pcs"]

    with pytest.raises(McpError) as e:
        sa1_game.call("get_emulator_state", cpuType="NecDsp")
    assert error_code(e.value) == "cpu_not_present"

    # the SA-1 runs from the cartridge ROM: cpuType makes the breakpoint watch the SA-1, not the main CPU
    sa1_game.call("set_breakpoints", breakpoints=[
        {"callbackType": "write", "startAddress": T.SA1_COUNTER, "cpuType": "sa1", "action": "log", "maxLogged": 2, "name": "inc",
         "condition": "a == 255"},  # the SA-1's own A (LDA #$FF), not the main CPU's
    ])
    first = sa1_game.call("get_breakpoint_hits").get("nextSeq", 0)
    sa1_game.call("advance_frame", frames=1)
    hits = sa1_game.call("get_breakpoint_hits", sinceSeq=first + 1)
    assert hits["counts"][0]["count"] > 100
    rows = hits["hits"]
    assert len(rows) == 2 and all(r["cpuType"] == "Sa1" for r in rows), rows
    # pc is the SA-1's k:pc while INC $3000 writes, i.e. already past its operand (as for main-CPU log rows)
    assert all(r["pc"] == T.SA1_LOOP + 3 and r["regs"]["a"] == 0xFF for r in rows), [(r["pc"], r["regs"].get("a")) for r in rows]

    sa1_game.call("set_breakpoints", breakpoints=[{"callbackType": "exec", "startAddress": T.SA1_LOOP, "cpuType": "chip"}])
    got = sa1_game.call("advance_frame", frames=1)
    assert got["stopReason"] == "breakpoint" and got["break"]["address"] == T.SA1_LOOP, got


def test_chip_cpu_on_a_game_without_one(mesen, chip_roms):
    mesen.call("load_rom", path=chip_roms["plain"], paused=True)
    for cpu in ("NecDsp", "chip"):
        with pytest.raises(McpError) as e:
            mesen.call("get_emulator_state", cpuType=cpu)
        assert error_code(e.value) == "cpu_not_present"
    assert mesen.call("get_coprocessor_info")["coprocessor"] is None


# -- real game (local only) -----------------------------------------------------------------------------------------

@pytest.fixture
def smk_paths():
    rom = os.environ.get("GAIAMESEN_SMK_ROM")
    fw_dir = os.environ.get("GAIAMESEN_FIRMWARE_DIR")
    fw = os.path.join(fw_dir, "dsp1b.rom") if fw_dir else None
    if not rom or not os.path.isfile(rom) or not fw or not os.path.isfile(fw):
        pytest.skip("set GAIAMESEN_SMK_ROM and GAIAMESEN_FIRMWARE_DIR (with dsp1b.rom) to run the Super Mario Kart tests")
    return rom, fw


@pytest.mark.smk
def test_super_mario_kart_uses_the_dsp(mesen, smk_paths):
    rom, fw = smk_paths
    installed = mesen.call("install_firmware", type="DSP1B", sourcePath=fw)
    assert installed["knownGoodDump"], installed
    mesen.call("load_rom", path=rom, paused=True)
    chip = mesen.call("get_coprocessor_info")["coprocessor"]
    assert chip["cpuType"] == "NecDsp"
    assert chip["firmware"]["identified"] and chip["firmware"]["type"] == "DSP1B", chip

    mesen.call("set_breakpoints", breakpoints=[
        {"callbackType": "exec", "startAddress": 0, "endAddress": 0x17FF, "memType": "dspProgramRom", "action": "count", "name": "dsp"},
    ])
    mesen.call("advance_frame", frames=600)
    counts = mesen.call("get_breakpoint_hits")["counts"]
    assert counts[0]["count"] > 0, "the DSP-1B never ran in 600 frames"
