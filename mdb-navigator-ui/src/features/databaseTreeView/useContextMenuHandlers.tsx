import { useCallback } from "react";
import { TreeViewNodeData } from "../../ui/treeView/TreeViewNodeData";
import { CoordPosition, EmptyPosition } from "../../types/coordPosition";
import { findFirstParentOfType, findNode } from "../../ui/treeView/treeViewUtils";
import { getDatabaseParentNode, getNodeHierarchy, getServerNodeFromDatabaseNode, hasLoaderNode } from "./databaseTreeViewUtils";
import { NodeType } from "./NodeType";
import { treeMenuItems } from "./menuItems";
import { databaseForScript } from "./databaseForScript";
import { dialectOf, featuresOf } from "../connect/connectionFeatures";
import { changesDocuments, newObjectSchema } from "../../models/connect/sqlDialect";
import { invalidateCompletionSchema } from "../databaseCommand/completion/completionSchemaCache";
import useAuth from "../../contexts/auth/useAuth";
import useDatabaseSchemaContext from "../../contexts/databaseSchema/useDatabaseSchema";
import useCommandQueryContext from "../../contexts/commandQuery/useCommandQueryContext";
import useDatabaseConnectContext from "../../contexts/databaseServerConnect/useDatabaseServerConnect";
import useWorkspaceViews from "../../contexts/workspaceViews/useWorkspaceViews";
import { viewInputFor } from "../workspace/viewSources";
import type { CopyDestination } from "../tableCopy/tableCopyForm";
import type { TableRef } from "../../models/tableCopy/tableCopy";
import type { CopyTablesSource } from "../../models/tableCopy/tableCopyBatch";
import type { ConvertSource } from "../../models/objectConversion/objectConversion";
import type { ImportCsvTarget, ImportFileKind } from "../../models/csvImport/csvImport";
import { openDatabaseOf } from "../../models/connect/connectedResult";

interface UseContextMenuHandlersProps {
  root: TreeViewNodeData | null;
  setContextMenuTarget: (target: CoordPosition) => void;
  setCurrentNode: (node: TreeViewNodeData | undefined) => void;
  // Opens the Copy Table dialog for this table, on its own server or to another one (the tree view renders it).
  openCopyTable: (copy: { source: TableRef; destination: CopyDestination }) => void;
  // Opens the Copy Tables dialog for the tables of this database (the tree view renders it).
  openCopyTables: (source: CopyTablesSource) => void;
  // Opens the Import CSV dialog (the tree view renders it).
  openImportCsv: (target: ImportCsvTarget) => void;
  // Opens the Convert to… dialog for this procedure, function or view (the tree view renders it).
  openConvert: (source: ConvertSource) => void;
}

