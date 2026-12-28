// deno test supabase/functions/gmap-ingest/bundle_test.ts --allow-read=testdata
// testdata/session.gmap is a bundle GaiaMesen wrote for the 32 KB mapping test ROM (tools/gaiatest/testrom.py).
import { assertEquals, assertRejects } from "jsr:@std/assert@1";
import { check, Refused } from "./bundle.ts";

const bundle = () => Deno.readFile(new URL("./testdata/session.gmap", import.meta.url));

Deno.test("a bundle that GaiaMesen wrote passes", async () => {
    const manifest = await check(await bundle());
    assertEquals([manifest.kind, manifest.rom.size, manifest.session.length], ["gaiamesen-mapping", 32768, 32]);
});

/** The bundle with one file name changed in its central directory and local header (same length) */
function renamed(data: Uint8Array, from: string, to: string): Uint8Array {
    const copy = data.slice(), a = new TextEncoder().encode(from), b = new TextEncoder().encode(to);
    for (let i = 0; i + a.length <= copy.length; i++) if (a.every((x, k) => copy[i + k] === x)) copy.set(b, i);
    return copy;
}

Deno.test("a bundle with a file it never has, or without its log, is refused", async () => {
    const data = await bundle();
    await assertRejects(() => check(renamed(data, "dma.jsonl", "shot.png1")), Refused, "holds shot.png1");
    await assertRejects(() => check(renamed(data, "session.cdl", "session.sav")), Refused, "session.sav");
    await assertRejects(() => check(new Uint8Array(100)), Refused, "not a ZIP");
});
