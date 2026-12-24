import { TreeViewNodeData } from "../../ui/treeView/TreeViewNodeData";
import { NodeType } from "./NodeType";
import { LuBraces, LuCircleAlert, LuColumns2, LuDatabase, LuEye, LuFolder, LuFolderOpen, LuList, LuServer, LuShieldCheck, LuSquareFunction, LuTable } from "react-icons/lu";
import { findFirstParentOfType, findNodeOfType } from "../../ui/treeView/treeViewUtils";
import { fullTypeName, shortTypeName } from "./columnTypeText";
import { objectText } from "./objectText";

export function createLoaderNode(parentNode: TreeViewNodeData): TreeViewNodeData {
  return {
    id: `${parentNode.id}::loader`,
    nodeName: 'Loading...',
    isExpanded: false,
    nodes: [],
    type: NodeType.Loader,
    className:'z-order-0 z-0',
    parentNode
  };
}

export function createErrorNode(parentNode: TreeViewNodeData, message: string): TreeViewNodeData {
  return {
    id: `${parentNode.id}::error`,
    nodeName: message,
    isExpanded: false,
    nodes: [],
    type: NodeType.Error,
    className: "text-danger",
    Icon: <LuCircleAlert size={14} />,
    parentNode,
  };
}

export function createServersNode(isExpanded: boolean): TreeViewNodeData {
  return {
    id: "servers-root",
    nodeName: 'Servers',
    isExpanded: isExpanded,
    Icon: <LuServer size={14} />,
    nodes: [],
    type: NodeType.Servers,
  };
}

export function createServerNode(id: string, name: string, isExpanded: boolean, color: string): TreeViewNodeData {
  return {
    id: id,
    nodeName: name,
    nodeText: name,
    nodeTextElement: <span className="font-semibold">{name}</span>,
    isExpanded: isExpanded,
    // The server's color, as on its query tabs (utils/connectionColor.ts).
    Icon: <span className="inline-block size-2.5 rounded-[2px]" style={{ backgroundColor: color }} />,
    nodes: [],
    type: NodeType.Server,
  };
}

export function createDatabasesFolderNode(parentNode: TreeViewNodeData, isExpanded: boolean): TreeViewNodeData {
  return {
    id: `${parentNode.id}::databases`,
    nodeName: 'Databases',
    isExpanded: isExpanded,
    Icon: <LuFolder size={14} />,
    IconExpanded: <LuFolderOpen size={14} />,
    nodes: [],
    type: NodeType.Databases,
    parentNode
  };
}

// showRoutines: false for SQLite, which has no procedures and functions: Views is then next to Tables, since a "Programmability"
// folder with nothing else in it would only be one more click.
export function createDatabaseNode(name: string, parentNode: TreeViewNodeData, isExpanded: boolean, showRoutines: boolean): TreeViewNodeData {

  const dbNode: TreeViewNodeData = {
    id: `${parentNode.id}::db::${name}`,
    nodeName: name,
    nodeText: name,
    Icon: <LuDatabase size={14} />,
    IconExpanded: <LuDatabase size={14} />,
    isExpanded: isExpanded,
    nodes: [],
    type: NodeType.Database,
    parentNode
  };

  const tableFoldersNode = createTableFoldersNode(dbNode);
  dbNode.nodes!.push(tableFoldersNode, showRoutines ? createProgrammabilityFoldersNode(dbNode) : createViewsNode(dbNode));

  return dbNode;
}

function createTableFoldersNode(parentNode: TreeViewNodeData): TreeViewNodeData {
  const result: TreeViewNodeData = {
    id: `${parentNode.id}::tables`,
    nodeName: 'Tables',
    isExpanded: false,
    Icon: <LuFolder size={14} />,
    IconExpanded: <LuFolderOpen size={14} />,
    nodes: [],
    type: NodeType.Tables,
    parentNode
  };

  result.nodes!.push(createLoaderNode(result));
  return result;
}

export function createTableNode(databaseSchema: string, name: string, parentNode: TreeViewNodeData, createDefinitionLoaderNode: boolean, showSchema: boolean): TreeViewNodeData {
  const result: TreeViewNodeData = {
    id: `${parentNode.id}::table::${databaseSchema}::${name}`,
    nodeName: name,
    nodeText: objectText(databaseSchema, name, showSchema),
    isExpanded: false,
    Icon: <LuTable size={14} />,
    nodes: [],
    type: NodeType.Table,
    metaData: databaseSchema,
    parentNode
  };

  if (createDefinitionLoaderNode) {
    result.nodes!.push(createLoaderNode(result));
  }

  return result;
}

export function createTableColumnsFolderNode(parentNode: TreeViewNodeData): TreeViewNodeData {
  return {
    id: `${parentNode.id}::columns`,
    nodeName: 'Columns',
    isExpanded: false,
    Icon: <LuFolder size={14} />,
    IconExpanded: <LuFolderOpen size={14} />,
    nodes: [],
    type: NodeType.TableColumns,
    parentNode
  };
}

