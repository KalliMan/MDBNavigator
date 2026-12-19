import { describe, expect, it } from 'vitest';
import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import type { TableRef } from '../../models/tableCopy/tableCopy';
import type { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer';
import { DATABASE_FEATURES, type DatabaseFeature } from '../../models/connect/databaseFeature';
import { ServerType } from '../../types/serverTypeOptions';
import { cannotStartReason, copyTargetConnections, defaultCopyName, defaultSchema, tablesIn, targetSchemas, targetTableName, type CopyForm } from './tableCopyForm';

const source: TableRef = { connectionId: 'c1', databaseName: 'pagila', schema: 'public', table: 'film' };

const form = (overrides: Partial<CopyForm> = {}): CopyForm => ({
  connectionId: 'c1', databaseName: 'pagila', schema: 'public', mode: 'Create',
  newTable: 'film_copy', existingTable: 'actor', ...overrides,
});

const relation = (schema: string, name: string, kind: 'table' | 'view' = 'table'): CompletionRelation =>
  ({ schema, name, kind, columns: [] });

describe('targetSchemas', () => {
  it('drops the system schemas', () => {
    expect(targetSchemas(['public', 'pg_catalog', 'information_schema', 'pg_toast', 'pg_toast_temp_1', 'pg_temp_3', 'sales']))
      .toEqual(['public', 'sales']);
  });
});

describe('defaultSchema', () => {
  it('prefers the source schema when the target has it', () => {
    expect(defaultSchema(['public', 'sales'], ['public'], 'sales')).toBe('sales');
  });

  it('then the first search path schema the target has', () => {
    expect(defaultSchema(['other', 'public'], ['"$user"', 'public'], 'sales')).toBe('public');
  });

  it('then the first schema', () => {
    expect(defaultSchema(['other', 'more'], ['public'], 'sales')).toBe('other');
    expect(defaultSchema([], ['public'], 'sales')).toBe('');
  });
});

describe('tablesIn', () => {
  it('keeps the tables of one schema, sorted by name', () => {
    const relations = [
      relation('public', 'film'), relation('public', 'actor'), relation('public', 'film_list', 'view'), relation('sales', 'order'),
    ];
    expect(tablesIn(relations, 'public')).toEqual(['actor', 'film']);
    expect(tablesIn(relations, 'sales')).toEqual(['order']);
    expect(tablesIn(relations, 'none')).toEqual([]);
  });
});

describe('defaultCopyName', () => {
  it('adds _copy', () => {
    expect(defaultCopyName('film')).toBe('film_copy');
  });

  it('cuts at 63 characters', () => {
    const name = defaultCopyName('x'.repeat(70));
    expect(name).toHaveLength(63);
    expect(name).toBe('x'.repeat(63));
  });

  it("cuts at the server type's own limit", () => {
    expect(defaultCopyName('x'.repeat(128), 128)).toBe('x'.repeat(128));
    expect(defaultCopyName('x'.repeat(70), 128)).toBe(`${'x'.repeat(70)}_copy`);
  });
});

describe('targetTableName', () => {
  it('trims a typed name, never a picked one', () => {
    expect(targetTableName(form({ newTable: ' film ' }))).toBe('film');
    expect(targetTableName(form({ mode: 'Append', existingTable: ' film' }))).toBe(' film');
  });
});

describe('cannotStartReason', () => {
  it('is null for a copy that can start', () => {
    expect(cannotStartReason(form(), source, ['film', 'actor'])).toBeNull();
    expect(cannotStartReason(form({ mode: 'Append', existingTable: 'actor' }), source, ['film', 'actor'])).toBeNull();
  });

  it('asks for a database and a schema', () => {
    expect(cannotStartReason(form({ databaseName: '' }), source, null)).toBe('Pick a database.');
    expect(cannotStartReason(form({ connectionId: '' }), source, null)).toBe('Pick a database.');
    expect(cannotStartReason(form({ schema: '' }), source, null)).toBe('Pick a schema.');
  });

  it('asks for a name when creating', () => {
    expect(cannotStartReason(form({ newTable: '' }), source, [])).toBe('Enter a table name.');
    expect(cannotStartReason(form({ newTable: '   ' }), source, [])).toBe('Enter a table name.');
  });

  it('refuses a name over the limit', () => {
    expect(cannotStartReason(form({ newTable: 'x'.repeat(64) }), source, []))
      .toBe('The table name can be at most 63 characters.');
    expect(cannotStartReason(form({ newTable: 'x'.repeat(63) }), source, [])).toBeNull();
    expect(cannotStartReason(form({ newTable: 'x'.repeat(129) }), source, [], 128))
      .toBe('The table name can be at most 128 characters.');
    expect(cannotStartReason(form({ newTable: 'x'.repeat(128) }), source, [], 128)).toBeNull();
  });

  it('asks for a table when appending', () => {
    expect(cannotStartReason(form({ mode: 'Append', existingTable: '' }), source, [])).toBe('Pick a table.');
  });

  it('refuses a copy into itself, in both modes', () => {
    expect(cannotStartReason(form({ newTable: 'film' }), source, ['film'])).toBe("A table can't be copied into itself.");
    expect(cannotStartReason(form({ mode: 'Append', existingTable: 'film' }), source, ['film']))
      .toBe("A table can't be copied into itself.");
  });

  it('allows the same table name in another database', () => {
    expect(cannotStartReason(form({ databaseName: 'archive', newTable: 'film' }), source, [])).toBeNull();
  });

  it('refuses a new name that exists, but not when appending', () => {
    expect(cannotStartReason(form({ newTable: 'actor' }), source, ['film', 'actor']))
      .toBe('That table already exists here. Choose another name, or add the rows to it.');
    expect(cannotStartReason(form({ mode: 'Append', existingTable: 'actor' }), source, ['film', 'actor'])).toBeNull();
  });

  it('lets the server decide while the tables are not known', () => {
    expect(cannotStartReason(form({ newTable: 'actor' }), source, null)).toBeNull();
  });
});

function connection(id: string, serverType: ServerType, features: DatabaseFeature[] | null): DatabaseServerConnection {
  return {
    isConnectedToDB: true, isConnecting: false, color: '#000000', name: id, connectionSettings: null,
    expired: false, autoReconnecting: false, demo: false, error: null,
    connectedResult: features && {
      connectionId: id, connectionName: id, serverType, serverName: 'localhost', port: 5432, userName: 'user',
      databaseName: 'db', encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: null, features,
    },
  };
}

describe('copyTargetConnections', () => {
  const all = [...DATABASE_FEATURES];
  const c1 = connection('c1', ServerType.PostgreSQL, all);
  const c2 = connection('c2', ServerType.PostgreSQL, all);
  const c3 = connection('c3', ServerType.PostgreSQL, all.filter(f => f !== 'CopyTable'));
  const c4 = connection('c4', ServerType.MSSQLServer, all);
  const c5 = connection('c5', ServerType.PostgreSQL, null);

  it("keeps the connected servers of the source's type that can copy tables, the source's own included", () => {
    expect(copyTargetConnections([c1, c2, c3, c4, c5], 'c1')).toEqual([c1, c2]);
  });

  it('gives nothing for an unknown source', () => {
    expect(copyTargetConnections([c1, c2], 'other')).toEqual([]);
  });
});
