// gmap-ingest: receives the playthrough mapping bundles (.gmap) that GaiaMesen sends after a play session.
//   POST, Content-Type application/zip, the bundle as the body.
//   201 stored · 409 this session was already received · 400/413/415 refused for good · 429 later
// A bundle is stored when it is one (bundle.ts) and its sender (by a salted hash of the address) has not sent too many
// lately. A ROM that gaia-games maps (mapping/index.json) goes under <game>/<region>/; any other ROM under
// unknown/<sha1>/, so the games players play most show up before anyone maps them.
import { createClient } from "npm:@supabase/supabase-js@2";
import { check, MAX_BUNDLE, Refused } from "./bundle.ts";

const INDEX_URL = Deno.env.get("GMAP_PACK_INDEX_URL") ?? "https://raw.githubusercontent.com/GaiaLabsDev/gaia-games/main/mapping/index.json";
const PER_HOUR = Number(Deno.env.get("GMAP_PER_HOUR") ?? "12");
const PER_DAY = Number(Deno.env.get("GMAP_PER_DAY") ?? "60");
const SALT = Deno.env.get("GMAP_IP_SALT") ?? "";
const BUCKET = "gmap-bundles";

const db = createClient(Deno.env.get("SUPABASE_URL")!, Deno.env.get("SUPABASE_SERVICE_ROLE_KEY")!, { auth: { persistSession: false } });

let packs: { at: number; packs: Record<string, { game: string; region: string; version: number }> } | null = null;

/** The pack index, kept for 10 minutes */
async function packIndex() {
    if (packs && Date.now() - packs.at < 10 * 60_000) return packs.packs;
    const response = await fetch(INDEX_URL);
    if (!response.ok) throw new Error(`pack index: HTTP ${response.status}`);
    packs = { at: Date.now(), packs: (await response.json()).packs ?? {} };
    return packs.packs;
}

async function hashOf(text: string): Promise<string> {
    const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(SALT + text));
    return Array.from(new Uint8Array(digest), (b) => b.toString(16).padStart(2, "0")).join("");
}

const reply = (status: number, body: Record<string, unknown>) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

async function sentSince(ipHash: string, ms: number): Promise<number> {
    const { count, error } = await db.from("gmap_submissions").select("id", { count: "exact", head: true })
        .eq("ip_hash", ipHash).gte("received_at", new Date(Date.now() - ms).toISOString());
    if (error) throw error;
    return count ?? 0;
}

Deno.serve(async (request) => {
    if (request.method !== "POST") return reply(405, { error: "POST a .gmap bundle" });
    if (!(request.headers.get("content-type") ?? "").startsWith("application/zip")) return reply(415, { error: "send application/zip" });
    if (Number(request.headers.get("content-length") ?? "0") > MAX_BUNDLE) return reply(413, { error: "larger than 32 MB" });
    try {
        const ip = (request.headers.get("x-forwarded-for") ?? "").split(",")[0].trim() || "unknown";
        const ipHash = await hashOf(ip);
        if (await sentSince(ipHash, 3600_000) >= PER_HOUR || await sentSince(ipHash, 86400_000) >= PER_DAY) return reply(429, { error: "too many bundles; try later" });

        const data = new Uint8Array(await request.arrayBuffer());
        const manifest = await check(data);
        let pack: { game: string; region: string } | undefined;
        try {
            pack = (await packIndex())[manifest.rom.sha1];
        } catch (e) {
            console.error(e);   // the index is only for the folder: store the bundle anyway
        }
        const game = pack?.game ?? "unknown", region = pack?.region ?? manifest.rom.sha1;
        const path = `${game}/${region}/${manifest.session}.gmap`;
        const { error: insertError } = await db.from("gmap_submissions").insert({
            session: manifest.session, game, region, rom_sha1: manifest.rom.sha1,
            pack_version: manifest.pack?.version ?? null, recorder: manifest.recorder ?? null,
            emulator_version: manifest.emulator?.version ?? null, frames: manifest.frames ?? null,
            segments: manifest.counts?.segments ?? null, tainted_segments: manifest.counts?.taintedSegments ?? null,
            bytes: data.length, object_path: path, ip_hash: ipHash,
        });
        if (insertError?.code === "23505") return reply(409, { error: "already received", session: manifest.session });
        if (insertError) throw insertError;

        const { error: uploadError } = await db.storage.from(BUCKET).upload(path, data, { contentType: "application/zip", upsert: false });
        if (uploadError) {
            await db.from("gmap_submissions").delete().eq("session", manifest.session);
            throw uploadError;
        }
        return reply(201, { stored: path, session: manifest.session });
    } catch (e) {
        if (e instanceof Refused) return reply(400, { error: e.message });
        console.error(e);
        return reply(500, { error: "could not store the bundle; it will be sent again later" });
    }
});