export function createTableColumnNode(columnName: string, dataType: string, maxLength: number | undefined, isNullable: boolean, parentMetaData: object,  parentNode: TreeViewNodeData): TreeViewNodeData {
  // Short, muted type; only "not null" is marked, because most columns are nullable. The full text is the tooltip.
  const typeText = shortTypeName(dataType, maxLength);
  // A column of a SQLite table can have no type at all.
  const nodeTitle = `${columnName}: ${[fullTypeName(dataType, maxLength), isNullable ? 'null' : 'not null'].filter(Boolean).join(', ')}`;
  const nodeTextElement = (
    <>
      {columnName}{' '}
      <span className="text-fg-muted">{typeText}</span>
      {!isNullable && <span className="text-fg-faint"> not null</span>}
    </>
  );

  return {
    id: `${parentNode.id}::column::${columnName}`,
    nodeName: columnName,
    nodeText: [columnName, typeText, isNullable ? '' : 'not null'].filter(Boolean).join(' '),
    nodeTextElement,
    nodeTitle,
    isExpanded: false,
    Icon: <LuColumns2 size={14} />,
    nodes: [],
    type: NodeType.TableColumn,
    metaData: JSON.stringify(parentMetaData),
    parentNode
  };
}

export function createTableIndexesFolderNode(parentNode: TreeViewNodeData): TreeViewNodeData {
  return {
    id: `${parentNode.id}::indexes`,
    nodeName: 'Indexes',
    isExpanded: false,
    Icon: <LuFolder size={14} />,
    IconExpanded: <LuFolderOpen size={14} />,
    nodes: [],
    type: NodeType.TableIndexes,
    parentNode
  };
}

export function createTableIndexNode(indexName: string, isUnique: boolean, indexType: number, parentMetaData: object,  parentNode: TreeViewNodeData): TreeViewNodeData {
  const tags: string[] = [];
  if (indexType === 2) tags.push('PK');
  else if (indexType === 3) tags.push('UK');
  if (isUnique) tags.push('Unique');
  const badge = tags.join(', ');
  const nodeTextElement = (
    <>
      {indexName}
      {badge && <span className="text-fg-muted">{` (${badge})`}</span>}
    </>
  );

  return {
    id: `${parentNode.id}::index::${indexName}`,
    nodeName: indexName,
    nodeText: undefined,
    nodeTextElement,
    isExpanded: false,
    Icon: <LuList size={14} />,
    nodes: [],
    type: NodeType.TableIndex,
    metaData: JSON.stringify(parentMetaData),
    parentNode
  };
}


export function createTableConstraintsFolderNode(parentNode: TreeViewNodeData): TreeViewNodeData {
  return {
    id: `${parentNode.id}::constraints`,
    nodeName: 'Constraints',
    isExpanded: false,
    Icon: <LuFolder size={14} />,
    IconExpanded: <LuFolderOpen size={14} />,
    nodes: [],
    type: NodeType.TableConstraints,
    parentNode
  };
}

export function createTableConstraintNode(constraintName: string, constraintType: string, parentMetaData: object,  parentNode: TreeViewNodeData): TreeViewNodeData {
  const nodeTextElement = (
    <>
      {constraintName}{' '}
      <span className="text-fg-muted">{constraintType.toLowerCase()}</span>
    </>
  );

  return {
    // The type is in the id because two constraints of a table can share a name (MySQL and MariaDB allow a unique and a foreign key named alike).
    id: `${parentNode.id}::constraint::${constraintType}::${constraintName}`,
    nodeName: constraintName,
    nodeText: undefined,
    nodeTextElement,
    isExpanded: false,
    Icon: <LuShieldCheck size={14} />,
    nodes: [],
    type: NodeType.TableConstraint,
    metaData: JSON.stringify(parentMetaData),
    parentNode
  };
}

export function createProgrammabilityFoldersNode(parentNode: TreeViewNodeData): TreeViewNodeData {
  const result: TreeViewNodeData = {
    id: `${parentNode.id}::programmability`,
    nodeName: 'Programmability',
    isExpanded: false,
    Icon: <LuFolder size={14} />,
    IconExpanded: <LuFolderOpen size={14} />,
    nodes: [],
    type: NodeType.Programability,
    parentNode
  };

  result.nodes!.push(createStoredProceduresFoldersNode(result));
  result.nodes!.push(createFunctionsFoldersNode(result));
  result.nodes!.push(createViewsNode(result));
  return result;
}

function createStoredProceduresFoldersNode(parentNode: TreeViewNodeData): TreeViewNodeData {
  const result: TreeViewNodeData = {
    id: `${parentNode.id}::stored-procedures`,
    nodeName: 'Stored Procedures',
    isExpanded: false,
    Icon: <LuFolder size={14} />,
    IconExpanded: <LuFolderOpen size={14} />,
    nodes: [],
    type: NodeType.StoredProcedures,
    parentNode
  };

  result.nodes!.push(createLoaderNode(result));
  return result;
}

