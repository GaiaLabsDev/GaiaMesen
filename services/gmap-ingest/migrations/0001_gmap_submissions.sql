-- One row per playthrough mapping bundle that gmap-ingest stored in R2 (gmap-bundles/<object_path>).
CREATE TABLE IF NOT EXISTS gmap_submissions (
    session TEXT PRIMARY KEY CHECK (length(session) = 32),
    game TEXT NOT NULL,              -- 'unknown' for a ROM gaia-games does not map yet
    region TEXT NOT NULL,            -- the ROM's SHA-1 for an unknown game
    rom_sha1 TEXT NOT NULL CHECK (length(rom_sha1) = 40),
    pack_version INTEGER,
    recorder TEXT,
    emulator_version TEXT,
    frames INTEGER,
    segments INTEGER,
    tainted_segments INTEGER,
    bytes INTEGER NOT NULL,
    object_path TEXT NOT NULL,
    ip_hash TEXT NOT NULL,           -- salted SHA-256 of the sender's address, never the address
    received_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    status TEXT NOT NULL DEFAULT 'new' CHECK (status IN ('new', 'merged', 'rejected')),
    note TEXT
);

CREATE INDEX IF NOT EXISTS gmap_submissions_ip_time ON gmap_submissions (ip_hash, received_at);
CREATE INDEX IF NOT EXISTS gmap_submissions_game_status ON gmap_submissions (game, region, status);

-- Which ROMs players record most, mapped or not: the start of a new mapping project
CREATE VIEW IF NOT EXISTS gmap_popularity AS
SELECT rom_sha1, game, region,
       count(*) AS sessions,
       count(DISTINCT ip_hash) AS players,
       sum(frames) / 3600 AS minutes,
       max(received_at) AS last_received
FROM gmap_submissions
WHERE status <> 'rejected'
GROUP BY rom_sha1, game, region;
