import useDatabaseCommandContext from '../../contexts/databaseCommand/useDatabaseCommandContext';
import useDatabaseSchemaContext from '../../contexts/databaseSchema/useDatabaseSchema';
import type { CommandFinishedResult } from '../../models/databaseCommand/result/commandFinishedResult';
import { invalidateCompletionSchema } from '../databaseCommand/completion/completionSchemaCache';
import { treeRefreshAfterRun } from './treeRefresh';

// Loads again what a finished run changed in the tree, where the server says it (changedObjects: MongoDB). In place: the lists
// are not emptied first, so what is open in the tree stays open. Other server types are refreshed by hand, as before.
export default function useTreeRefreshAfterRun(): (result: CommandFinishedResult) => void {
  const { commands } = useDatabaseCommandContext();
  const { databaseSchemas, fetchTables, fetchViews, fetchTableDefinition } = useDatabaseSchemaContext();

  async function refresh(connectionId: string, databaseName: string, result: CommandFinishedResult) {
    const database = databaseSchemas?.find(s => s.connectionId === connectionId)
      ?.databasesDetails?.databases.find(db => db.name === databaseName);
    const { tables, views, definitions } = treeRefreshAfterRun(result.changedObjects ?? [], database);

    if (views) {
      void fetchViews(connectionId, databaseName);
    }
    const list = tables ? (await fetchTables(connectionId, databaseName))?.payload : database?.tablesDetails;
    for (const name of definitions) {
      const table = list?.tables.find(t => t.name === name);
      if (table) {
        void fetchTableDefinition(connectionId, databaseName, table.databaseSchema, name);
      }
    }
  }

  return result => {
    // The run's own target: its tab may point somewhere else by now. A closed tab's run is not known any more, and its changes
    // show at the next refresh.
    const ranOn = commands.find(c => c.executionId === result.executionId)?.ranOn;
    if (!ranOn || !result.changedObjects?.length) {
      return;
    }
    invalidateCompletionSchema(ranOn.connectionId, ranOn.databaseName);
    void refresh(ranOn.connectionId, ranOn.databaseName, result);
  };
}
