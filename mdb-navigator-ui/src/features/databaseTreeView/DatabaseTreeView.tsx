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

export default function DatabaseTreeView() {
  const { databaseServerConnections } = useDatabaseConnectContext();

  const { databaseSchemas, isLoading } = useDatabaseSchemaContext();
  const { root } = useDatabaseTreeState(databaseSchemas, databaseServerConnections);
  const [contextMenuTarget, setContextMenuTarget] = useState(EmptyPosition);
  const [currentNode, setCurrentNode] = useState<TreeViewNodeData>();
  // The table the Copy Table dialog is open for; null when it is closed.
  const [copySource, setCopySource] = useState<TableRef | null>(null);

  const handlers = useContextMenuHandlers({ root, setContextMenuTarget, setCurrentNode, openCopyTable: setCopySource });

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
    </>
  );
}
