import axios, { AxiosError, AxiosResponse } from 'axios'
import LocalSessionStorage from '../utils/localSessionStorage';
import { ConnectionSettings } from '../models/connect/connectionSettings';
import type { ServerType } from '../types/serverTypeOptions';
import { TablesDetails } from '../models/schema/table/tablesDetails';
import { DatabasesDetails } from '../models/schema/database/databasesDetails';
import { ExecuteQueryRequest } from '../models/databaseCommand/query/executeQueryRequest';
import { toast } from 'react-toastify';
import { v4 as uuidv4 } from 'uuid';
import { getResponseErrorMessage } from '../utils/errorMessage';
import { ProceduresDetails } from '../models/schema/procedure/proceduresDetails';
import { ConnectedResult } from '../models/connect/connectedResult';
import type { PackagesDetails } from '../models/schema/package/packagesDetails';
import { ViewDetails } from '../models/schema/view/viewsDetails';
import { TableDefinitionDetails } from '../models/schema/table/tableDefinitionDetails';
import { DatabaseDiagram } from '../models/schema/diagram/databaseDiagram';
import { captchaHeaders } from './authApi';
import { SavedConnection, SavedConnectionInput } from '../models/connect/savedConnection';
import { SavedQuery, SavedQueryInput, SavedQuerySummary } from '../models/savedQuery/savedQuery';
import { NOT_CONNECTED_CODE, reportNotConnected } from './connectionExpiry';
import { CompletionSchema } from '../models/schema/completion/completionSchema';
import { ActivityActionResult, LocksResult, SessionsResult, TableSizesResult } from '../models/activity/serverActivity';
import type { ApplyResult, TableChange, TableData } from '../models/tableData/tableData';
import type { StartTableCopyRequest, TableCopyRequest, TableCopyReview } from '../models/tableCopy/tableCopy';
import type { StartTableCopyBatchRequest, TableCopyBatchRequest, TableCopyBatchReview, TableReplaceCheck } from '../models/tableCopy/tableCopyBatch';
import type { AssistantAnswer, AssistantRequest } from '../models/assistant/assistant';
import type {
  Conversion, ConversionCheckResult, ConversionRequest, ConvertRequest, CreateObjectRequest, ObjectCreated,
} from '../models/objectConversion/objectConversion';
import type { CsvImportRequest, CsvImportResult, CsvImportScript, CsvPreview, CsvPreviewRequest } from '../models/csvImport/csvImport';

axios.defaults.baseURL = import.meta.env.VITE_API_URL;
// Regular API calls are short (queries stream via SignalR after a 202), so a hanging request is an error.
axios.defaults.timeout = 60_000;

// For the definitions of Oracle's tables and views: right after its start the server can take most of a minute for the first one
// (DdlTimeoutSeconds in OracleScriptGenerator.cs, which must be shorter).
const SLOW_SCRIPT_TIMEOUT = 180_000;

declare module 'axios' {
  interface AxiosRequestConfig {
    // For background requests nobody asked for (autocomplete's names): a failure is rejected without a toast, and
    // the caller decides what to do. A 401 still ends the session, as for any request.
    quiet?: boolean;
  }
}

axios.interceptors.request.use((config) => {
  if (config.headers) {
    config.headers.set('id', LocalSessionStorage.getTabId());
    // When the connection drops before the answer, the browser may send a POST again by itself. With the same key the
    // server doesn't run it a second time (RunOnceAttribute).
    if (config.method?.toLowerCase() === 'post') {
      config.headers.set('Idempotency-Key', uuidv4());
    }
  }

  return config;
});

// Set by the auth context: a 401 means the session ended, and the app shows the sign-in page.
let onUnauthorized: (() => void) | null = null;
export function setUnauthorizedHandler(handler: (() => void) | null) {
  onUnauthorized = handler;
}

// The id of the connection the server no longer has, when the error answer says so by its code.
function notConnectedId(data: unknown): string | null {
  if (typeof data !== 'object' || data === null) return null;
  const { code, connectionId } = data as { code?: unknown; connectionId?: unknown };
  return code === NOT_CONNECTED_CODE && typeof connectionId === 'string' ? connectionId : null;
}

