import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import useAuth from '../../contexts/auth/useAuth';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import useDatabaseSchemaContext from '../../contexts/databaseSchema/useDatabaseSchema';
import useOpenQueryText from '../../common/sharedHooks/useOpenQueryText';
import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import type { TableCopyMode, TableCopyFinished, TableRef } from '../../models/tableCopy/tableCopy';
import { hasSchemas, sqlDialect } from '../../models/connect/sqlDialect';
import { TABLE_NAME_MAX_LENGTH } from '../../models/tableCopy/tableCopyLimits';
import { serverTypeText } from '../../types/serverTypeOptions';
import { getErrorMessage } from '../../utils/errorMessage';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import FormField from '../../ui/common/FormField';
import Notice from '../../ui/common/Notice';
import Select from '../../ui/common/Select';
import TextField from '../../ui/common/TextField';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import { dialectOf, serverTypeOf } from '../connect/connectionFeatures';
import { getCompletionSchema, invalidateCompletionSchema } from '../databaseCommand/completion/completionSchemaCache';
import { databaseForServer, databaseList, queryTargetFor } from '../databaseCommand/queryBar/queryTargets';
import { objectText } from '../databaseTreeView/objectText';
import CopyTableReview from './CopyTableReview';
import TablePlace from './TablePlace';
import {
  cannotStartReason, copyTargetsFor, defaultCopyName, defaultSchema, isAcrossTypes, nameForServer, serverChoices, tablesIn,
  targetSchemas, targetTableName, targetTableText, type CopyDestination, type CopyForm,
} from './tableCopyForm';
import { failureText, formatElapsed, progressFraction, progressText, shownView, type CopyPhase, type ReviewedCopy } from './tableCopyState';
import useTableCopy from './useTableCopy';

interface Props {
  source: TableRef;
  destination: CopyDestination;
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
  showSchema: boolean;
  acrossTypes: boolean;
}

type SchemaState =
  | { state: 'loading' }
  | { state: 'failed'; message: string }
  | { state: 'loaded'; schemas: string[]; searchPath: string[]; relations: CompletionRelation[] };

const LOADING = [{ text: 'Loading…', value: '' }];

// How long clicks do nothing after the form and the review changed places.
const VIEW_SETTLE_MS = 500;

// "A new table": what it gets, and what it doesn't.
const CREATE_HINT = 'Columns, types, NOT NULL, defaults, identity and generated columns, and the primary key. Indexes, foreign keys, other constraints and triggers are not copied.';
const CREATE_HINT_WITH_CHECKS = "The table's own definition: columns, types, NOT NULL, defaults, checks, UNIQUE, generated columns and the primary key. Foreign keys, other indexes and triggers are not copied.";
const CREATE_HINT_ACROSS_TYPES = 'Columns with types of the other database, NOT NULL, the primary key and automatic numbering. The review shows them, and what is not copied, before anything is written.';

// acrossTypes: a copy to another database type has a note for every remark of its review, so they go into one box.
function finishedNotices(result: TableCopyFinished, acrossTypes: boolean) {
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
        {!acrossTypes && result.notes?.map(note => <Notice key={note} tone="info">{note}</Notice>)}
        {acrossTypes && result.notes && result.notes.length > 0 && (
          <Notice tone="info">
            <p>Good to know about the copy:</p>
            <div
              // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable list: focusable so the keyboard can scroll it
              tabIndex={0}
              role="region"
              aria-label="Remarks"
              className="mt-1 max-h-[40vh] overflow-y-auto outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
            >
              <ul className="flex list-disc flex-col gap-1 pl-5 text-sm [overflow-wrap:anywhere]">
                {result.notes.map((note, i) => <li key={i}>{note}</li>)}
              </ul>
            </div>
          </Notice>
        )}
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
  onReview: (form: CopyForm) => Promise<void>;
  onEdited: () => void;
  onStart: (form: CopyForm) => Promise<void>;
  onStop: () => void;
  onBack: () => void;
  // ModalWindow hands this to its child; the dialog closes through its own onClose.
  onCloseModal?: () => void;
}