export function createStoredProcedureNode(databaseSchema: string, name: string, parentNode: TreeViewNodeData, showSchema: boolean): TreeViewNodeData {
  return {
    id: `${parentNode.id}::procedure::${databaseSchema}::${name}`,
    nodeName: name,
    nodeText: objectText(databaseSchema, name, showSchema),
    isExpanded: true,
    Icon: <LuBraces size={14} />,
    nodes: [],
    type: NodeType.StoredProcedure,
    metaData: databaseSchema,
    parentNode
  };
}

function createFunctionsFoldersNode(parentNode: TreeViewNodeData): TreeViewNodeData {
  const result: TreeViewNodeData = {
    id: `${parentNode.id}::functions`,
    nodeName: 'Functions',
    isExpanded: false,
    Icon: <LuFolder size={14} />,
    IconExpanded: <LuFolderOpen size={14} />,
    nodes: [],
    type: NodeType.Functions,
    parentNode
  };

  result.nodes!.push(createLoaderNode(result));
  return result;
}

export function createFunctionNode(databaseSchema: string, name: string, parentNode: TreeViewNodeData, showSchema: boolean): TreeViewNodeData {
  return {
    id: `${parentNode.id}::function::${databaseSchema}::${name}`,
    nodeName: name,
    nodeText: objectText(databaseSchema, name, showSchema),
    isExpanded: true,
    Icon: <LuSquareFunction size={14} />,
    nodes: [],
    type: NodeType.Function,
    metaData: databaseSchema,
    parentNode
  };
}

export function createViewsNode(parentNode: TreeViewNodeData): TreeViewNodeData {
  const result: TreeViewNodeData = {
    id: `${parentNode.id}::views`,
    nodeName: 'Views',
    isExpanded: false,
    Icon: <LuFolder size={14} />,
    IconExpanded: <LuFolderOpen size={14} />,
    nodes: [],
    type: NodeType.Views,
    parentNode
  };
  result.nodes!.push(createLoaderNode(result));
  return result;
}

export function createViewNode(databaseSchema: string, name: string, parentNode: TreeViewNodeData, showSchema: boolean): TreeViewNodeData {
  return {
    id: `${parentNode.id}::view::${databaseSchema}::${name}`,
    nodeName: name,
    nodeText: objectText(databaseSchema, name, showSchema),
    isExpanded: true,
    Icon: <LuEye size={14} />,
    nodes: [],
    type: NodeType.View,
    metaData: databaseSchema,
    parentNode
  };
}

export function hasLoaderNode(databaseNode: TreeViewNodeData): boolean {
  return databaseNode?.nodes?.length === 1 && databaseNode?.nodes?.[0].type === NodeType.Loader;
}

export function getServerNodeFromServersNode(serversNode: TreeViewNodeData, id: string): TreeViewNodeData | undefined {
  if (serversNode?.nodes?.length) {
    return serversNode.nodes.find(node => node.id === id);
  }

  return undefined;
}

export function getDatabaseNodeFromServerNode(serverNode: TreeViewNodeData, databaseName: string): TreeViewNodeData | undefined {
  if (serverNode?.nodes?.length) {
    const databasesNode = serverNode.nodes[0];
    return databasesNode?.nodes?.find(node => node.nodeName === databaseName);
  }

  return undefined;
}

export function getServerNodeFromDatabaseNode(databaseNode: TreeViewNodeData): TreeViewNodeData | undefined {
  return findFirstParentOfType(databaseNode, NodeType.Server);
}

export function getDatabaseParentNode(targetNode: TreeViewNodeData): TreeViewNodeData | undefined {
  return findFirstParentOfType(targetNode, NodeType.Database);
}

export function getTablesFolderNode(databaseNode: TreeViewNodeData): TreeViewNodeData | undefined {
  return databaseNode?.nodes?.find(node => node.type === NodeType.Tables);
}

export function getStoredProceduresNode(databaseNode: TreeViewNodeData): TreeViewNodeData | undefined {
  return findNodeOfType(databaseNode, NodeType.StoredProcedures);
}

export function getFunctionsNode(databaseNode: TreeViewNodeData): TreeViewNodeData | undefined {
  return findNodeOfType(databaseNode, NodeType.Functions);
}

export function getViewsFolderNode(databaseNode: TreeViewNodeData): TreeViewNodeData | undefined {
  return findNodeOfType(databaseNode, NodeType.Views);
}

export function getNodeHierarchy(targetNode: TreeViewNodeData | undefined) {
  if (!targetNode) {
    return null;
  }

  const databaseNode = getDatabaseParentNode(targetNode);
  const serverNode = getServerNodeFromDatabaseNode(databaseNode!);

  if (!databaseNode || !serverNode) {
    return null;
  }

  return { databaseNode, serverNode };
}
