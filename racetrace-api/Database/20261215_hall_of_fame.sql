-- Hall of Fame membership. The database only records that a rider is inducted and when;
-- biographies, photos and featured runs live in the web app content.
alter table public.riders
  add column if not exists hall_of_fame_inducted_on date;

create index if not exists riders_hall_of_fame_inducted_on_idx
  on public.riders (hall_of_fame_inducted_on)
  where hall_of_fame_inducted_on is not null;

-- First inductees that have a rider row, matched by UCI id (Greg Minnaar, Sam Hill,
-- Gee Atherton, Rachel Atherton). Nicolas Vouilloz, Fabien Barel, Stevie Smith and
-- Anne-Caroline Chausson have no rider row and exist only in the web app content.
update public.riders
set hall_of_fame_inducted_on = date '2026-12-15'
where uci_id::text in ('10002818640', '10014070337', '10003434386', '10003434487')
  and hall_of_fame_inducted_on is null;

notify pgrst, 'reload schema';
