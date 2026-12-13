import { useState } from "react";
import TreeView from "../../ui/treeView/TreeView";
import { TreeViewNodeData } from "../../ui/treeView/TreeViewNodeData";
import { EmptyPosition } from "../../types/coordPosition";
import useDatabaseConnectContext from "../../contexts/databaseServerConnect/useDatabaseServerConnect";
import useDatabaseSchemaContext from "../../contexts/databaseSchema/useDatabaseSchema";
import useDatabaseTreeState from "./useDatabaseTreeState";
import useContextMenuHandlers from "./useContextMenuHandlers";
import DatabaseContextMenu from "./DatabaseContextMenu";

export default function DatabaseTreeView() {
  const { databaseServerConnections } = useDatabaseConnectContext();

  const { databaseSchemas, isLoading } = useDatabaseSchemaContext();
  const { root } = useDatabaseTreeState(databaseSchemas, databaseServerConnections);
  const [contextMenuTarget, setContextMenuTarget] = useState(EmptyPosition);
  const [currentNode, setCurrentNode] = useState<TreeViewNodeData>();

  const handlers = useContextMenuHandlers({ root, setContextMenuTarget, setCurrentNode });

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
    </>
  );
}
