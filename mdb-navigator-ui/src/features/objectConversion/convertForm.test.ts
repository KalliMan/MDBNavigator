import { describe, expect, it } from 'vitest';
import type { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer';
import { DATABASE_FEATURES, type DatabaseFeature } from '../../models/connect/databaseFeature';
import type { ConversionCheckResult, ConvertSource } from '../../models/objectConversion/objectConversion';
import { ServerType } from '../../types/serverTypeOptions';
import {
  conversionRequest, convertTargetsFor, incompleteReason, isReplacing, readiness, requestKey, type CheckState, type ConvertForm,
} from './convertForm';

const source: ConvertSource = { connectionId: 'pg', databaseName: 'pagila', schema: 'public', name: 'film_in_stock', kind: 'Function' };

const form = (overrides: Partial<ConvertForm> = {}): ConvertForm =>
  ({ connectionId: 'ms', databaseName: 'shop', schema: 'dbo', name: 'film_in_stock', replaceKey: null, ...overrides });

const connection = (id: string, serverType: ServerType, features: DatabaseFeature[] = [...DATABASE_FEATURES]) =>
  ({ name: id, color: '#000', connectedResult: { connectionId: id, serverType, features } }) as unknown as DatabaseServerConnection;

const CONNECTIONS = [
  connection('pg', ServerType.PostgreSQL), connection('pg2', ServerType.PostgreSQL), connection('ms', ServerType.MSSQLServer),
  connection('my', ServerType.MySQL), connection('my2', ServerType.MySQL), connection('lite', ServerType.SQLite),
  connection('mongo', ServerType.MongoDB), connection('noScripts', ServerType.MySQL, ['RunQueries']),
  connection('noRun', ServerType.MySQL, ['Scripts']), { name: 'off', color: '#000' } as unknown as DatabaseServerConnection,
];

const ids = (list: DatabaseServerConnection[]) => list.map(c => c.connectedResult?.connectionId);

describe('convertTargetsFor', () => {
  it('offers a routine the other types that have routines', () => {
    expect(ids(convertTargetsFor(CONNECTIONS, 'pg', 'Function'))).toEqual(['ms', 'my', 'my2']);
    expect(ids(convertTargetsFor(CONNECTIONS, 'ms', 'Procedure'))).toEqual(['pg', 'pg2', 'my', 'my2']);
  });

  it('offers a view every other type', () => {
    expect(ids(convertTargetsFor(CONNECTIONS, 'pg', 'View'))).toEqual(['ms', 'my', 'my2', 'lite', 'mongo']);
    expect(ids(convertTargetsFor(CONNECTIONS, 'mongo', 'View'))).toEqual(['pg', 'pg2', 'ms', 'my', 'my2', 'lite']);
  });

  it('offers MySQL another connection of its own type, for MariaDB', () => {
    expect(ids(convertTargetsFor(CONNECTIONS, 'my', 'Procedure'))).toEqual(['pg', 'pg2', 'ms', 'my2']);
  });

  it('offers Oracle for a view and a routine, and the others for one of its own', () => {
    const withOracle = [...CONNECTIONS, connection('ora', ServerType.Oracle), connection('ora2', ServerType.Oracle)];
    expect(ids(convertTargetsFor(withOracle, 'pg', 'View'))).toEqual(['ms', 'my', 'my2', 'lite', 'mongo', 'ora', 'ora2']);
    expect(ids(convertTargetsFor(withOracle, 'pg', 'Function'))).toEqual(['ms', 'my', 'my2', 'ora', 'ora2']);
    expect(ids(convertTargetsFor(withOracle, 'ora', 'View'))).toEqual(['pg', 'pg2', 'ms', 'my', 'my2', 'lite', 'mongo']);
    expect(ids(convertTargetsFor(withOracle, 'ora', 'Procedure'))).toEqual(['pg', 'pg2', 'ms', 'my', 'my2']);
  });

  it('offers nothing for an unknown connection', () => {
    expect(convertTargetsFor(CONNECTIONS, 'gone', 'View')).toEqual([]);
  });
});

describe('conversionRequest', () => {
  it('names both ends and trims the typed name', () => {
    expect(conversionRequest(source, form({ name: '  stock ' }))).toEqual({
      sourceConnectionId: 'pg', sourceDatabase: 'pagila', sourceSchema: 'public', sourceName: 'film_in_stock', kind: 'Function',
      targetConnectionId: 'ms', targetDatabase: 'shop', targetSchema: 'dbo', targetName: 'stock',
    });
  });
});

describe('incompleteReason', () => {
  const of = (overrides: Partial<ConvertForm>) => incompleteReason(conversionRequest(source, form(overrides)));

  it('says what is missing', () => {
    expect(of({ databaseName: '' })).toBe('Pick a database.');
    expect(of({ schema: '' })).toBe('Pick a schema.');
    expect(of({ name: '  ' })).toBe('Enter a name.');
    expect(of({})).toBeNull();
  });
});

describe('readiness', () => {
  const request = conversionRequest(source, form());
  const key = requestKey(request);
  const free: ConversionCheckResult = { problem: null, existingKind: null, whyNotReplace: null, mayBeCutOff: false };
  const taken: ConversionCheckResult = { ...free, existingKind: 'procedure' };
  const check = (result: ConversionCheckResult): CheckState => ({ key, result, error: null });

  it('waits for the answer of the latest form', () => {
    expect(readiness(request, null, null)).toMatchObject({ ready: false, reason: null, result: null });
    expect(readiness(request, { ...check(free), key: 'older' }, null)).toMatchObject({ ready: false, result: null });
    expect(readiness(request, check(free), null)).toMatchObject({ ready: true, reason: null, replace: false });
  });

  it('stays disabled after a failed check', () => {
    expect(readiness(request, { key, result: null, error: 'x' }, null).ready).toBe(false);
  });

  it('is disabled by a problem, not by a long definition', () => {
    expect(readiness(request, check({ ...free, problem: 'FerretDB has no views.' }), null).ready).toBe(false);
    expect(readiness(request, check({ ...free, mayBeCutOff: true }), null).ready).toBe(true);
  });

  it('wants a choice for a taken name', () => {
    expect(readiness(request, check(taken), null)).toMatchObject(
      { ready: false, reason: 'The name is taken. Use another name, or replace the existing one.' });
    expect(readiness(request, check(taken), key)).toMatchObject({ ready: true, replace: true });
    // Chosen for another name or target.
    expect(readiness(request, check(taken), 'older')).toMatchObject({ ready: false, replace: false });
  });

  it("doesn't replace what can't be replaced, or a free name", () => {
    expect(isReplacing(key, key, { ...taken, whyNotReplace: 'It is a table.' })).toBe(false);
    expect(isReplacing(key, key, free)).toBe(false);
  });
});
