-- Hifz Tracker: recitations people share, to make Recite hear everyone better.
-- Run once in Supabase → SQL Editor. Safe to re-run. Until it has been run, the app asks nobody.
--
-- Only from people who said yes (src/recite/share.ts). A row is a phrase: its sound (src/recite/pack.ts) and
-- what the app heard. Part 0 is how the whole recitation went. `who` is a random number made on the phone at that
-- yes: no name, no email, no account. The app can only add rows, never read them.
--
-- There's little room: at 500 MB the free plan would stop the whole app, so this takes half of that at most.
-- `pnpm recitations` moves what's here to your Mac.

create table if not exists public.hifz_sharers (
  who   uuid primary key,
  since timestamptz not null default now(),
  -- They took their yes back: nothing more is taken, and `pnpm recitations` deletes what's on your Mac.
  gone  timestamptz
);

create table if not exists public.hifz_recitations (
  who     uuid not null references public.hifz_sharers (who) on delete cascade,
  started timestamptz not null,
  part    integer not null check (part between 0 and 2000),
  about   jsonb not null check (pg_column_size(about) <= 200000),
  sound   bytea check (octet_length(sound) <= 200000),
  sent    timestamptz not null default now(),
  primary key (who, started, part)
);
-- The sound is packed already: no use in trying again.
alter table public.hifz_recitations alter column sound set storage external;

alter table public.hifz_sharers enable row level security;
alter table public.hifz_recitations enable row level security;
revoke all on public.hifz_sharers, public.hifz_recitations from anon, authenticated;
-- Only for `pnpm recitations`, with the secret key.
grant select on public.hifz_sharers to service_role;
grant select, delete on public.hifz_recitations to service_role;

-- Whether there's room: 250 MB in all, and 5,000 phrases a day, whoever they're from.
create or replace function public.hifz_share_open()
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select coalesce(sum(coalesce(octet_length(sound), 0) + pg_column_size(about)), 0) < 250000000
     and count(*) filter (where sent > now() - interval '1 day') < 5000
  from public.hifz_recitations;
$$;

-- Takes a phrase, or how a recitation went (sent again when they correct it). False: not taken, there's no room, it's
-- been 200 from this phone in a day, or they've taken their yes back.
create or replace function public.hifz_share(p_who uuid, p_started timestamptz, p_part integer, p_about jsonb, p_sound text default null)
returns boolean
language plpgsql
security definer
set search_path = ''
as $$
begin
  if not public.hifz_share_open()
    or exists (select 1 from public.hifz_sharers where who = p_who and gone is not null)
    or (select count(*) from public.hifz_recitations where who = p_who and sent > now() - interval '1 day') >= 200 then
    return false;
  end if;
  insert into public.hifz_sharers (who) values (p_who) on conflict do nothing;
  insert into public.hifz_recitations (who, started, part, about, sound)
  values (p_who, p_started, p_part, p_about, decode(p_sound, 'base64'))
  on conflict (who, started, part) do update set about = excluded.about;
  return true;
end;
$$;

-- They took their yes back: everything they sent is deleted.
create or replace function public.hifz_unshare(p_who uuid)
returns void
language plpgsql
security definer
set search_path = ''
as $$
begin
  update public.hifz_sharers set gone = now() where who = p_who and gone is null;
  delete from public.hifz_recitations where who = p_who;
end;
$$;

revoke all on function public.hifz_share_open() from public;
revoke all on function public.hifz_share(uuid, timestamptz, integer, jsonb, text) from public;
revoke all on function public.hifz_unshare(uuid) from public;
grant execute on function public.hifz_share_open() to anon, authenticated;
grant execute on function public.hifz_share(uuid, timestamptz, integer, jsonb, text) to anon, authenticated;
grant execute on function public.hifz_unshare(uuid) to anon, authenticated;
