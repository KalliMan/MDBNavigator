import { describe, expect, it } from 'vitest'
import { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer'
import { ConnectedResult } from '../../models/connect/connectedResult'
import { DatabaseFeature } from '../../models/connect/databaseFeature'
import { ServerType } from '../../types/serverTypeOptions'
import { dialectOf, featuresOf, notAvailableText, offersFeature, serverTypeOf } from './connectionFeatures'

function connection(id: string, serverType: ServerType, features: DatabaseFeature[] | null): DatabaseServerConnection {
  return {
    isConnectedToDB: true,
    isConnecting: false,
    color: '#000000',
    name: id,
    connectionSettings: null,
    expired: false,
    autoReconnecting: false,
    demo: false,
    connectedResult: features && {
      connectionId: id,
      connectionName: id,
      serverType,
      serverName: 'localhost',
      port: 5432,
      userName: 'user',
      databaseName: 'db',
      encryption: 'prefer',
      trustServerCertificate: true,
      hostNameInCertificate: null,
      features,
    },
    error: null,
  }
}

describe('featuresOf', () => {
  it("gives the connection's features", () => {
    const connections = [connection('c1', ServerType.PostgreSQL, ['RunQueries', 'Plan'])]

    expect(featuresOf(connections, 'c1')).toEqual(new Set(['RunQueries', 'Plan']))
  })

  it('gives null for an unknown id', () => {
    expect(featuresOf([connection('c1', ServerType.PostgreSQL, ['Plan'])], 'other')).toBeNull()
  })

  it('gives null for a connection entry without a connect result', () => {
    expect(featuresOf([connection('c1', ServerType.PostgreSQL, null)], 'c1')).toBeNull()
  })

  it('gives an empty set for a result without features (an API older than the UI)', () => {
    const old = connection('c1', ServerType.PostgreSQL, [])
    old.connectedResult = { ...old.connectedResult, features: undefined } as unknown as ConnectedResult

    expect(featuresOf([old], 'c1')).toEqual(new Set())
  })
})

describe('offersFeature', () => {
  it('a disconnected connection hides nothing', () => {
    expect(offersFeature(null, 'RunQueries')).toBe(true)
    expect(offersFeature(null, 'CancelQuery')).toBe(true)
  })

  it('offers what the set has and hides the rest', () => {
    const features = new Set<DatabaseFeature>(['RunQueries'])

    expect(offersFeature(features, 'RunQueries')).toBe(true)
    expect(offersFeature(features, 'Plan')).toBe(false)
  })

  it('offers nothing with an empty set', () => {
    expect(offersFeature(new Set(), 'RunQueries')).toBe(false)
  })
})

describe('serverTypeOf', () => {
  it("gives the connection's server type", () => {
    expect(serverTypeOf([connection('c1', ServerType.PostgreSQL, [])], 'c1')).toBe(ServerType.PostgreSQL)
  })

  it('gives null for an unknown id', () => {
    expect(serverTypeOf([], 'c1')).toBeNull()
  })
})

describe('dialectOf', () => {
  it("gives the connection's dialect, and PostgreSQL's for an unknown id", () => {
    expect(dialectOf([connection('c1', ServerType.PostgreSQL, [])], 'c1').defaultPort).toBe(5432)
    expect(dialectOf([], 'c1').defaultPort).toBe(5432)
  })
})

describe('notAvailableText', () => {
  it("names the server type, in the API's words", () => {
    expect(notAvailableText(ServerType.MSSQLServer)).toBe('Not available for MS SQL Server.')
  })

  it('has a text for no server type', () => {
    expect(notAvailableText(null)).toBe('Not available for this server.')
  })
})