axios.interceptors.response.use(
  (response) => response,
  (error: AxiosError) => {
    if (error.config?.quiet) {
      if (error.response?.status === 401) {
        onUnauthorized?.();
      }
      // Quiet means no toast. An expired connection is still reported, so the banner appears when autocomplete is
      // the first to find out.
      const quietExpiredId = notConnectedId(error.response?.data);
      if (quietExpiredId !== null) {
        reportNotConnected(quietExpiredId);
      }
      return Promise.reject(error);
    }
    if (error.code === AxiosError.ECONNABORTED || error.code === AxiosError.ETIMEDOUT) {
      toast.error("The server did not respond in time.");
      return Promise.reject(error);
    }
    if (!error.response) {
      toast.error("Network error - cannot connect to the server!");
      return Promise.reject(error);
    }

    const { data, status } = error.response;

    // The server no longer has this connection (it restarted, or the connection sat unused). One banner says so and
    // offers to reconnect; a toast per failed request would repeat it for every click.
    const expiredId = notConnectedId(data);
    if (expiredId !== null) {
      reportNotConnected(expiredId);
      return Promise.reject(error);
    }

    switch (status) {
      case 401:
        // No toast: the sign-in page explains it.
        onUnauthorized?.();
        break;
      case 403:
        toast.error("Forbidden!");
        break;
      case 428:
        // No toast: the request needs a CAPTCHA, and the dialog that sent it shows one.
        break;
      default:
        // 400, 404, 409, 5xx ...: the server's explanation, or a status-based fallback.
        toast.error(getResponseErrorMessage(data, status));
        break;
    }

    return Promise.reject(error);
  }
);

const responseBody = <T,>(resp: AxiosResponse<T>): T => resp.data;

// Object names (database, schema, table...) travel as query parameters, which axios encodes, so names with
// characters like '/', '?' or '#' can't break the URL.
type QueryParams = Record<string, string | number>;

const requests = {
  get: <T> (url: string, params?: QueryParams, timeout?: number) => axios.get<T>(url, { params, ...(timeout && { timeout }) }).then(responseBody),
  post: <T> (url: string, body: object, headers?: Record<string, string>) => axios.post<T>(url, body, { headers }).then(responseBody),
  put: <T> (url: string, body: object) => axios.put<T>(url, body).then(responseBody),
  del: (url: string) => axios.delete(url).then(() => undefined)
};

// The server answered 428: the request needs a solved CAPTCHA (after repeated failed connects).
export const isCaptchaRequired = (error: unknown) => error instanceof AxiosError && error.response?.status === 428;

const id = (connectionId: string) => encodeURIComponent(connectionId);

// captchaToken: only needed after repeated failed connects, when the server asks for one (428).
const databaseConnectionApi = {
  connect: (connectionSettings: ConnectionSettings, captchaToken?: string | null): Promise<ConnectedResult> =>
    requests.post<ConnectedResult>('/databaseConnection/connect', connectionSettings, captchaHeaders(captchaToken)),
  reconnect: (connectionId: string, reconnectionSettings: ConnectionSettings, captchaToken?: string | null): Promise<ConnectedResult> =>
    requests.post<ConnectedResult>(`/databaseConnection/reconnect/${connectionId}`, reconnectionSettings, captchaHeaders(captchaToken)),
  disconnect: (connectionId: string): Promise<void> =>
    requests.post<void>(`/databaseConnection/disconnect/${connectionId}`, { }),
}

// The signed-in user's saved connections (1.2a). Errors toast through the interceptor like any other call.
const savedConnectionsApi = {
  list: (): Promise<SavedConnection[]> => requests.get<SavedConnection[]>('/savedConnections'),
  create: (input: SavedConnectionInput): Promise<SavedConnection> => requests.post<SavedConnection>('/savedConnections', input),
  update: (id: string, input: SavedConnectionInput): Promise<SavedConnection> =>
    requests.put<SavedConnection>(`/savedConnections/${encodeURIComponent(id)}`, input),
  remove: (id: string): Promise<void> => requests.del(`/savedConnections/${encodeURIComponent(id)}`),
  forgetPassword: (id: string): Promise<void> => requests.del(`/savedConnections/${encodeURIComponent(id)}/password`),
};

