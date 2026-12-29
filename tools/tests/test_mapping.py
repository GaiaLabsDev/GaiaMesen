"""ROM-free tests of playthrough mapping: the recorder (mapping_session) and the bundle tools, on the mapping test ROM.

The mapping test ROM (gaiatest.testrom.build_mapping) changes "scene" ($0020) every 64 frames, calls one of four
routines through a pointer table (JSR (table,X)) and DMAs 32 bytes of ROM to VRAM every frame. So one session has
segments per scene, an indirect call with four targets, one DMA source and pack events, all at known offsets.
"""
import json
import os
import zipfile

import pytest

from gaiatest import testrom as T

M = T.MAPPING
ALLOWED = {"manifest.json", "session.cdl", "segments.json", "events.jsonl", "dma.jsonl", "indirect.jsonl", "suspects.jsonl"}


def off(cpu):
    """ROM offset of a bank 0 CPU address of the 32 KB LoROM test ROM."""
    return cpu - 0x8000


@pytest.fixture
def mapping_game(mesen, tmp_path):
    rom = tmp_path / "mapping.sfc"
    rom.write_bytes(T.build_mapping())
    pack = tmp_path / "mapping.json"
    pack.write_text(json.dumps(T.mapping_pack()))
    mesen.call("load_rom", path=str(rom), paused=True)
    mesen.pack = str(pack)
    mesen.tmp = tmp_path
    return mesen


def record(m, frames=300, **between):
    started = m.call("mapping_session", action="start", pack=m.pack)
    assert started["started"] and started["pack"]["segments"] == ["scene"], started
    m.call("advance_frame", frames=frames)
    return m.call("mapping_session", action="stop", path=str(m.tmp / "session.gmap"))


def test_session_writes_a_bundle_of_offsets_only(mapping_game):
    out = record(mapping_game)
    path = out["path"]
    with zipfile.ZipFile(path) as z:
        names = set(z.namelist())
        assert names <= ALLOWED, names - ALLOWED
        rom = T.build_mapping()
        data = rom[off(M["data"]):off(M["data"]) + T.MAP_DMA_SIZE]
        code = rom[off(M["nmi"]):off(M["nmi"]) + 16]
        for name in names:
            content = z.read(name)
            assert data not in content and code not in content, f"{name} holds ROM bytes"
        cdl = z.read("session.cdl")
    assert cdl[:5] == b"CDLv2" and len(cdl) == 9 + 0x8000
    assert cdl[9 + off(M["nmi"])] & 0x01, "the NMI handler ran but is not logged as code"

    manifest = out["manifest"]
    assert manifest["kind"] == "gaiamesen-mapping" and manifest["format"] == 1
    assert manifest["recorder"] == "mcp" and manifest["frames"] >= 299
    assert manifest["rom"]["size"] == 0x8000 and len(manifest["rom"]["sha1"]) == 40


def test_segments_follow_the_scene_variable(mapping_game):
    out = record(mapping_game, frames=300)
    labels = [s["label"] for s in out["segments"]]
    for scene in ("zero", "one", "two", "three"):
        assert f"scene={scene}" in labels, labels
    with zipfile.ZipFile(out["path"]) as z:
        segments = json.loads(z.read("segments.json"))
        events = [json.loads(line) for line in z.read("events.jsonl").decode().splitlines() if line]
    two = next(s for s in segments if s["label"] == "scene=two")
    routine2 = off(M["routines"]) + 6
    calls = dict((r[0], r[1]) for r in two["routines"])
    assert 55 <= calls.get(routine2, 0) <= 70, (routine2, two["routines"])
    assert any(r[0] <= routine2 < r[1] for r in two["newCode"]), two["newCode"]
    assert any(a <= T.MAP_COUNTERS + 2 < b for a, b, _ in two["wram"]["written"]), two["wram"]
    assert two["watchesAtEnd"]["counters"][4:6] != "00"
    assert not two["taint"]
    assert any(e["id"] == "two-ran" and e["segment"] == two["index"] for e in events), events


def test_indirect_calls_and_dma_are_recorded(mapping_game):
    out = record(mapping_game, frames=300)
    with zipfile.ZipFile(out["path"]) as z:
        indirect = [json.loads(line) for line in z.read("indirect.jsonl").decode().splitlines() if line]
        dma = [json.loads(line) for line in z.read("dma.jsonl").decode().splitlines() if line]
    jsr = [j for j in indirect if j["site"] == off(M["jsr"])]
    assert {j["target"] for j in jsr} == {off(M["routines"]) + 3 * i for i in range(4)}, indirect
    assert {j["table"] for j in jsr} == {off(M["table"]) + 2 * i for i in range(4)}, indirect
    assert all(j["opcode"] == "FC" and j["m8"] and j["x8"] for j in jsr)

    assert len(dma) == 1, dma
    d = dma[0]
    assert d["source"]["prgOffset"] == off(M["data"]) and d["size"] == T.MAP_DMA_SIZE and d["port"] == "$2118"
    assert d["vramWord"] == f"{T.MAP_VRAM_WORD:04X}" and d["class"] == "bgTiles", d
    assert d["count"] >= 295


