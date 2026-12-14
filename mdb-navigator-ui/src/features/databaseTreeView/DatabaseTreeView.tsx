import { useState } from "react";
import TreeView from "../../ui/treeView/TreeView";
import { TreeViewNodeData } from "../../ui/treeView/TreeViewNodeData";
import { EmptyPosition } from "../../types/coordPosition";
import useDatabaseConnectContext from "../../contexts/databaseServerConnect/useDatabaseServerConnect";
import useDatabaseSchemaContext from "../../contexts/databaseSchema/useDatabaseSchema";
import useDatabaseTreeState from "./useDatabaseTreeState";
import useContextMenuHandlers from "./useContextMenuHandlers";
import DatabaseContextMenu from "./DatabaseContextMenu";
import CopyTableDialog from "../tableCopy/CopyTableDialog";
import type { TableRef } from "../../models/tableCopy/tableCopy";
import ImportCsvDialog from "../csvImport/ImportCsvDialog";
import type { ImportCsvTarget } from "../../models/csvImport/csvImport";

export default function DatabaseTreeView() {
  const { databaseServerConnections } = useDatabaseConnectContext();

  const { databaseSchemas, isLoading } = useDatabaseSchemaContext();
  const { root } = useDatabaseTreeState(databaseSchemas, databaseServerConnections);
  const [contextMenuTarget, setContextMenuTarget] = useState(EmptyPosition);
  const [currentNode, setCurrentNode] = useState<TreeViewNodeData>();
  // The table the Copy Table dialog is open for; null when it is closed.
  const [copySource, setCopySource] = useState<TableRef | null>(null);
  // Where the Import CSV dialog is open: a table, or a database's Tables node; null when it is closed.
  const [importTarget, setImportTarget] = useState<ImportCsvTarget | null>(null);

  const handlers = useContextMenuHandlers({ root, setContextMenuTarget, setCurrentNode, openCopyTable: setCopySource, openImportCsv: setImportTarget });

  if (!root) {
    return null;
  }

  return (
    <>
      <TreeView root={root}
        settings={{
          allowKeepSelectedNode: true,
          showRoot: false,
          label: 'Connections'
        }}
        onNodeClick={handlers.handleOnNodeClick}
        onExpand={handlers.handleExpand}
      />
      <DatabaseContextMenu
        targetPosition={contextMenuTarget}
        currentNode={currentNode}
        handlers={handlers}
        isLoading={isLoading}
      />
      {copySource && <CopyTableDialog source={copySource} onClose={() => setCopySource(null)} />}
      {importTarget && <ImportCsvDialog target={importTarget} onClose={() => setImportTarget(null)} />}
    </>
  );
}
