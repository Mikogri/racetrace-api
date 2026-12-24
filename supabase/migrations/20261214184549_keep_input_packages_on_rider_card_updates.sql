-- Rider cards are editorial data. No timing, rating, or source package uses them.
-- Leave invalidation for all sporting and identity changes in place.
do $migration$
declare
    definition text;
    marker constant text := '  -- BEFORE triggers can resolve deleted parents before cascading deletes remove relationships.';
    guard constant text := $guard$
  if tg_table_name = 'riders' and tg_op = 'UPDATE' then
    if (to_jsonb(new) - array['rider_card','updated_at'])
       is not distinct from (to_jsonb(old) - array['rider_card','updated_at']) then
      return new;
    end if;
  end if;

$guard$;
begin
    select pg_get_functiondef('racetrace_private.calculation_source_changed()'::regprocedure)
      into strict definition;
    if position(guard in definition) > 0 then
        return;
    end if;
    if (length(definition) - length(replace(definition, marker, ''))) / length(marker) <> 1 then
        raise exception 'Unexpected RaceTrace calculation invalidation trigger definition';
    end if;
    execute replace(definition, marker, guard || marker);
end
$migration$;
