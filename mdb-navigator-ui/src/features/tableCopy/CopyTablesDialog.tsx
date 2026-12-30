import { useEffect, useId, useRef, useState } from 'react';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import useDatabaseSchemaContext from '../../contexts/databaseSchema/useDatabaseSchema';
import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import type { Table } from '../../models/schema/table/table';
import type { CopyTablesSource } from '../../models/tableCopy/tableCopyBatch';
import { hasSchemas } from '../../models/connect/sqlDialect';
import agent from '../../services/apiAgent';
import { serverTypeText } from '../../types/serverTypeOptions';
import { getErrorMessage } from '../../utils/errorMessage';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import FormField from '../../ui/common/FormField';
import Notice from '../../ui/common/Notice';
import Select from '../../ui/common/Select';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import { dialectOf, serverTypeOf } from '../connect/connectionFeatures';
import { getCompletionSchema, invalidateCompletionSchema } from '../databaseCommand/completion/completionSchemaCache';
import { databaseForServer, databaseList, queryTargetFor } from '../databaseCommand/queryBar/queryTargets';
import { CREATE_HINT, CREATE_HINT_ACROSS_TYPES, CREATE_HINT_WITH_CHECKS } from './copyHints';
import CopyTablesResult from './CopyTablesResult';
import CopyTablesReview from './CopyTablesReview';
import {
  cannotStartReason, effectiveSelection, firstSourceSchema, offeredTables, sourceSchemas, tablesOf, takenNames, type CopyTablesForm,
} from './copyTablesForm';
import { shownView, tablesText, type CopyTablesPhase, type ReviewedTables } from './copyTablesState';
import { copyTargetConnections, defaultSchema, isAcrossTypes, serverChoices, targetSchemas } from './tableCopyForm';
import { formatElapsed, progressText } from './tableCopyState';
import TablePicker from './TablePicker';
import TablePlace from './TablePlace';
import useCopyTables from './useCopyTables';
import useViewSettle from './useViewSettle';

interface Props {
  source: CopyTablesSource;
  onClose: () => void;
}

type SourceState =
  | { state: 'loading' }
  | { state: 'failed'; message: string }
  | { state: 'loaded'; tables: Table[]; searchPath: string[] };

type TargetState =
  | { state: 'loading' }
  | { state: 'failed'; message: string }
  | { state: 'loaded'; schemas: string[]; searchPath: string[]; relations: CompletionRelation[]; ignoreCase: boolean; truncated: boolean };

const LOADING = [{ text: 'Loading…', value: '' }];
const WIDTH = 'flex w-[min(560px,calc(100vw-4rem))] flex-col';

interface BodyProps extends Props {
  phase: CopyTablesPhase;
  onReview: (form: CopyTablesForm, tables: string[]) => Promise<void>;
  onEdited: () => void;
  onStart: (form: CopyTablesForm, tables: string[]) => Promise<void>;
  onStop: () => void;
  onBack: () => void;
  // ModalWindow hands this to its child; the dialog closes through its own onClose.
  onCloseModal?: () => void;
}

