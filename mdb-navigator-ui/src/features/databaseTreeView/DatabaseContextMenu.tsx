import Menus from "../../ui/contextMenu/Menus";
import { TreeViewNodeData } from "../../ui/treeView/TreeViewNodeData";
import { CoordPosition } from "../../types/coordPosition";
import { NodeType } from "./NodeType";
import { PiPlugsConnectedFill, PiRows } from "react-icons/pi";
import { BsFiletypeSql } from "react-icons/bs";
import { GrNewWindow, GrRefresh, GrTableAdd } from "react-icons/gr";
import { TbPlugConnected, TbPlugConnectedX, TbRowInsertBottom, TbTablePlus, TbTrash } from "react-icons/tb";
import { RiFunctionAddFill, RiFunctionAddLine } from "react-icons/ri";
import { LuActivity, LuCopy, LuFileSpreadsheet, LuFileUp, LuNetwork, LuTableProperties } from "react-icons/lu";
import useAuth from "../../contexts/auth/useAuth";
import useDatabaseServerConnectContext from "../../contexts/databaseServerConnect/useDatabaseServerConnect";
import { findFirstParentOfType } from "../../ui/treeView/treeViewUtils";
import { featuresOf } from "../connect/connectionFeatures";
import type { ImportFileKind } from "../../models/csvImport/csvImport";
import { copyTargetConnections } from "../tableCopy/tableCopyForm";
import { treeMenuItems, TreeMenuItem } from "./menuItems";

interface DatabaseContextMenuProps {
  targetPosition: CoordPosition;
  currentNode: TreeViewNodeData | undefined;
  isLoading: boolean;
  handlers: {
    handleCloseContextMenu: () => void;
    handleNewServerConnection: (node: TreeViewNodeData | undefined) => void;
    handleDisconnect: (node: TreeViewNodeData | undefined) => void;
    handleReconnect: (node: TreeViewNodeData | undefined) => void;
    handleServerActivity: (node: TreeViewNodeData | undefined) => void;
    handleNewQueryForDatabase: (node: TreeViewNodeData | undefined) => void;
    handleShowDiagram: (node: TreeViewNodeData | undefined) => void;
    handleCreateNewTable: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleCreateTableScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleNewQueryForTables: (node: TreeViewNodeData | undefined) => void;
    handleInsertTableScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshTables: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleSelectTop100Records: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleSelectAllRecords: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleEditTableData: (node: TreeViewNodeData | undefined) => void;
    handleCopyTable: (node: TreeViewNodeData | undefined) => void;
    handleImport: (node: TreeViewNodeData | undefined, fileKind: ImportFileKind) => void;
    handleDropTable: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshProcedures: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshFunctions: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryCreateStoredProcedureScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryProcedureDefinition: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryViewDefinition: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshViews: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryCreateFunctionScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryCreateViewScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryDropProcedureScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryDropViewScript: (node: TreeViewNodeData | undefined) => Promise<void>;
  };
}

