import { describe, expect, it } from 'vitest'
import { ServerType } from '../../types/serverTypeOptions'
import { ConnectForm, sameTarget, serverTypeChanges } from './savedConnectionForm'

function form(changes: Partial<ConnectForm>): ConnectForm {
  return {
    name: '',
    serverType: ServerType.PostgreSQL,
    serverName: 'localhost',
    port: 5432,
    databaseName: '',
    userName: 'sa',
    password: '',
    color: null,
    rememberPassword: false,
    ...changes,
  }
}

describe('serverTypeChanges', () => {
  it('moves the port to 1433 when it still holds 5432', () => {
    expect(serverTypeChanges(form({ port: 5432 }), ServerType.MSSQLServer)).toEqual({ serverType: ServerType.MSSQLServer, port: 1433 })
  })

  it('fills an empty port with the new default', () => {
    expect(serverTypeChanges(form({ port: 0 }), ServerType.MSSQLServer)).toEqual({ serverType: ServerType.MSSQLServer, port: 1433 })
  })

  it('moves an untouched 1433 back to 5432', () => {
    const changes = serverTypeChanges(form({ serverType: ServerType.MSSQLServer, port: 1433 }), ServerType.PostgreSQL)

    expect(changes).toEqual({ serverType: ServerType.PostgreSQL, port: 5432 })
  })

  it('keeps a port the user typed', () => {
    expect(serverTypeChanges(form({ port: 14335 }), ServerType.MSSQLServer)).toEqual({ serverType: ServerType.MSSQLServer })
  })
})

describe('sameTarget', () => {
  it("compares a target without a port with its server type's default port", () => {
    const target = { serverType: ServerType.MSSQLServer, serverName: 'localhost', userName: 'sa' }

    expect(sameTarget(form({ serverType: ServerType.MSSQLServer, port: 1433 }), target)).toBe(true)
    expect(sameTarget(form({ serverType: ServerType.MSSQLServer, port: 5432 }), target)).toBe(false)
  })
})
