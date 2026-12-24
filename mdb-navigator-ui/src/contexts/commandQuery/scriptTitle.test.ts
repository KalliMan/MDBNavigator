import { describe, expect, it } from 'vitest'
import { ServerType } from '../../types/serverTypeOptions'
import type { DatabaseServerConnection } from '../databaseServerConnect/DatabaseServerConnectReducer'
import { scriptTitle } from './scriptTitle'

function connection(id: string, serverType: ServerType): DatabaseServerConnection {
  return {
    isConnectedToDB: true, isConnecting: false, color: '#000000', name: id, connectionSettings: null, expired: false, autoReconnecting: false,
    demo: false, error: null,
    connectedResult: {
      connectionId: id, connectionName: id, serverType, serverName: 'localhost', port: 1, userName: 'user', databaseName: 'db',
      encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: null, features: ['Scripts'],
    },
  }
}

describe("a script tab's title", () => {
  const connections = [connection('pg', ServerType.PostgreSQL), connection('mssql', ServerType.MSSQLServer), connection('mysql', ServerType.MySQL), connection('sqlite', ServerType.SQLite)]

  it('has the schema on PostgreSQL and SQL Server', () => {
    expect(scriptTitle(connections, 'pg', 'public', 'film')).toBe('public.film')
    expect(scriptTitle(connections, 'mssql', 'dbo', 'TableName')).toBe('dbo.TableName')
  })

  it("is only the name on MySQL, where the schema is the tab's database", () => {
    expect(scriptTitle(connections, 'mysql', 'sakila', 'film')).toBe('film')
    expect(scriptTitle(connections, 'mysql', 'sakila', 'TableName')).toBe('TableName')
  })

  it("is only the name on SQLite, where the schema is always main", () => {
    expect(scriptTitle(connections, 'sqlite', 'main', 'film')).toBe('film')
  })

  it('has the schema for a connection that is gone', () => {
    expect(scriptTitle(connections, 'other', 'public', 'film')).toBe('public.film')
  })
})