// The signed-in user's saved queries (1.10). The list has previews only; get has the whole text.
const savedQueriesApi = {
  list: (): Promise<SavedQuerySummary[]> => requests.get<SavedQuerySummary[]>('/savedQueries'),
  get: (id: string): Promise<SavedQuery> => requests.get<SavedQuery>(`/savedQueries/${encodeURIComponent(id)}`),
  create: (input: SavedQueryInput): Promise<SavedQuery> => requests.post<SavedQuery>('/savedQueries', input),
  update: (id: string, input: SavedQueryInput): Promise<SavedQuery> =>
    requests.put<SavedQuery>(`/savedQueries/${encodeURIComponent(id)}`, input),
  remove: (id: string): Promise<void> => requests.del(`/savedQueries/${encodeURIComponent(id)}`),
};

const databaseSchemaApi = {
  fetchDatabases: (connectionId: string): Promise<DatabasesDetails> =>
    requests.get<DatabasesDetails>(`/databaseSchema/databases/${id(connectionId)}`),

  fetchTables: (connectionId: string, database: string): Promise<TablesDetails> =>
    requests.get<TablesDetails>(`/databaseSchema/tables/${id(connectionId)}`, { database }),
  tableDefinition: (connectionId: string, database: string, schema: string, table: string): Promise<TableDefinitionDetails> =>
    requests.get<TableDefinitionDetails>(`/databaseSchema/tableDefinition/${id(connectionId)}`, { database, schema, table }),
  fetchDiagram: (connectionId: string, database: string): Promise<DatabaseDiagram> =>
    requests.get<DatabaseDiagram>(`/databaseSchema/diagram/${id(connectionId)}`, { database }),

  fetchStoredProcedures: (connectionId: string, database: string): Promise<ProceduresDetails> =>
    requests.get<ProceduresDetails>(`/databaseSchema/storedProcedures/${id(connectionId)}`, { database }),
  fetchFunctions: (connectionId: string, database: string): Promise<ProceduresDetails> =>
    requests.get<ProceduresDetails>(`/databaseSchema/functions/${id(connectionId)}`, { database }),
  // Only Oracle has them; the others answer with an empty list.
  fetchPackages: (connectionId: string, database: string): Promise<PackagesDetails> =>
    requests.get<PackagesDetails>(`/databaseSchema/packages/${id(connectionId)}`, { database }),
  fetchViews: (connectionId: string, database: string): Promise<ViewDetails> =>
    requests.get<ViewDetails>(`/databaseSchema/views/${id(connectionId)}`, { database }),

  // Quiet: the editor asks for these names in the background, and completion just falls back to keywords on failure.
  fetchCompletionSchema: (connectionId: string, database: string): Promise<CompletionSchema> =>
    axios.get<CompletionSchema>(`/databaseSchema/completion/${id(connectionId)}`, { params: { database }, quiet: true }).then(responseBody),
};