function CopyTablesBody({ source, onClose, phase, onReview, onEdited, onStart, onStop, onBack }: BodyProps) {
  const ids = useId();
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { databaseSchemas, fetchDatabases, fetchTables, resetTables } = useDatabaseSchemaContext();
  const rootRef = useRef<HTMLDivElement>(null);

  const targets = copyTargetConnections(databaseServerConnections, source.connectionId);
  const connected = targets.flatMap(c => (c.connectedResult ? [{ connection: c, result: c.connectedResult }] : []));

  // What was picked. The two schemas are '' until the user picks one: then the default counts, which is known only when the
  // names have arrived.
  const [form, setForm] = useState<CopyTablesForm>(() => {
    const own: CopyTablesForm = {
      sourceSchema: '', connectionId: source.connectionId, databaseName: source.databaseName, schema: '', selected: new Set(),
    };
    const other = connected.find(e => e.result.connectionId !== source.connectionId);
    return other ? onServer(own, other.result.connectionId) : own;
  });
  const [sourceState, setSourceState] = useState<SourceState>({ state: 'loading' });
  const [targetState, setTargetState] = useState<TargetState>({ state: 'loading' });
  // Counted up to load the names again: the source's by Retry, the target's when a copy is over.
  const [sourceLoads, setSourceLoads] = useState(0);
  const [targetLoads, setTargetLoads] = useState(0);
  // Where the running copy goes: the form may be changed after it.
  const [target, setTarget] = useState<{ connectionId: string; databaseName: string } | null>(null);

  useViewSettle(shownView(phase));

  // The tree's list, which has no views and is never cut, without the partitions. The search path only picks the first
  // schema, so without it the dialog works as well.
  useEffect(() => {
    let current = true;
    setSourceState({ state: 'loading' });
    Promise.all([
      agent.databaseSchemaApi.fetchTables(source.connectionId, source.databaseName),
      getCompletionSchema(source.connectionId, source.databaseName).then(completion => completion.searchPath, () => []),
    ])
      .then(([{ tables }, searchPath]) => {
        if (current) {
          setSourceState({ state: 'loaded', tables: offeredTables(tables), searchPath });
        }
      })
      .catch((e: unknown) => {
        if (current) {
          setSourceState({ state: 'failed', message: getErrorMessage(e) });
        }
      });
    return () => { current = false; };
  }, [source, sourceLoads]);

  // The database: the one picked, unless the server's list is loaded and doesn't have it (as in Copy Table).
  const targetEntry = connected.find(e => e.result.connectionId === form.connectionId);
  const dbList = databaseList(databaseSchemas?.find(s => s.connectionId === form.connectionId));
  const databaseName = dbList.state === 'loaded' && !dbList.names.includes(form.databaseName)
    ? databaseForServer(source.databaseName, targetEntry?.connection.name ?? '', dbList, targetEntry?.result.databaseName).databaseName
    : form.databaseName;

  // The schemas and names of the picked database. An answer for an older choice is dropped.
  useEffect(() => {
    if (!form.connectionId || !databaseName) {
      return;
    }
    let current = true;
    setTargetState({ state: 'loading' });
    getCompletionSchema(form.connectionId, databaseName)
      .then(completion => {
        if (current) {
          setTargetState({
            state: 'loaded', schemas: targetSchemas(completion.schemas), searchPath: completion.searchPath, relations: completion.relations,
            ignoreCase: completion.caseSensitive === false, truncated: completion.truncated,
          });
        }
      })
      .catch((e: unknown) => {
        if (current) {
          setTargetState({ state: 'failed', message: getErrorMessage(e) });
        }
      });
    return () => { current = false; };
  }, [form.connectionId, databaseName, targetLoads]);

  // MySQL, MariaDB and SQLite: the schema isn't the user's to pick. The form holds it, but doesn't show it.
  const sourceHasSchemas = hasSchemas(dialectOf(databaseServerConnections, source.connectionId));
  const targetDialect = dialectOf(databaseServerConnections, form.connectionId);
  const showSchema = hasSchemas(targetDialect);
  const acrossTypes = isAcrossTypes(databaseServerConnections, source.connectionId, form.connectionId);

  const loadedSource = sourceState.state === 'loaded' ? sourceState : null;
  const schemas = loadedSource ? sourceSchemas(loadedSource.tables) : [];
  const sourceSchema = form.sourceSchema || firstSourceSchema(schemas, loadedSource?.searchPath ?? []);
  const tables = loadedSource ? tablesOf(loadedSource.tables, sourceSchema) : [];

  const loaded = targetState.state === 'loaded' ? targetState : null;
  const schema = !loaded ? ''
    : loaded.schemas.includes(form.schema) ? form.schema
    : defaultSchema(loaded.schemas, loaded.searchPath, sourceSchema);
  const ignoreCase = loaded?.ignoreCase === true;
  // The tables' own schema has all of their names, and the reason below says what is wrong with it: no table is marked for that.
  const isOwnSchema = form.connectionId === source.connectionId && databaseName === source.databaseName && schema === sourceSchema;
  const taken = takenNames(tables, loaded && !isOwnSchema ? loaded.relations : [], schema, ignoreCase);
  const picked = effectiveSelection(tables, form.selected, taken);
  const effective: CopyTablesForm = { ...form, sourceSchema, databaseName, schema };
  const reason = cannotStartReason(effective, source, picked, ignoreCase, showSchema);
  const starting = phase.kind === 'starting';
  const reviewing = phase.kind === 'reviewing';

  // The form after another server was picked.
  function onServer(f: CopyTablesForm, connectionId: string): CopyTablesForm {
    const entry = connected.find(e => e.result.connectionId === connectionId);
    if (!entry) {
      return f;
    }
    const list = databaseList(databaseSchemas?.find(s => s.connectionId === connectionId));
    const choice = databaseForServer(source.databaseName, entry.connection.name, list, entry.result.databaseName);
    return { ...f, connectionId, databaseName: choice.databaseName, schema: '' };
  }

  // Every choice goes through here: a review that is on its way, or the last one's error, is about the old ones.
  function change(update: (f: CopyTablesForm) => CopyTablesForm) {
    onEdited();
    setForm(update);
  }

  // The form's button: a copy to another database type is reviewed first.
  function submit() {
    if (reason !== null || phase.kind !== 'form') {
      return;
    }
    if (acrossTypes) {
      void onReview(effective, picked);
    } else {
      start(effective, picked);
    }
  }

  // copied: the form as it is, or as it was reviewed.
  function start(copied: CopyTablesForm, names: string[]) {
    setTarget({ connectionId: copied.connectionId, databaseName: copied.databaseName });
    void onStart(copied, names);
  }

  // When the copy is over: the names on the target are read again, so that Back shows which tables are there now, and the tree's
  // list when a table was made, or may have been. The tree is refreshed only when it already loaded that database's tables:
  // otherwise expanding the node loads them.
  const refreshedCopyId = useRef<string | null>(null);
  useEffect(() => {
    if (phase.kind !== 'finished' || !target || refreshedCopyId.current === phase.result.copyId) {
      return;
    }
    refreshedCopyId.current = phase.result.copyId;
    invalidateCompletionSchema(target.connectionId, target.databaseName);
    setTargetLoads(n => n + 1);
    if (!phase.result.tables.some(t => t.status === 'Completed' || t.errorCode === 'OutcomeUnknown')) {
      return;
    }
    const database = databaseSchemas
      ?.find(s => s.connectionId === target.connectionId)
      ?.databasesDetails?.databases.find(d => d.name === target.databaseName);
    if (database?.tablesDetails) {
      resetTables(target.connectionId, target.databaseName);
      void fetchTables(target.connectionId, target.databaseName);
    }
  }, [phase, target, databaseSchemas, resetTables, fetchTables]);

  // Where the focus goes when the view changes: the same rules as in CopyTableDialog.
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
      // The form was on screen all the time: only the Review button lost the focus while it was disabled.
      if (!rootRef.current?.contains(document.activeElement)) {
        rootRef.current?.querySelector<HTMLElement>('[data-actions] button[type="submit"]')?.focus();
      }
      return;
    }
    const selector = phase.kind === 'form' ? 'select:not([disabled]), input:not([disabled])'
      : phase.kind === 'review' ? '[data-review-heading]' : '[data-actions] button:not([disabled])';
    rootRef.current?.querySelector<HTMLElement>(selector)?.focus();
  }, [phase.kind]);

  const sourceTarget = queryTargetFor(source.connectionId, source.databaseName, databaseServerConnections);

  function renderReview({ form: copied, tables: reviews }: ReviewedTables) {
    const sourceType = serverTypeOf(databaseServerConnections, source.connectionId);
    const targetType = serverTypeOf(databaseServerConnections, copied.connectionId);
    return (
      <div ref={rootRef}>
        <CopyTablesReview
          tables={reviews}
          source={sourceTarget}
          sourceSchema={sourceHasSchemas ? copied.sourceSchema : undefined}
          sourceType={sourceType ? serverTypeText(sourceType) : 'Source'}
          target={queryTargetFor(copied.connectionId, copied.databaseName, databaseServerConnections)}
          targetSchema={hasSchemas(dialectOf(databaseServerConnections, copied.connectionId)) ? copied.schema : undefined}
          targetType={targetType ? serverTypeText(targetType) : 'Target'}
          starting={starting}
          onBack={onBack}
          onCopy={names => start(copied, names)}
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
    const hint = acrossTypes ? CREATE_HINT_ACROSS_TYPES : targetDialect.copyKeepsChecks ? CREATE_HINT_WITH_CHECKS : CREATE_HINT;
    const count = picked.length > 0 ? ` ${tablesText(picked.length)}` : '';
    return (
      <form
        className={WIDTH}
        onSubmit={e => {
          e.preventDefault();
          submit();
        }}
      >
        <div ref={rootRef} className="flex flex-col">
          {/* A disabled fieldset disables every control in it: nothing can change once Copy was clicked. */}
          <fieldset
            disabled={starting}
            className="m-0 grid min-w-0 grid-cols-[max-content_minmax(0,1fr)] gap-x-3 gap-y-2 border-0 px-4 py-3"
          >
            {/* As in Copy Table: where the tables go stands out, and follows every choice below. */}
            <div className="col-span-2 mb-1 overflow-hidden rounded-[3px] border border-line">
              <div className="bg-surface px-3 py-1.5">
                <TablePlace label="From" place={sourceTarget} table={sourceHasSchemas ? sourceSchema : undefined} />
              </div>
              <div className="border-t border-line bg-selected px-3 py-1.5 text-on-selected">
                <TablePlace
                  label="To"
                  place={queryTargetFor(form.connectionId, databaseName, databaseServerConnections)}
                  table={showSchema ? schema : undefined}
                  highlighted
                />
              </div>
            </div>

            {sourceHasSchemas && schemas.length > 0 && (
              <FormField label="Tables of" htmlFor={`${ids}-source-schema`} layout="side">
                <Select
                  id={`${ids}-source-schema`}
                  value={sourceSchema}
                  values={schemas.map(s => ({ text: s, value: s }))}
                  // The ticked names belong to the other schema.
                  onChange={s => change(f => ({ ...f, sourceSchema: s, selected: new Set() }))}
                />
              </FormField>
            )}

            <FormField label="To server" htmlFor={`${ids}-server`} layout="side">
              <Select
                id={`${ids}-server`}
                value={form.connectionId}
                values={serverChoices(targets, serverTypeOf(databaseServerConnections, source.connectionId))}
                onChange={connectionId => change(f => onServer(f, connectionId))}
              />
            </FormField>
            <FormField label="Database" htmlFor={`${ids}-database`} layout="side">
              <Select
                id={`${ids}-database`}
                value={dbList.state === 'loaded' ? databaseName : ''}
                values={databaseValues}
                disabled={dbList.state !== 'loaded'}
                onChange={name => change(f => ({ ...f, databaseName: name, schema: '' }))}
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
                  value={schema}
                  values={loaded ? loaded.schemas.map(s => ({ text: s, value: s })) : LOADING}
                  disabled={!loaded}
                  onChange={s => change(f => ({ ...f, schema: s }))}
                />
              </FormField>
            )}
            {targetState.state === 'failed' && (
              <div className="col-span-2">
                <Notice tone="error">Couldn&apos;t load the {showSchema ? 'schemas' : 'tables'}: {targetState.message}</Notice>
              </div>
            )}

            <div className="col-span-2 mt-1 min-w-0">
              {sourceState.state === 'loading' && <p className="text-sm text-fg-muted">Loading the tables…</p>}
              {sourceState.state === 'failed' && (
                <Notice tone="error">
                  <div className="flex items-center justify-between gap-3">
                    <span>Couldn&apos;t load the tables: {sourceState.message}</span>
                    <Button type={ButtonType.secondary} onClick={() => setSourceLoads(n => n + 1)}>Retry</Button>
                  </div>
                </Notice>
              )}
              {loadedSource && (
                <TablePicker
                  // The filter was for the other schema's names.
                  key={sourceSchema}
                  tables={tables}
                  selected={form.selected}
                  taken={taken}
                  truncated={loaded?.truncated === true}
                  emptyText={`No tables in this ${sourceHasSchemas ? 'schema' : 'database'}.`}
                  disabled={starting}
                  onChange={selected => change(f => ({ ...f, selected }))}
                />
              )}
            </div>
            <p className="col-span-2 text-xs text-fg-muted">{hint} Each table is copied by itself: if one fails, the others stay.</p>
          </fieldset>
          {reason !== null && targetState.state !== 'loading' && loadedSource && !starting && (showSchema || schema !== '') && (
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
            <Button type={ButtonType.primary} disabled={reason !== null || starting || reviewing}>
              {starting ? 'Starting…' : reviewing ? `Reviewing ${phase.done} of ${phase.total}…` : `${acrossTypes ? 'Review' : 'Copy'}${count}`}
            </Button>
          </div>
        </div>
      </form>
    );
  }

  if (phase.kind === 'running') {
    const total = phase.tables.length;
    const done = phase.results.filter(result => result !== null).length;
    const failed = phase.results.filter(result => result?.status === 'Failed').length;
    // Between two tables: the next one, which is about to begin; after the last one, that one.
    const next = phase.results.indexOf(null);
    const place = phase.current?.index ?? (next === -1 ? total - 1 : next);
    return (
      <div ref={rootRef} className={WIDTH}>
        <div className="flex flex-col gap-3 px-4 py-3">
          <p className="[overflow-wrap:anywhere]">
            Copying table {place + 1} of {total}: <span className="font-mono text-[13px]">{phase.tables[place]}</span>…
          </p>
          <div
            role="progressbar"
            aria-label="Copy progress"
            aria-valuemin={0}
            aria-valuemax={total}
            aria-valuenow={done}
            className="h-2 overflow-hidden rounded-full bg-surface ring-1 ring-line"
          >
            <div className="h-full bg-accent transition-[width]" style={{ width: `${(done / total) * 100}%` }} />
          </div>
          <p className="text-sm text-fg-muted" aria-live="polite">
            {phase.current && `${progressText(phase.current.rowsCopied, phase.current.estimatedRows)} · `}{formatElapsed(phase.elapsedMs)}
          </p>
          {failed > 0 && <p className="text-sm text-danger">{failed} failed so far</p>}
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
      <div ref={rootRef} className={WIDTH}>
        <div className="px-4 py-3">
          <Notice tone="info">
            The connection to the server&apos;s progress messages was lost. The copies may still be running; refresh the target
            database&apos;s tables later to see.
          </Notice>
        </div>
        <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
          <Button type={ButtonType.primary} onClick={onClose}>Close</Button>
        </div>
      </div>
    );
  }

  return (
    <div ref={rootRef} className={WIDTH}>
      <CopyTablesResult result={phase.result} onBack={onBack} onClose={onClose} />
    </div>
  );
}

// Copies many tables of one schema into new tables of another database, on the same server or another connected one, of the same or
// another type (then a review follows the form). As Copy Table, it can't be closed while the copy runs: Stop is the way out.
export default function CopyTablesDialog({ source, onClose }: Props) {
  const { phase, review, edited, start, stop, back } = useCopyTables(source);
  const canClose = phase.kind !== 'starting' && phase.kind !== 'running';
  return (
    <ModalWindow name="copyTables" title="Copy tables" canClose={canClose} onClose={onClose}>
      <CopyTablesBody
        source={source} onClose={onClose} phase={phase}
        onReview={review} onEdited={edited} onStart={start} onStop={stop} onBack={back}
      />
    </ModalWindow>
  );
}
