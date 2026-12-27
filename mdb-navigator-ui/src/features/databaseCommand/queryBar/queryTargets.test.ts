import { describe, expect, it } from 'vitest'
import { DatabaseSchema } from '../../../contexts/databaseSchema/DatabaseSchemaReducer'
import { DatabaseServerConnection } from '../../../contexts/databaseServerConnect/DatabaseServerConnectReducer'
import { DATABASE_FEATURES } from '../../../models/connect/databaseFeature'
import { ServerType } from '../../../types/serverTypeOptions'
import { newQueryTarget, newTabTarget, noQueryTargetText } from './queryTargets'

function connection(id: string, name: string, color: string, defaultDatabase: string | null): DatabaseServerConnection {
  return {
    isConnectedToDB: true,
    isConnecting: false,
    color,
    name,
    connectionSettings: null,
    expired: false,
    autoReconnecting: false,
    demo: false,
    connectedResult: {
      connectionId: id,
      connectionName: name,
      serverType: ServerType.PostgreSQL,
      serverName: 'localhost',
      port: 5432,
      userName: 'user',
      databaseName: defaultDatabase,
      encryption: 'prefer',
      trustServerCertificate: true,
      hostNameInCertificate: null,
      features: [...DATABASE_FEATURES],
    },
    error: null,
  }
}

function schema(connectionId: string, databaseNames: string[] | null): DatabaseSchema {
  return {
    connectionId,
    isLoading: false,
    error: null,
    databasesDetails: databaseNames && {
      connectionId,
      dataSource: 'localhost',
      databases: databaseNames.map(name => ({
        internalId: name,
        name,
        tablesDetails: null,
        tableDefinitionDetails: null,
        storedProceduresDetails: null,
        functionsDetails: null,
        viewsDetails: null,
      })),
    },
  }
}

// A server type that is still being built (MongoDB after 2.15a): connected, but without any feature.
function withoutQueries(id: string): DatabaseServerConnection {
  const c = connection(id, 'Mongo', '#333333', null)
  return { ...c, connectedResult: { ...c.connectedResult!, serverType: ServerType.MongoDB, features: [] } }
}

const first = connection('c1', 'First', '#111111', 'main')
const second = connection('c2', 'Second', '#222222', 'other')

describe('newQueryTarget', () => {
  it('opens on the database clicked last in the tree', () => {
    expect(newQueryTarget({ connectionId: 'c2', databaseName: 'sales' }, [first, second], null)).toEqual({
      connectionId: 'c2',
      databaseName: 'sales',
      serverName: 'Second',
      color: '#222222',
    })
  })

  it('falls back to the first server when the last clicked database\'s server is gone', () => {
    expect(newQueryTarget({ connectionId: 'gone', databaseName: 'sales' }, [first, second], null)).toEqual({
      connectionId: 'c1',
      databaseName: 'main',
      serverName: 'First',
      color: '#111111',
    })
  })

  it('opens on the first server\'s default database', () => {
    expect(newQueryTarget(null, [first, second], null)?.databaseName).toBe('main')
  })

  it('opens on the first loaded database when the server has no default', () => {
    const noDefault = connection('c1', 'First', '#111111', null)
    expect(newQueryTarget(null, [noDefault], [schema('c1', ['alpha', 'beta'])])?.databaseName).toBe('alpha')
  })

  it('is null when the server has no default and its list is not loaded', () => {
    const noDefault = connection('c1', 'First', '#111111', null)
    expect(newQueryTarget(null, [noDefault], null)).toBeNull()
    expect(newQueryTarget(null, [noDefault], [schema('c1', null)])).toBeNull()
  })

  it('is null without connections', () => {
    expect(newQueryTarget(null, [], null)).toBeNull()
  })

  it('skips a server that runs no queries', () => {
    const mongo = withoutQueries('m')
    const inMongo = { connectionId: 'm', databaseName: 'sakila' }

    expect(newQueryTarget(inMongo, [mongo, first], null)).toMatchObject({ connectionId: 'c1', databaseName: 'main' })
    expect(newQueryTarget(null, [mongo], [schema('m', ['sakila'])])).toBeNull()
    expect(newTabTarget(inMongo, null, [mongo, first], null)).toMatchObject({ connectionId: 'c1' })
  })
})

describe('newTabTarget', () => {
  const last = { connectionId: 'c1', databaseName: 'main' }

  it('opens on the active tab\'s database', () => {
    expect(newTabTarget({ connectionId: 'c2', databaseName: 'sales' }, last, [first, second], null)).toMatchObject({ connectionId: 'c2', databaseName: 'sales' })
  })

  it('opens where the tree was clicked when the tab\'s server is gone, or the tab has no database', () => {
    expect(newTabTarget({ connectionId: 'gone', databaseName: 'sales' }, last, [first, second], null)).toMatchObject(last)
    expect(newTabTarget({ connectionId: 'c2', databaseName: '' }, last, [first, second], null)).toMatchObject(last)
    expect(newTabTarget(null, last, [first, second], null)).toMatchObject(last)
  })
})

describe('noQueryTargetText', () => {
  it('says why no query can be opened', () => {
    expect(noQueryTargetText([])).toBe('Connect to a server first.')
    expect(noQueryTargetText([withoutQueries('m')])).toBe("Queries aren't available for the connected server.")
    expect(noQueryTargetText([withoutQueries('m'), connection('c1', 'First', '#111111', null)])).toBe('Waiting for the list of databases…')
  })
})
