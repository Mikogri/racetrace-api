-- One bounded, read-only category field. No duplicated names per run, no rider profiles,
-- no calculated ratings. Parallel split and award aggregates avoid a cross product.
create function public.get_season_insights_inputs(p_session_ids bigint[])
returns jsonb
language sql stable security invoker set search_path = ''
as $$
with field as materialized (
  select r.id,r.session_id,r.rider_id,r.position,r.race_time_ms,r.status,r.is_classified
  from public.results r
  where cardinality(p_session_ids) between 1 and 150
    and r.session_id = any(p_session_ids)
),
splits as (
  select t.result_id,jsonb_agg(jsonb_build_array(t.split_index,t.race_time) order by t.split_index,t.id) vals
  from public.time_splits t join field f on f.id=t.result_id
  where t.split_index>0 and t.race_time>0 group by t.result_id
),
awards as (
  select a.result_id,jsonb_agg(jsonb_build_array(a.points_system_id,a.points_awarded) order by a.id) vals
  from public.result_points a join field f on f.id=a.result_id group by a.result_id
)
select jsonb_build_object(
 'v',1,
 'd',coalesce((select jsonb_agg(jsonb_build_array(d.id,d.first_name,d.last_name,d.nation) order by d.id)
               from public.riders d where d.id in (select rider_id from field)), '[]'::jsonb),
 'r',coalesce((select jsonb_agg(jsonb_build_array(f.id,f.session_id,f.rider_id,f.position,f.race_time_ms,f.status,f.is_classified,s.vals,a.vals) order by f.id)
               from field f left join splits s on s.result_id=f.id left join awards a on a.result_id=f.id), '[]'::jsonb)
)
where cardinality(p_session_ids) between 1 and 150;
$$;
revoke all on function public.get_season_insights_inputs(bigint[]) from public;
grant execute on function public.get_season_insights_inputs(bigint[]) to anon,authenticated,service_role;
