import { useEffect, useId, useRef, useState } from 'react';
import useAuth from '../../contexts/auth/useAuth';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import useDatabaseSchemaContext from '../../contexts/databaseSchema/useDatabaseSchema';
import useOpenQueryText from '../../common/sharedHooks/useOpenQueryText';
import type { ConvertSource } from '../../models/objectConversion/objectConversion';
import { hasSchemas } from '../../models/connect/sqlDialect';
import { TABLE_NAME_MAX_LENGTH } from '../../models/tableCopy/tableCopyLimits';
import { getErrorMessage } from '../../utils/errorMessage';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import FormField from '../../ui/common/FormField';
import Notice from '../../ui/common/Notice';
import Select from '../../ui/common/Select';
import TextInput from '../../ui/common/TextInput';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import { providerList } from '../assistant/assistantText';
import { dialectOf, serverTypeOf } from '../connect/connectionFeatures';
import { getCompletionSchema, invalidateCompletionSchema } from '../databaseCommand/completion/completionSchemaCache';
import { databaseForServer, databaseList, queryTargetFor } from '../databaseCommand/queryBar/queryTargets';
import { objectText } from '../databaseTreeView/objectText';
import TablePlace from '../tableCopy/TablePlace';
import { defaultCopyName, defaultSchema, serverChoices, targetSchemas } from '../tableCopy/tableCopyForm';
import useViewSettle from '../tableCopy/useViewSettle';
import ConvertResult from './ConvertResult';
import ConvertReview from './ConvertReview';
import { conversionRequest, convertTargetsFor, KIND_WORDS, readiness, requestKey, type ConvertForm } from './convertForm';
import { convertView } from './convertState';
import useConversion, { useConversionCheck } from './useConversion';
import { openDatabaseOf } from '../../models/connect/connectedResult';

interface Props {
  source: ConvertSource;
  onClose: () => void;
}

type SchemaState =
  | { state: 'loading' }
  | { state: 'failed'; message: string }
  | { state: 'loaded'; schemas: string[] };

const LOADING = [{ text: 'Loading…', value: '' }];

interface BodyProps extends Props {
  conversion: ReturnType<typeof useConversion>;
  // ModalWindow hands this to its child; the dialog closes through its own onClose.
  onCloseModal?: () => void;
}

