// deno test --allow-read test/
// session.gmap is a bundle GaiaMesen wrote for the generated 32 KB mapping test ROM (tools/gaiatest/testrom.py).
import { assertEquals, assertRejects } from "jsr:@std/assert@1";
import { check, Refused } from "../src/bundle.ts";
import { bundle, renamed } from "./helpers.ts";

Deno.test("a bundle that GaiaMesen wrote passes", async () => {
    const manifest = await check(await bundle());
    assertEquals([manifest.kind, manifest.rom.size, manifest.session.length], ["gaiamesen-mapping", 32768, 32]);
});

Deno.test("a bundle with a file it never has, or without its log, is refused", async () => {
    const data = await bundle();
    await assertRejects(() => check(renamed(data, "dma.jsonl", "shot.png1")), Refused, "holds shot.png1");
    await assertRejects(() => check(renamed(data, "session.cdl", "session.sav")), Refused, "session.sav");
    await assertRejects(() => check(new Uint8Array(100)), Refused, "not a ZIP");
});
