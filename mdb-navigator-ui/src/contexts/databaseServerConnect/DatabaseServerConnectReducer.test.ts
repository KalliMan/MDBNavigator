import { describe, expect, it } from 'vitest'
import { ConnectedResult } from '../../models/connect/connectedResult'
import { DATABASE_FEATURES } from '../../models/connect/databaseFeature'
import { ServerType } from '../../types/serverTypeOptions'
import { CONNECTION_COLORS } from '../../utils/connectionColor'
import { DatabaseConnectActions, DatabaseServerConnectActionTypes } from './DatabaseServerConnectActionTypes'
import {
  databaseConnectReducer,
  DatabaseConnectState,
  DatabaseServerConnection,
  initialDatabaseConnectState,
  restoredConnectState,
} from './DatabaseServerConnectReducer'

function connected(overrides: Partial<ConnectedResult> = {}): ConnectedResult {
  return {
    connectionId: 'c1',
    connectionName: 'c1',
    serverType: ServerType.PostgreSQL,
    serverName: 'db.example.test',
    port: 5432,
    userName: 'reader',
    encryption: 'prefer',
    trustServerCertificate: true,
    hostNameInCertificate: null,
    features: [...DATABASE_FEATURES],
    ...overrides,
  }
}

function connection(overrides: Partial<DatabaseServerConnection> = {}): DatabaseServerConnection {
  return {
    isConnectedToDB: true,
    isConnecting: false,
    color: CONNECTION_COLORS[0],
    name: 'Server',
    connectionSettings: null,
    connectedResult: connected(),
    error: null,
    expired: false,
    autoReconnecting: false,
    demo: false,
    ...overrides,
  }
}

function stateOf(overrides: Partial<DatabaseConnectState> = {}): DatabaseConnectState {
  return { ...initialDatabaseConnectState, ...overrides }
}

// Runs the reducer and checks that it did not change the state it was given.
function reduce(state: DatabaseConnectState, action: DatabaseConnectActions): DatabaseConnectState {
  const copy = structuredClone(state)
  const next = databaseConnectReducer(state, action)
  expect(state).toEqual(copy)
  return next
}

describe('Connecting', () => {
  it('sets isConnecting, clears the error and leaves the dialog open', () => {
    const state = stateOf({ connectNewDatabaseServer: true, error: 'old' })

    const next = reduce(state, { type: DatabaseServerConnectActionTypes.Connecting, payload: null })

    expect(next).toMatchObject({ isConnecting: true, error: null, connectNewDatabaseServer: true })
  })
})

describe('Demo connection', () => {
  it('is marked when opened by the demo endpoint, and not otherwise', () => {
    const demo = reduce(stateOf(), {
      type: DatabaseServerConnectActionTypes.Connected,
      payload: connected(),
      display: { name: 'Sample database', color: null },
      demo: true,
    })
    const normal = reduce(stateOf(), {
      type: DatabaseServerConnectActionTypes.Connected,
      payload: connected(),
      display: { name: null, color: null },
    })

    expect(demo.databaseServerConnections[0].demo).toBe(true)
    expect(normal.databaseServerConnections[0].demo).toBe(false)
  })

  it('stays marked after a reconnect, which clears the expiry', () => {
    const state = stateOf({ databaseServerConnections: [connection({ demo: true, expired: true, autoReconnecting: true })] })

    const next = reduce(state, { type: DatabaseServerConnectActionTypes.Reconnected, payload: connected() })

    expect(next.databaseServerConnections[0]).toMatchObject({ demo: true, expired: false, autoReconnecting: false })
  })
})

describe('Connected', () => {
  it('adds the connection and closes the dialog', () => {
    const state = stateOf({
      isConnecting: true,
      connectNewDatabaseServer: true,
      reconnectDatabaseServer: true,
      reconnectDatabaseServerId: 'c9',
      captchaRequired: true,
    })
    const result = connected()

    const next = reduce(state, {
      type: DatabaseServerConnectActionTypes.Connected,
      payload: result,
      display: { name: null, color: null },
    })

    expect(next).toMatchObject({
      isConnecting: false,
      connectNewDatabaseServer: false,
      reconnectDatabaseServer: false,
      reconnectDatabaseServerId: null,
      captchaRequired: false,
    })
    expect(next.databaseServerConnections).toHaveLength(1)
    expect(next.databaseServerConnections[0]).toMatchObject({
      isConnectedToDB: true,
      isConnecting: false,
      error: null,
      connectedResult: result,
    })
  })

  it('names the connection after the chosen name, else after the server', () => {
    const named = reduce(initialDatabaseConnectState, {
      type: DatabaseServerConnectActionTypes.Connected,
      payload: connected(),
      display: { name: 'My server', color: null },
    })
    const unnamed = reduce(initialDatabaseConnectState, {
      type: DatabaseServerConnectActionTypes.Connected,
      payload: connected(),
      display: { name: null, color: null },
    })

    expect(named.databaseServerConnections[0].name).toBe('My server')
    expect(unnamed.databaseServerConnections[0].name).toBe('db.example.test')
  })

  it('uses the chosen color', () => {
    const next = reduce(initialDatabaseConnectState, {
      type: DatabaseServerConnectActionTypes.Connected,
      payload: connected(),
      display: { name: null, color: '#123456' },
    })

    expect(next.databaseServerConnections[0].color).toBe('#123456')
  })

  it('picks a color from the palette when none is chosen, and a different one for the same server again', () => {
    const first = reduce(initialDatabaseConnectState, {
      type: DatabaseServerConnectActionTypes.Connected,
      payload: connected({ connectionId: 'c1' }),
      display: { name: null, color: null },
    })
    const second = reduce(first, {
      type: DatabaseServerConnectActionTypes.Connected,
      payload: connected({ connectionId: 'c2' }),
      display: { name: null, color: null },
    })

    const [a, b] = second.databaseServerConnections.map(c => c.color)
    expect(CONNECTION_COLORS).toContain(a)
    expect(CONNECTION_COLORS).toContain(b)
    expect(a).not.toBe(b)
  })
})

