import { describe, expect, it } from 'vitest'
import { createDatabaseNode, createDatabasesFolderNode, createServerNode, createTableNode } from './databaseTreeViewUtils'
import { hasSchemas, sqlDialect } from '../../models/connect/sqlDialect'
import { ServerType } from '../../types/serverTypeOptions'

const folder = createDatabasesFolderNode(createServerNode('1', 'Oracle', true, '#16a34a'), true)
const dialect = sqlDialect(ServerType.Oracle)

describe("an Oracle schema in the tree", () => {
  it('has the folders that a database has', () => {
    const node = createDatabaseNode('SCOTT', folder, true, dialect)

    expect(node.nodes!.map(n => n.nodeName)).toEqual(['Tables', 'Programmability'])
    expect(node.isExpanded).toBe(true)
  })

  it("names its tables without the schema, which is the database's name", () => {
    const tables = createDatabaseNode('SCOTT', folder, false, dialect).nodes![0]

    expect(createTableNode('SCOTT', 'EMP', tables, false, hasSchemas(dialect)).nodeText).toBe('EMP')
  })
})