def test_state_load_and_memory_writes_start_and_mark_segments(mapping_game):
    m = mapping_game
    m.call("advance_frame", frames=10)
    state = str(m.tmp / "s.mss")
    m.call("save_state_file", path=state)
    m.call("mapping_session", action="start", pack=m.pack)
    m.call("advance_frame", frames=40)
    m.call("load_state_file", path=state)
    m.call("advance_frame", frames=20)
    m.call("write_memory", address=0x100, data=[1])
    m.call("advance_frame", frames=5)
    out = m.call("mapping_session", action="stop", path=str(m.tmp / "s.gmap"))
    causes = [s["cause"] for s in out["segments"]]
    assert "stateLoaded" in causes, causes
    with zipfile.ZipFile(out["path"]) as z:
        segments = json.loads(z.read("segments.json"))
    loaded = next(s for s in segments if s["cause"] == "stateLoaded")
    assert len(loaded["state"]["wramSha1"]) == 40
    assert "memoryWrite" in segments[-1]["taint"], segments[-1]


def test_scripts_and_cpu_state_mark_segments(mapping_game):
    """A loaded script marks the segment it was loaded in and every later one while it stays loaded (also in a new
    session); after unload_script a session is clean again. set_cpu_state marks its segment with cpuState."""
    m = mapping_game
    m.call("mapping_session", action="start", intervalFrames=60)
    m.call("advance_frame", frames=70)
    m.call("load_script", name="warp", code="emu.write(0x100, 1, emu.memType.snesWorkRam)")
    m.call("advance_frame", frames=130)
    out = m.call("mapping_session", action="stop", path=str(m.tmp / "script.gmap"))
    taints = [s["taint"] for s in out["segments"]]
    assert taints[0] == [] and all("script" in t for t in taints[1:]) and len(taints) >= 3, taints

    m.call("mapping_session", action="start", intervalFrames=60)
    m.call("advance_frame", frames=70)
    out = m.call("mapping_session", action="stop", path=str(m.tmp / "still.gmap"))
    assert all("script" in s["taint"] for s in out["segments"]), out["segments"]

    m.call("unload_script", name="warp")
    m.call("mapping_session", action="start", intervalFrames=60)
    m.call("advance_frame", frames=70)
    m.call("set_cpu_state", state={"cpu": {"x": 0x12}})
    m.call("advance_frame", frames=70)
    out = m.call("mapping_session", action="stop", path=str(m.tmp / "cpu.gmap"))
    taints = [s["taint"] for s in out["segments"]]
    assert taints[0] == [] and taints[1] == ["cpuState"] and taints[2] == [], taints

def test_bundle_tools(mapping_game):
    m = mapping_game
    out = record(m, frames=300)
    loaded = m.call("load_mapping_bundle", path=out["path"])
    assert loaded["cdlLoaded"] == "merged" and loaded["segments"]
    facts = m.call("get_segment_facts", path=out["path"], label="scene=two")
    seg = facts["segments"][0]
    assert any(r["prgOffset"] == off(M["routines"]) + 6 for r in seg["routines"]), seg["routines"]
    assert facts["dma"] and facts["events"]

    second = m.tmp / "second.gmap"
    m.call("mapping_session", action="start", pack=m.pack)
    m.call("advance_frame", frames=300)
    m.call("mapping_session", action="stop", path=str(second))
    merged = m.call("merge_mapping_bundles", paths=[out["path"], str(second)], out=str(m.tmp / "merged.cdl"))
    assert merged["bundles"] == 2 and merged["sessions"] == 2
    assert merged["codeBytesRunByTwoOrMore"] > 0
    assert os.path.getsize(merged["out"]) == 9 + 0x8000

    cands = m.call("get_naming_candidates", paths=[out["path"], str(second)])
    only = {c["prgOffset"]: c["onlyWhen"] for c in cands["routines"]}
    assert only.get(off(M["routines"]) + 6) == "scene=two", cands["routines"]
    assert cands["routines"][0]["sessions"] == 2


def test_a_bundle_with_extra_files_is_refused(mapping_game, tmp_path):
    out = record(mapping_game, frames=120)
    bad = tmp_path / "bad.gmap"
    with zipfile.ZipFile(out["path"]) as src, zipfile.ZipFile(bad, "w") as dst:
        for name in src.namelist():
            dst.writestr(name, src.read(name))
        dst.writestr("rom.sfc", b"\x00" * 16)
    from gaiatest.client import McpError
    with pytest.raises(McpError) as e:
        mapping_game.call("load_mapping_bundle", path=str(bad))
    assert "not a bundle file" in str(e.value)


def test_a_game_without_a_pack_is_cut_by_time_and_gets_scene_candidates(mapping_game):
    """No pack: segments every intervalFrames, and the scene byte ($0020, changed every 64 frames, each change running a
    routine for the first time) is the best scene variable candidate, while new routines still run. The per-frame counters ($0030+) are not candidates."""
    m = mapping_game
    # the routines are 3 bytes each, so here the first run of one is a load
    started = m.call("mapping_session", action="start", intervalFrames=100, loadNewCode=1)
    assert started["started"] and started["pack"]["segments"] == [], started
    m.call("advance_frame", frames=300)
    out = m.call("mapping_session", action="stop", path=str(m.tmp / "nopack.gmap"))
    with zipfile.ZipFile(out["path"]) as z:
        manifest = json.loads(z.read("manifest.json"))
        segments = json.loads(z.read("segments.json"))
    causes = [s["cause"] for s in segments]
    assert causes[0] == "start" and causes.count("interval") >= 2, causes
    candidates = manifest["variableCandidates"]
    assert candidates and candidates[0]["ram"] == T.MAP_SCENE, candidates
    assert all(not T.MAP_COUNTERS <= c["ram"] < T.MAP_COUNTERS + 4 for c in candidates), candidates
    assert manifest["loads"] >= 1, manifest
