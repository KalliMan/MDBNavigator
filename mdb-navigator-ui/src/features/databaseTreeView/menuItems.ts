import type { DatabaseFeature } from '../../models/connect/databaseFeature';
import { offersFeature } from '../connect/connectionFeatures';
import { NodeType } from './NodeType';

// One action of the tree's context menu. DatabaseContextMenu gives each its label, icon and handler; which actions a
// node offers, and where the separators go, is decided here, so it is tested without React.
export type TreeMenuItem =
  | 'NewConnection'
  | 'Disconnect' | 'Reconnect' | 'ServerActivity'
  | 'NewQuery' | 'ShowDiagram' | 'CopyTables'
  | 'CreateNewDatabase' | 'RenameDatabaseScript' | 'DropDatabaseScript'
  | 'CreateNewTable' | 'ImportCsv' | 'ImportExcel' | 'Refresh'
  | 'SelectTop100' | 'SelectAll' | 'EditData' | 'CopyTable' | 'CopyTableToServer'
  | 'CreateTableScript' | 'DropTableScript' | 'InsertRowsScript'
  | 'CreateNewProcedure' | 'CreateNewFunction' | 'CreateNewPackage' | 'CreateNewView'
  | 'QueryDefinition' | 'ConvertObject' | 'DropScript'
  // Only of collections and their indexes.
  | 'CountDocuments' | 'RenameScript' | 'CreateNewIndex' | 'CreateIndexScript' | 'DropIndexScript';

export type TreeMenuEntry = TreeMenuItem | 'Separator';

