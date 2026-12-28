// Test helpers: the sample bundle and a way to break it.
export const bundle = () => Deno.readFile(new URL("./session.gmap", import.meta.url));

/** The bundle with one file name changed in its central directory and local header (same length) */
export function renamed(data: Uint8Array, from: string, to: string): Uint8Array {
    const copy = data.slice(), a = new TextEncoder().encode(from), b = new TextEncoder().encode(to);
    for (let i = 0; i + a.length <= copy.length; i++) if (a.every((x, k) => copy[i + k] === x)) copy.set(b, i);
    return copy;
}
