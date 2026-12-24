import { describe, expect, it } from 'vitest'
import {
  createDatabaseNode, createDatabasesFolderNode, createServerNode, createTableColumnNode, getViewsFolderNode,
} from './databaseTreeViewUtils'

const folder = createDatabasesFolderNode(createServerNode('1', 'SQLite', true, '#16a34a'), true)
const childNames = (showRoutines: boolean) => createDatabaseNode('a.db', folder, false, showRoutines).nodes!.map(n => n.nodeName)

describe("a database's folders", () => {
  it('has Views next to Tables without routines, and Programmability with them', () => {
    expect(childNames(false)).toEqual(['Tables', 'Views'])
    expect(childNames(true)).toEqual(['Tables', 'Programmability'])
  })

  it('has its Views folder found in both', () => {
    for (const showRoutines of [false, true]) {
      expect(getViewsFolderNode(createDatabaseNode('a.db', folder, false, showRoutines))?.nodeName).toBe('Views')
    }
  })
})

describe('a column of a SQLite table', () => {
  const column = (name: string, type: string, isNullable: boolean) => createTableColumnNode(name, type, undefined, isNullable, {}, folder)

  it('can have no type', () => {
    expect(column('note', '', true)).toMatchObject({ nodeText: 'note', nodeTitle: 'note: null' })
  })

  it('shows its type as for the other servers', () => {
    expect(column('id', 'integer', false)).toMatchObject({ nodeText: 'id integer not null', nodeTitle: 'id: integer, not null' })
  })
})
