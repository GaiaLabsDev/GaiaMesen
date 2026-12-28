# gmap-ingest

The service that receives playthrough mapping bundles (`.gmap`) from GaiaMesen. See MCP_README.md, "Playthrough mapping".

- `supabase/functions/gmap-ingest`: the Edge Function. `POST` a bundle as `application/zip`. It checks the bundle
  (`bundle.ts`: only the seven bundle files, at most 32 MB, a manifest of format 1, a log that fits the ROM) and a rate
  per sender (a salted SHA-256 of the address, never the address), then stores it in the private bucket `gmap-bundles`
  at `<game>/<region>/<session>.gmap` for a ROM that gaia-games maps (`mapping/index.json`), else at
  `unknown/<rom sha1>/<session>.gmap`, and adds a row to `gmap_submissions`. The view `gmap_popularity`
  (sessions, players, minutes per ROM) shows which games, mapped or not, are played most. Answers: 201 stored, 409 already received, 400/413/415 refused for good (GaiaMesen
  moves the bundle to `Outbox/refused`), 429 and 5xx later (GaiaMesen sends it again).
- `supabase/migrations`: the bucket, the table and the `gmap_popularity` view. Row level security is on with no policies: only the function
  (service role) reads and writes.

## Deploy

```
supabase link --project-ref <ref>
supabase db push
supabase secrets set GMAP_IP_SALT=<random string>
supabase functions deploy gmap-ingest --no-verify-jwt
```

Optional secrets: `GMAP_PER_HOUR` (12), `GMAP_PER_DAY` (60), `GMAP_PACK_INDEX_URL`. Then set `MappingEndpoints.IngestUrl`
(UI/Mapping/MappingStorage.cs) to `https://<ref>.supabase.co/functions/v1/gmap-ingest` and `IngestKey` to the project's
publishable (anon) key, or pass them as `GAIAMESEN_INGEST_URL` / `GAIAMESEN_INGEST_KEY`.

## Test

```
deno test --allow-read supabase/functions/gmap-ingest/bundle_test.ts
```

`testdata/session.gmap` is a bundle GaiaMesen wrote for the generated 32 KB mapping test ROM; it holds no game data.
