// gmap-ingest: receives the playthrough mapping bundles (.gmap) that GaiaMesen sends after a play session.
//   POST, Content-Type application/zip, the bundle as the body.
//   201 stored · 409 this session was already received · 400/405/413/415 refused for good · 429 and 5xx later
// A bundle is stored when it is one (bundle.ts) and its sender (by a salted hash of the address) has not sent too many
// lately. A ROM that gaia-games maps (mapping/index.json) goes to R2 under <game>/<region>/; any other ROM under
// unknown/<sha1>/, so the games players play most show up (gmap_popularity) before anyone maps them.
import { check, MAX_BUNDLE, Refused } from "./bundle.ts";

/** The parts of the Workers runtime this Worker uses (R2 and D1), so it needs no type package */
export interface Env {
    BUNDLES: { put(key: string, value: Uint8Array, options?: { httpMetadata?: { contentType?: string } }): Promise<unknown> };
    DB: { prepare(sql: string): Statement };
    GMAP_PACK_INDEX_URL?: string;
    GMAP_PER_HOUR?: string;
    GMAP_PER_DAY?: string;
    GMAP_IP_SALT?: string;
}
export interface Statement { bind(...values: unknown[]): Statement; first<T = Record<string, unknown>>(): Promise<T | null>; run(): Promise<unknown> }

type PackIndex = Record<string, { game: string; region: string; version: number }>;
let packs: { at: number; packs: PackIndex } | null = null;

/** The pack index, kept for 10 minutes. Only for the folder a bundle goes to: without it the bundle is stored anyway */
async function packIndex(env: Env): Promise<PackIndex> {
    if (packs && Date.now() - packs.at < 10 * 60_000) return packs.packs;
    const url = env.GMAP_PACK_INDEX_URL ?? "https://raw.githubusercontent.com/GaiaLabsDev/gaia-games/main/mapping/index.json";
    const response = await fetch(url);
    if (!response.ok) throw new Error(`pack index: HTTP ${response.status}`);
    packs = { at: Date.now(), packs: ((await response.json()) as { packs?: PackIndex }).packs ?? {} };
    return packs.packs;
}

/** Forgets the cached pack index (tests) */
export function resetPackIndex(): void {
    packs = null;
}

async function hashOf(salt: string, text: string): Promise<string> {
    const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(salt + text));
    return Array.from(new Uint8Array(digest), (b) => b.toString(16).padStart(2, "0")).join("");
}

const reply = (status: number, body: Record<string, unknown>) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

async function sentSince(env: Env, ipHash: string, ms: number): Promise<number> {
    const row = await env.DB.prepare("SELECT count(*) AS n FROM gmap_submissions WHERE ip_hash = ? AND received_at >= ?")
        .bind(ipHash, new Date(Date.now() - ms).toISOString()).first<{ n: number }>();
    return row?.n ?? 0;
}

export async function handle(request: Request, env: Env): Promise<Response> {
    if (request.method !== "POST") return reply(405, { error: "POST a .gmap bundle" });
    if (!(request.headers.get("content-type") ?? "").startsWith("application/zip")) return reply(415, { error: "send application/zip" });
    if (Number(request.headers.get("content-length") ?? "0") > MAX_BUNDLE) return reply(413, { error: "larger than 32 MB" });
    try {
        const ip = request.headers.get("cf-connecting-ip") ?? "unknown";
        const ipHash = await hashOf(env.GMAP_IP_SALT ?? "", ip);
        const perHour = Number(env.GMAP_PER_HOUR ?? "12"), perDay = Number(env.GMAP_PER_DAY ?? "60");
        if (await sentSince(env, ipHash, 3600_000) >= perHour || await sentSince(env, ipHash, 86400_000) >= perDay) {
            return reply(429, { error: "too many bundles; try later" });
        }

        const data = new Uint8Array(await request.arrayBuffer());
        if (data.length > MAX_BUNDLE) return reply(413, { error: "larger than 32 MB" });
        const manifest = await check(data);
        let pack: { game: string; region: string } | undefined;
        try {
            pack = (await packIndex(env))[manifest.rom.sha1];
        } catch (e) {
            console.error(e);
        }
        const game = pack?.game ?? "unknown", region = pack?.region ?? manifest.rom.sha1;
        const path = `${game}/${region}/${manifest.session}.gmap`;

        try {
            await env.DB.prepare(`INSERT INTO gmap_submissions (session, game, region, rom_sha1, pack_version, recorder, emulator_version,
                frames, segments, tainted_segments, bytes, object_path, ip_hash) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`)
                .bind(manifest.session, game, region, manifest.rom.sha1, manifest.pack?.version ?? null, manifest.recorder ?? null,
                    manifest.emulator?.version ?? null, manifest.frames ?? null, manifest.counts?.segments ?? null,
                    manifest.counts?.taintedSegments ?? null, data.length, path, ipHash)
                .run();
        } catch (e) {
            if (/UNIQUE|PRIMARY KEY/i.test(String((e as Error)?.message ?? e))) return reply(409, { error: "already received", session: manifest.session });
            throw e;
        }
        try {
            await env.BUNDLES.put(path, data, { httpMetadata: { contentType: "application/zip" } });
        } catch (e) {
            await env.DB.prepare("DELETE FROM gmap_submissions WHERE session = ?").bind(manifest.session).run();
            throw e;
        }
        return reply(201, { stored: path, session: manifest.session });
    } catch (e) {
        if (e instanceof Refused) return reply(400, { error: e.message });
        console.error(e);
        return reply(500, { error: "could not store the bundle; it will be sent again later" });
    }
}

export default { fetch: handle };
