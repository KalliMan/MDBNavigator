import { afterEach, describe, expect, it, vi } from 'vitest'
import { StoredWorkspace } from './storedWorkspace'
import { clearWorkspace, loadWorkspace, saveWorkspace, WorkspaceStorage, workspaceKey } from './workspaceStore'

function workspace(overrides: Partial<StoredWorkspace> = {}): StoredWorkspace {
  return {
    version: 1,
    connections: [],
    queryTabs: [{
      id: 'a', title: 'Query 1', name: '', openedAt: 1, text: 'select 1', edited: true,
      target: { connectionId: 'c1', serverName: 'S', databaseName: 'd', address: '', color: '#16a34a' },
    }],
    views: [],
    order: ['a'],
    pinned: [],
    activeId: 'a',
    tabCounter: 1,
    ...overrides,
  }
}

function fakeStorage(): WorkspaceStorage & { items: Map<string, string> } {
  const items = new Map<string, string>()
  return {
    items,
    getItem: key => items.get(key) ?? null,
    setItem: (key, value) => void items.set(key, value),
    removeItem: key => void items.delete(key),
  }
}

const KEY = workspaceKey('a@example.test')

describe('workspaceStore', () => {
  it('has a key per owner', () => {
    expect(KEY).toBe('mdbnav.workspace.v1:a@example.test')
  })

  it('loads what it saved', () => {
    const storage = fakeStorage()
    expect(saveWorkspace(storage, KEY, workspace())).toBe(true)
    expect(loadWorkspace(storage, KEY)).toEqual(workspace())
    expect(loadWorkspace(storage, workspaceKey('other'))).toBeNull()
  })

  it('removes the key for an empty workspace', () => {
    const storage = fakeStorage()
    saveWorkspace(storage, KEY, workspace())
    expect(saveWorkspace(storage, KEY, workspace({ queryTabs: [], order: [], activeId: null }))).toBe(true)
    expect(storage.items.size).toBe(0)
  })

  it('never throws with a storage that does', () => {
    const throwing = () => { throw new Error('blocked') }
    const storage: WorkspaceStorage = { getItem: throwing, setItem: throwing, removeItem: throwing }
    expect(loadWorkspace(storage, KEY)).toBeNull()
    expect(saveWorkspace(storage, KEY, workspace())).toBe(false)
    expect(saveWorkspace(storage, KEY, workspace({ queryTabs: [] }))).toBe(false)
    expect(() => clearWorkspace(storage, KEY)).not.toThrow()
  })

  it('writes without the texts when the browser refuses the first write', () => {
    const storage = fakeStorage()
    let refused = false
    const quota: WorkspaceStorage = {
      ...storage,
      setItem: (key, value) => {
        if (!refused) {
          refused = true
          throw new Error('quota')
        }
        storage.setItem(key, value)
      },
    }
    expect(saveWorkspace(quota, KEY, workspace())).toBe(true)
    expect(loadWorkspace(storage, KEY)?.queryTabs.map(t => t.text)).toEqual([null])
  })
})

describe('forgetWorkspace', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    // The flag is a module's: a fresh module for the next test.
    vi.resetModules()
  })

  it('removes both copies and stops later saves', async () => {
    const session = fakeStorage()
    const local = fakeStorage()
    vi.stubGlobal('window', { sessionStorage: session, localStorage: local })
    vi.resetModules()
    const store = await import('./workspaceStore')
    store.saveWorkspace(session, KEY, workspace())
    store.saveWorkspace(local, KEY, workspace())
    expect(store.isSavingStopped()).toBe(false)

    store.forgetWorkspace('a@example.test')

    expect(session.items.size).toBe(0)
    expect(local.items.size).toBe(0)
    expect(store.isSavingStopped()).toBe(true)
  })

  it('does not throw without a window', async () => {
    vi.resetModules()
    const store = await import('./workspaceStore')
    expect(() => store.forgetWorkspace('x')).not.toThrow()
    expect(store.isSavingStopped()).toBe(true)
  })
})
