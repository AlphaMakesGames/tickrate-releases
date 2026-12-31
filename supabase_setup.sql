create table if not exists public.user_stats (
    friend_code text primary key,
    display_name text not null,
    live_status text not null default 'Idle',
    current_activity text not null default '',
    is_online boolean not null default false,
    today_seconds bigint not null default 0,
    today_date text not null default '',
    week_seconds bigint not null default 0,
    week_key text not null default '',
    month_seconds bigint not null default 0,
    month_key text not null default '',
    total_seconds bigint not null default 0,
    current_streak integer not null default 0,
    longest_streak integer not null default 0,
    dev_level integer not null default 1,
    joined_at timestamptz not null default now(),
    equipped_tag text,
    unlocked_tags jsonb not null default '[]'::jsonb,
    editor_seconds bigint not null default 0,
    code_seconds bigint not null default 0,
    art_seconds bigint not null default 0,
    audio_seconds bigint not null default 0,
    research_seconds bigint not null default 0,
    top_tools jsonb not null default '[]'::jsonb,
    heatmap_days jsonb not null default '{}'::jsonb,
    updated_at timestamptz not null default now()
);

alter table public.user_stats add column if not exists month_seconds bigint not null default 0;
alter table public.user_stats add column if not exists month_key text not null default '';
alter table public.user_stats add column if not exists joined_at timestamptz not null default now();
alter table public.user_stats add column if not exists equipped_tag text;
alter table public.user_stats add column if not exists unlocked_tags jsonb not null default '[]'::jsonb;
alter table public.user_stats add column if not exists editor_seconds bigint not null default 0;
alter table public.user_stats add column if not exists code_seconds bigint not null default 0;
alter table public.user_stats add column if not exists art_seconds bigint not null default 0;
alter table public.user_stats add column if not exists audio_seconds bigint not null default 0;
alter table public.user_stats add column if not exists research_seconds bigint not null default 0;
alter table public.user_stats add column if not exists top_tools jsonb not null default '[]'::jsonb;
alter table public.user_stats add column if not exists heatmap_days jsonb not null default '{}'::jsonb;

create index if not exists idx_user_stats_updated_at on public.user_stats (updated_at desc);
create index if not exists idx_user_stats_week on public.user_stats (week_key, week_seconds desc);
create index if not exists idx_user_stats_month on public.user_stats (month_key, month_seconds desc);
create index if not exists idx_user_stats_total on public.user_stats (total_seconds desc);

alter table public.user_stats drop constraint if exists chk_tickrate_bounds;
alter table public.user_stats add constraint chk_tickrate_bounds check (
    total_seconds >= 0 and total_seconds <= 315360000 and
    today_seconds >= 0 and today_seconds <= 86400 and
    week_seconds >= 0 and week_seconds <= 604800 and
    month_seconds >= 0 and month_seconds <= 2678400 and
    week_seconds <= total_seconds + 60 and
    month_seconds <= total_seconds + 60 and
    current_streak >= 0 and current_streak <= 3650 and
    longest_streak >= current_streak and
    char_length(friend_code) between 6 and 24 and
    char_length(display_name) between 1 and 40
);

create or replace function public.enforce_tickrate_anticheat()
returns trigger
language plpgsql
as $$
declare
    elapsed_sec double precision;
    cat_sum bigint;
    verified_tags text[] := array[]::text[];
begin
    new.display_name := left(btrim(new.display_name), 40);
    if new.display_name = '' then
        raise exception 'Invalid display_name';
    end if;

    new.dev_level := 1 + floor(new.total_seconds / 18000.0)::int;

    if tg_op = 'UPDATE' then
        new.joined_at := old.joined_at;
        elapsed_sec := greatest(1.0, extract(epoch from (now() - old.updated_at)));
        if (new.total_seconds - old.total_seconds) > (elapsed_sec + 300) then
            raise exception 'Anti-cheat: implausible time delta (%s gained in %ss)',
                (new.total_seconds - old.total_seconds), round(elapsed_sec);
        end if;
    else
        if new.joined_at is null or new.joined_at > now() then
            new.joined_at := now();
        elsif new.joined_at < timestamptz '2026-11-01T00:00:00Z' then
            new.joined_at := timestamptz '2026-11-01T00:00:00Z';
        end if;

        elapsed_sec := greatest(259200.0, extract(epoch from (now() - new.joined_at)) + 300.0);
        if new.total_seconds > least(1800000.0, elapsed_sec) and new.friend_code <> 'TR-ZQ6Q-NA' then
            raise exception 'Anti-cheat: initial sync exceeds allowed starter bound';
        end if;
    end if;

    cat_sum := greatest(0, new.editor_seconds) + greatest(0, new.code_seconds) +
               greatest(0, new.art_seconds) + greatest(0, new.audio_seconds) +
               greatest(0, new.research_seconds);
    if cat_sum > (new.total_seconds + 60) then
        raise exception 'Anti-cheat: category total exceeds total_seconds';
    end if;

    if new.code_seconds >= 3600000 then
        verified_tags := array_append(verified_tags, '0x3E8');
    end if;
    if new.art_seconds >= 3600000 then
        verified_tags := array_append(verified_tags, '#FF00FF');
    end if;
    if new.audio_seconds >= 3600000 then
        verified_tags := array_append(verified_tags, '0dBFS');
    end if;
    if new.editor_seconds >= 3600000 then
        verified_tags := array_append(verified_tags, 'World Origin');
    end if;
    if greatest(new.editor_seconds, new.code_seconds, new.art_seconds, new.audio_seconds, new.research_seconds) >= 36000000 then
        verified_tags := array_append(verified_tags, 'SINGULARITY');
    end if;

    new.unlocked_tags := to_jsonb(verified_tags);
    if new.equipped_tag is not null and not (new.equipped_tag = any(verified_tags)) then
        new.equipped_tag := null;
    end if;

    new.updated_at := now();
    return new;
end;
$$;

drop trigger if exists trg_tickrate_anticheat on public.user_stats;
create trigger trg_tickrate_anticheat
    before insert or update on public.user_stats
    for each row
    execute function public.enforce_tickrate_anticheat();

grant usage on schema public to anon;
revoke all on table public.user_stats from anon;
grant select, insert, update on table public.user_stats to anon;

alter table public.user_stats enable row level security;

drop policy if exists "Allow anon read user_stats" on public.user_stats;
create policy "Allow anon read user_stats"
    on public.user_stats for select
    to anon
    using (true);

drop policy if exists "Allow anon insert user_stats" on public.user_stats;
create policy "Allow anon insert user_stats"
    on public.user_stats for insert
    to anon
    with check (true);

drop policy if exists "Allow anon update user_stats" on public.user_stats;
create policy "Allow anon update user_stats"
    on public.user_stats for update
    to anon
    using (true)
    with check (true);
