import Menus from "../../ui/contextMenu/Menus";
import { TreeViewNodeData } from "../../ui/treeView/TreeViewNodeData";
import { CoordPosition } from "../../types/coordPosition";
import { NodeType } from "./NodeType";
import { PiPlugsConnectedFill, PiRows } from "react-icons/pi";
import { BsFiletypeSql } from "react-icons/bs";
import { GrNewWindow, GrRefresh, GrTableAdd } from "react-icons/gr";
import { TbPlugConnected, TbPlugConnectedX, TbRowInsertBottom, TbTableExport, TbTablePlus, TbTrash } from "react-icons/tb";
import { RiFunctionAddFill, RiFunctionAddLine } from "react-icons/ri";
import { LuActivity, LuArrowRightLeft, LuCopy, LuDatabase, LuFileCode, LuFileSpreadsheet, LuFileUp, LuHash, LuListPlus, LuListX, LuNetwork, LuPackagePlus, LuPencil, LuTableProperties } from "react-icons/lu";
import useAuth from "../../contexts/auth/useAuth";
import useDatabaseServerConnectContext from "../../contexts/databaseServerConnect/useDatabaseServerConnect";
import { findFirstParentOfType } from "../../ui/treeView/treeViewUtils";
import { dialectOf, featuresOf } from "../connect/connectionFeatures";
import { changesDocuments, convertsObjects } from "../../models/connect/sqlDialect";
import type { ImportFileKind } from "../../models/csvImport/csvImport";
import { copyTargetsFor, type CopyDestination } from "../tableCopy/tableCopyForm";
import { convertTargetsFor } from "../objectConversion/convertForm";
import type { ObjectKind } from "../../models/objectConversion/objectConversion";
import { tableItemText, treeMenuItems, TreeMenuItem } from "./menuItems";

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
    handleCopyTable: (node: TreeViewNodeData | undefined, destination: CopyDestination) => void;
    handleCopyTables: (node: TreeViewNodeData | undefined) => void;
    handleConvert: (node: TreeViewNodeData | undefined) => void;
    handleImport: (node: TreeViewNodeData | undefined, fileKind: ImportFileKind) => void;
    handleDropTable: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshProcedures: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshFunctions: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryCreateStoredProcedureScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryProcedureDefinition: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryViewDefinition: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshViews: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshPackages: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryPackageDefinition: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryCreatePackageScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryDropPackageScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryCreateFunctionScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryCreateViewScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryDropProcedureScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleQueryDropViewScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshTable: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleCountDocuments: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRenameTableScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleCreateNewIndex: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleIndexDefinition: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleDropIndexScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleCreateNewDatabase: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRenameDatabaseScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleDropDatabaseScript: (node: TreeViewNodeData | undefined) => Promise<void>;
    handleRefreshDatabases: (node: TreeViewNodeData | undefined) => Promise<void>;
  };
}

// The types that have the entry DropScript.
const DROP_WORDS: Partial<Record<NodeType, string>> = {
  [NodeType.StoredProcedure]: 'Procedure',
  [NodeType.Function]: 'Function',
  [NodeType.Package]: 'Package',
  [NodeType.View]: 'View',
};

