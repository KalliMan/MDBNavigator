import { useEffect, useId, useRef, useState } from 'react';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import useDatabaseSchemaContext from '../../contexts/databaseSchema/useDatabaseSchema';
import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import type { TableCopyMode, TableCopyFinished, TableRef } from '../../models/tableCopy/tableCopy';
import { hasSchemas } from '../../models/connect/sqlDialect';
import { TABLE_NAME_MAX_LENGTH } from '../../models/tableCopy/tableCopyLimits';
import { connectionAddress } from '../../utils/connectionColor';
import { getErrorMessage } from '../../utils/errorMessage';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import FormField from '../../ui/common/FormField';
import Notice from '../../ui/common/Notice';
import Select from '../../ui/common/Select';
import TextField from '../../ui/common/TextField';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import { dialectOf } from '../connect/connectionFeatures';
import { getCompletionSchema, invalidateCompletionSchema } from '../databaseCommand/completion/completionSchemaCache';
import { databaseForServer, databaseList, queryTargetFor } from '../databaseCommand/queryTargets';
import { objectText } from '../databaseTreeView/objectText';
import {
  cannotStartReason, copyTargetConnections, defaultCopyName, defaultSchema, tablesIn, targetSchemas, targetTableName, type CopyForm,
} from './tableCopyForm';
import { failureText, formatElapsed, progressFraction, progressText, type CopyPhase } from './tableCopyState';
import useTableCopy from './useTableCopy';

interface Props {
  source: TableRef;
  onClose: () => void;
}

// What the target looks like in the running and finished views: the form can't be read then, it may be edited again.
interface CopyTarget {
  connectionId: string;
  serverName: string;
  databaseName: string;
  schema: string;
  table: string;
  mode: TableCopyMode;
}

type SchemaState =
  | { state: 'loading' }
  | { state: 'failed'; message: string }
  | { state: 'loaded'; schemas: string[]; searchPath: string[]; relations: CompletionRelation[] };

const LOADING = [{ text: 'Loading…', value: '' }];

function Square({ color }: { color: string }) {
  return <span className="size-2.5 flex-none rounded-[2px]" style={{ backgroundColor: color }} aria-hidden="true" />;
}

function finishedNotices(result: TableCopyFinished) {
  if (result.status === 'Completed') {
    return (
      <>
        <Notice tone="success">
          Copied {progressText(result.rowsCopied, null)} in {formatElapsed(result.elapsedMs)}.
        </Notice>
        {result.skippedColumns.length > 0 && (
          <Notice tone="info">
            Not copied, no column of that name in the target: {result.skippedColumns.join(', ')}.
          </Notice>
        )}
        {result.notes?.map(note => <Notice key={note} tone="info">{note}</Notice>)}
      </>
    );
  }
  if (result.status === 'Cancelled') {
    return <Notice tone="info">Stopped. Nothing was written.</Notice>;
  }
  return <Notice tone="error">{failureText(result)}</Notice>;
}

interface BodyProps extends Props {
  phase: CopyPhase;
  onStart: (form: CopyForm) => Promise<void>;
  onStop: () => void;
  onBack: () => void;
  // ModalWindow hands this to its child; the dialog closes through its own onClose.
  onCloseModal?: () => void;
}

