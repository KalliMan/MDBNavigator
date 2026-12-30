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
import CopyTablesDialog from "../tableCopy/CopyTablesDialog";
import type { CopyDestination } from "../tableCopy/tableCopyForm";
import type { TableRef } from "../../models/tableCopy/tableCopy";
import type { CopyTablesSource } from "../../models/tableCopy/tableCopyBatch";
import ImportCsvDialog from "../csvImport/ImportCsvDialog";
import type { ImportCsvTarget } from "../../models/csvImport/csvImport";
import ConvertDialog from "../objectConversion/ConvertDialog";
import type { ConvertSource } from "../../models/objectConversion/objectConversion";

export default function DatabaseTreeView() {
  const { databaseServerConnections } = useDatabaseConnectContext();

  const { databaseSchemas, isLoading } = useDatabaseSchemaContext();
  const { root } = useDatabaseTreeState(databaseSchemas, databaseServerConnections);
  const [contextMenuTarget, setContextMenuTarget] = useState(EmptyPosition);
  const [currentNode, setCurrentNode] = useState<TreeViewNodeData>();
  // The table the Copy Table dialog is open for, and which of the two menu entries opened it; null when it is closed.
  const [tableCopy, setTableCopy] = useState<{ source: TableRef; destination: CopyDestination } | null>(null);
  // The database the Copy Tables dialog is open for; null when it is closed.
  const [copyTablesSource, setCopyTablesSource] = useState<CopyTablesSource | null>(null);
  // Where the Import CSV dialog is open: a table, or a database's Tables node; null when it is closed.
  const [importTarget, setImportTarget] = useState<ImportCsvTarget | null>(null);

  // What the Convert to… dialog is open for; null when it is closed.
  const [convertSource, setConvertSource] = useState<ConvertSource | null>(null);

  const handlers = useContextMenuHandlers({
    root, setContextMenuTarget, setCurrentNode, openCopyTable: setTableCopy, openCopyTables: setCopyTablesSource, openImportCsv: setImportTarget, openConvert: setConvertSource,
  });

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
      {tableCopy && <CopyTableDialog source={tableCopy.source} destination={tableCopy.destination} onClose={() => setTableCopy(null)} />}
      {copyTablesSource && <CopyTablesDialog source={copyTablesSource} onClose={() => setCopyTablesSource(null)} />}
      {importTarget && <ImportCsvDialog target={importTarget} onClose={() => setImportTarget(null)} />}
      {convertSource && <ConvertDialog source={convertSource} onClose={() => setConvertSource(null)} />}
    </>
  );
}
