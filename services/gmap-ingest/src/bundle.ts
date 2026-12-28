// Checks a GaiaMesen playthrough mapping bundle (.gmap, a ZIP) before it is stored: its files, sizes and manifest.
// It holds offsets, flags and counts only; anything else (a screenshot, a save state, ROM bytes) is refused.

export const ALLOWED_FILES = new Set(["manifest.json", "session.cdl", "segments.json", "events.jsonl", "dma.jsonl", "indirect.jsonl", "suspects.jsonl"]);
export const MAX_BUNDLE = 32 << 20;
const MAX_UNPACKED = 64 << 20;
const MAX_ROM = 16 << 20;

export interface Entry { name: string; method: number; packed: number; size: number; offset: number }

export interface Manifest {
    kind: string;
    format: number;
    session: string;
    recorder?: string;
    emulator?: { name?: string; version?: string };
    frames?: number;
    rom: { sha1: string; size: number };
    game?: string;
    region?: string;
    pack?: { version?: number; source?: string };
    counts?: { segments?: number; taintedSegments?: number };
}

export class Refused extends Error {}

/** The entries of a ZIP's central directory. No ZIP64: a bundle is at most 32 MB */
export function entries(data: Uint8Array): Entry[] {
    const view = new DataView(data.buffer, data.byteOffset, data.byteLength);
    let end = -1;
    for (let at = data.length - 22; at >= Math.max(0, data.length - 22 - 0xffff); at--) {
        if (view.getUint32(at, true) === 0x06054b50) { end = at; break; }
    }
    if (end < 0) throw new Refused("not a ZIP file");
    const count = view.getUint16(end + 10, true);
    let at = view.getUint32(end + 16, true);
    const list: Entry[] = [];
    let total = 0;
    for (let i = 0; i < count; i++) {
        if (at + 46 > data.length || view.getUint32(at, true) !== 0x02014b50) throw new Refused("broken ZIP central directory");
        const nameLength = view.getUint16(at + 28, true);
        const entry: Entry = {
            name: new TextDecoder().decode(data.subarray(at + 46, at + 46 + nameLength)),
            method: view.getUint16(at + 10, true),
            packed: view.getUint32(at + 20, true),
            size: view.getUint32(at + 24, true),
            offset: view.getUint32(at + 42, true),
        };
        at += 46 + nameLength + view.getUint16(at + 30, true) + view.getUint16(at + 32, true);
        if (!ALLOWED_FILES.has(entry.name)) throw new Refused(`holds ${entry.name}, which a mapping bundle never has`);
        if (list.some((e) => e.name === entry.name)) throw new Refused(`holds ${entry.name} twice`);
        if (entry.method !== 0 && entry.method !== 8) throw new Refused(`${entry.name}: compression ${entry.method}`);
        if ((total += entry.size) > MAX_UNPACKED) throw new Refused("unpacks to more than 64 MB");
        list.push(entry);
    }
    for (const required of ["manifest.json", "session.cdl", "segments.json"]) {
        if (!list.some((e) => e.name === required)) throw new Refused(`has no ${required}`);
    }
    return list;
}

/** The bytes of one entry, unpacked */
export async function read(data: Uint8Array, entry: Entry): Promise<Uint8Array> {
    const view = new DataView(data.buffer, data.byteOffset, data.byteLength);
    if (entry.offset + 30 > data.length || view.getUint32(entry.offset, true) !== 0x04034b50) throw new Refused(`broken entry ${entry.name}`);
    const start = entry.offset + 30 + view.getUint16(entry.offset + 26, true) + view.getUint16(entry.offset + 28, true);
    const raw = data.slice(start, start + entry.packed);
    let body: Uint8Array;
    if (entry.method === 0) body = raw;
    else body = new Uint8Array(await new Response(new Blob([raw as Uint8Array<ArrayBuffer>]).stream().pipeThrough(new DecompressionStream("deflate-raw"))).arrayBuffer());
    if (body.length !== entry.size) throw new Refused(`${entry.name}: unpacks to ${body.length} bytes, not ${entry.size}`);
    return body;
}

/** Checks the bundle and returns its manifest. Throws Refused for a bundle that is not one */
export async function check(data: Uint8Array): Promise<Manifest> {
    if (data.length > MAX_BUNDLE) throw new Refused("larger than 32 MB");
    const list = entries(data);
    const byName = new Map(list.map((e) => [e.name, e]));
    let manifest: Manifest;
    try {
        manifest = JSON.parse(new TextDecoder().decode(await read(data, byName.get("manifest.json")!)));
    } catch (e) {
        if (e instanceof Refused) throw e;
        throw new Refused("manifest.json is not JSON");
    }
    if (manifest?.kind !== "gaiamesen-mapping" || manifest.format !== 1) throw new Refused("not a GaiaMesen mapping bundle of format 1");
    if (typeof manifest.session !== "string" || !/^[0-9a-f]{32}$/.test(manifest.session)) throw new Refused("no session id");
    if (typeof manifest.rom?.sha1 !== "string" || !/^[0-9a-f]{40}$/.test(manifest.rom.sha1)) throw new Refused("no ROM SHA-1");
    if (!Number.isInteger(manifest.rom.size) || manifest.rom.size <= 0 || manifest.rom.size > MAX_ROM) throw new Refused("no ROM size");
    // The log has one flag byte per ROM byte after its 9-byte head ("CDLv2" and a CRC32)
    const cdl = byName.get("session.cdl")!;
    if (cdl.size !== manifest.rom.size + 9) throw new Refused("session.cdl does not fit the ROM size");
    const head = await read(data, { ...cdl, size: cdl.size }).then((b) => new TextDecoder().decode(b.subarray(0, 5)));
    if (head !== "CDLv2") throw new Refused("session.cdl is not a CDLv2 log");
    for (const name of ["segments.json"]) {
        try {
            if (!Array.isArray(JSON.parse(new TextDecoder().decode(await read(data, byName.get(name)!))))) throw new Error();
        } catch (e) {
            if (e instanceof Refused) throw e;
            throw new Refused(`${name} is not a JSON array`);
        }
    }
    return manifest;
}