// A node's menu: the items the connection's server type (features; null when unknown, which hides nothing) and the
// user (isGuest) allow, in their groups, with a Separator only between two groups that both kept an item. Empty for a
// node without a menu (a column, an index, ...). hasOtherServer: another connected server can take a table of this one (for a
// guest: they can review a copy to it). hasDocuments: the tables are collections (changesDocuments of the dialect). Their indexes have a menu too, and what can be asked of a
// collection can be asked of a view. canConvert: the AI assistant is on and the user may use Convert to….
export function treeMenuItems(
  nodeType: NodeType | undefined,
  features: ReadonlySet<DatabaseFeature> | null,
  isGuest: boolean,
  hasOtherServer = false,
  hasDocuments = false,
  canConvert = false
): TreeMenuEntry[] {
  const has = (feature: DatabaseFeature) => offersFeature(features, feature);
  // Not for demo guests, who don't get the review of several tables either. hasOtherServer: the SQLite files that may only be read.
  const copiesTables = !isGuest && (has('CopyTable') || hasOtherServer);

  // Not for demo guests, whose database role could never run them.
  const managesDatabases = !isGuest && has('DatabaseScripts');

  // Each group is a list of items with whether each is shown.
  let groups: [TreeMenuItem, boolean][][];
  switch (nodeType) {
    case NodeType.Servers:
      groups = [[['NewConnection', true]]];
      break;
    case NodeType.Server:
      groups = [[
        ['Disconnect', true],
        ['Reconnect', true],
        // Off for demo guests: they share one database role, so each would see the others' queries (the API refuses too).
        ['ServerActivity', !isGuest && has('ServerActivity')],
      ]];
      break;
    case NodeType.Databases:
      groups = [[['CreateNewDatabase', managesDatabases], ['Refresh', true]]];
      break;
    case NodeType.Database:
      groups = [
        [['NewQuery', has('RunQueries')], ['ShowDiagram', has('Diagram')], ['CopyTables', copiesTables]],
        [['RenameDatabaseScript', managesDatabases], ['DropDatabaseScript', managesDatabases]],
      ];
      break;
    case NodeType.Tables:
      groups = [[
        ['CreateNewTable', has('Scripts')],
        // Shown to demo guests too: they get the preview and the script; the dialog leaves out Import.
        ['ImportCsv', has('ImportCsv')],
        // The same import: the browser turns the sheet into CSV, so the server can't tell the two apart.
        ['ImportExcel', has('ImportCsv')],
        ['CopyTables', copiesTables],
        ['NewQuery', has('RunQueries')],
        ['Refresh', true],
      ]];
      break;
    case NodeType.Table:
      groups = [
        [
          ['SelectTop100', has('Scripts') && has('RunQueries')],
          ['SelectAll', has('Scripts') && has('RunQueries')],
          ['CountDocuments', hasDocuments && has('Scripts') && has('RunQueries')],
          // Off for demo guests, as Server activity is: the API refuses too, and the demo's database role can't write.
          ['EditData', !isGuest && has('EditData')],
          // Not for demo guests: a copy on the same server has no review, and the review is all they get.
          ['CopyTable', !isGuest && has('CopyTable')],
          // Without another server it is shown disabled, so people learn that it exists. Not to guests, who can't connect to
          // one. CopyToOtherTypes alone: the SQLite files that may only be read.
          ['CopyTableToServer', isGuest ? hasOtherServer : has('CopyTable') || has('CopyToOtherTypes')],
          // Shown to demo guests too: they get the preview and the script; the dialog leaves out Import.
          ['ImportCsv', has('ImportCsv')],
          ['ImportExcel', has('ImportCsv')],
        ],
        [['CreateTableScript', has('Scripts')], ['DropTableScript', has('Scripts')], ['RenameScript', hasDocuments && has('Scripts')]],
        [['InsertRowsScript', has('Scripts')], ['CreateNewIndex', hasDocuments && has('Scripts')]],
        // A collection's fields come from a sample, so they change without anything in this app.
        [['Refresh', hasDocuments]],
      ];
      break;
    case NodeType.TableIndex:
      groups = [[['CreateIndexScript', hasDocuments && has('Scripts')], ['DropIndexScript', hasDocuments && has('Scripts')]]];
      break;
    case NodeType.StoredProcedures:
      groups = [[['CreateNewProcedure', has('Scripts')], ['Refresh', true]]];
      break;
    case NodeType.Functions:
      groups = [[['CreateNewFunction', has('Scripts')], ['Refresh', true]]];
      break;
    case NodeType.Packages:
      groups = [[['CreateNewPackage', has('Scripts')], ['Refresh', true]]];
      break;
    case NodeType.Package:
      // Without Convert to…, which has no packages.
      groups = [[['QueryDefinition', has('Scripts')], ['DropScript', has('Scripts')]]];
      break;
    case NodeType.Views:
      groups = [[['CreateNewView', has('Scripts')], ['Refresh', true]]];
      break;
    case NodeType.StoredProcedure:
    case NodeType.Function:
    case NodeType.View: {
      const isAsked = hasDocuments && nodeType === NodeType.View && has('Scripts') && has('RunQueries');
      groups = [
        [['SelectTop100', isAsked], ['SelectAll', isAsked], ['CountDocuments', isAsked]],
        [['QueryDefinition', has('Scripts')], ['ConvertObject', canConvert && has('Scripts')], ['DropScript', has('Scripts')]],
      ];
      break;
    }
    default:
      groups = [];
  }

  // A group whose items are all hidden leaves no separator behind.
  const shown = groups.map(group => group.filter(([, visible]) => visible).map(([item]) => item)).filter(group => group.length > 0);
  return shown.flatMap<TreeMenuEntry>((group, i) => (i === 0 ? group : ['Separator', ...group]));
}

// The entries that are named after tables and rows. The others are called the same everywhere (DatabaseContextMenu).
export type TableWordItem = 'CreateNewTable' | 'SelectTop100' | 'SelectAll' | 'CreateTableScript' | 'DropTableScript' | 'InsertRowsScript';

const TABLE_WORDS: Record<TableWordItem, string> = {
  CreateNewTable: 'Create New Table',
  SelectTop100: 'Select TOP 100 Records',
  SelectAll: 'Select All Records',
  CreateTableScript: 'Create Table Script',
  DropTableScript: 'Drop Table Script',
  InsertRowsScript: 'Insert Table Rows Script',
};

const COLLECTION_WORDS: Record<TableWordItem, string> = {
  CreateNewTable: 'Create New Collection',
  SelectTop100: 'Find First 100 Documents',
  SelectAll: 'Find All Documents',
  CreateTableScript: 'Create Collection Script',
  DropTableScript: 'Drop Collection Script',
  InsertRowsScript: 'Insert Document Script',
};

export function tableItemText(item: TableWordItem, hasDocuments: boolean): string {
  return (hasDocuments ? COLLECTION_WORDS : TABLE_WORDS)[item];
}
