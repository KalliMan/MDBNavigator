import { describe, expect, it } from 'vitest'
import { ServerType } from '../types/serverTypeOptions'
import { connectionAddress } from './connectionColor'

describe('connectionAddress', () => {
  it('is the server type for SQLite, which has no user and no host', () => {
    expect(connectionAddress({ serverType: ServerType.SQLite, serverName: '', port: 0, userName: '' })).toBe('SQLite')
  })

  it('is user@host:port for a server', () => {
    expect(connectionAddress({ serverType: ServerType.PostgreSQL, serverName: 'h', port: 5432, userName: 'u' })).toBe('u@h:5432')
  })

  it('is host:port without a sign-in', () => {
    expect(connectionAddress({ serverType: ServerType.MongoDB, serverName: 'h', port: 27017, userName: '' })).toBe('h:27017')
  })
})
