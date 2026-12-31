export enum NodeType {
  Servers = 'Servers',
  Server = 'Server',
  Databases = 'Databases',
  Database = 'Database',

  Tables = 'Tables',
  Table = 'Table',
  TableColumns = 'TableColumns',
  TableColumn = 'TableColumn',
  TableIndexes = 'TableIndexes',
  TableIndex = 'TableIndex',
  TableConstraints = 'TableConstraints',
  TableConstraint = 'TableConstraint',

  Programability = 'Programability',
  StoredProcedures = 'StoredProcedures',
  StoredProcedure = 'StoredProcedure',

  Functions = 'Functions',
  Function = 'Function',

  // Oracle.
  Packages = 'Packages',
  Package = 'Package',

  Views = 'Views',
  View = 'View',
  // MongoDB: the collection a view reads, and a stage of its pipeline.
  ViewSource = 'ViewSource',
  ViewStage = 'ViewStage',

  Loader = 'Loader',
  Error = 'Error',
//  DatabasesFolder = "DatabasesFolder"
}
