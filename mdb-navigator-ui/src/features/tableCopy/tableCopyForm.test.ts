import { describe, expect, it } from 'vitest';
import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import type { TableRef } from '../../models/tableCopy/tableCopy';
import type { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer';
import { DATABASE_FEATURES, type DatabaseFeature } from '../../models/connect/databaseFeature';
import { ServerType } from '../../types/serverTypeOptions';
import {
  cannotStartReason, copyRequest, copyTargetConnections, copyTargetsFor, defaultCopyName, defaultSchema, isAcrossTypes, nameForServer,
  serverChoices, tablesIn, targetSchemas, targetTableName, targetTableText, type CopyForm,
} from './tableCopyForm';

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

describe('nameForServer', () => {
  it('offers the name again for the limit of the other server type', () => {
    expect(nameForServer('film_copy', 'film', 63, 128)).toBe('film_copy');
    expect(nameForServer(`${'x'.repeat(100)}_copy`, 'x'.repeat(100), 128, 63)).toBe('x'.repeat(63));
    expect(nameForServer('x'.repeat(63), 'x'.repeat(100), 63, 128)).toBe(`${'x'.repeat(100)}_copy`);
  });

  it('keeps a name that was typed', () => {
    expect(nameForServer('movies', 'film', 63, 128)).toBe('movies');
    expect(nameForServer('', 'film', 63, 128)).toBe('');
  });
});

describe('copyRequest', () => {
  it('names both tables, the target by the mode', () => {
    expect(copyRequest(source, form({ connectionId: 'c4', databaseName: 'shop', schema: 'dbo', newTable: ' movies ' }))).toEqual({
      sourceConnectionId: 'c1', sourceDatabase: 'pagila', sourceSchema: 'public', sourceTable: 'film',
      targetConnectionId: 'c4', targetDatabase: 'shop', targetSchema: 'dbo', targetTable: 'movies', mode: 'Create',
    });
    expect(copyRequest(source, form({ mode: 'Append' })).targetTable).toBe('actor');
  });
});

describe('targetTableName', () => {
  it('trims a typed name, never a picked one', () => {
    expect(targetTableName(form({ newTable: ' film ' }))).toBe('film');
    expect(targetTableName(form({ mode: 'Append', existingTable: ' film' }))).toBe(' film');
  });
});

describe('targetTableText', () => {
  it('names the table of the picked mode, with its schema where there is one', () => {
    expect(targetTableText(form(), true)).toBe('public.film_copy');
    expect(targetTableText(form({ mode: 'Append' }), true)).toBe('public.actor');
    expect(targetTableText(form({ schema: 'sakila' }), false)).toBe('film_copy');
  });

  it('leaves out what is not known yet', () => {
    expect(targetTableText(form({ schema: '' }), true)).toBe('film_copy');
    expect(targetTableText(form({ newTable: ' ' }), true)).toBe('public.…');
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
  const c4 = connection('c4', ServerType.MSSQLServer, all.filter(f => f !== 'CopyFromOtherTypes'));
  const c5 = connection('c5', ServerType.PostgreSQL, null);

  it("keeps the connected servers of the source's type that can copy tables, the source's own included", () => {
    expect(copyTargetConnections([c1, c2, c3, c4, c5], 'c1')).toEqual([c1, c2]);
  });

  it('gives nothing for an unknown source', () => {
    expect(copyTargetConnections([c1, c2], 'other')).toEqual([]);
  });

  it('adds servers of another type that can take the table', () => {
    const sqlServer = connection('sql', ServerType.MSSQLServer, ['CopyTable', 'CopyFromOtherTypes']);
    const readOnly = connection('ro', ServerType.MSSQLServer, ['CopyFromOtherTypes']);
    const mySql = connection('my', ServerType.MySQL, ['CopyTable']);
    const gone = connection('gone', ServerType.MSSQLServer, null);
    expect(copyTargetConnections([c1, sqlServer, readOnly, mySql, gone], 'c1')).toEqual([c1, sqlServer, readOnly]);
  });

  it("offers no other type when the source's tables can't be read for it", () => {
    const sqlServer = connection('sql', ServerType.MSSQLServer, ['CopyTable', 'CopyFromOtherTypes']);
    expect(copyTargetConnections([c1, c2, sqlServer], 'sql')).toEqual([sqlServer]);
  });

  it('gives a demo guest only the servers of another type', () => {
    const sqlServer = connection('sql', ServerType.MSSQLServer, ['CopyTable', 'CopyFromOtherTypes']);
    const mySql = connection('my', ServerType.MySQL, ['CopyTable', 'CopyFromOtherTypes']);
    expect(copyTargetConnections([c1, c2, sqlServer, mySql], 'c1', true)).toEqual([sqlServer, mySql]);
    // One type only: nothing to review.
    expect(copyTargetConnections([c1, c2], 'c1', true)).toEqual([]);
  });

  it('gives SQLite files that may only be read the servers of another type, and never takes them as a target', () => {
    const readOnly = connection('lite', ServerType.SQLite, ['CopyToOtherTypes']);
    const writable = connection('lite', ServerType.SQLite, ['CopyTable', 'CopyToOtherTypes', 'CopyFromOtherTypes']);
    expect(copyTargetConnections([readOnly, c1, c4], 'lite')).toEqual([c1]);
    expect(copyTargetConnections([readOnly, c1], 'c1')).toEqual([c1]);
    expect(copyTargetConnections([writable, c1], 'lite')).toEqual([writable, c1]);
    expect(copyTargetConnections([writable, c1], 'c1')).toEqual([writable, c1]);
  });

  it('does not take CopyFromOtherTypes for the right to copy within one type', () => {
    const other = connection('c6', ServerType.PostgreSQL, ['CopyFromOtherTypes']);
    expect(copyTargetConnections([c1, other], 'c1')).toEqual([c1]);
  });
});

describe('copyTargetsFor', () => {
  const all = [...DATABASE_FEATURES];
  const c1 = connection('c1', ServerType.PostgreSQL, all);
  const c2 = connection('c2', ServerType.PostgreSQL, all);
  const sql = connection('sql', ServerType.MSSQLServer, all);

  it("splits the targets into the source's own connection and the others", () => {
    expect(copyTargetsFor('SameServer', [c1, c2, sql], 'c1')).toEqual([c1]);
    expect(copyTargetsFor('OtherServer', [c1, c2, sql], 'c1')).toEqual([c2, sql]);
  });

  it('has no other server when only the source is connected', () => {
    expect(copyTargetsFor('OtherServer', [c1], 'c1')).toEqual([]);
  });

  it('gives a demo guest nothing on the same server, and only other types elsewhere', () => {
    expect(copyTargetsFor('SameServer', [c1, c2, sql], 'c1', true)).toEqual([]);
    expect(copyTargetsFor('OtherServer', [c1, c2, sql], 'c1', true)).toEqual([sql]);
  });

  it('gives SQLite files that may only be read no target of their own', () => {
    const readOnly = connection('lite', ServerType.SQLite, ['CopyToOtherTypes']);
    expect(copyTargetsFor('SameServer', [readOnly, c1], 'lite')).toEqual([]);
    expect(copyTargetsFor('OtherServer', [readOnly, c1], 'lite')).toEqual([c1]);
  });
});

describe('isAcrossTypes', () => {
  const pg = connection('pg', ServerType.PostgreSQL, []);
  const pg2 = connection('pg2', ServerType.PostgreSQL, []);
  const sql = connection('sql', ServerType.MSSQLServer, []);

  it('compares the server types', () => {
    expect(isAcrossTypes([pg, pg2, sql], 'pg', 'pg')).toBe(false);
    expect(isAcrossTypes([pg, pg2, sql], 'pg', 'pg2')).toBe(false);
    expect(isAcrossTypes([pg, pg2, sql], 'pg', 'sql')).toBe(true);
  });

  it('is false for an unknown connection', () => {
    expect(isAcrossTypes([pg], 'pg', 'gone')).toBe(false);
    expect(isAcrossTypes([pg], 'gone', 'pg')).toBe(false);
  });
});

describe('serverChoices', () => {
  const pg = connection('pg', ServerType.PostgreSQL, []);
  const pg2 = connection('pg2', ServerType.PostgreSQL, []);
  const sql = connection('sql', ServerType.MSSQLServer, []);
  const mySql = connection('my', ServerType.MySQL, []);

  it('gives the name and the address', () => {
    expect(serverChoices([pg, pg2])).toEqual([
      { value: 'pg', text: 'pg (user@localhost:5432)' }, { value: 'pg2', text: 'pg2 (user@localhost:5432)' },
    ]);
  });

  it('adds the types when there are just two', () => {
    expect(serverChoices([pg, sql]).map(c => c.text)).toEqual([
      'pg · PostgreSQL (user@localhost:5432)', 'sql · MS SQL Server (user@localhost:5432)',
    ]);
  });

  it("adds the types when the only server is of another type than the source", () => {
    expect(serverChoices([sql], ServerType.PostgreSQL).map(c => c.text)).toEqual(['sql · MS SQL Server (user@localhost:5432)']);
    expect(serverChoices([pg2], ServerType.PostgreSQL).map(c => c.text)).toEqual(['pg2 (user@localhost:5432)']);
  });

  it('adds the types when there is more than one', () => {
    expect(serverChoices([pg, sql, mySql]).map(c => c.text)).toEqual([
      'pg · PostgreSQL (user@localhost:5432)', 'sql · MS SQL Server (user@localhost:5432)', 'my · MySQL / MariaDB (user@localhost:5432)',
    ]);
  });
});