function CopyTableBody({ source, destination, onClose, phase, onReview, onEdited, onStart, onStop, onBack }: BodyProps) {
  const ids = useId();
  // In the public demo: only servers of another type, and the review is where it ends (the API answers 403 to a copy).
  const { user } = useAuth();
  const isGuest = !!user?.guest;
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { databaseSchemas, fetchDatabases, fetchTables, resetTables } = useDatabaseSchemaContext();
  const { openQueryText } = useOpenQueryText();
  const rootRef = useRef<HTMLDivElement>(null);

  const targets = copyTargetsFor(destination, databaseServerConnections, source.connectionId, isGuest);
  const connected = targets
    .flatMap(c => (c.connectedResult ? [{ connection: c, result: c.connectedResult }] : []));

  // Changed only from the latest form (f => …): the default schema arrives by itself, and a key typed at that moment
  // must not put the old, empty one back.
  const [form, setForm] = useState<CopyForm>(() => {
    const own: CopyForm = {
      connectionId: source.connectionId,
      databaseName: source.databaseName,
      schema: '',
      mode: 'Create',
      newTable: defaultCopyName(source.table, nameMaxLengthOf(source.connectionId)),
      existingTable: '',
    };
    // To another server: the source's own isn't in the list, so the first one that is.
    return connected.length > 0 && !connected.some(e => e.result.connectionId === source.connectionId) ? onServer(own, connected[0].result.connectionId) : own;
  });
  const [schemaState, setSchemaState] = useState<SchemaState>({ state: 'loading' });
  const [target, setTarget] = useState<CopyTarget | null>(null);

  // A click meant for the view that was on screen must not act on the one that replaced it: the review often
  // arrives between the two clicks of a double click on Review, and the second would land on Copy, on Open as
  // script or outside the dialog, before anything was read. So for a moment after the form and the review change
  // places, clicks do nothing. Keyboard "clicks" (Enter or Space on a button) have detail 0 and are let through:
  // the focus rules below cover those.
  const view = shownView(phase);
  const previousView = useRef(view);
  const viewChangedAt = useRef(Number.NEGATIVE_INFINITY);
  // A layout effect: the time is set before the new view can be painted and clicked.
  useLayoutEffect(() => {
    if (previousView.current !== view) {
      if (previousView.current !== null && view !== null) {
        viewChangedAt.current = performance.now();
      }
      previousView.current = view;
    }
  }, [view]);
  useEffect(() => {
    const swallow = (e: MouseEvent) => {
      if (e.detail > 0 && performance.now() - viewChangedAt.current < VIEW_SETTLE_MS) {
        e.stopPropagation();
        e.preventDefault();
      }
    };
    // On the window and capturing, so it comes before ModalWindow's outside click, which listens on the document.
    window.addEventListener('click', swallow, true);
    return () => window.removeEventListener('click', swallow, true);
  }, []);

  // Of the picked server, which can be of another type than the source.
  const nameMaxLength = nameMaxLengthOf(form.connectionId);
  // MySQL and MariaDB: the schema is the database, which has its own field. The form holds it, but doesn't show it.
  const targetDialect = dialectOf(databaseServerConnections, form.connectionId);
  const showSchema = hasSchemas(targetDialect);
  // Always for a guest, who has nothing but the review.
  const acrossTypes = isGuest || isAcrossTypes(databaseServerConnections, source.connectionId, form.connectionId);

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
  const reviewing = phase.kind === 'reviewing';

  function nameMaxLengthOf(connectionId: string): number {
    return dialectOf(databaseServerConnections, connectionId).tableNameMaxLength ?? TABLE_NAME_MAX_LENGTH;
  }

  // The form after another server was picked.
  function onServer(f: CopyForm, connectionId: string): CopyForm {
    const entry = connected.find(e => e.result.connectionId === connectionId);
    if (!entry) {
      return f;
    }
    const list = databaseList(databaseSchemas?.find(s => s.connectionId === connectionId));
    const choice = databaseForServer(source.databaseName, entry.connection.name, list, entry.result.databaseName);
    return {
      ...f, connectionId, databaseName: choice.databaseName, schema: '',
      newTable: nameForServer(f.newTable, source.table, nameMaxLengthOf(f.connectionId), nameMaxLengthOf(connectionId)),
    };
  }

  // Both clear the schema, which only comes back when the server or database really changed, so picking the
  // one already chosen must do nothing.
  function handleServerChange(connectionId: string) {
    if (connectionId === form.connectionId) {
      return;
    }
    setForm(f => onServer(f, connectionId));
  }

  function handleDatabaseChange(name: string) {
    if (name === databaseName) {
      return;
    }
    setForm(f => ({ ...f, databaseName: name, schema: '' }));
  }

  // The form's button: a copy to another database type is reviewed first.
  function submit() {
    if (reason !== null || phase.kind !== 'form') {
      return;
    }
    if (acrossTypes) {
      void onReview(effective);
    } else {
      start(effective);
    }
  }

  // copied: the form as it is, or as it was reviewed.
  function start(copied: CopyForm) {
    setTarget({
      connectionId: copied.connectionId,
      serverName: queryTargetFor(copied.connectionId, copied.databaseName, databaseServerConnections).serverName,
      databaseName: copied.databaseName,
      schema: copied.schema,
      table: targetTableName(copied),
      mode: copied.mode,
      showSchema: hasSchemas(dialectOf(databaseServerConnections, copied.connectionId)),
      acrossTypes: isAcrossTypes(databaseServerConnections, source.connectionId, copied.connectionId),
    });
    void onStart(copied);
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
  // (ModalWindow places the focus then) and not while starting or reviewing (the button is still there, disabled). The
  // review's heading takes it instead of a button: it is there to be read.
  const previousKind = useRef(phase.kind);
  useEffect(() => {
    if (previousKind.current === phase.kind) {
      return;
    }
    const wasReviewing = previousKind.current === 'reviewing';
    previousKind.current = phase.kind;
    if (phase.kind === 'starting' || phase.kind === 'reviewing') {
      return;
    }
    if (phase.kind === 'form' && wasReviewing) {
      // The form was on screen all the time: whoever changed a field, or pressed Enter in one, is still there. Only the
      // Review button lost the focus while it was disabled, and it is the way to try again.
      if (!rootRef.current?.contains(document.activeElement)) {
        rootRef.current?.querySelector<HTMLElement>('[data-actions] button[type="submit"]')?.focus();
      }
      return;
    }
    const selector = phase.kind === 'form' ? 'select:not([disabled]), input:not([disabled])'
      : phase.kind === 'review' ? '[data-review-heading]' : '[data-actions] button:not([disabled])';
    rootRef.current?.querySelector<HTMLElement>(selector)?.focus();
  }, [phase.kind]);

  const sourceText = objectText(source.schema, source.table, hasSchemas(dialectOf(databaseServerConnections, source.connectionId)));

  function renderReview({ form: copied, review }: ReviewedCopy) {
    const table = targetTableName(copied);
    const targetType = serverTypeOf(databaseServerConnections, copied.connectionId);
    const sourceType = serverTypeOf(databaseServerConnections, source.connectionId);
    return (
      <div ref={rootRef}>
        <CopyTableReview
          review={review}
          mode={copied.mode}
          source={sourceTarget}
          sourceTable={sourceText}
          sourceType={sourceType ? serverTypeText(sourceType) : 'Source'}
          target={queryTargetFor(copied.connectionId, copied.databaseName, databaseServerConnections)}
          targetTable={objectText(copied.schema, table, hasSchemas(sqlDialect(targetType)))}
          targetType={targetType ? serverTypeText(targetType) : 'Target'}
          starting={starting}
          isGuest={isGuest}
          onOpenAsScript={script => {
            // Closed as after Import CSV's: the tab is behind the dialog.
            if (openQueryText(script, `Create ${table}`, { connectionId: copied.connectionId, databaseName: copied.databaseName })) {
              onClose();
            }
          }}
          onBack={onBack}
          onCopy={() => start(copied)}
        />
      </div>
    );
  }

  if (phase.kind === 'review') {
    return renderReview(phase.reviewed);
  }
  // Copy was clicked in the review: it stays until the copy runs.
  if (phase.kind === 'starting' && phase.reviewed) {
    return renderReview(phase.reviewed);
  }

  if (phase.kind === 'form' || phase.kind === 'reviewing' || phase.kind === 'starting') {
    const databaseValues = dbList.state === 'loaded' ? dbList.names.map(n => ({ text: n, value: n })) : LOADING;
    const schemaValues = loaded ? loaded.schemas.map(s => ({ text: s, value: s })) : LOADING;
    const tableValues = loaded ? tables.map(t => ({ text: t, value: t })) : LOADING;
    const modeName = `${ids}-mode`;

    return (
      <form
        className="flex w-[min(560px,calc(100vw-4rem))] flex-col"
        onSubmit={e => {
          e.preventDefault();
          submit();
        }}
        // Any field of it: a review that is on its way, or the last one's error, is about the old choices.
        onChange={onEdited}
      >
        <div ref={rootRef} className="flex flex-col">
          {/* A disabled fieldset disables every control in it: nothing can change once Copy was clicked. */}
          <fieldset
            disabled={starting}
            className="m-0 grid min-w-0 grid-cols-[max-content_minmax(0,1fr)] gap-x-3 gap-y-2 border-0 px-4 py-3"
          >
            {/* Where the table goes stands out, and follows every choice below. */}
            <div className="col-span-2 mb-1 overflow-hidden rounded-[3px] border border-line">
              <div className="bg-surface px-3 py-1.5">
                <TablePlace label="From" place={sourceTarget} table={sourceText} />
              </div>
              <div data-copy-target className="border-t border-line bg-selected px-3 py-1.5 text-on-selected">
                <TablePlace
                  label="To"
                  place={queryTargetFor(form.connectionId, databaseName, databaseServerConnections)}
                  table={targetTableText(effective, showSchema)}
                  highlighted
                />
              </div>
            </div>

            <div role="group" aria-labelledby={`${ids}-destination`} className="col-span-2 grid grid-cols-subgrid gap-y-2">
              <p id={`${ids}-destination`} className="col-span-2 font-semibold">Destination</p>
              {destination === 'OtherServer' && (
                <FormField label="Server" htmlFor={`${ids}-server`} layout="side">
                  <Select
                    id={`${ids}-server`}
                    value={form.connectionId}
                    values={serverChoices(targets, serverTypeOf(databaseServerConnections, source.connectionId))}
                    onChange={handleServerChange}
                  />
                </FormField>
              )}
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
            </div>

            <fieldset className="col-span-2 m-0 my-1 flex min-w-0 flex-col gap-2 border-0 p-0">
              <legend className="mb-1 p-0 font-semibold">What to copy into</legend>
              {([
                ['Create', 'A new table', acrossTypes ? CREATE_HINT_ACROSS_TYPES : targetDialect.copyKeepsChecks ? CREATE_HINT_WITH_CHECKS : CREATE_HINT],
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
          {reason !== null && schemaState.state !== 'loading' && !starting && (showSchema || form.schema !== '') && (
            <p className="px-4 pb-2 text-xs text-fg-muted">{reason}</p>
          )}
          {phase.kind === 'form' && phase.reviewError !== undefined && (
            <div className="px-4 pb-3">
              {/* PostgreSQL's DETAIL and HINT come on lines of their own. */}
              <Notice tone="error"><span className="whitespace-pre-wrap [overflow-wrap:anywhere]">{phase.reviewError}</span></Notice>
            </div>
          )}
          <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
            <Button type={ButtonType.secondary} disabled={starting} onClick={onClose}>Cancel</Button>
            {/* No onClick: it is the form's submit button, so Enter in the name field starts the copy (or the review) too. */}
            <Button type={ButtonType.primary} disabled={reason !== null || starting || reviewing}>
              {starting ? 'Starting…' : reviewing ? 'Reviewing…' : acrossTypes ? 'Review' : 'Copy'}
            </Button>
          </div>
        </div>
      </form>
    );
  }

  const where = target ? `${target.serverName} · ${target.databaseName} · ${objectText(target.schema, target.table, target.showSchema)}` : '';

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
      <div className="flex flex-col gap-2 px-4 py-3">{finishedNotices(result, target?.acrossTypes === true)}</div>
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

// Copies one table to another database, on the same server or on another connected one (destination: the menu has an entry for
// each), which can be of another type: then the form is followed by a review. While the copy runs the dialog can't be closed (Stop is the way out): closing it would leave a
// copy nobody can stop or see the end of. A review only reads, so closing the dialog just cancels it.
export default function CopyTableDialog({ source, destination, onClose }: Props) {
  const { phase, review, edited, start, stop, back } = useTableCopy(source);
  const canClose = phase.kind !== 'starting' && phase.kind !== 'running';
  return (
    <ModalWindow name="copyTable" title={destination === 'SameServer' ? 'Copy table' : 'Copy table to another server'} canClose={canClose} onClose={onClose}>
      <CopyTableBody
        source={source} destination={destination} onClose={onClose} phase={phase}
        onReview={review} onEdited={edited} onStart={start} onStop={stop} onBack={back}
      />
    </ModalWindow>
  );
}
