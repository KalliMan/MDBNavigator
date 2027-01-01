import { useEffect, useId, useMemo, useRef, useState } from 'react';
import useAuth from '../../contexts/auth/useAuth';
import useDatabaseSchemaContext from '../../contexts/databaseSchema/useDatabaseSchema';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import useOpenQueryText from '../../common/sharedHooks/useOpenQueryText';
import type {
  CsvDelimiter, CsvImportResult, CsvPreview, ImportColumnType, ImportCsvTarget, TableImportMode,
} from '../../models/csvImport/csvImport';
import { IMPORT_COLUMN_TYPES } from '../../models/csvImport/csvImport';
import { MAX_FILE_BYTES, NAME_MAX_LENGTH } from '../../models/csvImport/csvImportLimits';
import { emptyTextIsNull, hasSchemas } from '../../models/connect/sqlDialect';
import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import agent from '../../services/apiAgent';
import { getErrorMessage } from '../../utils/errorMessage';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Checkbox from '../../ui/common/Checkbox';
import FormField from '../../ui/common/FormField';
import Notice from '../../ui/common/Notice';
import Select from '../../ui/common/Select';
import TextField from '../../ui/common/TextField';
import TextInput from '../../ui/common/TextInput';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import { dialectOf } from '../connect/connectionFeatures';
import { ExcelFileError } from '../excel/excelFileError';
import { sheetToCsv } from '../excel/excelSheetCsv';
import { openWorkbook, type ExcelSource, type ExcelWorkbook } from '../excel/excelWorkbook';
import { getCompletionSchema, invalidateCompletionSchema } from '../databaseCommand/completion/completionSchemaCache';
import { objectText } from '../databaseTreeView/objectText';
import { defaultSchema, tablesIn, targetSchemas } from '../tableCopy/tableCopyForm';
import { isOutcomeUnknown } from '../tableData/failureText';
import {
  cannotImportReason, columnLabel, defaultExcelSource, defaultTargets, excelCsvFileName, excelSourceLabel, existingTableOf, initialColumns, stoppedText,
  targetTableName, toImportRequest,
  type ImportColumnChoice, type ImportForm,
} from './csvImportForm';
import { formatBytes, readSample } from './csvSample';

interface Props {
  target: ImportCsvTarget;
  onClose: () => void;
}

// Where the dialog is. The first five share one view (the form, with a file picker on top); the others each have a view
// of their own.
type Phase =
  | { kind: 'choose' }
  | { kind: 'previewing' }
  | { kind: 'form' }
  | { kind: 'checking' }
  | { kind: 'scripting' }
  | { kind: 'sending'; sent: number; total: number }
  | { kind: 'writing' }
  | { kind: 'finished'; result: CsvImportResult }
  // stopped: the user's own Stop, shown as information rather than an error (as Copy Table shows its stop).
  | { kind: 'failed'; message: string; stopped?: boolean };

type SchemaState =
  | { state: 'loading' }
  | { state: 'failed'; message: string }
  | { state: 'loaded'; schemas: string[]; searchPath: string[]; relations: CompletionRelation[] };

const LOADING = [{ text: 'Loading…', value: '' }];
const DELIMITERS: { value: CsvDelimiter; text: string }[] = [
  { value: 'Comma', text: 'Comma' }, { value: 'Semicolon', text: 'Semicolon' }, { value: 'Tab', text: 'Tab' }, { value: 'Pipe', text: 'Pipe' },
];
const MODES: { value: TableImportMode; text: string }[] = [
  { value: 'Create', text: 'A new table' }, { value: 'Append', text: 'An existing table' },
];
const PICK = [{ text: '— choose —', value: '' }];
const SKIP = [{ text: '— skip —', value: '' }];
const PREVIEW_ROWS = 10;
const CELL_CHARS = 40;

// "x failed" messages end without a full stop at times (a database's own text): the notice adds one.
function sentence(text: string): string {
  return /[.!?]$/.test(text) ? text : `${text}.`;
}

// A value cut for a narrow cell. Counted in characters, not UTF-16 units, so an emoji is never cut in half.
function cut(text: string): string {
  if (text.length <= CELL_CHARS) {
    return text;
  }
  const characters = Array.from(text);
  return characters.length <= CELL_CHARS ? text : `${characters.slice(0, CELL_CHARS).join('')}…`;
}

// Which view a phase shows: the focus moves to the new view's first action when this changes.
function viewOf(phase: Phase): string {
  switch (phase.kind) {
    case 'choose':
    case 'previewing':
    case 'form':
    case 'checking':
    case 'scripting':
      return 'setup';
    default:
      return phase.kind;
  }
}