export default function DatabaseContextMenu({ targetPosition, currentNode, isLoading, handlers }: DatabaseContextMenuProps) {
  const currentNodeType = currentNode?.type as NodeType;
  // Off for demo guests: they share one database role, so each would see the others' queries (the API refuses too).
  const { user, settings } = useAuth();
  const isGuest = !!user?.guest;
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  // The server node's id is the connection's id.
  const connectionId = currentNode ? findFirstParentOfType(currentNode, NodeType.Server)?.id ?? '' : '';
  // Only what the connection's server type can do (features in the connect result) and the user may do.
  const dialect = dialectOf(databaseServerConnections, connectionId);
  const hasDocuments = changesDocuments(dialect);
  const queryIcon = hasDocuments ? <LuFileCode /> : <BsFiletypeSql />;
  const hasOtherServer = copyTargetsFor('OtherServer', databaseServerConnections, connectionId, isGuest).length > 0;
  // Not for demo guests (the API answers 403), only where the server has an AI assistant, and not of Oracle yet.
  const canConvert = !isGuest && settings?.assistant != null && convertsObjects(dialect);
  const entries = treeMenuItems(currentNodeType, featuresOf(databaseServerConnections, connectionId), isGuest, hasOtherServer, hasDocuments, canConvert);
  const objectKind: ObjectKind = currentNodeType === NodeType.View ? 'View' : currentNodeType === NodeType.StoredProcedure ? 'Procedure' : 'Function';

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
            icon={queryIcon}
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
      case 'CopyTables':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuCopy />} onClick={() => handlers.handleCopyTables(currentNode)}>
            Copy Tables…
          </Menus.MenuItem>
        );
      case 'CreateNewDatabase':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuDatabase />} onClick={() => handlers.handleCreateNewDatabase(currentNode)}>
            Create New Database
          </Menus.MenuItem>
        );
      case 'RenameDatabaseScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuPencil />} onClick={() => handlers.handleRenameDatabaseScript(currentNode)}>
            Rename Database Script
          </Menus.MenuItem>
        );
      case 'DropDatabaseScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<TbTrash />} onClick={() => handlers.handleDropDatabaseScript(currentNode)}>
            Drop Database Script
          </Menus.MenuItem>
        );
      case 'CreateNewTable':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<GrTableAdd />} onClick={() => handlers.handleCreateNewTable(currentNode)}>
            {tableItemText(item, hasDocuments)}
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
                case NodeType.Databases: return handlers.handleRefreshDatabases(currentNode);
                case NodeType.Tables: return handlers.handleRefreshTables(currentNode);
                case NodeType.Table: return handlers.handleRefreshTable(currentNode);
                case NodeType.StoredProcedures: return handlers.handleRefreshProcedures(currentNode);
                case NodeType.Functions: return handlers.handleRefreshFunctions(currentNode);
                case NodeType.Packages: return handlers.handleRefreshPackages(currentNode);
                default: return handlers.handleRefreshViews(currentNode);
              }
            }}>
            Refresh
          </Menus.MenuItem>
        );
      case 'SelectTop100':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<PiRows />} onClick={() => handlers.handleSelectTop100Records(currentNode)}>
            {tableItemText(item, hasDocuments)}
          </Menus.MenuItem>
        );
      case 'SelectAll':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<PiRows />} onClick={() => handlers.handleSelectAllRecords(currentNode)}>
            {tableItemText(item, hasDocuments)}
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
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuCopy />} onClick={() => handlers.handleCopyTable(currentNode, 'SameServer')}>
            Copy Table…
          </Menus.MenuItem>
        );
      case 'CopyTableToServer':
        return (
          <Menus.MenuItem key={item} disabled={isLoading || !hasOtherServer} icon={<TbTableExport />} onClick={() => handlers.handleCopyTable(currentNode, 'OtherServer')}>
            Copy Table to Another Server…
          </Menus.MenuItem>
        );
      case 'CreateTableScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<TbTablePlus />} onClick={() => handlers.handleCreateTableScript(currentNode)}>
            {tableItemText(item, hasDocuments)}
          </Menus.MenuItem>
        );
      case 'DropTableScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<TbTrash />} onClick={() => handlers.handleDropTable(currentNode)}>
            {tableItemText(item, hasDocuments)}
          </Menus.MenuItem>
        );
      case 'InsertRowsScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<TbRowInsertBottom />} onClick={() => handlers.handleInsertTableScript(currentNode)}>
            {tableItemText(item, hasDocuments)}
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
      case 'CreateNewPackage':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuPackagePlus />} onClick={() => handlers.handleQueryCreatePackageScript(currentNode)}>
            Create New Package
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
            icon={queryIcon}
            onClick={() => {
              switch (currentNodeType) {
                case NodeType.View: return handlers.handleQueryViewDefinition(currentNode);
                case NodeType.Package: return handlers.handleQueryPackageDefinition(currentNode);
                default: return handlers.handleQueryProcedureDefinition(currentNode);
              }
            }}>
            Query Definition
          </Menus.MenuItem>
        );
      case 'ConvertObject':
        return (
          <Menus.MenuItem
            key={item}
            disabled={isLoading || convertTargetsFor(databaseServerConnections, connectionId, objectKind).length === 0}
            icon={<LuArrowRightLeft />}
            onClick={() => handlers.handleConvert(currentNode)}>
            Convert to…
          </Menus.MenuItem>
        );
      case 'DropScript':
        return (
          <Menus.MenuItem
            key={item}
            disabled={isLoading}
            icon={<TbTrash />}
            onClick={() => {
              switch (currentNodeType) {
                case NodeType.View: return handlers.handleQueryDropViewScript(currentNode);
                case NodeType.Package: return handlers.handleQueryDropPackageScript(currentNode);
                default: return handlers.handleQueryDropProcedureScript(currentNode);
              }
            }}>
            Drop {DROP_WORDS[currentNodeType]} Script
          </Menus.MenuItem>
        );
      case 'CountDocuments':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuHash />} onClick={() => handlers.handleCountDocuments(currentNode)}>
            Count Documents
          </Menus.MenuItem>
        );
      case 'RenameScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuPencil />} onClick={() => handlers.handleRenameTableScript(currentNode)}>
            Rename Collection Script
          </Menus.MenuItem>
        );
      case 'CreateNewIndex':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuListPlus />} onClick={() => handlers.handleCreateNewIndex(currentNode)}>
            Create New Index
          </Menus.MenuItem>
        );
      case 'CreateIndexScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuListPlus />} onClick={() => handlers.handleIndexDefinition(currentNode)}>
            Create Index Script
          </Menus.MenuItem>
        );
      case 'DropIndexScript':
        return (
          <Menus.MenuItem key={item} disabled={isLoading} icon={<LuListX />} onClick={() => handlers.handleDropIndexScript(currentNode)}>
            Drop Index Script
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