function ConvertBody({ source, onClose, conversion }: BodyProps) {
  const { phase, convert, create, edited, back } = conversion;
  const ids = useId();
  const { settings } = useAuth();
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { databaseSchemas, fetchDatabases, fetchStoredProcedures, fetchFunctions, fetchViews } = useDatabaseSchemaContext();
  const { openQueryText } = useOpenQueryText();
  const rootRef = useRef<HTMLDivElement>(null);

  const targets = convertTargetsFor(databaseServerConnections, source.connectionId, source.kind);
  const connected = targets
    .flatMap(c => (c.connectedResult ? [{ connection: c, result: c.connectedResult }] : []));

  // Changed only from the latest form (f => …): the default schema arrives by itself, and a key typed at that moment
  // must not put the old, empty one back.
  const [form, setForm] = useState<ConvertForm>(() => {
    const own: ConvertForm = { connectionId: '', databaseName: '', schema: '', name: source.name, replaceKey: null };
    return connected.length > 0 ? onServer(own, connected[0].result.connectionId) : own;
  });
  const [schemaState, setSchemaState] = useState<SchemaState>({ state: 'loading' });

  useViewSettle(convertView(phase));

  // MySQL and MariaDB, SQLite and MongoDB: there is no schema to pick. The form holds it, but doesn't show it.
  const showSchema = hasSchemas(dialectOf(databaseServerConnections, form.connectionId));
  const nameMaxLength = dialectOf(databaseServerConnections, form.connectionId).tableNameMaxLength ?? TABLE_NAME_MAX_LENGTH;

  // The database: the one picked, unless the server's list is loaded and doesn't have it (after the server changed
  // while that list was still loading): then the same choice a server change makes.
  const targetEntry = connected.find(e => e.result.connectionId === form.connectionId);
  const dbList = databaseList(databaseSchemas?.find(s => s.connectionId === form.connectionId));
  const databaseName = dbList.state === 'loaded' && !dbList.names.includes(form.databaseName)
    ? databaseForServer(source.databaseName, targetEntry?.connection.name ?? '', dbList, openDatabaseOf(targetEntry?.result)).databaseName
    : form.databaseName;

  // The schemas of the picked database. An answer for an older choice is dropped.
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
        setSchemaState({ state: 'loaded', schemas });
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
  const request = conversionRequest(source, { ...form, databaseName });
  const check = useConversionCheck(request, convertView(phase) === 'form');
  const { ready, reason, result: found, replace } = readiness(request, check, form.replaceKey);
  const key = requestKey(request);
  const converting = phase.kind === 'converting';
  const checkError = check?.key === key ? check.error : null;

  // The form after another server was picked.
  function onServer(f: ConvertForm, connectionId: string): ConvertForm {
    const entry = connected.find(e => e.result.connectionId === connectionId);
    if (!entry) {
      return f;
    }
    const list = databaseList(databaseSchemas?.find(s => s.connectionId === connectionId));
    const choice = databaseForServer(source.databaseName, entry.connection.name, list, openDatabaseOf(entry.result));
    return { ...f, connectionId, databaseName: choice.databaseName, schema: '' };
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

  const nameId = `${ids}-name`;

  function handleUseAnotherName() {
    setForm(f => ({ ...f, name: defaultCopyName(f.name.trim(), nameMaxLength) }));
    // The radios go away with the old name's answer, so the focus goes to what changed.
    document.getElementById(nameId)?.focus();
  }

  // After the object was created, or may have been, the target's lists in the tree and the editor's names are out of
  // date. Loaded again in place, and only those the tree already has.
  const refreshed = useRef<object | null>(null);
  useEffect(() => {
    if (phase.kind !== 'result' || phase.outcome.type !== 'create') {
      return;
    }
    const { result, reviewed } = phase.outcome;
    if (result.status === 'Failed' || refreshed.current === result) {
      return;
    }
    refreshed.current = result;
    const { targetConnectionId, targetDatabase, kind } = reviewed.request;
    invalidateCompletionSchema(targetConnectionId, targetDatabase);
    const database = databaseSchemas
      ?.find(s => s.connectionId === targetConnectionId)
      ?.databasesDetails?.databases.find(d => d.name === targetDatabase);
    if (kind === 'View') {
      if (database?.viewsDetails) {
        void fetchViews(targetConnectionId, targetDatabase);
      }
      return;
    }
    // Both: a procedure may have become a function.
    if (database?.storedProceduresDetails) {
      void fetchStoredProcedures(targetConnectionId, targetDatabase);
    }
    if (database?.functionsDetails) {
      void fetchFunctions(targetConnectionId, targetDatabase);
    }
  }, [phase, databaseSchemas, fetchStoredProcedures, fetchFunctions, fetchViews]);

  // The control that had the focus is gone when the view changes (the Create button after a click), so the focus goes
  // to the new view's first action, or to the first field when the form comes back. Not on the first render
  // (ModalWindow places the focus then) and not while converting or creating (the button is still there, disabled). The
  // review's heading takes it instead of a button: it is there to be read.
  const previousKind = useRef(phase.kind);
  useEffect(() => {
    if (previousKind.current === phase.kind) {
      return;
    }
    const wasConverting = previousKind.current === 'converting';
    previousKind.current = phase.kind;
    if (phase.kind === 'converting' || phase.kind === 'creating') {
      return;
    }
    if (phase.kind === 'form' && wasConverting) {
      // The form was on screen all the time: only what lost the focus while it was disabled needs it back, and the
      // Convert button is the way to try again.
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
  const sourceText = objectText(source.schema, source.name, hasSchemas(dialectOf(databaseServerConnections, source.connectionId)));
  const nameText = (connectionId: string, schema: string, name: string) =>
    objectText(schema, name, hasSchemas(dialectOf(databaseServerConnections, connectionId)));

  // Closed as after Import CSV's: the tab is behind the dialog.
  function openScript(script: string, name: string, connectionId: string, database: string) {
    if (openQueryText(script, name, { connectionId, databaseName: database })) {
      onClose();
    }
  }

  if (phase.kind === 'review' || phase.kind === 'creating') {
    const { reviewed } = phase;
    const { targetConnectionId, targetDatabase, targetSchema, targetName } = reviewed.request;
    return (
      <div ref={rootRef}>
        <ConvertReview
          reviewed={reviewed}
          source={sourceTarget}
          sourceName={sourceText}
          target={queryTargetFor(targetConnectionId, targetDatabase, databaseServerConnections)}
          targetName={nameText(targetConnectionId, targetSchema, targetName)}
          language={dialectOf(databaseServerConnections, targetConnectionId).editorLanguage}
          creating={phase.kind === 'creating'}
          onOpenAsScript={() => openScript(reviewed.conversion.script, targetName, targetConnectionId, targetDatabase)}
          onBack={back}
          onCreate={() => void create(reviewed)}
        />
      </div>
    );
  }

  if (phase.kind === 'result') {
    // Without a script there is nothing to open, and the name isn't shown.
    const made = phase.outcome.type === 'create' ? phase.outcome.reviewed.request : null;
    return (
      <div ref={rootRef}>
        <ConvertResult
          outcome={phase.outcome}
          targetName={made ? nameText(made.targetConnectionId, made.targetSchema, made.targetName) : ''}
          onOpenScript={script => {
            if (made) openScript(script, made.targetName, made.targetConnectionId, made.targetDatabase);
          }}
          onBack={back}
          onClose={onClose}
        />
      </div>
    );
  }

  const databaseValues = dbList.state === 'loaded' ? dbList.names.map(n => ({ text: n, value: n })) : LOADING;
  const schemaValues = loaded ? loaded.schemas.map(s => ({ text: s, value: s })) : LOADING;
  const serverType = serverTypeOf(databaseServerConnections, source.connectionId);
  const replaceHintId = `${ids}-why-not-replace`;

  return (
    <form
      className="flex w-[min(560px,calc(100vw-4rem))] flex-col"
      onSubmit={e => {
        e.preventDefault();
        if (ready && phase.kind === 'form') {
          void convert({ ...request, replace });
        }
      }}
      // Any field of it: the last conversion's error is about the old choices.
      onChange={edited}
    >
      <div ref={rootRef} className="flex flex-col">
        {/* A disabled fieldset disables every control in it: nothing can change while converting. */}
        <fieldset
          disabled={converting}
          className="m-0 grid min-w-0 grid-cols-[max-content_minmax(0,1fr)] gap-x-3 gap-y-2 border-0 px-4 py-3"
        >
          {/* Where the object goes stands out, and follows every choice below. */}
          <div className="col-span-2 mb-1 overflow-hidden rounded-[3px] border border-line">
            <div className="bg-surface px-3 py-1.5">
              <TablePlace label="From" place={sourceTarget} table={sourceText} />
            </div>
            <div className="border-t border-line bg-selected px-3 py-1.5 text-on-selected">
              <TablePlace
                label="To"
                place={queryTargetFor(form.connectionId, databaseName, databaseServerConnections)}
                table={objectText(form.schema, request.targetName || '…', showSchema && form.schema !== '')}
                highlighted
              />
            </div>
          </div>

          <FormField label="Server" htmlFor={`${ids}-server`} layout="side">
            <Select
              id={`${ids}-server`}
              value={form.connectionId}
              values={serverChoices(targets, serverType)}
              onChange={handleServerChange}
            />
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
              <Notice tone="error">Couldn&apos;t load the {showSchema ? 'schemas' : 'database'}: {schemaState.message}</Notice>
            </div>
          )}
          <FormField label="Name" htmlFor={nameId} layout="side">
            <TextInput
              id={nameId}
              type="text"
              value={form.name}
              onChange={name => setForm(f => ({ ...f, name }))}
              maxLength={nameMaxLength}
              autoComplete="off"
            />
          </FormField>

          {found && found.problem !== null && (
            <div className="col-span-2">
              <Notice tone="error"><span className="[overflow-wrap:anywhere]">{found.problem}</span></Notice>
            </div>
          )}
          {found && found.problem === null && found.existingKind !== null && (
            <fieldset className="col-span-2 m-0 my-1 flex min-w-0 flex-col gap-2 border-0 p-0">
              <legend className="mb-1 p-0 font-semibold [overflow-wrap:anywhere]">
                {objectText(request.targetSchema, request.targetName, showSchema)} already exists ({found.existingKind}).
              </legend>
              <div className="flex items-center gap-2">
                <input
                  id={`${ids}-other-name`}
                  type="radio"
                  name={`${ids}-taken`}
                  checked={false}
                  onChange={handleUseAnotherName}
                  className="size-4 flex-none cursor-pointer accent-accent disabled:cursor-not-allowed"
                />
                <label htmlFor={`${ids}-other-name`} className="cursor-pointer">Use another name</label>
              </div>
              <div className="flex items-start gap-2">
                <input
                  id={`${ids}-replace`}
                  type="radio"
                  name={`${ids}-taken`}
                  checked={replace}
                  disabled={found.whyNotReplace !== null}
                  onChange={() => setForm(f => ({ ...f, replaceKey: key }))}
                  aria-describedby={found.whyNotReplace !== null ? replaceHintId : undefined}
                  className="mt-1 size-4 flex-none cursor-pointer accent-accent disabled:cursor-not-allowed"
                />
                <div className="flex min-w-0 flex-col">
                  <label htmlFor={`${ids}-replace`} className="cursor-pointer">Replace the existing one</label>
                  {found.whyNotReplace !== null && (
                    <p id={replaceHintId} className="text-xs text-fg-muted">{found.whyNotReplace}</p>
                  )}
                </div>
              </div>
            </fieldset>
          )}
          {found?.mayBeCutOff && (
            <div className="col-span-2">
              <Notice tone="warning">This definition is long. The AI&apos;s answer may be cut off.</Notice>
            </div>
          )}
          <p className="col-span-2 text-xs text-fg-muted">
            The definition, with its comments and values, and the table and column names of both databases go
            to {providerList(settings?.assistant?.providers ?? [])}. Nothing is sent before you press Convert.
          </p>
        </fieldset>
        {reason !== null && schemaState.state !== 'loading' && !converting && (showSchema || form.schema !== '') && (
          <p className="px-4 pb-2 text-xs text-fg-muted">{reason}</p>
        )}
        {checkError !== null && (
          <div className="px-4 pb-3">
            <Notice tone="error"><span className="[overflow-wrap:anywhere]">{checkError}</span></Notice>
          </div>
        )}
        {phase.kind === 'form' && phase.error !== undefined && (
          <div className="px-4 pb-3">
            <Notice tone="error"><span className="whitespace-pre-wrap [overflow-wrap:anywhere]">{phase.error}</span></Notice>
          </div>
        )}
        <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
          <Button type={ButtonType.secondary} onClick={onClose}>Cancel</Button>
          {/* No onClick: it is the form's submit button, so Enter in the name field converts too. */}
          <Button type={ButtonType.primary} disabled={!ready || converting}>{converting ? 'Converting…' : 'Convert'}</Button>
        </div>
      </div>
    </form>
  );
}

// Converts one procedure, function or view for a server of another database type: the form, a review of what the AI
// service wrote, and the report on creating it. While it is being created the dialog can't be closed: the server goes on
// whatever the browser does, and only the report says how it ended. Before that, closing just cancels.
export default function ConvertDialog({ source, onClose }: Props) {
  const conversion = useConversion();
  return (
    <ModalWindow name="convertObject" title={`Convert ${KIND_WORDS[source.kind]}`} canClose={conversion.phase.kind !== 'creating'} onClose={onClose}>
      <ConvertBody source={source} onClose={onClose} conversion={conversion} />
    </ModalWindow>
  );
}
