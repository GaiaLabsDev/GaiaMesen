-- Playthrough mapping bundles (.gmap) that GaiaMesen sends: a private bucket and one row per session.
-- Only the gmap-ingest function (service role) writes; nobody reads through the public API.

insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values ('gmap-bundles', 'gmap-bundles', false, 33554432, array['application/zip'])
on conflict (id) do nothing;

create table if not exists public.gmap_submissions (
    id uuid primary key default gen_random_uuid(),
    session text not null unique check (session ~ '^[0-9a-f]{32}$'),
    game text not null,
    region text not null,
    rom_sha1 text not null check (rom_sha1 ~ '^[0-9a-f]{40}$'),
    pack_version integer,
    recorder text,
    emulator_version text,
    frames bigint,
    segments integer,
    tainted_segments integer,
    bytes integer not null,
    object_path text not null,
    ip_hash text not null,
    received_at timestamptz not null default now(),
    status text not null default 'new' check (status in ('new', 'merged', 'rejected')),
    note text
);

create index if not exists gmap_submissions_ip_time on public.gmap_submissions (ip_hash, received_at desc);
create index if not exists gmap_submissions_game_status on public.gmap_submissions (game, region, status);

-- RLS on and no policies: the anon and authenticated roles see and write nothing
alter table public.gmap_submissions enable row level security;
revoke all on public.gmap_submissions from anon, authenticated;

-- Which ROMs players record most, mapped or not: the start of a new mapping project
create or replace view public.gmap_popularity with (security_invoker = true) as
select rom_sha1, game, region,
       count(*) as sessions,
       count(distinct ip_hash) as players,
       sum(frames) / 3600 as minutes,
       max(received_at) as last_received
from public.gmap_submissions
where status <> 'rejected'
group by rom_sha1, game, region;

revoke all on public.gmap_popularity from anon, authenticated;
