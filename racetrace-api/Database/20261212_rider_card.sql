alter table public.riders
  add column if not exists rider_card jsonb;

notify pgrst, 'reload schema';