export default function useContextMenuHandlers({
  root,
  setContextMenuTarget,
  setCurrentNode,
  openCopyTable,
  openCopyTables,
  openImportCsv,
  openConvert,
}: UseContextMenuHandlersProps) {

  const {
    databaseServerConnections,
    connectNewDatabase,
    disconnect,
    promptReconnectWithSettings
  } = useDatabaseConnectContext();

  const {
    databaseSchemas,
    fetchDatabases,
    fetchTables,
    fetchTableDefinition,
    fetchStoredProcedures,
    fetchFunctions,
    fetchPackages,
    fetchViews,
    resetTables,
    resetStoredProcedures,
    resetFunctions,
    resetPackages,
    resetViews,
  } = useDatabaseSchemaContext();

  const {
    rememberTreeDatabase,
    queryCommandGetTopNTableRecords,
    queryForDatabase,
    queryCommandProcedureDefinition,
    queryCommandCreateStoredProcedureScript,
    queryCommandPackageDefinition,
    queryCommandCreatePackageScript,
    queryCommandDropPackageScript,
    queryCommandViewDefinition,
    queryCommandCreateNewTableScript,
    queryCommandCreateTableScript,
    queryCommandInsertTableScript,
    queryCommandDropTableScript,
    queryCommandCreateFunctionScript,
    queryCommandCreateViewScript,
    queryCommandDropProcedureScript,
    queryCommandDropViewScript,
    queryCommandCountDocuments,
    queryCommandRenameTableScript,
    queryCommandCreateNewIndexScript,
    queryCommandIndexDefinition,
    queryCommandDropIndexScript,
    queryCommandCreateDatabaseScript,
    queryCommandRenameDatabaseScript,
    queryCommandDropDatabaseScript
  } = useCommandQueryContext();

  const { openWorkspaceView } = useWorkspaceViews();

  // Off for demo guests, as in DatabaseContextMenu.
  const { user } = useAuth();

  function handleOnNodeClick(node: TreeViewNodeData, e: CoordPosition) {
    setCurrentNode(node);
    // The menu opens only when the node has an item. For a node without any (a folder such as Columns, a
    // column, an index of a table, a constraint, a loading or error row, and for a server type without the Scripts feature also a
    // table, view, procedure or function) no position is kept: an empty menu would take the focus and offer nothing, and a
    // position kept with nothing shown would open a menu there later, when the connection's features change (a
    // disconnected connection hides nothing). The same call as DatabaseContextMenu's.
    const connectionId = findFirstParentOfType(node, NodeType.Server)?.id ?? '';
    const hasDocuments = changesDocuments(dialectOf(databaseServerConnections, connectionId));
    const hasItems = treeMenuItems(node.type as NodeType, featuresOf(databaseServerConnections, connectionId), !!user?.guest, false, hasDocuments).length > 0;
    setContextMenuTarget(hasItems ? e : EmptyPosition);

    // A click on a database or anything inside it: the empty workspace's "New query" opens there (NoQueryOpen).
    const nodes = getNodeHierarchy(node);
    if (nodes) {
      rememberTreeDatabase(nodes.serverNode.id, nodes.databaseNode.nodeName);
    }
  }

  async function handleExpand(id: string, expanded: boolean) {
    if (!root) {
      return;
    }

    const targetNode = findNode(root, id);
    if (targetNode && expanded) {
      if (hasLoaderNode(targetNode)) {
        const databaseNode = getDatabaseParentNode(targetNode);
        const serverNode = getServerNodeFromDatabaseNode(databaseNode!);

        if (databaseNode && serverNode) {
          switch (targetNode.type) {
          case NodeType.Tables:
            await fetchTables(serverNode.id, databaseNode.nodeName);
            break;
          case NodeType.Table:
            if(targetNode.metaData && typeof targetNode.metaData === "string") {
              await fetchTableDefinition(serverNode.id, databaseNode.nodeName, targetNode.metaData, targetNode.nodeName);
            }
            break;
          case NodeType.StoredProcedures:
            await fetchStoredProcedures(serverNode.id, databaseNode.nodeName);
            break;
          case NodeType.Functions:
            await fetchFunctions(serverNode.id, databaseNode.nodeName);
            break;
          case NodeType.Packages:
            await fetchPackages(serverNode.id, databaseNode.nodeName);
            break;
          case NodeType.Views:
            await fetchViews(serverNode.id, databaseNode.nodeName);
            break;
          default:
            break;
          }
        }
      }
    }
  }

  function handleNewServerConnection(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);

    if (targetNode) {
      connectNewDatabase();
    }
  }

  function handleDisconnect(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    if (targetNode) {
      // disconnect reports failures through the connect context's error state.
      void disconnect(targetNode.id);
    }
  }

  function handleReconnect(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    if (targetNode) {
      promptReconnectWithSettings(targetNode.id);
    }
  }

  // One Activity tab per server; asking again shows the one that is open.
  function handleServerActivity(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    if (targetNode) {
      const connectionId = targetNode.id;
      openWorkspaceView(viewInputFor({ kind: 'activity', connectionId }));
    }
  }

  function handleNewQueryForDatabase(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);

    if (targetNode) {
      const serverNode = getServerNodeFromDatabaseNode(targetNode);

      if (serverNode) {
        queryForDatabase(serverNode?.id, targetNode.nodeName, targetNode?.metaData || "");
      }
    }
  }

  // The diagram is a tab of its own (a workspace view); asking again shows the tab that is open.
  function handleShowDiagram(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);

    if (targetNode) {
      const serverNode = getServerNodeFromDatabaseNode(targetNode);

      if (serverNode) {
        const connectionId = serverNode.id;
        const databaseName = targetNode.nodeName;
        openWorkspaceView(viewInputFor({ kind: 'diagram', connectionId, databaseName }));
      }
    }
  }

  async function handleSelectTop100Records(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    await selectTopNRecords(targetNode, 100);
  }

  async function handleSelectAllRecords(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    await selectTopNRecords(targetNode, -1);
  }

  // Edit Data is a tab of its own (a workspace view), one per table; asking again shows the tab that is open.
  function handleEditTableData(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);

    if (!targetNode) {
      return;
    }

    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      const connectionId = nodes.serverNode.id;
      const databaseName = nodes.databaseNode.nodeName;
      const schema = targetNode.metaData || "";
      const table = targetNode.nodeName;
      openWorkspaceView(viewInputFor({ kind: 'tableData', connectionId, databaseName, schema, table }));
    }
  }

  function handleCopyTable(targetNode: TreeViewNodeData | undefined, destination: CopyDestination) {
    setContextMenuTarget(EmptyPosition);

    if (!targetNode) {
      return;
    }

    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      openCopyTable({
        source: {
          connectionId: nodes.serverNode.id,
          databaseName: nodes.databaseNode.nodeName,
          schema: targetNode.metaData || "",
          table: targetNode.nodeName,
        },
        destination,
      });
    }
  }

  // From a database's menu, or its Tables node's.
  function handleCopyTables(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);

    if (!targetNode) {
      return;
    }

    if ((targetNode.type as NodeType) === NodeType.Database) {
      const serverNode = getServerNodeFromDatabaseNode(targetNode);
      if (serverNode) {
        openCopyTables({ connectionId: serverNode.id, databaseName: targetNode.nodeName });
      }
      return;
    }

    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      openCopyTables({ connectionId: nodes.serverNode.id, databaseName: nodes.databaseNode.nodeName });
    }
  }

  // Of a procedure, function or view.
  function handleConvert(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);

    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      const type = targetNode.type as NodeType;
      openConvert({
        connectionId: nodes.serverNode.id,
        databaseName: nodes.databaseNode.nodeName,
        schema: targetNode.metaData || "",
        name: targetNode.nodeName,
        kind: type === NodeType.View ? 'View' : type === NodeType.StoredProcedure ? 'Procedure' : 'Function',
      });
    }
  }

  // A table's menu imports into that table; the Tables node's menu makes a new table (no schema or table yet).
  function handleImport(targetNode: TreeViewNodeData | undefined, fileKind: ImportFileKind) {
    setContextMenuTarget(EmptyPosition);

    if (!targetNode) {
      return;
    }

    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      const isTable = (targetNode.type as NodeType) === NodeType.Table;
      openImportCsv({
        connectionId: nodes.serverNode.id,
        databaseName: nodes.databaseNode.nodeName,
        schema: isTable ? targetNode.metaData || "" : null,
        table: isTable ? targetNode.nodeName : null,
        fileKind,
      });
    }
  }

  async function selectTopNRecords(targetNode: TreeViewNodeData | undefined, recordsNumber: number) {
    if (!targetNode) {
      return;
    }

    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      await queryCommandGetTopNTableRecords(
        nodes.serverNode?.id || "",
        nodes.databaseNode.nodeName,
        targetNode.metaData || "",
        targetNode.nodeName || "",
        recordsNumber
      );
    }
  }

  function handleNewQueryForTables(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);

    if (!targetNode) {
      return;
    }

    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      queryForDatabase(
        nodes.serverNode?.id,
        nodes.databaseNode.nodeName,
        targetNode.metaData || ""
      );
    }
  }

  async function handleQueryProcedureDefinition(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await queryCommandProcedureDefinition(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        targetNode?.metaData || "",
        targetNode?.nodeName || ""
      );
    }
  }

  async function handleQueryCreateStoredProcedureScript(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await queryCommandCreateStoredProcedureScript(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        newObjectSchema(dialectOf(databaseServerConnections, nodes.serverNode.id), nodes.databaseNode.nodeName)
      );
    }
  }

  async function handleQueryCreateFunctionScript(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      await queryCommandCreateFunctionScript(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        newObjectSchema(dialectOf(databaseServerConnections, nodes.serverNode.id), nodes.databaseNode.nodeName)
      );
    }
  }

  async function handleQueryViewDefinition(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await queryCommandViewDefinition(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        targetNode?.metaData || "",
        targetNode?.nodeName
      );
    }
  }

  async function handleQueryCreateViewScript(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      await queryCommandCreateViewScript(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        newObjectSchema(dialectOf(databaseServerConnections, nodes.serverNode.id), nodes.databaseNode.nodeName)
      );
    }
  }

  async function handleRefreshProcedures(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      resetStoredProcedures(nodes.serverNode.id, nodes.databaseNode.nodeName);
      await fetchStoredProcedures(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName
      );
    }
  }

  async function handleQueryDropProcedureScript(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await queryCommandDropProcedureScript(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        targetNode?.metaData || "",
        targetNode?.nodeName
      );
    }
  }

  async function handleRefreshFunctions(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      resetFunctions(nodes.serverNode.id, nodes.databaseNode.nodeName);
      await fetchFunctions(nodes.serverNode.id, nodes.databaseNode.nodeName);
    }
  }

  async function handleCreateNewTable(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      await queryCommandCreateNewTableScript(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        newObjectSchema(dialectOf(databaseServerConnections, nodes.serverNode.id), nodes.databaseNode.nodeName)
      );
    }
  }

   async function handleCreateTableScript(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await queryCommandCreateTableScript(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        targetNode?.metaData || "",
        targetNode.nodeName
      );
    }
  }

  async function handleInsertTableScript(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await queryCommandInsertTableScript(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        targetNode?.metaData || "",
        targetNode.nodeName
      );
    }
  }

  async function handleRefreshTables(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      resetTables(nodes.serverNode.id, nodes.databaseNode.nodeName);
      invalidateCompletionSchema(nodes.serverNode.id, nodes.databaseNode.nodeName);
      await fetchTables(nodes.serverNode.id, nodes.databaseNode.nodeName);
    }
  }

  // A collection's fields and indexes, read again in their place. As every Refresh of names here, also for the editor's list.
  async function handleRefreshTable(targetNode: TreeViewNodeData | undefined) {
    await withTable(targetNode, async (connectionId, databaseName, schema, table) => {
      invalidateCompletionSchema(connectionId, databaseName);
      await fetchTableDefinition(connectionId, databaseName, schema, table);
    });
  }

  // Of a view too.
  async function handleCountDocuments(targetNode: TreeViewNodeData | undefined) {
    await withTable(targetNode, queryCommandCountDocuments);
  }

  async function handleRenameTableScript(targetNode: TreeViewNodeData | undefined) {
    await withTable(targetNode, queryCommandRenameTableScript);
  }

  async function handleCreateNewIndex(targetNode: TreeViewNodeData | undefined) {
    await withTable(targetNode, queryCommandCreateNewIndexScript);
  }

  async function withTable(targetNode: TreeViewNodeData | undefined,
    act: (connectionId: string, databaseName: string, schema: string, table: string) => Promise<void>) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await act(nodes.serverNode.id, nodes.databaseNode.nodeName, targetNode.metaData || "", targetNode.nodeName);
    }
  }

  async function handleIndexDefinition(targetNode: TreeViewNodeData | undefined) {
    await withIndex(targetNode, queryCommandIndexDefinition);
  }

  async function handleDropIndexScript(targetNode: TreeViewNodeData | undefined) {
    await withIndex(targetNode, queryCommandDropIndexScript);
  }

  async function withIndex(targetNode: TreeViewNodeData | undefined,
    act: (connectionId: string, databaseName: string, schema: string, table: string, index: string) => Promise<void>) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    const table = targetNode && findFirstParentOfType(targetNode, NodeType.Table);
    if (nodes && table) {
      await act(nodes.serverNode.id, nodes.databaseNode.nodeName, table.metaData || "", table.nodeName, targetNode.nodeName);
    }
  }

  async function handleDropTable(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);

    if (!targetNode) {
      return;
    }

    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      await queryCommandDropTableScript(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        targetNode.metaData || "",
        targetNode.nodeName
      );
    }
  }

  async function handleQueryPackageDefinition(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await queryCommandPackageDefinition(nodes.serverNode.id, nodes.databaseNode.nodeName, targetNode.metaData || "", targetNode.nodeName);
    }
  }

  async function handleQueryCreatePackageScript(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      const { id } = nodes.serverNode;
      await queryCommandCreatePackageScript(id, nodes.databaseNode.nodeName, newObjectSchema(dialectOf(databaseServerConnections, id), nodes.databaseNode.nodeName));
    }
  }

  async function handleQueryDropPackageScript(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await queryCommandDropPackageScript(nodes.serverNode.id, nodes.databaseNode.nodeName, targetNode.metaData || "", targetNode.nodeName);
    }
  }

  async function handleRefreshPackages(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      resetPackages(nodes.serverNode.id, nodes.databaseNode.nodeName);
      invalidateCompletionSchema(nodes.serverNode.id, nodes.databaseNode.nodeName);
      await fetchPackages(nodes.serverNode.id, nodes.databaseNode.nodeName);
    }
  }

  async function handleRefreshViews(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes) {
      resetViews(nodes.serverNode.id, nodes.databaseNode.nodeName);
      invalidateCompletionSchema(nodes.serverNode.id, nodes.databaseNode.nodeName);
      await fetchViews(nodes.serverNode.id, nodes.databaseNode.nodeName);
    }
  }

  async function handleQueryDropViewScript(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const nodes = getNodeHierarchy(targetNode);
    if (nodes && targetNode) {
      await queryCommandDropViewScript(
        nodes.serverNode.id,
        nodes.databaseNode.nodeName,
        targetNode?.metaData || "",
        targetNode?.nodeName
      );
    }
  }

  // Of the Databases folder.
  async function handleCreateNewDatabase(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const connectionId = targetNode && findFirstParentOfType(targetNode, NodeType.Server)?.id;
    if (connectionId) {
      await queryCommandCreateDatabaseScript(connectionId, databaseToOpen(connectionId, null));
    }
  }

  async function handleRenameDatabaseScript(targetNode: TreeViewNodeData | undefined) {
    await withDatabase(targetNode, queryCommandRenameDatabaseScript);
  }

  async function handleDropDatabaseScript(targetNode: TreeViewNodeData | undefined) {
    await withDatabase(targetNode, queryCommandDropDatabaseScript);
  }

  async function withDatabase(targetNode: TreeViewNodeData | undefined,
    act: (connectionId: string, database: string, name: string) => Promise<void>) {
    setContextMenuTarget(EmptyPosition);
    const connectionId = targetNode && getServerNodeFromDatabaseNode(targetNode)?.id;
    if (connectionId) {
      await act(connectionId, databaseToOpen(connectionId, targetNode.nodeName), targetNode.nodeName);
    }
  }

  // target: the database the script is about, which the script's tab must not be in.
  function databaseToOpen(connectionId: string, target: string | null): string {
    const databases = databaseSchemas?.find(s => s.connectionId === connectionId)?.databasesDetails?.databases.map(db => db.name) ?? [];
    const connected = databaseServerConnections.find(c => c.connectedResult?.connectionId === connectionId)?.connectedResult;
    return databaseForScript(target, databases, openDatabaseOf(connected), dialectOf(databaseServerConnections, connectionId).serverDatabase);
  }

  // Reads the list again; what is loaded and open stays (the reducer).
  async function handleRefreshDatabases(targetNode: TreeViewNodeData | undefined) {
    setContextMenuTarget(EmptyPosition);
    const connectionId = targetNode && findFirstParentOfType(targetNode, NodeType.Server)?.id;
    if (connectionId) {
      await fetchDatabases(connectionId);
    }
  }

  const handleCloseContextMenu = useCallback(() => {
    setContextMenuTarget(EmptyPosition);
  }, [setContextMenuTarget]);

  return {
    handleOnNodeClick,
    handleExpand,
    handleNewServerConnection,
    handleDisconnect,
    handleReconnect,
    handleServerActivity,
    handleNewQueryForDatabase,
    handleShowDiagram,
    handleSelectTop100Records,
    handleSelectAllRecords,
    handleEditTableData,
    handleCopyTable,
    handleCopyTables,
    handleConvert,
    handleImport,
    handleNewQueryForTables,
    handleQueryProcedureDefinition,
    handleQueryCreateStoredProcedureScript,
    handleQueryCreateFunctionScript,
    handleQueryViewDefinition,
    handleQueryCreateViewScript,
    handleRefreshProcedures,
    handleRefreshFunctions,
    handleCreateNewTable,
    handleCreateTableScript,
    handleInsertTableScript,
    handleRefreshTables,
    handleDropTable,
    handleRefreshPackages,
    handleQueryPackageDefinition,
    handleQueryCreatePackageScript,
    handleQueryDropPackageScript,
    handleRefreshViews,
    handleQueryDropProcedureScript,
    handleQueryDropViewScript,
    handleRefreshTable,
    handleCountDocuments,
    handleRenameTableScript,
    handleCreateNewIndex,
    handleIndexDefinition,
    handleDropIndexScript,
    handleCreateNewDatabase,
    handleRenameDatabaseScript,
    handleDropDatabaseScript,
    handleRefreshDatabases,
    handleCloseContextMenu
  };
}
