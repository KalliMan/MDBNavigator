import { describe, expect, it } from 'vitest'
import { DATABASE_FEATURES, DatabaseFeature } from '../../models/connect/databaseFeature'
import { NodeType } from './NodeType'
import { tableItemText, treeMenuItems } from './menuItems'

// PostgreSQL has every feature; a server type that is still being built has none; the third lacks only Copy Table (as SQLite
// files that may only be read), the last also the copy to other types.
const ALL = new Set<DatabaseFeature>(DATABASE_FEATURES)
const NONE = new Set<DatabaseFeature>()
const NO_COPY = new Set<DatabaseFeature>(DATABASE_FEATURES.filter(f => f !== 'CopyTable'))
const NO_COPY_AT_ALL = new Set<DatabaseFeature>(DATABASE_FEATURES.filter(f => f !== 'CopyTable' && f !== 'CopyToOtherTypes'))

describe('treeMenuItems', () => {
  it('offers PostgreSQL everything, as before', () => {
    expect(treeMenuItems(NodeType.Servers, ALL, false)).toEqual(['NewConnection'])
    expect(treeMenuItems(NodeType.Server, ALL, false)).toEqual(['Disconnect', 'Reconnect', 'ServerActivity'])
    expect(treeMenuItems(NodeType.Databases, ALL, false)).toEqual(['CreateNewDatabase', 'Refresh'])
    expect(treeMenuItems(NodeType.Database, ALL, false)).toEqual([
      'NewQuery', 'ShowDiagram', 'CopyTables',
      'Separator', 'RenameDatabaseScript', 'DropDatabaseScript',
    ])
    expect(treeMenuItems(NodeType.Tables, ALL, false)).toEqual(['CreateNewTable', 'ImportCsv', 'ImportExcel', 'CopyTables', 'NewQuery', 'Refresh'])
    expect(treeMenuItems(NodeType.Table, ALL, false)).toEqual([
      'SelectTop100', 'SelectAll', 'EditData', 'CopyTable', 'CopyTableToServer', 'ImportCsv', 'ImportExcel',
      'Separator', 'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
    expect(treeMenuItems(NodeType.StoredProcedures, ALL, false)).toEqual(['CreateNewProcedure', 'Refresh'])
    expect(treeMenuItems(NodeType.Functions, ALL, false)).toEqual(['CreateNewFunction', 'Refresh'])
    expect(treeMenuItems(NodeType.Views, ALL, false)).toEqual(['CreateNewView', 'Refresh'])
    for (const type of [NodeType.StoredProcedure, NodeType.Function, NodeType.View]) {
      expect(treeMenuItems(type, ALL, false)).toEqual(['QueryDefinition', 'DropScript'])
    }
  })

  it("keeps a guest's menu as before", () => {
    expect(treeMenuItems(NodeType.Server, ALL, true)).toEqual(['Disconnect', 'Reconnect'])
    expect(treeMenuItems(NodeType.Table, ALL, true)).toEqual([
      'SelectTop100', 'SelectAll', 'ImportCsv', 'ImportExcel',
      'Separator', 'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
  })

  it('offers a guest only the copy to another server, when there is a review to see', () => {
    expect(treeMenuItems(NodeType.Table, ALL, true, true)).toEqual([
      'SelectTop100', 'SelectAll', 'CopyTableToServer', 'ImportCsv', 'ImportExcel',
      'Separator', 'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
    // Whatever the server type can do within itself.
    expect(treeMenuItems(NodeType.Table, NO_COPY, true, true)).toContain('CopyTableToServer')
  })

  it('shows the copy to another server to others also when there is none yet', () => {
    expect(treeMenuItems(NodeType.Table, ALL, false, false)).toContain('CopyTableToServer')
    expect(treeMenuItems(NodeType.Table, ALL, false, true)).toContain('CopyTableToServer')
  })

  it('offers a table that only another server type can take no copy on its own server', () => {
    expect(treeMenuItems(NodeType.Table, NO_COPY, false, true)).toContain('CopyTableToServer')
    expect(treeMenuItems(NodeType.Table, NO_COPY, false, true)).not.toContain('CopyTable')
  })

  it('offers neither where tables can\'t be copied (MongoDB)', () => {
    const items = treeMenuItems(NodeType.Table, NO_COPY_AT_ALL, false, true)
    expect(items).not.toContain('CopyTable')
    expect(items).not.toContain('CopyTableToServer')
  })

  it('offers Copy Tables where tables can be copied, on this server or to another one', () => {
    for (const type of [NodeType.Database, NodeType.Tables]) {
      expect(treeMenuItems(type, ALL, false)).toContain('CopyTables')
      expect(treeMenuItems(type, NO_COPY, false, true)).toContain('CopyTables')
      expect(treeMenuItems(type, NO_COPY, false, false)).not.toContain('CopyTables')
      expect(treeMenuItems(type, NO_COPY_AT_ALL, false, false)).not.toContain('CopyTables')
      // A guest can't use it, whatever there is to review.
      expect(treeMenuItems(type, ALL, true, true)).not.toContain('CopyTables')
    }
  })

  it('offers a server type without features only browsing', () => {
    expect(treeMenuItems(NodeType.Server, NONE, false)).toEqual(['Disconnect', 'Reconnect'])
    expect(treeMenuItems(NodeType.Database, NONE, false)).toEqual([])
    expect(treeMenuItems(NodeType.Tables, NONE, false)).toEqual(['Refresh'])
    // No separator is left over.
    expect(treeMenuItems(NodeType.Table, NONE, false)).toEqual([])
    for (const type of [NodeType.StoredProcedures, NodeType.Functions, NodeType.Packages, NodeType.Views]) {
      expect(treeMenuItems(type, NONE, false)).toEqual(['Refresh'])
    }
    expect(treeMenuItems(NodeType.StoredProcedure, NONE, false)).toEqual([])
    expect(treeMenuItems(NodeType.View, NONE, false)).toEqual([])
    expect(treeMenuItems(NodeType.Package, NONE, false)).toEqual([])
  })

  it('offers a new query where queries run', () => {
    const queries = new Set<DatabaseFeature>(['RunQueries'])
    expect(treeMenuItems(NodeType.Database, queries, false)).toEqual(['NewQuery'])
    expect(treeMenuItems(NodeType.Tables, queries, false)).toEqual(['NewQuery', 'Refresh'])
  })

  it("hides only the copies when the server type can't copy", () => {
    expect(treeMenuItems(NodeType.Table, NO_COPY_AT_ALL, false)).toEqual([
      'SelectTop100', 'SelectAll', 'EditData', 'ImportCsv', 'ImportExcel',
      'Separator', 'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
  })

  it('drops the first separator when the first group is empty', () => {
    expect(treeMenuItems(NodeType.Table, new Set<DatabaseFeature>(['Scripts']), true)).toEqual([
      'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
  })

  it('hides nothing for an unknown connection', () => {
    const types = [
      NodeType.Servers, NodeType.Server, NodeType.Database, NodeType.Tables, NodeType.Table,
      NodeType.StoredProcedures, NodeType.Functions, NodeType.Packages, NodeType.Views,
      NodeType.StoredProcedure, NodeType.Function, NodeType.Package, NodeType.View,
    ]
    for (const type of types) {
      expect(treeMenuItems(type, null, false)).toEqual(treeMenuItems(type, ALL, false))
    }
  })

  it('offers Convert to… for a procedure, function or view, where it can be used', () => {
    for (const type of [NodeType.StoredProcedure, NodeType.Function, NodeType.View]) {
      expect(treeMenuItems(type, ALL, false, false, false, true)).toEqual(['QueryDefinition', 'ConvertObject', 'DropScript'])
      expect(treeMenuItems(type, ALL, false, false, false, false)).not.toContain('ConvertObject')
      expect(treeMenuItems(type, NONE, false, false, false, true)).toEqual([])
    }
    // Nothing else gets it.
    expect(treeMenuItems(NodeType.Table, ALL, false, false, false, true)).not.toContain('ConvertObject')
    expect(treeMenuItems(NodeType.Views, ALL, false, false, false, true)).not.toContain('ConvertObject')
  })

  it('offers a package its scripts, and never Convert to…', () => {
    const oracle = new Set<DatabaseFeature>(['RunQueries', 'Scripts'])
    expect(treeMenuItems(NodeType.Packages, oracle, false)).toEqual(['CreateNewPackage', 'Refresh'])
    expect(treeMenuItems(NodeType.Package, oracle, false, false, false, true)).toEqual(['QueryDefinition', 'DropScript'])
  })

  it('offers the scripts about databases only where the server type has them, and never to a guest', () => {
    const without = new Set<DatabaseFeature>(DATABASE_FEATURES.filter(f => f !== 'DatabaseScripts'))
    for (const [features, isGuest] of [[ALL, true], [without, false]] as const) {
      // The list can always be read again.
      expect(treeMenuItems(NodeType.Databases, features, isGuest)).toEqual(['Refresh'])
      expect(treeMenuItems(NodeType.Database, features, isGuest)).not.toContain('DropDatabaseScript')
      expect(treeMenuItems(NodeType.Database, features, isGuest)).not.toContain('RenameDatabaseScript')
      expect(treeMenuItems(NodeType.Database, features, isGuest)).not.toContain('Separator')
    }
  })

  it('has no menu for other nodes', () => {
    expect(treeMenuItems(NodeType.TableColumn, ALL, false)).toEqual([])
    expect(treeMenuItems(NodeType.Loader, ALL, false)).toEqual([])
    expect(treeMenuItems(undefined, ALL, false)).toEqual([])
    // An index of a table has none, only one of a collection.
    expect(treeMenuItems(NodeType.TableIndex, ALL, false)).toEqual([])
  })
})

describe('the menus of a server with collections', () => {
  // What MongoProvider.cs declares.
  const MONGODB = new Set<DatabaseFeature>(['RunQueries', 'Scripts'])
  const items = (type: NodeType, isGuest = false, features = MONGODB) => treeMenuItems(type, features, isGuest, false, true)

  it('have scripts for a collection, a view and an index, and nothing that MongoDB lacks', () => {
    expect(items(NodeType.Server)).toEqual(['Disconnect', 'Reconnect'])
    expect(items(NodeType.Databases)).toEqual(['Refresh'])
    expect(items(NodeType.Database)).toEqual(['NewQuery'])
    expect(items(NodeType.Tables)).toEqual(['CreateNewTable', 'NewQuery', 'Refresh'])
    expect(items(NodeType.Table)).toEqual([
      'SelectTop100', 'SelectAll', 'CountDocuments',
      'Separator', 'CreateTableScript', 'DropTableScript', 'RenameScript',
      'Separator', 'InsertRowsScript', 'CreateNewIndex',
      'Separator', 'Refresh',
    ])
    expect(items(NodeType.Views)).toEqual(['CreateNewView', 'Refresh'])
    expect(items(NodeType.View)).toEqual(['SelectTop100', 'SelectAll', 'CountDocuments', 'Separator', 'QueryDefinition', 'DropScript'])
    expect(items(NodeType.TableIndex)).toEqual(['CreateIndexScript', 'DropIndexScript'])
    for (const type of [NodeType.TableColumn, NodeType.TableColumns, NodeType.TableIndexes]) {
      expect(items(type)).toEqual([])
    }
  })

  it('are the same for a guest, who gets the text and may not run it', () => {
    for (const type of [NodeType.Tables, NodeType.Table, NodeType.Views, NodeType.View, NodeType.TableIndex]) {
      expect(items(type, true)).toEqual(items(type))
    }
  })

  it('are left to browsing without the feature', () => {
    expect(items(NodeType.Table, false, NONE)).toEqual(['Refresh'])
    expect(items(NodeType.View, false, NONE)).toEqual([])
    expect(items(NodeType.TableIndex, false, NONE)).toEqual([])
  })

  it('speak of collections and documents, and the others of tables and rows', () => {
    const words = ['CreateNewTable', 'SelectTop100', 'SelectAll', 'CreateTableScript', 'DropTableScript', 'InsertRowsScript'] as const

    expect(words.map(item => tableItemText(item, false))).toEqual([
      'Create New Table', 'Select TOP 100 Records', 'Select All Records', 'Create Table Script', 'Drop Table Script', 'Insert Table Rows Script',
    ])
    expect(words.map(item => tableItemText(item, true))).toEqual([
      'Create New Collection', 'Find First 100 Documents', 'Find All Documents', 'Create Collection Script', 'Drop Collection Script', 'Insert Document Script',
    ])
  })
})