interface BodyProps extends Props {
  phase: Phase;
  setPhase: (phase: Phase) => void;
  // ModalWindow hands this to its child; the dialog closes through its own onClose.
  onCloseModal?: () => void;
}

function ImportCsvBody({ target, onClose, phase, setPhase }: BodyProps) {
  const ids = useId();
  const { user } = useAuth();
  const isGuest = !!user?.guest;
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { databaseSchemas, fetchTables, resetTables } = useDatabaseSchemaContext();
  const { openQueryText } = useOpenQueryText();
  const rootRef = useRef<HTMLDivElement>(null);
  const abortRef = useRef<AbortController | null>(null);
  // Counts the previews asked for: an answer that is not for the latest one is dropped.
  const previewCount = useRef(0);
  const isExcel = target.fileKind === 'excel';
  // The same for reading a workbook: the running read can be aborted, and an older one's answer is dropped.
  const readAbort = useRef<AbortController | null>(null);
  const readCount = useRef(0);

  // The file the user chose: the workbook, or the CSV file itself.
  const [picked, setPicked] = useState<File | null>(null);
  const [workbook, setWorkbook] = useState<ExcelWorkbook | null>(null);
  const [sourceKey, setSourceKey] = useState('');
  const [errorCells, setErrorCells] = useState(0);
  // The rows read of a long sheet so far.
  const [readRows, setReadRows] = useState<number | null>(null);
  // What is uploaded: the CSV file, or the CSV made from the picked sheet.
  const [file, setFile] = useState<File | null>(null);
  // The start of the file the preview and the script use, read once per file.
  const [sample, setSample] = useState<{ sample: Blob; isWholeFile: boolean } | null>(null);
  const [preview, setPreview] = useState<CsvPreview | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  // An error of Open as script (the import's own errors go to the 'failed' view).
  const [actionError, setActionError] = useState<string | null>(null);
  const [schemaState, setSchemaState] = useState<SchemaState>({ state: 'loading' });
  const [form, setForm] = useState<ImportForm>({
    connectionId: target.connectionId,
    databaseName: target.databaseName,
    schema: '',
    mode: target.table !== null ? 'Append' : 'Create',
    newTable: '',
    existingTable: target.table ?? '',
    delimiter: 'Comma',
    hasHeader: true,
    emptyAsNull: true,
    columns: [],
  });
  // The table columns the targets were last matched against: when the table (or its columns, once loaded) is another
  // array, the file columns are matched again. null asks for a match (a new preview with other columns).
  const [targetsFor, setTargetsFor] = useState<string[] | null>(null);

  const dialect = dialectOf(databaseServerConnections, target.connectionId);
  // Where the schema is the database (MySQL, MariaDB), the list has that one name, and the form doesn't show it.
  const showSchema = hasSchemas(dialect);
  const nameMaxLength = dialect.tableNameMaxLength ?? NAME_MAX_LENGTH;

  const busy = phase.kind === 'previewing' || phase.kind === 'checking' || phase.kind === 'scripting';

  // The schemas and tables of the database. An answer for an older choice is dropped.
  useEffect(() => {
    let current = true;
    setSchemaState({ state: 'loading' });
    getCompletionSchema(target.connectionId, target.databaseName)
      .then(completion => {
        if (!current) {
          return;
        }
        const schemas = targetSchemas(completion.schemas);
        setSchemaState({ state: 'loaded', schemas, searchPath: completion.searchPath, relations: completion.relations });
        setForm(f => ({ ...f, schema: defaultSchema(schemas, completion.searchPath, target.schema ?? '') }));
      })
      .catch((e: unknown) => {
        if (current) {
          setSchemaState({ state: 'failed', message: getErrorMessage(e) });
          setForm(f => ({ ...f, schema: '' }));
        }
      });
    return () => { current = false; };
  }, [target.connectionId, target.databaseName, target.schema]);

  const loaded = schemaState.state === 'loaded' ? schemaState : null;
  const tables = loaded ? tablesIn(loaded.relations, form.schema) : [];
  const existingTable = existingTableOf(form.existingTable, tables, target.table);
  const effective: ImportForm = { ...form, existingTable };
  const relation = loaded?.relations.find(r => r.kind === 'table' && r.schema === form.schema && r.name === existingTable);
  const tableColumns = useMemo(() => relation?.columns.map(c => c.name) ?? [], [relation]);
  const reason = cannotImportReason(effective, loaded ? tables : null, nameMaxLength);
  const cannotRun = preview === null || reason !== null || busy;

  // Append: each file column goes to the table column of its name, again whenever another table (or its columns, once
  // loaded) is picked. The user's own choices stay until then.
  useEffect(() => {
    if (!preview || targetsFor === tableColumns) {
      return;
    }
    const targets = defaultTargets(preview.columns, tableColumns);
    setTargetsFor(tableColumns);
    setForm(f => ({ ...f, columns: f.columns.map((c, i) => ({ ...c, target: targets[i] ?? null })) }));
  }, [preview, tableColumns, targetsFor]);

  // After a table was created (or may have been), the database's table list in the tree and the editor's names are out of date. The tree
  // is refreshed only when it already loaded that database's tables: otherwise expanding the node loads them.
  const refreshedResult = useRef<CsvImportResult | null>(null);
  useEffect(() => {
    if (phase.kind !== 'finished' || !(phase.result.imported || phase.result.outcomeUnknown) || form.mode !== 'Create' || refreshedResult.current === phase.result) {
      return;
    }
    refreshedResult.current = phase.result;
    invalidateCompletionSchema(target.connectionId, target.databaseName);
    const database = databaseSchemas
      ?.find(s => s.connectionId === target.connectionId)
      ?.databasesDetails?.databases.find(d => d.name === target.databaseName);
    if (database?.tablesDetails) {
      resetTables(target.connectionId, target.databaseName);
      void fetchTables(target.connectionId, target.databaseName);
    }
  }, [phase, form.mode, target.connectionId, target.databaseName, databaseSchemas, resetTables, fetchTables]);

  // The control that had the focus is gone when the view changes (the Import button after a click), so the focus goes
  // to the new view's first action, or to the first field when the form comes back. Not on the first render
  // (ModalWindow places the focus then). A view without a button (Writing rows…) takes the focus itself.
  const view = viewOf(phase);
  const previousView = useRef(view);
  useEffect(() => {
    if (previousView.current === view) {
      return;
    }
    previousView.current = view;
    const container = rootRef.current?.querySelector<HTMLElement>(`[data-view="${view}"]`);
    const selector = view === 'setup' ? 'select:not([disabled]), input:not([disabled])' : '[data-actions] button:not([disabled])';
    (container?.querySelector<HTMLElement>(selector) ?? container)?.focus();
  }, [view]);

  // A control that was disabled while a preview, a check or a script ran loses the focus. It goes back to it.
  const focusedRef = useRef<Element | null>(null);
  const wasBusy = useRef(false);
  useEffect(() => {
    // For a workbook also after "This sheet is empty.": the focus goes back to the list of sheets.
    if (wasBusy.current && !busy && (phase.kind === 'form' || (isExcel && phase.kind === 'choose'))
        && focusedRef.current instanceof HTMLElement && focusedRef.current.isConnected
        && (!document.activeElement || document.activeElement === document.body)) {
      focusedRef.current.focus();
    }
    wasBusy.current = busy;
  }, [busy, phase.kind, isExcel]);

  // Closing the dialog ends a read that still runs.
  useEffect(() => () => {
    readCount.current++;
    readAbort.current?.abort();
  }, []);

  // Asks the server to read the sample. A new file starts the columns over; the same file read again (another
  // delimiter, or the header option) keeps the user's choice of table columns when the file still has as many columns.
  async function readPreview(source: File, read: { sample: Blob; isWholeFile: boolean }, delimiter: CsvDelimiter | null,
    hasHeader: boolean, isNewFile: boolean) {
    const number = ++previewCount.current;
    const previous = form.columns;
    setFileError(null);
    setActionError(null);
    setPhase({ kind: 'previewing' });
    try {
      const result = await agent.csvImportApi.preview(
        { fileName: source.name, delimiter, hasHeader, sampleIsWholeFile: read.isWholeFile }, read.sample);
      if (number !== previewCount.current) {
        return;
      }
      const keepTargets = !isNewFile && previous.length === result.columns.length;
      setPreview(result);
      setForm(f => ({
        ...f,
        delimiter: result.delimiter,
        hasHeader: result.hasHeader,
        newTable: isNewFile ? result.suggestedTableName : f.newTable,
        columns: initialColumns(result, [], dialect).map((c, i) => ({ ...c, target: keepTargets ? previous[i].target : null })),
      }));
      if (!keepTargets) {
        setTargetsFor(null);
      }
      setPhase({ kind: 'form' });
    } catch (e) {
      if (number !== previewCount.current) {
        return;
      }
      // The reading options stay on screen, so the delimiter can be changed after "a row has 2 values".
      setPreview(null);
      setFileError(getErrorMessage(e));
      setPhase({ kind: 'choose' });
    }
  }

  // Ends the running read and drops what was made of it. The number it gives back tells whether a later one started.
  function startRead() {
    readAbort.current?.abort();
    const controller = new AbortController();
    readAbort.current = controller;
    previewCount.current++;
    setFile(null);
    setSample(null);
    setPreview(null);
    setFileError(null);
    setActionError(null);
    setErrorCells(0);
    setReadRows(null);
    return { number: ++readCount.current, signal: controller.signal };
  }

  function showReadError(e: unknown) {
    setFileError(e instanceof ExcelFileError ? e.message : getErrorMessage(e));
    setPhase({ kind: 'choose' });
  }

  // Makes the CSV of one sheet or table and previews it as a CSV file that was chosen.
  async function readSource(opened: ExcelWorkbook, excelSource: ExcelSource, workbookFileName: string) {
    const { number, signal } = startRead();
    setSourceKey(excelSource.key);
    setForm(f => ({ ...f, hasHeader: excelSource.hasHeader }));
    setPhase({ kind: 'previewing' });
    try {
      const sheet = await sheetToCsv(opened, excelSource, {
        signal,
        onProgress: rows => {
          if (number === readCount.current) {
            setReadRows(rows);
          }
        },
      });
      if (number !== readCount.current) {
        return;
      }
      setReadRows(null);
      if (sheet.rows === 0) {
        setFileError('This sheet is empty.');
        setPhase({ kind: 'choose' });
        return;
      }
      const csv = new File([sheet.csv], excelCsvFileName(workbookFileName, excelSource, opened.sheetCount), { type: 'text/csv' });
      const read = await readSample(csv);
      if (number !== readCount.current) {
        return;
      }
      setFile(csv);
      setErrorCells(sheet.errorCells);
      if ('error' in read) {
        setFileError(read.error);
        setPhase({ kind: 'choose' });
        return;
      }
      setSample(read);
      // The CSV made here always has commas, so the server isn't asked to find the delimiter.
      await readPreview(csv, read, 'Comma', excelSource.hasHeader, true);
    } catch (e) {
      // An aborted read is silent: another one took its place, or the dialog closed.
      if (number === readCount.current) {
        showReadError(e);
      }
    }
  }

  async function handleWorkbookChosen(chosen: File) {
    const { number, signal } = startRead();
    setWorkbook(null);
    if (chosen.size > MAX_FILE_BYTES) {
      setPicked(null);
      setFileError("The file is larger than 100 MB, the import's limit.");
      setPhase({ kind: 'choose' });
      return;
    }
    setPicked(chosen);
    setPhase({ kind: 'previewing' });
    try {
      const opened = await openWorkbook(chosen, signal);
      if (number !== readCount.current) {
        return;
      }
      setWorkbook(opened);
      const first = defaultExcelSource(opened.sources);
      if (first) {
        await readSource(opened, first, chosen.name);
      }
    } catch (e) {
      if (number === readCount.current) {
        showReadError(e);
      }
    }
  }

  function handleSourceChange(key: string) {
    const excelSource = workbook?.sources.find(s => s.key === key);
    if (workbook && picked && excelSource) {
      void readSource(workbook, excelSource, picked.name);
    }
  }

  async function handleFileChosen(chosen: File | undefined) {
    if (!chosen) {
      return;
    }
    if (isExcel) {
      await handleWorkbookChosen(chosen);
      return;
    }
    previewCount.current++;
    setSample(null);
    setPreview(null);
    setActionError(null);
    if (chosen.size > MAX_FILE_BYTES) {
      setFile(null);
      setPicked(null);
      setFileError("The file is larger than 100 MB, the import's limit.");
      setPhase({ kind: 'choose' });
      return;
    }
    setFile(chosen);
    setPicked(chosen);
    setFileError(null);
    setPhase({ kind: 'previewing' });
    const read = await readSample(chosen);
    if ('error' in read) {
      setFileError(read.error);
      setPhase({ kind: 'choose' });
      return;
    }
    setSample(read);
    await readPreview(chosen, read, null, true, true);
  }

  // From here on every change starts from the latest form (f), not from the one of this render: the schemas may arrive in between,
  // and an older form would put the empty schema back.
  function handleDelimiterChange(value: string) {
    const delimiter = value as CsvDelimiter;
    setForm(f => ({ ...f, delimiter }));
    if (file && sample) {
      void readPreview(file, sample, delimiter, form.hasHeader, false);
    }
  }

  function handleHeaderChange(hasHeader: boolean) {
    setForm(f => ({ ...f, hasHeader }));
    if (file && sample) {
      void readPreview(file, sample, form.delimiter, hasHeader, false);
    }
  }

  function updateColumn(source: number, patch: Partial<ImportColumnChoice>) {
    setForm(f => ({ ...f, columns: f.columns.map(c => (c.source === source ? { ...c, ...patch } : c)) }));
  }

  // The server's script for the file's first rows, in a query tab. Reads the sample again: the file may have changed.
  async function openAsScript() {
    if (!file || cannotRun) {
      return;
    }
    setActionError(null);
    setPhase({ kind: 'scripting' });
    try {
      const read = await readSample(file);
      if ('error' in read) {
        throw new Error(read.error);
      }
      const answer = await agent.csvImportApi.script(
        effective.connectionId, toImportRequest(effective, read.isWholeFile), read.sample);
      openQueryText(answer.script, `Import ${targetTableName(effective)}`, {
        connectionId: effective.connectionId, databaseName: effective.databaseName,
      });
      onClose();
    } catch (e) {
      setActionError(getErrorMessage(e));
      setPhase({ kind: 'form' });
    }
  }

  async function startImport() {
    if (!file || !sample || cannotRun || isGuest) {
      return;
    }
    setActionError(null);
    // The script call checks the target (the table exists or not, the columns) on the sample, so a mistake comes back as
    // a plain message before any of the file is sent. The import checks again: the database may have changed.
    setPhase({ kind: 'checking' });
    try {
      await agent.csvImportApi.script(effective.connectionId, toImportRequest(effective, sample.isWholeFile), sample.sample);
    } catch (e) {
      setPhase({ kind: 'failed', message: getErrorMessage(e) });
      return;
    }

    const controller = new AbortController();
    abortRef.current = controller;
    setPhase({ kind: 'sending', sent: 0, total: file.size });
    let isSent = false;
    try {
      const result = await agent.csvImportApi.import(
        effective.connectionId, toImportRequest(effective, sample.isWholeFile), file, controller.signal,
        (sent, total) => {
          // A late progress event after Stop must not bring the sending view back.
          if (controller.signal.aborted) {
            return;
          }
          // Once every byte is sent the server may be committing: no Stop then (it couldn't say what was written).
          const isAll = total > 0 && sent >= total;
          isSent ||= isAll;
          setPhase(isAll ? { kind: 'writing' } : { kind: 'sending', sent, total });
        });
      setPhase({ kind: 'finished', result });
    } catch (e) {
      // Stop already moved the dialog to its own message.
      if (controller.signal.aborted) {
        return;
      }
      setPhase(isSent && isOutcomeUnknown(e)
        // The server had everything, and its answer didn't arrive or doesn't say what became of the rows.
        ? { kind: 'finished', result: { imported: false, rowsImported: 0, line: null, outcomeUnknown: true,
          error: `No answer came back that says whether the rows are there. Look at ${where} before you import again.` } }
        : { kind: 'failed', message: getErrorMessage(e) });
    } finally {
      abortRef.current = null;
    }
  }

  function stop() {
    abortRef.current?.abort();
    setPhase({ kind: 'failed', message: stoppedText(form.mode, dialect), stopped: true });
  }

  const where = objectText(effective.schema, targetTableName(effective), showSchema);

  // The form stays mounted (hidden) while the other views show, so the file input keeps its file and Back returns to
  // the form as it was.
  let otherView: React.ReactNode = null;

  if (phase.kind === 'sending' || phase.kind === 'writing') {
    const sending = phase.kind === 'sending';
    const percent = sending && phase.total > 0 ? Math.min(100, Math.floor((phase.sent / phase.total) * 100)) : 100;
    otherView = (
      <div data-view={view} tabIndex={-1} className="flex w-[min(560px,calc(100vw-4rem))] flex-col outline-none">
        <div className="flex flex-col gap-3 px-4 py-3">
          <p className="break-words">
            Importing <span className="font-mono text-[13px]">{picked?.name}</span> into <span className="font-mono text-[13px]">{where}</span>…
          </p>
          {sending ? (
            <>
              <div
                role="progressbar"
                aria-label="Upload progress"
                aria-valuemin={0}
                aria-valuemax={100}
                aria-valuenow={percent}
                className="h-2 overflow-hidden rounded-full bg-surface ring-1 ring-line"
              >
                <div className="h-full bg-accent transition-[width]" style={{ width: `${percent}%` }} />
              </div>
              <p className="text-sm text-fg-muted" aria-live="polite">
                Sending {formatBytes(phase.sent)} of {formatBytes(phase.total)}
              </p>
            </>
          ) : (
            <p className="text-sm text-fg-muted" role="status">Writing rows…</p>
          )}
        </div>
        {sending && (
          <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
            <Button type={ButtonType.danger} onClick={stop}>Stop</Button>
          </div>
        )}
      </div>
    );
  }

  if (phase.kind === 'finished' || phase.kind === 'failed') {
    const imported = phase.kind === 'finished' && phase.result.imported;
    const isUnknown = phase.kind === 'finished' && phase.result.outcomeUnknown;
    otherView = (
      <div data-view={view} tabIndex={-1} className="flex w-[min(560px,calc(100vw-4rem))] flex-col outline-none">
        <div className="flex flex-col gap-2 px-4 py-3">
          {phase.kind === 'failed' ? (
            <Notice tone={phase.stopped ? 'info' : 'error'}>{phase.message}</Notice>
          ) : imported ? (
            <Notice tone="success">Imported {phase.result.rowsImported.toLocaleString()} rows into {where}.</Notice>
          ) : (
            // PostgreSQL's DETAIL and HINT come on lines of their own, as the query editor shows them.
            <Notice tone="error">
              <span className="whitespace-pre-wrap break-words">{sentence(phase.result.error ?? 'The import failed')}</span>
              {!phase.result.outcomeUnknown && <><br />Nothing was written.</>}
            </Notice>
          )}
        </div>
        <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
          {imported ? (
            <Button type={ButtonType.primary} onClick={onClose}>Close</Button>
          ) : (
            <>
              {/* Not one click away from importing the rows twice. */}
              {!isUnknown && <Button type={ButtonType.secondary} onClick={() => setPhase({ kind: 'form' })}>Back</Button>}
              <Button type={ButtonType.secondary} onClick={onClose}>Close</Button>
            </>
          )}
        </div>
      </div>
    );
  }

  const schemaValues = loaded ? loaded.schemas.map(s => ({ text: s, value: s })) : LOADING;
  const tableValues = loaded ? [...(existingTable === '' ? PICK : []), ...tables.map(t => ({ text: t, value: t }))] : LOADING;
  const targetValues = [...SKIP, ...tableColumns.map(c => ({ text: c, value: c }))];
  const create = form.mode === 'Create';
  const previewing = phase.kind === 'previewing';
  const fileId = `${ids}-file`;

  return (
    <div ref={rootRef} className="contents" onFocusCapture={e => { focusedRef.current = e.target; }}>
      {otherView}
      <form
        data-view="setup"
        // At most the window's height, less ModalWindow's margins (the top one clears the top bar: 2.25rem + 1px + 1rem,
        // then 1rem below), its title bar (2.25rem) and border (2px): the title and the buttons stay on screen, and the
        // part between them scrolls.
        className={view === 'setup' ? 'flex max-h-[calc(100dvh-6.5rem-3px)] w-[min(760px,calc(100vw-4rem))] flex-col' : 'hidden'}
        onSubmit={e => {
          e.preventDefault();
          void startImport();
        }}
      >
        <div className="flex min-h-0 flex-col overflow-y-auto">
          {/* A disabled fieldset disables every control in it: nothing can change while a check or a script runs. */}
          <fieldset
            disabled={busy}
            className="m-0 grid min-w-0 grid-cols-[max-content_minmax(0,1fr)] gap-x-3 gap-y-2 border-0 px-4 py-3"
          >
            <FormField label={isExcel ? 'Excel file' : 'CSV file'} htmlFor={fileId} layout="side">
              <input
                id={fileId}
                type="file"
                accept={isExcel ? '.xlsx,.xlsm,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' : '.csv,.tsv,.txt,text/csv,text/plain'}
                aria-describedby={`${fileId}-hint`}
                onChange={e => {
                  void handleFileChosen(e.target.files?.[0]);
                }}
                className="block w-full min-w-0 text-sm file:mr-3 file:h-7 file:cursor-pointer file:rounded-[3px] file:border file:border-line file:bg-canvas file:px-3 file:text-fg hover:file:bg-hover"
              />
              <p id={`${fileId}-hint`} className="text-xs text-fg-muted">
                {isExcel
                  ? 'An .xlsx workbook, up to 100 MB. One sheet or table is imported, with the values its cells show for formulas. Empty rows are skipped.'
                  : 'UTF-8 text, up to 100 MB. Values that hold the delimiter or a line break must be in double quotes.'}
              </p>
            </FormField>
            {picked && (
              <p className="col-span-2 break-all text-sm text-fg-muted">
                {/* The file input already shows the name. */}
                Size: {formatBytes(picked.size)}
              </p>
            )}
            {fileError !== null && (
              <div className="col-span-2"><Notice tone="error">{fileError}</Notice></div>
            )}
            {previewing && (
              <p className="col-span-2 text-sm text-fg-muted" role="status">
                {readRows === null ? 'Reading the file…' : `Reading the sheet… ${readRows.toLocaleString()} rows`}
              </p>
            )}
            {workbook && (
              <FormField label="Sheet or table" htmlFor={`${ids}-source`} layout="side">
                <Select
                  id={`${ids}-source`}
                  value={sourceKey}
                  values={workbook.sources.map(s => ({ text: excelSourceLabel(s), value: s.key }))}
                  onChange={handleSourceChange}
                />
              </FormField>
            )}
            {errorCells > 0 && preview !== null && (
              <div className="col-span-2">
                <Notice tone="info">
                  {errorCells === 1
                    ? '1 cell holds an Excel error such as #N/A. It is imported as empty.'
                    : `${errorCells.toLocaleString()} cells hold an Excel error such as #N/A. They are imported as empty.`}
                </Notice>
              </div>
            )}

            {file && sample && (preview !== null || fileError !== null) && (
              <>
                {!isExcel && (
                  <FormField label="Delimiter" htmlFor={`${ids}-delimiter`} layout="side">
                    <Select id={`${ids}-delimiter`} value={form.delimiter} values={DELIMITERS} onChange={handleDelimiterChange} />
                  </FormField>
                )}
                <div className="col-span-2 flex flex-col gap-1">
                  <Checkbox checked={form.hasHeader} onChange={handleHeaderChange}>First row has the column names</Checkbox>
                  {emptyTextIsNull(dialect) ? (
                    // No choice: Oracle has no empty text.
                    <p className="text-sm text-fg-muted">Empty values become NULL: to Oracle an empty text is NULL.</p>
                  ) : (
                    <Checkbox checked={form.emptyAsNull} onChange={emptyAsNull => setForm(f => ({ ...f, emptyAsNull }))}>
                      Empty values become NULL
                    </Checkbox>
                  )}
                </div>
                {preview !== null && (
                  <p className="col-span-2 text-sm text-fg-muted">
                    {preview.rowCount.toLocaleString()} {preview.rowCount === 1 ? 'row' : 'rows'}
                    {preview.sampleCut ? ' in the first 1 MB. Types are guessed from these.' : ''}
                  </p>
                )}
              </>
            )}

            {preview !== null && (
              <>
                <FormField label="Import into" htmlFor={`${ids}-mode`} layout="side">
                  <Select
                    id={`${ids}-mode`}
                    value={form.mode}
                    values={MODES}
                    onChange={mode => setForm(f => ({ ...f, mode: mode as TableImportMode }))}
                  />
                </FormField>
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
                {create ? (
                  <TextField
                    label="Table name"
                    type="text"
                    layout="side"
                    value={form.newTable}
                    onChange={newTable => setForm(f => ({ ...f, newTable }))}
                    maxLength={nameMaxLength}
                    autoComplete="off"
                    hint={dialect.primaryKeyOnlyAtStart
                      ? "The new table gets these columns and types, without a primary key, and SQLite can't add one later. To edit the rows in Edit Data, make the table with a script first and import into it."
                      : 'The new table gets these columns and types, without a primary key. Add one later to edit its rows in Edit Data.'}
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

                <div className="col-span-2 max-h-[30vh] min-w-0 overflow-auto rounded-[3px] border border-line">
                  <table className="w-full border-collapse text-left text-sm">
                    <caption className="sr-only">File columns and where they go</caption>
                    <thead className="sticky top-0 z-10 bg-chrome">
                      <tr>
                        <th scope="col" className="border-b border-line px-2 py-1.5 font-semibold">File column</th>
                        <th scope="col" className="border-b border-line px-2 py-1.5 font-semibold">Sample</th>
                        {create ? (
                          <>
                            <th scope="col" className="border-b border-line px-2 py-1.5 font-semibold">Import</th>
                            <th scope="col" className="border-b border-line px-2 py-1.5 font-semibold">Column name</th>
                            <th scope="col" className="border-b border-line px-2 py-1.5 font-semibold">Type</th>
                          </>
                        ) : (
                          <th scope="col" className="border-b border-line px-2 py-1.5 font-semibold">Into table column</th>
                        )}
                      </tr>
                    </thead>
                    <tbody>
                      {form.columns.map((choice, i) => {
                        const label = columnLabel(preview.columns[i], i);
                        const sampleText = preview.columns[i].sample;
                        return (
                          <tr key={choice.source} className="border-b border-line-subtle">
                            <td className="max-w-48 truncate px-2 py-1" title={label}>{label}</td>
                            <td className="max-w-40 truncate px-2 py-1 font-mono text-[13px] text-fg-muted" title={sampleText ?? ''}>
                              {sampleText === null ? '' : cut(sampleText)}
                            </td>
                            {create ? (
                              <>
                                <td className="px-2 py-1">
                                  <Checkbox checked={choice.include} onChange={include => updateColumn(choice.source, { include })}>
                                    <span className="sr-only">Import {label}</span>
                                  </Checkbox>
                                </td>
                                <td className="min-w-40 px-2 py-1">
                                  <TextInput
                                    id={`${ids}-name-${choice.source}`}
                                    type="text"
                                    label={`Column name for ${label}`}
                                    value={choice.name}
                                    maxLength={nameMaxLength}
                                    autoComplete="off"
                                    onChange={name => updateColumn(choice.source, { name })}
                                  />
                                </td>
                                <td className="min-w-32 px-2 py-1">
                                  <Select
                                    id={`${ids}-type-${choice.source}`}
                                    label={`Type of ${label}`}
                                    value={choice.type}
                                    values={dialect.importColumnTypes ?? IMPORT_COLUMN_TYPES}
                                    onChange={type => updateColumn(choice.source, { type: type as ImportColumnType })}
                                  />
                                </td>
                              </>
                            ) : (
                              <td className="min-w-48 px-2 py-1">
                                <Select
                                  id={`${ids}-target-${choice.source}`}
                                  label={`Table column for ${label}`}
                                  value={choice.target ?? ''}
                                  values={targetValues}
                                  onChange={t => updateColumn(choice.source, { target: t === '' ? null : t })}
                                />
                              </td>
                            )}
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>

                <div className="col-span-2 flex min-w-0 flex-col gap-1">
                  <p className="text-fg">First rows</p>
                  <div
                    // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable table: focusable so the keyboard can scroll it
                    tabIndex={0}
                    role="region"
                    aria-label="First rows of the file"
                    className="max-h-[25vh] overflow-auto rounded-[3px] border border-line outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
                  >
                    <table className="w-full border-collapse text-left text-xs">
                      <thead className="sticky top-0 z-10 bg-chrome">
                        <tr>
                          {preview.columns.map((c, i) => (
                            <th key={i} scope="col" className="whitespace-nowrap border-b border-line px-2 py-1.5 font-semibold">
                              {columnLabel(c, i)}
                            </th>
                          ))}
                        </tr>
                      </thead>
                      <tbody>
                        {preview.rows.slice(0, PREVIEW_ROWS).map((row, r) => (
                          <tr key={r} className="border-b border-line-subtle">
                            {row.map((value, c) => (
                              <td key={c} className="whitespace-nowrap px-2 py-1 font-mono" title={value}>{cut(value)}</td>
                            ))}
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </div>
              </>
            )}
            {actionError !== null && (
              <div className="col-span-2"><Notice tone="error">{actionError}</Notice></div>
            )}
          </fieldset>
        </div>
        {reason !== null && preview !== null && schemaState.state !== 'loading' && !busy && (showSchema || form.schema !== '') && (
          <p className="shrink-0 px-4 pb-2 text-xs text-fg-muted">{reason}</p>
        )}
        <div data-actions className="flex shrink-0 items-center justify-end gap-2 border-t border-line px-4 py-3">
          {isGuest && (
            <div className="mr-auto min-w-0 text-xs">
              <Notice tone="info">
                Importing is off in the demo, whose database is read-only. Open as script shows the statements an import would run.
              </Notice>
            </div>
          )}
          <Button type={ButtonType.secondary} disabled={busy} onClick={onClose}>Cancel</Button>
          <Button type={ButtonType.secondary} disabled={cannotRun} onClick={() => void openAsScript()}>
            {phase.kind === 'scripting' ? 'Opening…' : 'Open as script'}
          </Button>
          {/* No onClick: it is the form's submit button, so Enter in the name field starts the import too. */}
          {!isGuest && (
            <Button type={ButtonType.primary} disabled={cannotRun}>
              {phase.kind === 'checking' ? 'Checking…' : 'Import'}
            </Button>
          )}
        </div>
      </form>
    </div>
  );
}

// Imports a CSV file, or one sheet of an Excel workbook, into a table, or into a new one. While the file is checked, sent or written the dialog can't be
// closed (Stop is the way out while it is sent): closing it would leave an import nobody can stop or see the end of.
export default function ImportCsvDialog({ target, onClose }: Props) {
  const [phase, setPhase] = useState<Phase>({ kind: 'choose' });
  const canClose = phase.kind !== 'checking' && phase.kind !== 'scripting' && phase.kind !== 'sending' && phase.kind !== 'writing';
  return (
    <ModalWindow name="importCsv" title={target.fileKind === 'excel' ? 'Import Excel' : 'Import CSV'} canClose={canClose} onClose={onClose}>
      <ImportCsvBody target={target} onClose={onClose} phase={phase} setPhase={setPhase} />
    </ModalWindow>
  );
}