function CopyTableBody({ source, onClose, phase, onStart, onStop, onBack }: BodyProps) {
  const ids = useId();
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { databaseSchemas, fetchDatabases, fetchTables, resetTables } = useDatabaseSchemaContext();
  const rootRef = useRef<HTMLDivElement>(null);
  // Every target is of the source's server type (copyTargetConnections).
  const dialect = dialectOf(databaseServerConnections, source.connectionId);
  const nameMaxLength = dialect.tableNameMaxLength ?? TABLE_NAME_MAX_LENGTH;
  // MySQL and MariaDB: the schema is the database, which has its own field. The form holds it, but doesn't show it.
  const showSchema = hasSchemas(dialect);

  // Changed only from the latest form (f => …): the default schema arrives by itself, and a key typed at that moment
  // must not put the old, empty one back.
  const [form, setForm] = useState<CopyForm>({
    connectionId: source.connectionId,
    databaseName: source.databaseName,
    schema: '',
    mode: 'Create',
    newTable: defaultCopyName(source.table, nameMaxLength),
    existingTable: '',
  });
  const [schemaState, setSchemaState] = useState<SchemaState>({ state: 'loading' });
  const [target, setTarget] = useState<CopyTarget | null>(null);

  const connected = copyTargetConnections(databaseServerConnections, source.connectionId)
    .flatMap(c => (c.connectedResult ? [{ connection: c, result: c.connectedResult }] : []));
  const sourceTarget = queryTargetFor(source.connectionId, source.databaseName, databaseServerConnections);

  // The database: the one picked, unless the server's list is loaded and doesn't have it (after the server changed
  // while that list was still loading): then the same choice a server change makes.
  const targetEntry = connected.find(e => e.result.connectionId === form.connectionId);
  const dbList = databaseList(databaseSchemas?.find(s => s.connectionId === form.connectionId));
  const databaseName = dbList.state === 'loaded' && !dbList.names.includes(form.databaseName)
    ? databaseForServer(source.databaseName, targetEntry?.connection.name ?? '', dbList, targetEntry?.result.databaseName).databaseName
    : form.databaseName;

  // The schemas and tables of the picked database. An answer for an older choice is dropped.
  useEffect(() => {
    if (!form.connectionId || !databaseName) {
      return;
    }
    let current = true;
    setSchemaState({ state: 'loading' });
    getCompletionSchema(form.connectionId, databaseName)
      .then(completion => {
        if (!current) {
          return;
        }
        const schemas = targetSchemas(completion.schemas);
        setSchemaState({ state: 'loaded', schemas, searchPath: completion.searchPath, relations: completion.relations });
        setForm(f => ({ ...f, schema: defaultSchema(schemas, completion.searchPath, source.schema) }));
      })
      .catch((e: unknown) => {
        if (current) {
          setSchemaState({ state: 'failed', message: getErrorMessage(e) });
          setForm(f => ({ ...f, schema: '' }));
        }
      });
    return () => { current = false; };
  }, [form.connectionId, databaseName, source.schema]);

  const loaded = schemaState.state === 'loaded' ? schemaState : null;
  const tables = loaded ? tablesIn(loaded.relations, form.schema) : [];
  // Append: the picked table, or the first when the schema changed under it.
  const existingTable = tables.includes(form.existingTable) ? form.existingTable : (tables[0] ?? '');
  const effective: CopyForm = { ...form, databaseName, existingTable };
  const reason = cannotStartReason(effective, source, loaded ? tables : null, nameMaxLength);
  const starting = phase.kind === 'starting';

  function handleServerChange(connectionId: string) {
    const entry = connected.find(e => e.result.connectionId === connectionId);
    if (!entry) {
      return;
    }
    const list = databaseList(databaseSchemas?.find(s => s.connectionId === connectionId));
    const choice = databaseForServer(source.databaseName, entry.connection.name, list, entry.result.databaseName);
    setForm(f => ({ ...f, connectionId, databaseName: choice.databaseName, schema: '' }));
  }

  function handleDatabaseChange(name: string) {
    setForm(f => ({ ...f, databaseName: name, schema: '' }));
  }

  function start() {
    if (reason !== null || starting) {
      return;
    }
    setTarget({
      connectionId: effective.connectionId,
      serverName: targetEntry?.connection.name ?? 'Unknown server',
      databaseName: effective.databaseName,
      schema: effective.schema,
      table: targetTableName(effective),
      mode: effective.mode,
    });
    void onStart(effective);
  }

  // After a table was created, or may have been, the target database's table list in the tree and the editor's names are out of date.
  // The tree is refreshed only when it already loaded that database's tables: otherwise expanding the node loads them.
  const refreshedCopyId = useRef<string | null>(null);
  useEffect(() => {
    if (phase.kind !== 'finished' || (phase.result.status !== 'Completed' && phase.result.errorCode !== 'OutcomeUnknown')
        || !target || target.mode !== 'Create' || refreshedCopyId.current === phase.result.copyId) {
      return;
    }
    refreshedCopyId.current = phase.result.copyId;
    invalidateCompletionSchema(target.connectionId, target.databaseName);
    const database = databaseSchemas
      ?.find(s => s.connectionId === target.connectionId)
      ?.databasesDetails?.databases.find(d => d.name === target.databaseName);
    if (database?.tablesDetails) {
      resetTables(target.connectionId, target.databaseName);
      void fetchTables(target.connectionId, target.databaseName);
    }
  }, [phase, target, databaseSchemas, resetTables, fetchTables]);

  // The control that had the focus is gone when the view changes (the Copy button after a click), so the focus goes
  // to the new view's first action, or to the first field when the form comes back. Not on the first render
  // (ModalWindow places the focus then) and not while starting (the Copy button is still there, disabled).
  const previousKind = useRef(phase.kind);
  useEffect(() => {
    if (previousKind.current === phase.kind) {
      return;
    }
    previousKind.current = phase.kind;
    if (phase.kind === 'starting') {
      return;
    }
    const selector = phase.kind === 'form' ? 'select:not([disabled]), input:not([disabled])' : '[data-actions] button:not([disabled])';
    rootRef.current?.querySelector<HTMLElement>(selector)?.focus();
  }, [phase.kind]);

  const sourceText = objectText(source.schema, source.table, showSchema);
  const targetText = target ? objectText(target.schema, target.table, showSchema) : '';

  if (phase.kind === 'form' || phase.kind === 'starting') {
    const serverValues = connected.map(({ connection, result }) => ({
      value: result.connectionId,
      text: `${connection.name} (${connectionAddress(result)})`,
    }));
    const databaseValues = dbList.state === 'loaded' ? dbList.names.map(n => ({ text: n, value: n })) : LOADING;
    const schemaValues = loaded ? loaded.schemas.map(s => ({ text: s, value: s })) : LOADING;
    const tableValues = loaded ? tables.map(t => ({ text: t, value: t })) : LOADING;
    const modeName = `${ids}-mode`;

    return (
      <form
        className="flex w-[min(560px,calc(100vw-4rem))] flex-col"
        onSubmit={e => {
          e.preventDefault();
          start();
        }}
      >
        <div ref={rootRef} className="flex flex-col">
          {/* A disabled fieldset disables every control in it: nothing can change once Copy was clicked. */}
          <fieldset
            disabled={starting}
            className="m-0 grid min-w-0 grid-cols-[max-content_minmax(0,1fr)] gap-x-3 gap-y-2 border-0 px-4 py-3"
          >
            <p className="col-span-2 mb-1 flex min-w-0 flex-wrap items-center gap-x-2 text-sm">
              <span className="text-fg-muted">From</span>
              <Square color={sourceTarget.color} />
              <span className="font-medium">{sourceTarget.serverName}</span>
              <span className="min-w-0 break-all font-mono text-xs text-fg-muted">{source.databaseName} · {sourceText}</span>
            </p>

            <FormField label="Server" htmlFor={`${ids}-server`} layout="side">
              <Select id={`${ids}-server`} value={form.connectionId} values={serverValues} onChange={handleServerChange} />
            </FormField>
            <FormField label="Database" htmlFor={`${ids}-database`} layout="side">
              <Select
                id={`${ids}-database`}
                value={dbList.state === 'loaded' ? databaseName : ''}
                values={databaseValues}
                disabled={dbList.state !== 'loaded'}
                onChange={handleDatabaseChange}
              />
            </FormField>
            {dbList.state === 'failed' && (
              <div className="col-span-2">
                <Notice tone="error">
                  <div className="flex items-center justify-between gap-3">
                    <span>Couldn&apos;t load the databases: {dbList.message}</span>
                    <Button type={ButtonType.secondary} onClick={() => void fetchDatabases(form.connectionId)}>Retry</Button>
                  </div>
                </Notice>
              </div>
            )}

            {showSchema && (
              <FormField label="Schema" htmlFor={`${ids}-schema`} layout="side">
                <Select
                  id={`${ids}-schema`}
                  value={loaded ? form.schema : ''}
                  values={schemaValues}
                  disabled={!loaded}
                  onChange={schema => setForm(f => ({ ...f, schema }))}
                />
              </FormField>
            )}
            {schemaState.state === 'failed' && (
              <div className="col-span-2">
                <Notice tone="error">Couldn&apos;t load the {showSchema ? 'schemas' : 'tables'}: {schemaState.message}</Notice>
              </div>
            )}

            <fieldset className="col-span-2 m-0 my-1 flex min-w-0 flex-col gap-2 border-0 p-0">
              <legend className="mb-1 p-0">What to copy into</legend>
              {([
                ['Create', 'A new table',
                  'Columns, types, NOT NULL, defaults, identity and generated columns, and the primary key. Indexes, foreign keys, other constraints and triggers are not copied.'],
                ['Append', 'An existing table',
                  'Rows are added; columns are matched by name, and source columns without a match are left out.'],
              ] as [TableCopyMode, string, string][]).map(([mode, text, hint]) => (
                <div key={mode} className="flex items-start gap-2">
                  <input
                    id={`${modeName}-${mode}`}
                    type="radio"
                    name={modeName}
                    value={mode}
                    checked={form.mode === mode}
                    onChange={() => setForm(f => ({ ...f, mode }))}
                    aria-describedby={`${modeName}-${mode}-hint`}
                    className="mt-1 size-4 flex-none cursor-pointer accent-accent disabled:cursor-not-allowed"
                  />
                  <div className="flex min-w-0 flex-col">
                    <label htmlFor={`${modeName}-${mode}`} className="cursor-pointer">{text}</label>
                    <p id={`${modeName}-${mode}-hint`} className="text-xs text-fg-muted">{hint}</p>
                  </div>
                </div>
              ))}
            </fieldset>

            {form.mode === 'Create' ? (
              <TextField
                label="New table name"
                type="text"
                layout="side"
                value={form.newTable}
                onChange={newTable => setForm(f => ({ ...f, newTable }))}
                maxLength={nameMaxLength}
                autoComplete="off"
              />
            ) : (
              <FormField label="Table" htmlFor={`${ids}-table`} layout="side">
                {loaded && tables.length === 0 ? (
                  <p className="flex h-7 items-center text-sm text-fg-muted">No tables in this {showSchema ? 'schema' : 'database'}.</p>
                ) : (
                  <Select
                    id={`${ids}-table`}
                    value={loaded ? existingTable : ''}
                    values={tableValues}
                    disabled={!loaded}
                    onChange={t => setForm(f => ({ ...f, existingTable: t }))}
                  />
                )}
              </FormField>
            )}
          </fieldset>
        </div>
        {reason !== null && schemaState.state !== 'loading' && !starting && (showSchema || form.schema !== '') && (
          <p className="px-4 pb-2 text-xs text-fg-muted">{reason}</p>
        )}
        <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
          <Button type={ButtonType.secondary} disabled={starting} onClick={onClose}>Cancel</Button>
          {/* No onClick: it is the form's submit button, so Enter in the name field starts the copy too. */}
          <Button type={ButtonType.primary} disabled={reason !== null || starting}>
            {starting ? 'Starting…' : 'Copy'}
          </Button>
        </div>
      </form>
    );
  }

  const where = target ? `${target.serverName} · ${target.databaseName} · ${targetText}` : '';

  if (phase.kind === 'running') {
    const fraction = progressFraction(phase.rowsCopied, phase.estimatedRows);
    const percent = fraction === null ? null : Math.round(fraction * 100);
    return (
      <div ref={rootRef} className="flex w-[min(560px,calc(100vw-4rem))] flex-col">
        <div className="flex flex-col gap-3 px-4 py-3">
          <p className="break-words">
            Copying <span className="font-mono text-[13px]">{sourceText}</span> to <span className="font-mono text-[13px]">{where}</span>…
          </p>
          {percent !== null && (
            <div
              role="progressbar"
              aria-label="Copy progress"
              aria-valuemin={0}
              aria-valuemax={100}
              aria-valuenow={percent}
              className="h-2 overflow-hidden rounded-full bg-surface ring-1 ring-line"
            >
              <div className="h-full bg-accent transition-[width]" style={{ width: `${percent}%` }} />
            </div>
          )}
          <p className="text-sm text-fg-muted" aria-live="polite">
            {progressText(phase.rowsCopied, phase.estimatedRows)} · {formatElapsed(phase.elapsedMs)}
          </p>
        </div>
        <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
          <Button type={ButtonType.danger} disabled={phase.stopping} onClick={onStop}>
            {phase.stopping ? 'Stopping…' : 'Stop'}
          </Button>
        </div>
      </div>
    );
  }

  if (phase.kind === 'lost') {
    return (
      <div ref={rootRef} className="flex w-[min(560px,calc(100vw-4rem))] flex-col">
        <div className="px-4 py-3">
          <Notice tone="info">
            The connection to the server&apos;s progress messages was lost. The copy may still be running; refresh the target
            database&apos;s tables later to see.
          </Notice>
        </div>
        <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
          <Button type={ButtonType.primary} onClick={onClose}>Close</Button>
        </div>
      </div>
    );
  }

  const result = phase.result;
  return (
    <div ref={rootRef} className="flex w-[min(560px,calc(100vw-4rem))] flex-col">
      <div className="flex flex-col gap-2 px-4 py-3">{finishedNotices(result)}</div>
      <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
        {result.status === 'Completed' ? (
          <Button type={ButtonType.primary} onClick={onClose}>Close</Button>
        ) : (
          <>
            <Button type={ButtonType.secondary} onClick={onBack}>Back</Button>
            <Button type={ButtonType.secondary} onClick={onClose}>Close</Button>
          </>
        )}
      </div>
    </div>
  );
}

// Copies one table to another database, on the same server or on another connected one. While the copy runs the dialog
// can't be closed (Stop is the way out): closing it would leave a copy nobody can stop or see the end of.
export default function CopyTableDialog({ source, onClose }: Props) {
  const { phase, start, stop, back } = useTableCopy(source);
  const canClose = phase.kind === 'form' || phase.kind === 'finished' || phase.kind === 'lost';
  return (
    <ModalWindow name="copyTable" title="Copy table" canClose={canClose} onClose={onClose}>
      <CopyTableBody source={source} onClose={onClose} phase={phase} onStart={start} onStop={stop} onBack={back} />
    </ModalWindow>
  );
}
