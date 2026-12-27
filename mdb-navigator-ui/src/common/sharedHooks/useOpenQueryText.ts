import useCommandQueryContext from '../../contexts/commandQuery/useCommandQueryContext';
import useDatabaseSchemaContext from '../../contexts/databaseSchema/useDatabaseSchema';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import { newQueryTarget } from '../../features/databaseCommand/queryBar/queryTargets';

// Opens a text kept elsewhere (the history, a saved query) in a new query tab. Always a new tab: it never
// replaces what is in an editor.
export default function useOpenQueryText() {
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { databaseSchemas } = useDatabaseSchemaContext();
  const { lastTreeDatabase, openQueryTab } = useCommandQueryContext();

  // Where "New query" would open: the database last used in the tree, else the first connection's.
  const target = newQueryTarget(lastTreeDatabase, databaseServerConnections, databaseSchemas);

  // preferred: where the text ran before; the caller passes it only while that server is still connected.
  // name: the tab's title; empty gives a numbered "Query N".
  function openQueryText(text: string, name: string, preferred?: { connectionId: string; databaseName: string }): boolean {
    const where = preferred ?? target;
    if (!where) {
      return false;
    }
    openQueryTab(where.connectionId, where.databaseName, name, text);
    return true;
  }

  return { canOpen: target !== null, openQueryText };
}
