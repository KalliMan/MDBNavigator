import { DatabaseSchemaActions, DatabaseSchemaActionTypes, DatabaseSchemaErrorScope } from './DatabaseSchemaActionTypes';
import { getErrorMessage } from '../../utils/errorMessage';

// What is loaded: one of a database's lists, or one table's definition. An error is kept there too.
export type LoadTarget = {
  connectionId: string;
  databaseName: string;
  scope: DatabaseSchemaErrorScope;
  tableName?: string;
  databaseSchema?: string;
}

// The last request sent for each target that has no answer yet.
const latest = new Map<string, object>();

// Loads a database's tables, procedures, functions or views, or a table's definition: the same steps for each of them. `fetched` asks the
// server and gives the action that takes the answer. Returns that action, or null after an error.
// Two runs that both change the tree ask twice, and the first answer can come last: only that of the last request is shown, whatever the
// order. An older one would bring back a list without the second change.
export async function loadObjects<TAction extends DatabaseSchemaActions>(
  dispatch: React.Dispatch<DatabaseSchemaActions>, target: LoadTarget, fetched: () => Promise<TAction>,
): Promise<TAction | null> {
  const key = JSON.stringify([target.connectionId, target.databaseName, target.scope, target.databaseSchema, target.tableName]);
  const request = {};
  latest.set(key, request);
  const show = (action: DatabaseSchemaActions) => {
    if (latest.get(key) === request) {
      latest.delete(key);
      dispatch(action);
    }
  };

  dispatch({
    type: DatabaseSchemaActionTypes.Loading,
  });

  try {
    const action = await fetched();
    show(action);
    return action;
  } catch (error: unknown) {
    show({
      type: DatabaseSchemaActionTypes.Error,
      payload: {
        message: getErrorMessage(error),
        ...target,
      },
    });
    return null;
  }
}
