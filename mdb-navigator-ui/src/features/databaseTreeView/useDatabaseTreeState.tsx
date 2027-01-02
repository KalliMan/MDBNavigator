import { useEffect, useState } from "react";
import { TreeViewNodeData } from "../../ui/treeView/TreeViewNodeData";
import { DatabaseSchema } from "../../contexts/databaseSchema/DatabaseSchemaReducer";
import {
  createDatabaseNode,
  createDatabasesFolderNode,
  createFunctionNode,
  createPackageNode,
  createServerNode,
  createServersNode,
  createStoredProcedureNode,
  createTableNode,
  createViewNode,
  createErrorNode,
  getFunctionsNode,
  getPackagesFolderNode,
  getStoredProceduresNode,
  getTablesFolderNode,
  getViewsFolderNode,
  createTableColumnsFolderNode,
  createTableIndexesFolderNode,
  createTableColumnNode,
  createCollectionFieldNode,
  createTableIndexNode,
  createTableConstraintsFolderNode,
  createTableConstraintNode,
} from "./databaseTreeViewUtils";
import { DatabaseServerConnection } from "../../contexts/databaseServerConnect/DatabaseServerConnectReducer";
import TableDefinition from "../../models/schema/table/tableDefinitionDetails";
import { hasSchemas, objectNames, ObjectNames, sqlDialect } from "../../models/connect/sqlDialect";
import { openDatabaseOf } from "../../models/connect/connectedResult";

