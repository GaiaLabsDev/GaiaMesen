# gmap-ingest

The Cloudflare Worker that receives playthrough mapping bundles (`.gmap`) from GaiaMesen. See MCP_README.md,
"Playthrough mapping".

- `src/index.ts`: `POST` a bundle as `application/zip`. The Worker checks the bundle (`src/bundle.ts`: only the seven
  bundle files, at most 32 MB, a manifest of format 1, a log that fits the ROM) and a rate per sender (a salted SHA-256
  of `CF-Connecting-IP`, never the address). It stores the bundle in the R2 bucket `gmap-bundles` at
  `<game>/<region>/<session>.gmap` for a ROM that gaia-games maps (`mapping/index.json`), else at
  `unknown/<rom sha1>/<session>.gmap`, and adds a row to the D1 table `gmap_submissions`. Answers: 201 stored, 409 already
  received, 400/405/413/415 refused for good (GaiaMesen moves the bundle to `Outbox/refused`), 429 and 5xx later
  (GaiaMesen sends it again).
- `migrations/`: the D1 table and the `gmap_popularity` view (sessions, players and minutes per ROM, mapped or not): the
  games played most are where new mapping projects start.
- The R2 bucket is private: no public access, no custom domain. Only the Worker and tooling with an R2 token read it.

The bundles are the raw evidence; GitHub Issues carry the work. A scheduled job (not part of this Worker yet) reads
`gmap_popularity` and the bundles and keeps one issue per game up to date (sessions, players, `bundles --help-wanted`,
scene variable candidates), and opens a "new game" issue when an unmapped ROM gets popular. Issues get only those
summaries, never bundles.

## Deploy

```
wrangler r2 bucket create gmap-bundles
wrangler d1 create gmap               # put the database_id into wrangler.toml
wrangler d1 migrations apply gmap --remote
wrangler secret put GMAP_IP_SALT      # a random string
wrangler deploy
```

`GMAP_PER_HOUR` (12), `GMAP_PER_DAY` (60) and `GMAP_PACK_INDEX_URL` are vars in wrangler.toml. Then set
`MappingEndpoints.IngestUrl` (UI/Mapping/MappingStorage.cs) to the Worker's URL, or pass it as `GAIAMESEN_INGEST_URL`.
No key is needed.

## Test

```
deno test --allow-read --allow-net test/
```

The Worker uses only web APIs (fetch, crypto.subtle, DecompressionStream), so the tests run it under Deno with an
in-memory R2 and D1. `test/session.gmap` is a bundle GaiaMesen wrote for the generated 32 KB mapping test ROM; it holds
no game data.
