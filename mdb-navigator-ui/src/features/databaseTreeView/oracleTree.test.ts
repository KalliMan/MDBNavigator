import { describe, expect, it } from 'vitest'
import { createDatabaseNode, createDatabasesFolderNode, createPackageNode, createServerNode, createTableNode, getPackagesFolderNode } from './databaseTreeViewUtils'
import { hasSchemas, sqlDialect } from '../../models/connect/sqlDialect'
import { NodeType } from './NodeType'
import { ServerType } from '../../types/serverTypeOptions'

const folder = createDatabasesFolderNode(createServerNode('1', 'Oracle', true, '#16a34a'), true)
const dialect = sqlDialect(ServerType.Oracle)

describe("an Oracle schema in the tree", () => {
  it('has the folders that a database has', () => {
    const node = createDatabaseNode('SCOTT', folder, true, dialect)

    expect(node.nodes!.map(n => n.nodeName)).toEqual(['Tables', 'Programmability'])
    expect(node.isExpanded).toBe(true)
  })

  it('has a folder for packages among the programs, and no other type does', () => {
    const programs = (type: ServerType) => createDatabaseNode('SCOTT', folder, true, sqlDialect(type)).nodes![1].nodes!.map(n => n.nodeName)

    expect(programs(ServerType.Oracle)).toEqual(['Stored Procedures', 'Functions', 'Packages', 'Views'])
    expect(programs(ServerType.PostgreSQL)).toEqual(['Stored Procedures', 'Functions', 'Views'])
  })

  it('has nothing under a package, whose schema goes with it', () => {
    const packages = getPackagesFolderNode(createDatabaseNode('SCOTT', folder, true, dialect))!

    expect(packages.nodes!.map(n => n.type)).toEqual([NodeType.Loader])
    expect(createPackageNode('SCOTT', 'RENTALS', packages, hasSchemas(dialect))).toMatchObject({
      nodeName: 'RENTALS', nodeText: 'RENTALS', type: NodeType.Package, metaData: 'SCOTT', nodes: [], isExpanded: true,
    })
  })

  it("names its tables without the schema, which is the database's name", () => {
    const tables = createDatabaseNode('SCOTT', folder, false, dialect).nodes![0]

    expect(createTableNode('SCOTT', 'EMP', tables, false, hasSchemas(dialect)).nodeText).toBe('EMP')
  })
})
