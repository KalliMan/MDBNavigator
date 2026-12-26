import type { DatabaseFeature } from '../../models/connect/databaseFeature';
import { offersFeature } from '../connect/connectionFeatures';
import { NodeType } from './NodeType';

// One action of the tree's context menu. DatabaseContextMenu gives each its label, icon and handler; which actions a
// node offers, and where the separators go, is decided here, so it is tested without React.
export type TreeMenuItem =
  | 'NewConnection'
  | 'Disconnect' | 'Reconnect' | 'ServerActivity'
  | 'NewQuery' | 'ShowDiagram'
  | 'CreateNewTable' | 'ImportCsv' | 'ImportExcel' | 'Refresh'
  | 'SelectTop100' | 'SelectAll' | 'EditData' | 'CopyTable'
  | 'CreateTableScript' | 'DropTableScript' | 'InsertRowsScript'
  | 'CreateNewProcedure' | 'CreateNewFunction' | 'CreateNewView'
  | 'QueryDefinition' | 'DropScript';

export type TreeMenuEntry = TreeMenuItem | 'Separator';

// A node's menu: the items the connection's server type (features; null when unknown, which hides nothing) and the
// user (isGuest) allow, in their groups, with a Separator only between two groups that both kept an item. Empty for a
// node without a menu (a column, an index, ...). guestCanReview: there is a server that a guest can review a copy to.
// canCopyElsewhere: for others, there is a server of another type that takes the table, though its own type can't copy it: the SQLite files that may only
// be read.
export function treeMenuItems(
  nodeType: NodeType | undefined,
  features: ReadonlySet<DatabaseFeature> | null,
  isGuest: boolean,
  guestCanReview = false,
  canCopyElsewhere = false
): TreeMenuEntry[] {
  const has = (feature: DatabaseFeature) => offersFeature(features, feature);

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
    case NodeType.Database:
      groups = [[['NewQuery', has('RunQueries')], ['ShowDiagram', has('Diagram')]]];
      break;
    case NodeType.Tables:
      groups = [[
        ['CreateNewTable', has('Scripts')],
        // Shown to demo guests too: they get the preview and the script; the dialog leaves out Import.
        ['ImportCsv', has('ImportCsv')],
        // The same import: the browser turns the sheet into CSV, so the server can't tell the two apart.
        ['ImportExcel', has('ImportCsv')],
        ['NewQuery', has('RunQueries')],
        ['Refresh', true],
      ]];
      break;
    case NodeType.Table:
      groups = [
        [
          ['SelectTop100', has('Scripts') && has('RunQueries')],
          ['SelectAll', has('Scripts') && has('RunQueries')],
          // Off for demo guests, as Server activity is: the API refuses too, and the demo's database role can't write.
          ['EditData', !isGuest && has('EditData')],
          // Demo guests get the review of a copy to another database type, and nothing within one type, which has no review.
          ['CopyTable', isGuest ? guestCanReview : has('CopyTable') || canCopyElsewhere],
          // Shown to demo guests too: they get the preview and the script; the dialog leaves out Import.
          ['ImportCsv', has('ImportCsv')],
          ['ImportExcel', has('ImportCsv')],
        ],
        [['CreateTableScript', has('Scripts')], ['DropTableScript', has('Scripts')]],
        [['InsertRowsScript', has('Scripts')]],
      ];
      break;
    case NodeType.StoredProcedures:
      groups = [[['CreateNewProcedure', has('Scripts')], ['Refresh', true]]];
      break;
    case NodeType.Functions:
      groups = [[['CreateNewFunction', has('Scripts')], ['Refresh', true]]];
      break;
    case NodeType.Views:
      groups = [[['CreateNewView', has('Scripts')], ['Refresh', true]]];
      break;
    case NodeType.StoredProcedure:
    case NodeType.Function:
    case NodeType.View:
      groups = [[['QueryDefinition', has('Scripts')], ['DropScript', has('Scripts')]]];
      break;
    default:
      groups = [];
  }

  // A group whose items are all hidden leaves no separator behind.
  const shown = groups.map(group => group.filter(([, visible]) => visible).map(([item]) => item)).filter(group => group.length > 0);
  return shown.flatMap<TreeMenuEntry>((group, i) => (i === 0 ? group : ['Separator', ...group]));
}