export default function useDatabaseTreeState(
  databaseSchemas: DatabaseSchema[] | null,
  databaseServerConnections: DatabaseServerConnection[] | null,
) {
  const [root, setRoot] = useState<TreeViewNodeData | null>(null);

  useEffect(() => {
  if (!databaseServerConnections || databaseServerConnections.length === 0) {
    setRoot(null);
    return;
  }

  const serversRoot = createServersNode(true);
  serversRoot.nodes = [];

  databaseServerConnections.forEach((connection) => {
    const connectedResult = connection.connectedResult;
    if (!connectedResult) {
      return;
    }

    const { connectionId } = connectedResult;
    // MySQL, MariaDB and MongoDB: the schema of an object is its database, which the tree already shows.
    const dialect = sqlDialect(connectedResult.serverType);
    const showSchema = hasSchemas(dialect);
    const names = objectNames(dialect);
    const serverNode = createServerNode(connectionId, connection.name, true, connection.color);
    serversRoot.nodes!.push(serverNode);

    const schema = databaseSchemas?.find(
      (s) => s.connectionId === connectionId
    );

    if (!schema || !schema.databasesDetails) {
      return;
    }

    const databasesFolder = createDatabasesFolderNode(serverNode, true);
    serverNode.nodes!.push(databasesFolder);

    schema.databasesDetails.databases?.forEach((db) => {
      // The connection's default database starts expanded; mergeTreeState keeps the user's choice after that.
      const dbNode = createDatabaseNode(db.name, databasesFolder, db.name === openDatabaseOf(connectedResult), dialect);
      databasesFolder.nodes!.push(dbNode);

      // Tables --> TODDO Add the definition loading state
      const tablesFolder = getTablesFolderNode(dbNode);
      if (tablesFolder) {
        if (db.tablesDetails?.tables) {
          tablesFolder.nodes =
            db.tablesDetails.tables.map((t) => {
              const tableDefinitionDetails = db.tableDefinitionDetails?.find(td => td.databaseSchema === t.databaseSchema && td.name === t.name) || null;
              const recreateTableNode = createTableNode(t.databaseSchema, t.name, tablesFolder, tableDefinitionDetails === null, showSchema);

              if (tableDefinitionDetails && !tableDefinitionDetails.tableDefinitionError) {
                const definitionNodes = createTableDefinitionNodes(tableDefinitionDetails, recreateTableNode, names);
                recreateTableNode.nodes!.push(...definitionNodes);
              } else { if (tableDefinitionDetails && tableDefinitionDetails.tableDefinitionError) {
                const errorNode = createErrorNode(recreateTableNode, `Error loading ${names.table} definition: ${tableDefinitionDetails.tableDefinitionError}`);
                recreateTableNode.nodes = [errorNode];
              }}
              return recreateTableNode;
            }) ?? [];

        } else if (db.tablesError) {
          tablesFolder.nodes = [
            createErrorNode(tablesFolder, `Error loading ${names.tables.toLowerCase()}: ${db.tablesError}`),
          ];
        }
      }

      // Stored Procedures
      const spFolder = getStoredProceduresNode(dbNode);
      if (spFolder) {
        if (db.storedProceduresDetails?.procedures) {
          spFolder.nodes =
            db.storedProceduresDetails.procedures.map((p) =>
              createStoredProcedureNode(p.databaseSchema, p.name, spFolder, showSchema)
            ) ?? [];
        } else if (db.storedProceduresError) {
          spFolder.nodes = [
            createErrorNode(
              spFolder,
              `Error loading procedures: ${db.storedProceduresError}`
            ),
          ];
        }
      }

      // Functions
      const functionsFolder = getFunctionsNode(dbNode);
      if (functionsFolder) {
        if (db.functionsDetails?.procedures) {
          functionsFolder.nodes =
            db.functionsDetails.procedures.map((f) =>
              createFunctionNode(f.databaseSchema, f.name, functionsFolder, showSchema)
            ) ?? [];
        } else if (db.functionsError) {
          functionsFolder.nodes = [
            createErrorNode(
              functionsFolder,
              `Error loading functions: ${db.functionsError}`
            ),
          ];
        }
      }

      // Packages (Oracle)
      const packagesFolder = getPackagesFolderNode(dbNode);
      if (packagesFolder) {
        if (db.packagesDetails?.packages) {
          packagesFolder.nodes = db.packagesDetails.packages.map((p) =>
            createPackageNode(p.databaseSchema, p.name, packagesFolder, showSchema)
          );
        } else if (db.packagesError) {
          packagesFolder.nodes = [
            createErrorNode(packagesFolder, `Error loading packages: ${db.packagesError}`),
          ];
        }
      }

      // Views
      const viewsFolder = getViewsFolderNode(dbNode);
      if (viewsFolder) {
        if (db.viewsDetails?.views) {
          viewsFolder.nodes =
            db.viewsDetails.views.map((v) =>
              createViewNode(v.databaseSchema, v.name, viewsFolder, showSchema, v)
            ) ?? [];
        } else if (db.viewsError) {
          viewsFolder.nodes = [
            createErrorNode(viewsFolder, `Error loading views: ${db.viewsError}`),
          ];
        }
      }
    });
  });

  setRoot(serversRoot);
}, [databaseServerConnections, databaseSchemas]);


  function createTableDefinitionNodes(tableDefinitionDetails: TableDefinition, tableNode: TreeViewNodeData, names: ObjectNames): TreeViewNodeData[] {
    // Only a MongoDB collection has a sample size.
    const { sampleSize } = tableDefinitionDetails;
    const columnsNode: TreeViewNodeData = createTableColumnsFolderNode(tableNode, names.columns, sampleSize);
    if (tableDefinitionDetails.columns) {
      columnsNode.nodes = tableDefinitionDetails.columns.map((col) => sampleSize !== undefined
        ? createCollectionFieldNode(col, sampleSize, columnsNode)
        : createTableColumnNode(col.columnName, col.dataType, col.maxLength, col.isNullable, col, columnsNode));
    }

    const indexesNode: TreeViewNodeData = createTableIndexesFolderNode(tableNode);
    if (tableDefinitionDetails.indexes) {
      indexesNode.nodes = tableDefinitionDetails.indexes.map((idx) =>
        createTableIndexNode(idx.indexName, idx.isUnique, idx.indexType, idx, indexesNode, idx.detail));
    };

    // No constraints there, and no empty folder for indexes that the user may not list.
    if (sampleSize !== undefined) {
      return tableDefinitionDetails.indexes ? [columnsNode, indexesNode] : [columnsNode];
    }

    const constraintsNode: TreeViewNodeData = createTableConstraintsFolderNode(tableNode);
    if (tableDefinitionDetails.constraints) {
      constraintsNode.nodes = tableDefinitionDetails.constraints.map(constraint =>
        createTableConstraintNode(constraint.constraintName, constraint.constraintType, constraint, constraintsNode));
    }



    return [columnsNode, indexesNode, constraintsNode];
  }

  return { root };
}