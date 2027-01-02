import { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer';
import { ConnectedResult } from '../../models/connect/connectedResult';
import type { DatabaseFeature } from '../../models/connect/databaseFeature';
import type { EncryptionMode } from '../../models/connect/encryption';
import { QueryTarget } from '../../models/databaseCommand/query/queryTarget';
import { ServerType } from '../../types/serverTypeOptions';

// What of the workspace is kept in the browser over a reload (1.13): its shape, reading it back, and the limits.
// What is read here becomes state, so it is checked value by value: the browser's storage can hold anything.

export const WORKSPACE_MAX_TABS = 200;
export const WORKSPACE_MAX_TAB_TEXT = 500_000;
export const WORKSPACE_MAX_TEXTS = 2_000_000;

export type ViewSource =
  | { kind: 'activity'; connectionId: string }
  | { kind: 'diagram'; connectionId: string; databaseName: string }
  | { kind: 'tableData'; connectionId: string; databaseName: string; schema: string; table: string };

export interface StoredConnection { result: ConnectedResult; name: string; color: string; demo: boolean }

export interface StoredQueryTab {
  id: string;
  title: string;
  // DatabaseSQLCommandQuery.name: the saved query or script it came from
  name: string;
  target: QueryTarget;
  openedAt: number;
  // null: too long to keep
  text: string | null;
  // the text differs from what the tab started with
  edited: boolean;
}

export interface StoredView { id: string; openedAt: number; source: ViewSource }

export interface StoredWorkspace {
  version: 1;
  connections: StoredConnection[];
  queryTabs: StoredQueryTab[];
  views: StoredView[];
  // the strip, left to right (arrangeTabs' ids)
  order: string[];
  pinned: string[];
  activeId: string | null;
  tabCounter: number;
}

// Field by field, so nothing else (and never a password) can slip into the storage through an object that has more.
function copyResult(r: ConnectedResult): ConnectedResult {
  return {
    connectionId: r.connectionId,
    connectionName: r.connectionName,
    serverType: r.serverType,
    serverName: r.serverName,
    port: r.port,
    userName: r.userName,
    databaseName: r.databaseName,
    openDatabaseName: r.openDatabaseName,
    encryption: r.encryption,
    trustServerCertificate: r.trustServerCertificate,
    hostNameInCertificate: r.hostNameInCertificate,
    savedConnectionId: r.savedConnectionId,
    features: [...r.features],
  };
}

function copyTarget(t: QueryTarget): QueryTarget {
  return {
    connectionId: t.connectionId,
    serverName: t.serverName,
    databaseName: t.databaseName,
    address: t.address,
    color: t.color,
  };
}

// What MainBar has, as it is stored. Applies the limits: texts are kept in strip order while the tab's own and the
// total limit hold, the others become null; tabs beyond WORKSPACE_MAX_TABS (counted in strip order, query tabs and
// views together) are left out. Connections that are still connecting or have no connectedResult are left out.
export function toStoredWorkspace(input: {
  connections: DatabaseServerConnection[];
  queryTabs: { id: string; title: string; name: string; target: QueryTarget; openedAt: number; text: string; edited: boolean }[];
  views: { id: string; openedAt: number; source: ViewSource }[];
  order: string[];
  pinnedCount: number;
  activeId: string | null;
  tabCounter: number;
}): StoredWorkspace {
  const open = new Set([...input.queryTabs.map(t => t.id), ...input.views.map(v => v.id)]);
  const strip = input.order.filter(id => open.has(id));
  const inStrip = new Set(strip);
  // An id the order doesn't name (not expected) goes to the end.
  const all = [...strip, ...[...open].filter(id => !inStrip.has(id))];
  const kept = all.slice(0, WORKSPACE_MAX_TABS);
  const keptIds = new Set(kept);

  const tabsById = new Map(input.queryTabs.map(t => [t.id, t]));
  const texts = new Map<string, string | null>();
  let total = 0;
  for (const id of kept) {
    const tab = tabsById.get(id);
    if (!tab) {
      continue;
    }
    const fits = tab.text.length <= WORKSPACE_MAX_TAB_TEXT && total + tab.text.length <= WORKSPACE_MAX_TEXTS;
    texts.set(id, fits ? tab.text : null);
    if (fits) {
      total += tab.text.length;
    }
  }

  return {
    version: 1,
    connections: input.connections.flatMap(c => c.isConnecting || !c.connectedResult
      ? []
      : [{ result: copyResult(c.connectedResult), name: c.name, color: c.color, demo: c.demo }]),
    queryTabs: input.queryTabs.filter(t => keptIds.has(t.id)).map(t => ({
      id: t.id,
      title: t.title,
      name: t.name,
      target: copyTarget(t.target),
      openedAt: t.openedAt,
      text: texts.get(t.id) ?? null,
      edited: t.edited,
    })),
    views: input.views.filter(v => keptIds.has(v.id)).map(v => ({ id: v.id, openedAt: v.openedAt, source: { ...v.source } })),
    order: kept,
    pinned: strip.slice(0, input.pinnedCount).filter(id => keptIds.has(id)),
    activeId: input.activeId !== null && keptIds.has(input.activeId) ? input.activeId : null,
    tabCounter: input.tabCounter,
  };
}

type Fields = Record<string, unknown>;

function isFields(value: unknown): value is Fields {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

const isString = (value: unknown): value is string => typeof value === 'string';
const isBoolean = (value: unknown): value is boolean => typeof value === 'boolean';
const isNumber = (value: unknown): value is number => typeof value === 'number' && Number.isFinite(value);
// A color is used in a style, so only this form is let through.
const isColor = (value: unknown): value is string => isString(value) && /^#[0-9a-fA-F]{6}$/.test(value);

const SERVER_TYPES: readonly string[] = Object.values(ServerType);
const ENCRYPTION_MODES: readonly string[] = ['prefer', 'require', 'verify-full', 'mandatory', 'strict'] satisfies EncryptionMode[];

// A field the interface lets be missing or null.
function isOptional<T>(value: unknown, is: (v: unknown) => v is T): value is T | null | undefined {
  return value === undefined || value === null || is(value);
}

function parseResult(value: unknown): ConnectedResult | null {
  if (!isFields(value)) {
    return null;
  }
  const {
    connectionId, connectionName, serverType, serverName, port, userName, databaseName, encryption,
    trustServerCertificate, hostNameInCertificate, savedConnectionId, features, openDatabaseName,
  } = value;
  if (!isString(connectionId) || !isString(connectionName) || !isString(serverType) || !SERVER_TYPES.includes(serverType)
    || !isString(serverName) || !isString(userName)
    // null for SQLite, which has no network (see ConnectedResult).
    || !(encryption === null || (isString(encryption) && ENCRYPTION_MODES.includes(encryption)))
    || !isBoolean(trustServerCertificate) || !(hostNameInCertificate === null || isString(hostNameInCertificate))
    || !(port === undefined || isNumber(port)) || !isOptional(databaseName, isString) || !isOptional(openDatabaseName, isString)
    || !isOptional(savedConnectionId, isString) || !Array.isArray(features) || !features.every(isString)) {
    return null;
  }
  return copyResult({
    connectionId, connectionName, serverType: serverType as ServerType, serverName, port, userName, databaseName,
    encryption: encryption as EncryptionMode, trustServerCertificate, hostNameInCertificate, savedConnectionId, openDatabaseName,
    features: features as DatabaseFeature[],
  });
}

function parseConnection(value: unknown): StoredConnection | null {
  if (!isFields(value) || !isString(value.name) || !isColor(value.color) || !isBoolean(value.demo)) {
    return null;
  }
  const result = parseResult(value.result);
  return result && { result, name: value.name, color: value.color, demo: value.demo };
}

function parseTarget(value: unknown): QueryTarget | null {
  if (!isFields(value)) {
    return null;
  }
  const { connectionId, serverName, databaseName, address, color } = value;
  if (!isString(connectionId) || !isString(serverName) || !isString(databaseName) || !isString(address) || !isColor(color)) {
    return null;
  }
  return { connectionId, serverName, databaseName, address, color };
}

function parseQueryTab(value: unknown): StoredQueryTab | null {
  if (!isFields(value)) {
    return null;
  }
  const { id, title, name, openedAt, text, edited } = value;
  const target = parseTarget(value.target);
  if (!target || !isString(id) || !isString(title) || !isString(name) || !isNumber(openedAt)
    || !(text === null || isString(text)) || !isBoolean(edited)) {
    return null;
  }
  return { id, title, name, target, openedAt, text, edited };
}

function parseSource(value: unknown): ViewSource | null {
  if (!isFields(value)) {
    return null;
  }
  const { kind, connectionId, databaseName, schema, table } = value;
  if (!isString(connectionId)) {
    return null;
  }
  if (kind === 'activity') {
    return { kind, connectionId };
  }
  if (!isString(databaseName)) {
    return null;
  }
  if (kind === 'diagram') {
    return { kind, connectionId, databaseName };
  }
  if (kind === 'tableData' && isString(schema) && isString(table)) {
    return { kind, connectionId, databaseName, schema, table };
  }
  return null;
}

function parseView(value: unknown): StoredView | null {
  if (!isFields(value) || !isString(value.id) || !isNumber(value.openedAt)) {
    return null;
  }
  const source = parseSource(value.source);
  return source && { id: value.id, openedAt: value.openedAt, source };
}

// The valid items, each key once: a repeated id would give two tabs the same React key.
function parseList<T>(list: unknown[], parse: (value: unknown) => T | null, keyOf: (item: T) => string, seen = new Set<string>()): T[] {
  const items: T[] = [];
  for (const value of list) {
    const item = parse(value);
    if (item && !seen.has(keyOf(item))) {
      seen.add(keyOf(item));
      items.push(item);
    }
  }
  return items;
}

// null for anything that is not a workspace of version 1: no text, broken JSON, another version, a wrong shape.
// A view whose connection is not among the connections is dropped; ids in order, pinned and activeId that name no tab
// are dropped. An invalid connection, tab or view is dropped alone; the rest is kept.
export function parseStoredWorkspace(json: string | null): StoredWorkspace | null {
  if (!json) {
    return null;
  }
  let value: unknown;
  try {
    value = JSON.parse(json);
  } catch {
    return null;
  }
  if (!isFields(value) || value.version !== 1) {
    return null;
  }
  const { connections, queryTabs, views, order, pinned, activeId, tabCounter } = value;
  if (!Array.isArray(connections) || !Array.isArray(queryTabs) || !Array.isArray(views) || !Array.isArray(order)
    || !Array.isArray(pinned) || !isNumber(tabCounter)) {
    return null;
  }

  const keptConnections = parseList(connections, parseConnection, c => c.result.connectionId);
  const connectionIds = new Set(keptConnections.map(c => c.result.connectionId));
  const tabIds = new Set<string>();
  const keptTabs = parseList(queryTabs, parseQueryTab, t => t.id, tabIds);
  const keptViews = parseList(views, parseView, v => v.id, tabIds)
    .filter(v => connectionIds.has(v.source.connectionId));
  const openIds = new Set([...keptTabs.map(t => t.id), ...keptViews.map(v => v.id)]);
  const openOnly = (ids: unknown[]) => [...new Set(ids.filter((id): id is string => isString(id) && openIds.has(id)))];

  return {
    version: 1,
    connections: keptConnections,
    queryTabs: keptTabs,
    views: keptViews,
    order: openOnly(order),
    pinned: openOnly(pinned),
    activeId: isString(activeId) && openIds.has(activeId) ? activeId : null,
    tabCounter,
  };
}

// True when nothing is worth keeping: no connection, no tab, no view.
export function isEmptyWorkspace(workspace: StoredWorkspace): boolean {
  return workspace.connections.length === 0 && workspace.queryTabs.length === 0 && workspace.views.length === 0;
}
