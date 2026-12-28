// The Worker's request handling, with an in-memory R2 bucket and D1 table.
import { assertEquals, assertMatch } from "jsr:@std/assert@1";
import { type Env, handle, resetPackIndex, type Statement } from "../src/index.ts";
import { check } from "../src/bundle.ts";
import { bundle, renamed } from "./helpers.ts";

interface Row { session: string; game: string; region: string; rom_sha1: string; ip_hash: string; received_at: string }

function fakeEnv(packs: Record<string, unknown> = {}, failPut = false) {
    const rows: Row[] = [], objects = new Map<string, Uint8Array>();
    const db = {
        prepare(sql: string): Statement {
            let values: unknown[] = [];
            const statement: Statement = {
                bind(...v: unknown[]) { values = v; return statement; },
                async first<T>(): Promise<T | null> {
                    const [ip, since] = values as [string, string];
                    return { n: rows.filter((r) => r.ip_hash === ip && r.received_at >= since).length } as T;
                },
                async run() {
                    if (sql.startsWith("INSERT")) {
                        const [session, game, region, rom_sha1] = values as string[];
                        if (rows.some((r) => r.session === session)) throw new Error("UNIQUE constraint failed: gmap_submissions.session");
                        rows.push({ session, game, region, rom_sha1, ip_hash: values[12] as string, received_at: new Date().toISOString() });
                    } else if (sql.startsWith("DELETE")) {
                        rows.splice(rows.findIndex((r) => r.session === values[0]), 1);
                    }
                    return {};
                },
            };
            return statement;
        },
    };
    const env: Env = {
        DB: db,
        BUNDLES: { async put(key: string, value: Uint8Array) { if (failPut) throw new Error("R2 down"); objects.set(key, value); return {}; } },
        GMAP_IP_SALT: "salt", GMAP_PER_HOUR: "2", GMAP_PACK_INDEX_URL: "data:application/json," + encodeURIComponent(JSON.stringify({ format: 1, packs })),
    };
    resetPackIndex();
    return { env, rows, objects };
}

const post = (body: Uint8Array, type = "application/zip") =>
    new Request("https://ingest.example/", { method: "POST", body: body as Uint8Array<ArrayBuffer>, headers: { "content-type": type, "cf-connecting-ip": "203.0.113.7" } });

Deno.test("a bundle of a ROM gaia-games does not map goes under unknown/<sha1>; the same session again is 409", async () => {
    const { env, rows, objects } = fakeEnv();
    const data = await bundle();
    const first = await handle(post(data), env);
    assertEquals(first.status, 201);
    const stored = (await first.json()).stored as string;
    assertMatch(stored, /^unknown\/[0-9a-f]{40}\/[0-9a-f]{32}\.gmap$/);
    assertEquals([objects.size, rows[0].game, rows[0].ip_hash.length, rows[0].ip_hash.includes("203.0.113.7")], [1, "unknown", 64, false]);
    assertEquals((await handle(post(data), env)).status, 409);
});

Deno.test("a mapped ROM goes under its game and region", async () => {
    const data = await bundle();
    const { rom } = await check(data);
    const { env } = fakeEnv({ [rom.sha1]: { game: "gaiatest", region: "test", path: "games/gaiatest/regions/test/mapping.json", version: 1 } });
    assertMatch((await (await handle(post(data), env)).json()).stored, /^gaiatest\/test\//);
});

Deno.test("refused for good: not a bundle, not a zip type, not POST; later: too many, or storage down", async () => {
    const data = await bundle();
    const { env } = fakeEnv();
    assertEquals((await handle(post(renamed(data, "dma.jsonl", "shot.png1")), env)).status, 400);
    assertEquals((await handle(post(data, "text/plain"), env)).status, 415);
    assertEquals((await handle(new Request("https://ingest.example/"), env)).status, 405);

    const limited = fakeEnv();
    assertEquals((await handle(post(data), limited.env)).status, 201);
    limited.rows.push({ ...limited.rows[0], session: "c".repeat(32) });   // a second bundle of that sender this hour (limit 2)
    assertEquals((await handle(post(data), limited.env)).status, 429);

    const down = fakeEnv({}, true);
    assertEquals((await handle(post(data), down.env)).status, 500);
    assertEquals(down.rows.length, 0, "the row goes when the bundle could not be stored");
});
