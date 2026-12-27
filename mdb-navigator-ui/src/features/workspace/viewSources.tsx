import ErDiagramView from '../erDiagram/ErDiagramView';
import ServerActivityView from '../serverActivity/ServerActivityView';
import TableDataView from '../tableData/TableDataView';
import { tableDataViewKey } from '../tableData/tableDataViewKey';
import type { WorkspaceViewInput } from '../../contexts/workspaceViews/WorkspaceViewsContext';
import type { ViewSource } from './storedWorkspace';

// The view a source stands for: its key, title, connection, database and content. The tree's menu opens views
// through this, and a restored workspace too, so both always agree.
export function viewInputFor(source: ViewSource): WorkspaceViewInput {
  const { connectionId } = source;
  switch (source.kind) {
    case 'activity':
      return {
        source,
        key: `activity:${connectionId}`,
        title: 'Activity',
        connectionId,
        databaseName: null,
        content: <ServerActivityView connectionId={connectionId} />,
      };
    case 'diagram':
      return {
        source,
        key: `diagram:${connectionId}:${source.databaseName}`,
        title: `Diagram · ${source.databaseName}`,
        connectionId,
        databaseName: source.databaseName,
        content: <ErDiagramView connectionId={connectionId} databaseName={source.databaseName} />,
      };
    case 'tableData': {
      const { databaseName, schema, table } = source;
      return {
        source,
        key: tableDataViewKey(connectionId, databaseName, schema, table),
        title: `Edit · ${table}`,
        connectionId,
        databaseName,
        content: <TableDataView connectionId={connectionId} databaseName={databaseName} schema={schema} table={table} />,
      };
    }
  }
}