export default function DatabaseContextMenu({ targetPosition, currentNode, isLoading, handlers }: DatabaseContextMenuProps) {
  const currentNodeType = currentNode?.type as NodeType;
  // Off for demo guests: they share one database role, so each would see the others' queries (the API refuses too).
  const { user } = useAuth();
  const isGuest = !!user?.guest;
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  // The server node's id is the connection's id.
  const connectionId = currentNode ? findFirstParentOfType(currentNode, NodeType.Server)?.id ?? '' : '';
  // Only what the connection's server type can do (features in the connect result) and the user may do.
  const hasCopyTarget = copyTargetConnections(databaseServerConnections, connectionId, isGuest).length > 0;
  const entries = treeMenuItems(currentNodeType, featuresOf(databaseServerConnections, connectionId), isGuest, isGuest && hasCopyTarget, !isGuest && hasCopyTarget);

  // A node without any item has no menu. handleOnNodeClick already keeps no position for it; this covers the moment
  // the features change while a menu is open.
  if (entries.length === 0) {
    return null;
  }

  function renderItem(item: TreeMenuItem) {
    switch (item) {
      case 'NewConnection':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<PiPlugsConnectedFill />} onClick={() => handlers.handleNewServerConnection(currentNode)}>
            New Connection
          </Menus.MenuItem>
        );
      case 'Disconnect':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<TbPlugConnectedX />} onClick={() => handlers.handleDisconnect(currentNode)}>
            Disconnect
          </Menus.MenuItem>
        );
      case 'Reconnect':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<TbPlugConnected />} onClick={() => handlers.handleReconnect(currentNode)}>
            Reconnect
          </Menus.MenuItem>
        );
      case 'ServerActivity':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuActivity />} onClick={() => handlers.handleServerActivity(currentNode)}>
            Server activity
          </Menus.MenuItem>
        );
      case 'NewQuery':
        return (
          <Menus.MenuItem
            key={item}
            disabled={isLoading}
            icon={<BsFiletypeSql />}
            onClick={() => currentNodeType === NodeType.Database
              ? handlers.handleNewQueryForDatabase(currentNode)
              : handlers.handleNewQueryForTables(currentNode)}>
            New Query for this database
          </Menus.MenuItem>
        );
      case 'ShowDiagram':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuNetwork />} onClick={() => handlers.handleShowDiagram(currentNode)}>
            Show diagram
          </Menus.MenuItem>
        );
      case 'CreateNewTable':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<GrTableAdd />} onClick={() => handlers.handleCreateNewTable(currentNode)}>
            Create New Table
          </Menus.MenuItem>
        );
      case 'ImportCsv':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuFileUp />} onClick={() => handlers.handleImport(currentNode, 'csv')}>
            Import CSV…
          </Menus.MenuItem>
        );
      case 'ImportExcel':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuFileSpreadsheet />} onClick={() => handlers.handleImport(currentNode, 'excel')}>
            Import Excel…
          </Menus.MenuItem>
        );
      case 'Refresh':
        return (
          <Menus.MenuItem
            key={item}
            disabled={isLoading}
            icon={<GrRefresh />}
            onClick={() => {
              switch (currentNodeType) {
                case NodeType.Tables: return handlers.handleRefreshTables(currentNode);
                case NodeType.StoredProcedures: return handlers.handleRefreshProcedures(currentNode);
                case NodeType.Functions: return handlers.handleRefreshFunctions(currentNode);
                default: return handlers.handleRefreshViews(currentNode);
              }
            }}>
            Refresh
          </Menus.MenuItem>
        );
      case 'SelectTop100':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<PiRows />} onClick={() => handlers.handleSelectTop100Records(currentNode)}>
            Select TOP 100 Records
          </Menus.MenuItem>
        );
      case 'SelectAll':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<PiRows />} onClick={() => handlers.handleSelectAllRecords(currentNode)}>
            Select All Records
          </Menus.MenuItem>
        );
      case 'EditData':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuTableProperties />} onClick={() => handlers.handleEditTableData(currentNode)}>
            Edit Data
          </Menus.MenuItem>
        );
      case 'CopyTable':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuCopy />} onClick={() => handlers.handleCopyTable(currentNode)}>
            Copy Table…
          </Menus.MenuItem>
        );
      case 'CreateTableScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<TbTablePlus />} onClick={() => handlers.handleCreateTableScript(currentNode)}>
            Create Table Script
          </Menus.MenuItem>
        );
      case 'DropTableScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<TbTrash />} onClick={() => handlers.handleDropTable(currentNode)}>
            Drop Table Script
          </Menus.MenuItem>
        );
      case 'InsertRowsScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<TbRowInsertBottom />} onClick={() => handlers.handleInsertTableScript(currentNode)}>
            Insert Table Rows Script
          </Menus.MenuItem>
        );
      case 'CreateNewProcedure':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<RiFunctionAddFill />} onClick={() => handlers.handleQueryCreateStoredProcedureScript(currentNode)}>
            Create New Procedure
          </Menus.MenuItem>
        );
      case 'CreateNewFunction':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<RiFunctionAddLine />} onClick={() => handlers.handleQueryCreateFunctionScript(currentNode)}>
            Create New Function
          </Menus.MenuItem>
        );
      case 'CreateNewView':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<GrNewWindow />} onClick={() => handlers.handleQueryCreateViewScript(currentNode)}>
            Create New View
          </Menus.MenuItem>
        );
      case 'QueryDefinition':
        return (
          <Menus.MenuItem
            key={item}
            disabled={isLoading}
            icon={<BsFiletypeSql />}
            onClick={() => currentNodeType === NodeType.View
              ? handlers.handleQueryViewDefinition(currentNode)
              : handlers.handleQueryProcedureDefinition(currentNode)}>
            Query Definition
          </Menus.MenuItem>
        );
      case 'DropScript':
        return (
          <Menus.MenuItem
            key={item}
            disabled={isLoading}
            icon={<TbTrash />}
            onClick={() => currentNodeType === NodeType.View
              ? handlers.handleQueryDropViewScript(currentNode)
              : handlers.handleQueryDropProcedureScript(currentNode)}>
            Drop {currentNodeType === NodeType.View ? 'View' : currentNodeType === NodeType.StoredProcedure ? 'Procedure' : 'Function'} Script
          </Menus.MenuItem>
        );
    }
  }

  return (
    <Menus
      targetPosition={targetPosition}
      id="DatabaseMenu"
      label={currentNode ? `${currentNode.nodeName} actions` : 'Actions'}
      clickedOutside={handlers.handleCloseContextMenu}>
      {entries.map((entry, i) => entry === 'Separator'
        ? <Menus.MenuItemSeparator key={`separator-${i}`} />
        : renderItem(entry))}
    </Menus>
  );
}