describe('Reconnected', () => {
  it('replaces the connected result and keeps the name and color', () => {
    const state = stateOf({
      databaseServerConnections: [
        connection({ name: 'Mine', color: '#123456', isConnectedToDB: false, error: 'lost' }),
        connection({ name: 'Other', connectedResult: connected({ connectionId: 'c2' }) }),
      ],
      reconnectDatabaseServer: true,
      reconnectDatabaseServerId: 'c1',
    })
    const result = connected({ serverName: 'new-host.example.test' })

    const next = reduce(state, { type: DatabaseServerConnectActionTypes.Reconnected, payload: result })

    expect(next.databaseServerConnections[0]).toMatchObject({
      name: 'Mine',
      color: '#123456',
      isConnectedToDB: true,
      error: null,
      connectedResult: result,
    })
    expect(next.databaseServerConnections[1]).toBe(state.databaseServerConnections[1])
    expect(next).toMatchObject({ reconnectDatabaseServer: false, reconnectDatabaseServerId: null, isConnecting: false })
  })
})

describe('ReconnectedSilently', () => {
  it('reopens the connection like Reconnected', () => {
    const state = stateOf({
      databaseServerConnections: [connection({ name: 'Mine', expired: true, autoReconnecting: true, demo: true })],
    })
    const result = connected({ serverName: 'new-host.example.test' })

    const next = reduce(state, { type: DatabaseServerConnectActionTypes.ReconnectedSilently, payload: result })

    expect(next.databaseServerConnections[0]).toMatchObject({
      name: 'Mine',
      demo: true,
      expired: false,
      autoReconnecting: false,
      connectedResult: result,
    })
  })

  it('leaves a dialog the user has open, and its connecting state, alone', () => {
    const state = stateOf({
      databaseServerConnections: [
        connection({ expired: true, autoReconnecting: true }),
        connection({ connectedResult: connected({ connectionId: 'c2' }), expired: true }),
      ],
      isConnecting: true,
      reconnectDatabaseServer: true,
      reconnectDatabaseServerId: 'c2',
      captchaRequired: true,
      error: 'wrong password',
    })

    const next = reduce(state, { type: DatabaseServerConnectActionTypes.ReconnectedSilently, payload: connected() })

    expect(next).toMatchObject({
      isConnecting: true,
      reconnectDatabaseServer: true,
      reconnectDatabaseServerId: 'c2',
      captchaRequired: true,
      error: 'wrong password',
    })
  })
})

describe('ConnectionExpired', () => {
  it('marks only that connection', () => {
    const state = stateOf({
      databaseServerConnections: [
        connection({ connectedResult: connected({ connectionId: 'c1' }) }),
        connection({ connectedResult: connected({ connectionId: 'c2' }) }),
      ],
    })

    const next = reduce(state, {
      type: DatabaseServerConnectActionTypes.ConnectionExpired,
      payload: { connectionId: 'c2', autoReconnecting: true },
    })

    expect(next.databaseServerConnections[0]).toBe(state.databaseServerConnections[0])
    expect(next.databaseServerConnections[1]).toMatchObject({ expired: true, autoReconnecting: true })
  })

  it('records that the app is not reconnecting by itself', () => {
    const state = stateOf({ databaseServerConnections: [connection()] })

    const next = reduce(state, {
      type: DatabaseServerConnectActionTypes.ConnectionExpired,
      payload: { connectionId: 'c1', autoReconnecting: false },
    })

    expect(next.databaseServerConnections[0]).toMatchObject({ expired: true, autoReconnecting: false })
  })

  it('ignores an unknown connection', () => {
    const state = stateOf({ databaseServerConnections: [connection()] })

    const next = reduce(state, {
      type: DatabaseServerConnectActionTypes.ConnectionExpired,
      payload: { connectionId: 'gone', autoReconnecting: true },
    })

    expect(next.databaseServerConnections).toEqual(state.databaseServerConnections)
  })
})

