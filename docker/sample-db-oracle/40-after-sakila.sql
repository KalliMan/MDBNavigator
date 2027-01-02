-- What jOOQ's port of Sakila leaves open, right after its data was loaded. Runs as SAKILA (load-sample.sh).

-- In MySQL's Sakila a trigger on film fills this table. This port has the table, but neither the trigger nor the rows.
insert into film_text (film_id, title, description)
select film_id, title, description from film;

commit;

declare
    next_id number;
begin
    for t in (select trigger_name from user_triggers) loop
        execute immediate 'alter trigger ' || t.trigger_name || ' enable';
    end loop;

    -- A new row gets its number from a sequence, ACTOR_SEQUENCE for ACTOR. They still begin at 1, which is taken.
    for s in (select sequence_name, replace(sequence_name, '_SEQUENCE') as table_name from user_sequences) loop
        execute immediate 'select max(' || s.table_name || '_id) + 1 from ' || s.table_name into next_id;
        execute immediate 'alter sequence ' || s.sequence_name || ' restart start with ' || next_id;
    end loop;

    dbms_stats.gather_schema_stats(user);
end;
/
