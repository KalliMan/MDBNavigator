import { describe, expect, it } from 'vitest'
import {
  createDatabaseNode, createDatabasesFolderNode, createServerNode, createTableColumnNode, getViewsFolderNode,
} from './databaseTreeViewUtils'
import { sqlDialect } from '../../models/connect/sqlDialect'
import { ServerType } from '../../types/serverTypeOptions'

const folder = createDatabasesFolderNode(createServerNode('1', 'SQLite', true, '#16a34a'), true)
const childNames = (serverType: ServerType) => createDatabaseNode('a.db', folder, false, sqlDialect(serverType)).nodes!.map(n => n.nodeName)

describe("a database's folders", () => {
  it('has Views next to Tables without routines, and Programmability with them', () => {
    expect(childNames(ServerType.SQLite)).toEqual(['Tables', 'Views'])
    expect(childNames(ServerType.PostgreSQL)).toEqual(['Tables', 'Programmability'])
  })

  it('has its Views folder found in both', () => {
    for (const serverType of [ServerType.SQLite, ServerType.PostgreSQL]) {
      expect(getViewsFolderNode(createDatabaseNode('a.db', folder, false, sqlDialect(serverType)))?.nodeName).toBe('Views')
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