describe('AutoReconnectFailed', () => {
  it('stops the silent reconnect and keeps the connection expired', () => {
    const state = stateOf({
      databaseServerConnections: [
        connection({ expired: true, autoReconnecting: true }),
        connection({ connectedResult: connected({ connectionId: 'c2' }), expired: true, autoReconnecting: true }),
      ],
    })

    const next = reduce(state, { type: DatabaseServerConnectActionTypes.AutoReconnectFailed, payload: 'c1' })

    expect(next.databaseServerConnections[0]).toMatchObject({ expired: true, autoReconnecting: false })
    expect(next.databaseServerConnections[1]).toMatchObject({ expired: true, autoReconnecting: true })
  })
})

describe('Reconnected after expiry', () => {
  it('clears both flags', () => {
    const state = stateOf({ databaseServerConnections: [connection({ expired: true, autoReconnecting: true })] })

    const next = reduce(state, { type: DatabaseServerConnectActionTypes.Reconnected, payload: connected() })

    expect(next.databaseServerConnections[0]).toMatchObject({ expired: false, autoReconnecting: false })
  })
})

describe('Disconnected', () => {
  it('removes only that connection', () => {
    const state = stateOf({
      databaseServerConnections: [
        connection({ connectedResult: connected({ connectionId: 'c1' }) }),
        connection({ connectedResult: connected({ connectionId: 'c2' }) }),
      ],
    })

    const next = reduce(state, { type: DatabaseServerConnectActionTypes.Disconnected, payload: 'c1' })

    expect(next.databaseServerConnections.map(c => c.connectedResult?.connectionId)).toEqual(['c2'])
  })
})

describe('Dialog actions', () => {
  const dirty = () => stateOf({ error: 'old', captchaRequired: true })

  it('ConnectNewDatabaseServer opens the new-connection dialog', () => {
    const next = reduce(
      stateOf({ error: 'old', captchaRequired: true, reconnectDatabaseServer: true, reconnectDatabaseServerId: 'c1' }),
      { type: DatabaseServerConnectActionTypes.ConnectNewDatabaseServer },
    )

    expect(next).toMatchObject({
      connectNewDatabaseServer: true,
      reconnectDatabaseServer: false,
      reconnectDatabaseServerId: null,
      error: null,
      captchaRequired: false,
    })
  })

  it('PromptReconnectWithSettings opens the reconnect dialog for that connection', () => {
    const next = reduce(dirty(), { type: DatabaseServerConnectActionTypes.PromptReconnectWithSettings, payload: 'c7' })

    expect(next).toMatchObject({
      connectNewDatabaseServer: false,
      reconnectDatabaseServer: true,
      reconnectDatabaseServerId: 'c7',
      error: null,
      captchaRequired: false,
    })
  })

  it('ConnectDialogCancelled closes both dialogs', () => {
    const next = reduce(
      stateOf({ error: 'old', captchaRequired: true, connectNewDatabaseServer: true, reconnectDatabaseServer: true, reconnectDatabaseServerId: 'c1' }),
      { type: DatabaseServerConnectActionTypes.ConnectDialogCancelled },
    )

    expect(next).toMatchObject({
      connectNewDatabaseServer: false,
      reconnectDatabaseServer: false,
      reconnectDatabaseServerId: null,
      error: null,
      captchaRequired: false,
    })
  })
})

describe('Error', () => {
  it('sets the error and stops connecting', () => {
    const next = reduce(stateOf({ isConnecting: true }), { type: DatabaseServerConnectActionTypes.Error, payload: 'nope' })

    expect(next).toMatchObject({ error: 'nope', isConnecting: false, captchaRequired: false })
  })

  it('captchaRequired in the action sets it', () => {
    const next = reduce(initialDatabaseConnectState, {
      type: DatabaseServerConnectActionTypes.Error,
      payload: 'captcha',
      captchaRequired: true,
    })

    expect(next.captchaRequired).toBe(true)
  })

  it('keeps captchaRequired once set, also after an error that does not ask for it', () => {
    const asked = reduce(initialDatabaseConnectState, {
      type: DatabaseServerConnectActionTypes.Error,
      payload: 'captcha',
      captchaRequired: true,
    })

    const next = reduce(asked, { type: DatabaseServerConnectActionTypes.Error, payload: 'wrong password' })

    expect(next.captchaRequired).toBe(true)
    expect(next.error).toBe('wrong password')
  })
})

describe('restoredConnectState', () => {
  it('shows the stored connections as open, without settings or errors', () => {
    const state = restoredConnectState([{ result: connected(), name: 'Mine', color: CONNECTION_COLORS[1], demo: true }])
    expect(state).toEqual({
      ...initialDatabaseConnectState,
      databaseServerConnections: [connection({ name: 'Mine', color: CONNECTION_COLORS[1], demo: true })],
    })
  })

  it('is the initial state without connections', () => {
    expect(restoredConnectState([])).toEqual(initialDatabaseConnectState)
  })
})
