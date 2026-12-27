import type { ChangedObject } from '../../models/databaseCommand/result/commandFinishedResult';
import type { Database } from '../../models/schema/database/database';

// What the tree has to load again after a run.
export interface TreeRefresh {
  tables: boolean;
  views: boolean;
  // Names whose definition (fields and indexes) the tree shows or showed, and which may be out of date. Load them after the
  // list, and only those the new list still has: a dropped one would only bring an error.
  definitions: string[];
}

// changes: what the server says the run may have changed (CommandFinishedResult.changedObjects).
// Only what the tree has loaded is loaded again; the rest is read when it is opened, as always.
// Written documents alone load nothing: the fields come from a sample, and sampling after every insert would cost more than it says.
export function treeRefreshAfterRun(
  changes: ChangedObject[], database: Pick<Database, 'tablesDetails' | 'viewsDetails' | 'tableDefinitionDetails'> | undefined
): TreeRefresh {
  const tables = database?.tablesDetails?.tables;
  const views = database?.viewsDetails?.views;
  const listed = (name: string) => !!tables?.some(t => t.name === name) || !!views?.some(v => v.name === name);
  // A write or an index in a collection the tree doesn't know: MongoDB has made it.
  const mayBeInList = (change: ChangedObject) => change.change === 'List' || !listed(change.name);

  const stale = changes.filter(change => change.change === 'Definition' || mayBeInList(change)).map(change => change.name);
  return {
    tables: !!tables && changes.some(mayBeInList),
    views: !!views && changes.some(change => change.change === 'List'),
    definitions: tables
      ? [...new Set(stale)].filter(name => !!database?.tableDefinitionDetails?.some(d => d.name === name))
      : [],
  };
}
