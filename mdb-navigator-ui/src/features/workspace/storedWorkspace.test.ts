import { describe, expect, it } from 'vitest'
import { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer'
import { DATABASE_FEATURES } from '../../models/connect/databaseFeature'
import { ServerType } from '../../types/serverTypeOptions'
import {
  isEmptyWorkspace,
  parseStoredWorkspace,
  StoredWorkspace,
  toStoredWorkspace,
  WORKSPACE_MAX_TAB_TEXT,
  WORKSPACE_MAX_TABS,
  WORKSPACE_MAX_TEXTS,
} from './storedWorkspace'

type Input = Parameters<typeof toStoredWorkspace>[0]
type Tab = Input['queryTabs'][number]

function connection(overrides: Partial<DatabaseServerConnection> = {}): DatabaseServerConnection {
  return {
    isConnectedToDB: true,
    isConnecting: false,
    color: '#16a34a',
    name: 'Server',
    connectionSettings: null,
    connectedResult: {
      connectionId: 'c1',
      connectionName: 'c1',
      serverType: ServerType.PostgreSQL,
      serverName: 'db.example.test',
      port: 5432,
      userName: 'reader',
      databaseName: 'pagila',
      encryption: 'prefer',
      trustServerCertificate: true,
      hostNameInCertificate: null,
      savedConnectionId: null,
      features: [...DATABASE_FEATURES],
    },
    error: null,
    expired: false,
    autoReconnecting: false,
    demo: false,
    ...overrides,
  }
}

function tab(id: string, text = 'select 1', overrides: Partial<Tab> = {}): Tab {
  return {
    id,
    title: `Tab ${id}`,
    name: '',
    target: { connectionId: 'c1', serverName: 'Server', databaseName: 'pagila', address: 'reader@db:5432', color: '#16a34a' },
    openedAt: 1,
    text,
    edited: true,
    ...overrides,
  }
}

function input(overrides: Partial<Input> = {}): Input {
  return {
    connections: [connection()],
    queryTabs: [tab('a'), tab('b', 'select 2', { edited: false })],
    views: [{ id: 'v', openedAt: 2, source: { kind: 'diagram', connectionId: 'c1', databaseName: 'pagila' } }],
    order: ['b', 'a', 'v'],
    pinnedCount: 1,
    activeId: 'a',
    tabCounter: 2,
    ...overrides,
  }
}

type Fields = Record<string, unknown>
type Raw = Fields & {
  connections: (Fields & { result: Fields })[]
  queryTabs: (Fields & { target: Fields })[]
  views: (Fields & { source: Fields })[]
  order: unknown[]
  pinned: unknown[]
}

const parse = (w: unknown) => parseStoredWorkspace(JSON.stringify(w))
const stored = () => toStoredWorkspace(input())
// A copy of a stored workspace with one thing changed by hand, as a broken or edited storage would have it.
function changed(change: (w: Raw) => void): StoredWorkspace | null {
  const copy = JSON.parse(JSON.stringify(stored())) as Raw
  change(copy)
  return parse(copy)
}

describe('toStoredWorkspace', () => {
  it('comes back the same from its JSON', () => {
    const workspace = stored()
    expect(parse(workspace)).toEqual(workspace)
    expect(workspace.order).toEqual(['b', 'a', 'v'])
    expect(workspace.pinned).toEqual(['b'])
    expect(workspace.connections[0].result.databaseName).toBe('pagila')
  })

  it('stores no settings or other state of a connection', () => {
    const workspace = toStoredWorkspace(input({
      connections: [connection({ connectionSettings: { password: 'secret' } as never, expired: true })],
    }))
    expect(JSON.stringify(workspace)).not.toContain('secret')
    expect(Object.keys(workspace.connections[0]).sort()).toEqual(['color', 'demo', 'name', 'result'])
  })

  it('drops extra fields of a connect result', () => {
    const c = connection()
    Object.assign(c.connectedResult!, { password: 'secret' })
    expect(JSON.stringify(toStoredWorkspace(input({ connections: [c] })))).not.toContain('secret')
  })

  it('leaves out connections still connecting or without a result', () => {
    const workspace = toStoredWorkspace(input({
      connections: [connection({ isConnecting: true }), connection({ connectedResult: null })],
    }))
    expect(workspace.connections).toEqual([])
  })

  it('keeps a text at the limit of one tab and drops one over it', () => {
    const workspace = toStoredWorkspace(input({
      queryTabs: [tab('a', 'x'.repeat(WORKSPACE_MAX_TAB_TEXT)), tab('b', 'x'.repeat(WORKSPACE_MAX_TAB_TEXT + 1))],
      order: ['a', 'b'],
      views: [],
    }))
    expect(workspace.queryTabs.map(t => t.text?.length ?? null)).toEqual([WORKSPACE_MAX_TAB_TEXT, null])
  })

  it('keeps texts in strip order while the total fits', () => {
    const count = WORKSPACE_MAX_TEXTS / WORKSPACE_MAX_TAB_TEXT + 1
    const ids = Array.from({ length: count }, (_, i) => `t${i}`)
    const workspace = toStoredWorkspace(input({
      queryTabs: [...ids.map(id => tab(id, 'x'.repeat(WORKSPACE_MAX_TAB_TEXT))), tab('small', 'y')],
      // The last in the list stands first in the strip, so it is the first to be kept.
      order: ['small', ...ids],
      views: [],
    }))
    const nulls = workspace.queryTabs.filter(t => t.text === null).map(t => t.id)
    // The small one took one character, so the last two big ones no longer fit.
    expect(nulls).toEqual(ids.slice(count - 2))
  })

  it(`keeps at most ${WORKSPACE_MAX_TABS} tabs, query tabs and views counted in strip order`, () => {
    const ids = Array.from({ length: WORKSPACE_MAX_TABS }, (_, i) => `t${i}`)
    const workspace = toStoredWorkspace(input({
      queryTabs: ids.map(id => tab(id)),
      order: ['v', ...ids],
      pinnedCount: 1,
      activeId: ids[ids.length - 1],
    }))
    expect(workspace.order).toHaveLength(WORKSPACE_MAX_TABS)
    expect(workspace.views).toHaveLength(1)
    expect(workspace.queryTabs).toHaveLength(WORKSPACE_MAX_TABS - 1)
    expect(workspace.activeId).toBeNull()
    expect(workspace.pinned).toEqual(['v'])
  })
})

describe('parseStoredWorkspace', () => {
  it('answers null for what is not a workspace of version 1', () => {
    for (const json of [null, '', '{', 'null', '[]', '"x"', JSON.stringify({ ...stored(), version: 2 })]) {
      expect(parseStoredWorkspace(json)).toBeNull()
    }
  })

  it('answers null for a wrong shape', () => {
    for (const field of ['connections', 'queryTabs', 'views', 'order', 'pinned', 'tabCounter']) {
      expect(changed(w => { w[field] = 'x' }), field).toBeNull()
    }
  })

  it('drops a connection with a wrong field, and the view of that connection', () => {
    const wrong: [string, unknown][] = [
      ['connectionId', 1], ['connectionName', null], ['serverType', 'Firebird'], ['serverName', 1], ['port', '5432'],
      ['userName', 1], ['databaseName', 1], ['encryption', 'none'], ['trustServerCertificate', 'yes'],
      ['hostNameInCertificate', 1], ['savedConnectionId', 1], ['features', [1]], ['openDatabaseName', 1],
    ]
    for (const [field, value] of wrong) {
      const workspace = changed(w => { w.connections[0].result[field] = value })
      expect(workspace?.connections, field).toEqual([])
      expect(workspace?.views, field).toEqual([])
      // The query tabs keep their own target.
      expect(workspace?.queryTabs, field).toHaveLength(2)
    }
    for (const [field, value] of [['name', 1], ['demo', 'no'], ['color', 'red'], ['color', '#12345'], ['color', 'url(x)']]) {
      expect(changed(w => { w.connections[0][field as string] = value })?.connections, `${field} ${value}`).toEqual([])
    }
  })

  it("keeps the schema that an Oracle connection opened, which isn't its database name", () => {
    const oracle = connection()
    oracle.connectedResult = { ...oracle.connectedResult!, serverType: ServerType.Oracle, databaseName: 'FREEPDB1', openDatabaseName: 'SCOTT' }

    const read = parseStoredWorkspace(JSON.stringify(toStoredWorkspace(input({ connections: [oracle] }))))

    expect(read?.connections[0].result).toMatchObject({ databaseName: 'FREEPDB1', openDatabaseName: 'SCOTT' })
  })

  it('accepts the optional fields of a connect result missing or null', () => {
    const workspace = changed(w => {
      delete w.connections[0].result.port
      delete w.connections[0].result.savedConnectionId
      w.connections[0].result.databaseName = null
    })
    expect(workspace?.connections).toHaveLength(1)
  })

  it('keeps a SQLite connection, which has no encryption', () => {
    // As the API sends it for SQLite: encryption null, empty names, the port 0.
    const workspace = changed(w => {
      Object.assign(w.connections[0].result, {
        serverType: 'SQLite', serverName: '', userName: '', port: 0, databaseName: 'sakila.db', encryption: null,
      })
    })
    expect(workspace?.connections).toHaveLength(1)
    expect(workspace?.connections[0].result.encryption).toBeNull()
    expect(workspace?.views).not.toEqual([])
  })

  it('drops a query tab with a wrong field', () => {
    const wrong: [string, unknown][] = [
      ['id', 1], ['title', 1], ['name', null], ['openedAt', '1'], ['text', 1], ['edited', 0], ['target', null],
    ]
    for (const [field, value] of wrong) {
      expect(changed(w => { w.queryTabs[0][field] = value })?.queryTabs.map(t => t.id), field).toEqual(['b'])
    }
    for (const field of ['connectionId', 'serverName', 'databaseName', 'address', 'color']) {
      expect(changed(w => { w.queryTabs[0].target[field] = 1 })?.queryTabs.map(t => t.id), field).toEqual(['b'])
    }
    expect(changed(w => { w.queryTabs[0].target.color = 'red' })?.queryTabs.map(t => t.id)).toEqual(['b'])
  })

  it('drops a view with a wrong source, and one without its connection', () => {
    for (const source of [null, { kind: 'x', connectionId: 'c1' }, { kind: 'diagram', connectionId: 'c1' },
      { kind: 'tableData', connectionId: 'c1', databaseName: 'db', schema: 'public' }, { kind: 'activity', connectionId: 'c2' }]) {
      expect(changed(w => { (w.views[0] as Fields).source = source })?.views, JSON.stringify(source)).toEqual([])
    }
    expect(changed(w => { w.views[0].openedAt = null })?.views).toEqual([])
  })

  it('drops ids that name no tab, and repeated ones', () => {
    const workspace = changed(w => {
      w.order = ['b', 'zz', 'a', 'a', 'v', 5]
      w.pinned = ['zz']
      w.activeId = 'zz'
      w.queryTabs.push(w.queryTabs[0])
    })
    expect(workspace?.order).toEqual(['b', 'a', 'v'])
    expect(workspace?.pinned).toEqual([])
    expect(workspace?.activeId).toBeNull()
    expect(workspace?.queryTabs).toHaveLength(2)
  })

  it('drops extra fields', () => {
    const workspace = changed(w => {
      w.password = 'p1'
      w.connections[0].password = 'p2'
      w.connections[0].result.password = 'p3'
      w.queryTabs[0].results = 'p4'
      w.queryTabs[0].target.extra = 'p5'
      w.views[0].source.extra = 'p6'
    })
    expect(JSON.stringify(workspace)).not.toMatch(/"p[1-6]"/)
  })
})

describe('isEmptyWorkspace', () => {
  it('is true only without any connection, tab or view', () => {
    expect(isEmptyWorkspace(toStoredWorkspace(input({ connections: [], queryTabs: [], views: [], order: [] })))).toBe(true)
    expect(isEmptyWorkspace(toStoredWorkspace(input({ queryTabs: [], views: [], order: [] })))).toBe(false)
    expect(isEmptyWorkspace(toStoredWorkspace(input({ connections: [] })))).toBe(false)
  })
})
