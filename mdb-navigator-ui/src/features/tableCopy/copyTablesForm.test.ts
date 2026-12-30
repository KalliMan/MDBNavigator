import { describe, expect, it } from 'vitest';
import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import {
  batchRequest, blockedNames, cannotStartReason, clashingNames, effectiveSelection, filterTables, firstSourceSchema, missingNames, offeredTables,
  sourceSchemas, tablesOf, takenNames, type CopyTablesForm,
} from './copyTablesForm';

const table = (databaseSchema: string, name: string, isPartition = false) => ({ databaseSchema, name, isPartition });
const relation = (schema: string, name: string, kind: CompletionRelation['kind'] = 'table'): CompletionRelation => ({ schema, name, kind, columns: [] });

const source = { connectionId: 'c1', databaseName: 'shop' };
const form: CopyTablesForm = { sourceSchema: 'public', connectionId: 'c2', databaseName: 'copy', schema: 'dbo', selected: new Set(['film']), mode: 'Create' };

describe('the source', () => {
  const tables = [table('sales', 'orders'), table('public', 'film'), table('public', 'Actor'), table('public', 'category')];

  it('leaves out partitions, and a schema that has nothing else', () => {
    const offered = offeredTables([table('public', 'payment'), table('public', 'payment_2022', true), table('parts', 'payment_2023', true)]);
    expect(offered).toEqual([table('public', 'payment')]);
    expect(sourceSchemas(offered)).toEqual(['public']);
  });

  it('offers the schemas that have tables, sorted', () => {
    expect(sourceSchemas(tables)).toEqual(['public', 'sales']);
    expect(sourceSchemas([])).toEqual([]);
  });

  it('lists the tables of one schema by name', () => {
    expect(tablesOf(tables, 'public')).toEqual(['Actor', 'category', 'film']);
    expect(tablesOf(tables, 'other')).toEqual([]);
  });

  it('starts with the first schema of the search path that has tables', () => {
    expect(firstSourceSchema(['archive', 'public', 'sales'], ['alex', 'sales', 'public'])).toBe('sales');
    expect(firstSourceSchema(['archive', 'sales'], ['public'])).toBe('archive');
    expect(firstSourceSchema(['archive', 'sales'], [])).toBe('archive');
    expect(firstSourceSchema([], ['public'])).toBe('');
  });
});

describe('takenNames', () => {
  const relations = [relation('dbo', 'Film'), relation('dbo', 'actor_info', 'view'), relation('old', 'actor')];

  it('has the names of tables and views of the target schema only', () => {
    expect([...takenNames(['Film', 'actor', 'actor_info'], relations, 'dbo', false)]).toEqual(['Film', 'actor_info']);
  });

  it('goes by case only where the target does', () => {
    expect([...takenNames(['film'], relations, 'dbo', false)]).toEqual([]);
    expect([...takenNames(['film'], relations, 'dbo', true)]).toEqual(['film']);
  });
});

describe('missingNames', () => {
  const relations = [relation('dbo', 'Film'), relation('dbo', 'actor_info', 'view'), relation('old', 'actor')];

  it('has the names that the target schema has no table of: a view is none', () => {
    expect([...missingNames(['Film', 'actor', 'actor_info'], relations, 'dbo', false)]).toEqual(['actor', 'actor_info']);
  });

  it('goes by case only where the target does', () => {
    expect([...missingNames(['film'], relations, 'dbo', false)]).toEqual(['film']);
    expect([...missingNames(['film'], relations, 'dbo', true)]).toEqual([]);
  });

  it('is what blocks in the modes into existing tables, and the taken names for new ones', () => {
    expect([...blockedNames('Create', ['Film', 'actor'], relations, 'dbo', false)]).toEqual(['Film']);
    expect([...blockedNames('Append', ['Film', 'actor'], relations, 'dbo', false)]).toEqual(['actor']);
    expect([...blockedNames('Replace', ['Film', 'actor'], relations, 'dbo', false)]).toEqual(['actor']);
  });
});

describe('the selection', () => {
  it('keeps the order of the list and leaves out what is taken or gone', () => {
    expect(effectiveSelection(['actor', 'city', 'film'], new Set(['film', 'actor', 'city', 'gone']), new Set(['city']))).toEqual(['actor', 'film']);
  });

  it('finds two names that would be one', () => {
    expect(clashingNames(['Film', 'actor', 'film'], true)).toEqual(['Film', 'film']);
    expect(clashingNames(['Film', 'actor', 'film'], false)).toBeNull();
    expect(clashingNames(['film', 'actor'], true)).toBeNull();
  });

  it('filters by a part of the name, ignoring case', () => {
    expect(filterTables(['Film', 'film_actor', 'city'], 'FILM')).toEqual(['Film', 'film_actor']);
    expect(filterTables(['Film', 'city'], ' ')).toEqual(['Film', 'city']);
    expect(filterTables(['Film', 'city'], 'x')).toEqual([]);
  });
});

describe('cannotStartReason', () => {
  const reason = (changes: Partial<CopyTablesForm>, tables = ['film'], ignoreCase = false, showSchema = true) =>
    cannotStartReason({ ...form, ...changes }, source, tables, ignoreCase, showSchema);
  const same = { connectionId: 'c1', databaseName: 'shop', schema: 'public' };

  it('is null when the copy can start', () => {
    expect(reason({})).toBeNull();
    expect(reason({ ...same, schema: 'other' })).toBeNull();
    expect(reason({ ...same, databaseName: 'copy' })).toBeNull();
    expect(reason({ ...same, connectionId: 'c2' })).toBeNull();
  });

  it('asks for a place first', () => {
    expect(reason({ connectionId: '' }, [])).toBe('Pick a database.');
    expect(reason({ databaseName: '' }, [])).toBe('Pick a database.');
    expect(reason({ schema: '' }, [])).toBe('Pick a schema.');
  });

  it('refuses the schema the tables are in', () => {
    expect(reason(same, [])).toBe('The tables keep their names, so they need another database or schema.');
    expect(reason(same, [], false, false)).toBe('The tables keep their names, so they need another database.');
  });

  it('refuses to copy tables into themselves', () => {
    for (const mode of ['Append', 'Replace'] as const) {
      expect(reason({ ...same, mode }, [])).toBe("The tables can't be copied into themselves. Pick another database or schema.");
      expect(reason({ ...same, mode }, [], false, false)).toBe("The tables can't be copied into themselves. Pick another database.");
    }
  });

  it('asks for tables, and not for too many', () => {
    expect(reason({}, [])).toBe('Pick at least one table.');
    const many = Array.from({ length: 201 }, (_, i) => `t${i}`);
    expect(reason({}, many)).toBe('At most 200 tables can be copied at once.');
    expect(reason({}, many.slice(1))).toBeNull();
  });

  it('refuses two tables that would be one', () => {
    expect(reason({}, ['Film', 'film'], true)).toBe('Film and film would be one table there. Leave one of them out.');
    expect(reason({}, ['Film', 'film'])).toBeNull();
  });
});

it('batchRequest names both places and the tables', () => {
  expect(batchRequest(source, { ...form, mode: 'Replace' }, ['film', 'actor'])).toEqual({
    sourceConnectionId: 'c1', sourceDatabase: 'shop', sourceSchema: 'public',
    targetConnectionId: 'c2', targetDatabase: 'copy', targetSchema: 'dbo', tables: ['film', 'actor'], mode: 'Replace',
  });
});