const databaseCommandApi = {
  execute: (request: ExecuteQueryRequest): Promise<{ id: string }> =>
    requests.post<{ id: string }>('/databaseCommand', request),
  cancel: (executionId: string): Promise<void> =>
    requests.post<void>(`/databaseCommand/cancel/${encodeURIComponent(executionId)}`, {}),

  getProcedureDefinition: (connectionId: string, database: string, schema: string, name: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/procedureDefinition/${id(connectionId)}`, { database, schema, name }),
  getCreateStoredProcedureScript: (connectionId: string, database: string, schema: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/createStoredProcedureScript/${id(connectionId)}`, { database, schema }),
  getCreateFunctionScript: (connectionId: string, database: string, schema: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/createFunctionScript/${id(connectionId)}`, { database, schema }),
  getDropProcedureScript: (connectionId: string, database: string, schema: string, name: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/dropProcedureScript/${id(connectionId)}`, { database, schema, name }),

  getPackageDefinition: (connectionId: string, database: string, schema: string, name: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/packageDefinition/${id(connectionId)}`, { database, schema, name }),
  getCreatePackageScript: (connectionId: string, database: string, schema: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/createPackageScript/${id(connectionId)}`, { database, schema }),
  getDropPackageScript: (connectionId: string, database: string, schema: string, name: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/dropPackageScript/${id(connectionId)}`, { database, schema, name }),
  getViewDefinition: (connectionId: string, database: string, schema: string, name: string, isSlow: boolean): Promise<string> =>
    requests.get<string>(`/databaseCommand/viewDefinition/${id(connectionId)}`, { database, schema, name }, isSlow ? SLOW_SCRIPT_TIMEOUT : undefined),
  getCreateViewScript: (connectionId: string, database: string, schema: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/createViewScript/${id(connectionId)}`, { database, schema }),
  getDropViewScript: (connectionId: string, database: string, schema: string, name: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/dropViewScript/${id(connectionId)}`, { database, schema, name }),

  // About a whole database. "database" is the one that is opened, another than "name", which the script is about.
  getCreateDatabaseScript: (connectionId: string, database: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/createDatabaseScript/${id(connectionId)}`, { database }),
  getRenameDatabaseScript: (connectionId: string, database: string, name: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/renameDatabaseScript/${id(connectionId)}`, { database, name }),
  getDropDatabaseScript: (connectionId: string, database: string, name: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/dropDatabaseScript/${id(connectionId)}`, { database, name }),

  getTopNTableRecordsScript: (connectionId: string, database: string, schema: string, table: string, recordsNumber: number): Promise<string> =>
    requests.get<string>(`/databaseCommand/tableRecordsScript/${id(connectionId)}`, { database, schema, table, recordsNumber }),

  getCreateNewTableScript: (connectionId: string, database: string, schema: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/createNewTableScript/${id(connectionId)}`, { database, schema }),
  getCreateTableScript: (connectionId: string, database: string, schema: string, table: string, isSlow: boolean): Promise<string> =>
    requests.get<string>(`/databaseCommand/createTableScript/${id(connectionId)}`, { database, schema, table }, isSlow ? SLOW_SCRIPT_TIMEOUT : undefined),
  getDropTableScript: (connectionId: string, database: string, schema: string, table: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/dropTableScript/${id(connectionId)}`, { database, schema, table }),
  getInsertTableScript: (connectionId: string, database: string, schema: string, table: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/insertTableScript/${id(connectionId)}`, { database, schema, table }),

  // Only of collections (MongoDB). The other server types answer 400.
  getCountDocumentsScript: (connectionId: string, database: string, schema: string, table: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/countDocumentsScript/${id(connectionId)}`, { database, schema, table }),
  getRenameTableScript: (connectionId: string, database: string, schema: string, table: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/renameTableScript/${id(connectionId)}`, { database, schema, table }),
  getCreateNewIndexScript: (connectionId: string, database: string, schema: string, table: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/createNewIndexScript/${id(connectionId)}`, { database, schema, table }),
  getIndexDefinition: (connectionId: string, database: string, schema: string, table: string, name: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/indexDefinition/${id(connectionId)}`, { database, schema, table, name }),
  getDropIndexScript: (connectionId: string, database: string, schema: string, table: string, name: string): Promise<string> =>
    requests.get<string>(`/databaseCommand/dropIndexScript/${id(connectionId)}`, { database, schema, table, name }),
}

// What a server is doing (2.3). Not for demo guests: the API answers 403. A failed call toasts once through the
// interceptor; the view then stops refreshing by itself, so the toast isn't repeated every few seconds.
const serverActivityApi = {
  sessions: (connectionId: string): Promise<SessionsResult> =>
    requests.get<SessionsResult>(`/serverActivity/sessions/${id(connectionId)}`),
  locks: (connectionId: string): Promise<LocksResult> =>
    requests.get<LocksResult>(`/serverActivity/locks/${id(connectionId)}`),
  tableSizes: (connectionId: string, database: string): Promise<TableSizesResult> =>
    requests.get<TableSizesResult>(`/serverActivity/tableSizes/${id(connectionId)}`, { database }),
  // sessionKey: the session's own from the list, when it has one (models/activity/serverActivity.ts).
  cancel: (connectionId: string, pid: number, sessionKey: string | null): Promise<ActivityActionResult> =>
    requests.post<ActivityActionResult>(`/serverActivity/cancel/${id(connectionId)}`, { pid, sessionKey }),
  terminate: (connectionId: string, pid: number, sessionKey: string | null): Promise<ActivityActionResult> =>
    requests.post<ActivityActionResult>(`/serverActivity/terminate/${id(connectionId)}`, { pid, sessionKey }),
};

// Edit Data (2.4): a table's rows, the statements of a set of changes, and applying them. Not for demo guests: the API
// answers 403. POSTs, so a filter's text and the values never appear in a URL.
const tableDataApi = {
  rows: (connectionId: string, database: string, schema: string, table: string, filter: string): Promise<TableData> =>
    requests.post<TableData>(`/tableData/rows/${id(connectionId)}`, { database, schema, table, filter }),
  script: (connectionId: string, database: string, schema: string, table: string, changes: TableChange[]): Promise<{ script: string }> =>
    requests.post<{ script: string }>(`/tableData/script/${id(connectionId)}`, { database, schema, table, changes }),
  // 200 also when a change failed (applied is false): the caller shows which one.
  apply: (connectionId: string, database: string, schema: string, table: string, changes: TableChange[]): Promise<ApplyResult> =>
    requests.post<ApplyResult>(`/tableData/apply/${id(connectionId)}`, { database, schema, table, changes }),
};

// Copy Table (2.5): starts a copy in the background (202 at once; progress and the outcome come over the hub) and stops
// it. Not for demo guests: the API answers 403.
const tableCopyApi = {
  // What a copy to another database type would do (2.11). Quiet: the dialog shows the error itself. signal: the dialog was
  // closed, or its form changed.
  review: (request: TableCopyRequest, signal: AbortSignal): Promise<TableCopyReview> =>
    axios.post<TableCopyReview>('/tableCopy/review', request, { quiet: true, signal }).then(responseBody),
  start: (request: StartTableCopyRequest): Promise<{ id: string }> =>
    requests.post<{ id: string }>('/tableCopy', request),
  // The review of several tables (2.14a). It can answer with the first ones only: ask again for the rest. Quiet, as review.
  reviewBatch: (request: TableCopyBatchRequest, signal: AbortSignal): Promise<TableCopyBatchReview> =>
    axios.post<TableCopyBatchReview>('/tableCopy/batch/review', request, { quiet: true, signal }).then(responseBody),
  checkBatch: (request: TableCopyBatchRequest, signal: AbortSignal): Promise<TableReplaceCheck> =>
    axios.post<TableReplaceCheck>('/tableCopy/batch/check', request, { quiet: true, signal }).then(responseBody),
  startBatch: (request: StartTableCopyBatchRequest): Promise<{ id: string }> =>
    requests.post<{ id: string }>('/tableCopy/batch', request),
  // Of one table or several. The outcome arrives as TableCopyFinished or TableCopyBatchFinished (Cancelled).
  cancel: (copyId: string): Promise<void> =>
    requests.post<void>(`/tableCopy/cancel/${encodeURIComponent(copyId)}`, {}),
};

// Convert to… (2.12): what the target holds under a name, the AI service's rewrite of a procedure, function or view, and
// its creation on the target. Not for demo guests (403); check and convert answer 404 when the assistant is off. Quiet:
// the dialog shows the errors itself.
const objectConversionApi = {
  // signal: the dialog was closed, or the name or the target changed.
  check: (request: ConversionRequest, signal: AbortSignal): Promise<ConversionCheckResult> =>
    axios.post<ConversionCheckResult>('/objectConversion/check', request, { quiet: true, signal }).then(responseBody),
  // No timeout: the server ends the wait for the AI service itself, and its setting can allow minutes. signal: Cancel.
  convert: (request: ConvertRequest, signal: AbortSignal): Promise<Conversion> =>
    axios.post<Conversion>('/objectConversion/convert', request, { quiet: true, timeout: 0, signal }).then(responseBody),
  // 200 also when the database refuses the statement. The server has 45 seconds for it and 15 to put a replaced object back,
  // which is more than the usual timeout.
  create: (request: CreateObjectRequest): Promise<ObjectCreated> =>
    axios.post<ObjectCreated>('/objectConversion/create', request, { quiet: true, timeout: 120_000 }).then(responseBody),
};

// The body of a CSV call: "options" (JSON) first and "file" second, in that order, because the server reads the upload as
// it arrives. No Content-Type is set, so the browser adds the multipart boundary itself.
function csvForm(options: object, file: Blob): FormData {
  const form = new FormData();
  form.append('options', new Blob([JSON.stringify(options)], { type: 'application/json' }));
  form.append('file', file, 'data.csv');
  return form;
}

// Import CSV (2.7): multipart uploads, "options" (JSON) first and "file" second. Quiet: the dialog shows the error itself.
// Guests may preview and get the script; import answers 403 to them.
const csvImportApi = {
  preview: (options: CsvPreviewRequest, sample: Blob): Promise<CsvPreview> =>
    axios.post<CsvPreview>('/csvImport/preview', csvForm(options, sample), { quiet: true }).then(responseBody),
  script: (connectionId: string, options: CsvImportRequest, sample: Blob): Promise<CsvImportScript> =>
    axios.post<CsvImportScript>(`/csvImport/script/${id(connectionId)}`, csvForm(options, sample), { quiet: true }).then(responseBody),
  // No timeout: a big file takes as long as it takes. signal: Stop. onProgress: bytes sent of total.
  import: (connectionId: string, options: CsvImportRequest, file: File, signal: AbortSignal,
    onProgress: (sent: number, total: number) => void): Promise<CsvImportResult> =>
    axios.post<CsvImportResult>(`/csvImport/import/${id(connectionId)}`, csvForm(options, file), {
      quiet: true,
      timeout: 0,
      signal,
      onUploadProgress: e => onProgress(e.loaded, e.total ?? file.size),
    }).then(responseBody),
};

// The AI assistant (2.6): writes, explains or fixes SQL. The answer is text for the editor; nothing is run. The server
// answers 404 when the assistant is off, 429 for a used-up allowance and 503 when no AI service answered. The dialog
// that asks shows that message itself, so the request is quiet (no toast): a toast on top would say it twice.
const assistantApi = {
  ask: (connectionId: string, request: AssistantRequest): Promise<AssistantAnswer> =>
    axios.post<AssistantAnswer>(`/assistant/${id(connectionId)}`, request, { quiet: true }).then(responseBody),
};

// A demo guest's connection to a sample database (serverType: which one): the server fills in the settings, so the
// password never reaches the browser.
const demoApi = {
  connect: (serverType: ServerType): Promise<ConnectedResult> =>
    requests.post<ConnectedResult>(`/demo/connect?serverType=${encodeURIComponent(serverType)}`, {}),
  // The same connection again, under its id, after the server forgot it.
  reconnect: (connectionId: string, serverType: ServerType): Promise<ConnectedResult> =>
    requests.post<ConnectedResult>(`/demo/reconnect/${id(connectionId)}?serverType=${encodeURIComponent(serverType)}`, {}),
};

const agent = {
  databaseConnectionApi,
  savedConnectionsApi,
  savedQueriesApi,
  demoApi,
  databaseSchemaApi,
  databaseCommandApi,
  assistantApi,
  serverActivityApi,
  tableDataApi,
  tableCopyApi,
  objectConversionApi,
  csvImportApi
};

export default agent;

