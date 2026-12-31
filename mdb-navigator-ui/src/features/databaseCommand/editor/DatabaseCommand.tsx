import Editor, { OnMount } from "@monaco-editor/react";
import { MONACO_THEMES } from "./monacoSetup";
// editor is a value here for its enums (OverviewRulerLane, TrackedRangeStickiness); it is also the type namespace.
import { KeyCode, KeyMod, editor, type IRange } from "monaco-editor";

import { RefObject, useEffect, useRef, useState } from "react";
import { toast } from "react-toastify";
import { LuBookmarkPlus, LuGauge, LuListTree, LuPlay, LuSparkles, LuSquare } from "react-icons/lu";
import { DatabaseSQLCommandQuery } from "../../../models/databaseCommand/query/databaseSQLCommandQuery";
import useDatabaseCommandContext from "../../../contexts/databaseCommand/useDatabaseCommandContext";
import useDatabaseCommandSelector from "../../../contexts/databaseCommand/useDatabaseCommandSelector";
import useDatabaseServerConnectContext from "../../../contexts/databaseServerConnect/useDatabaseServerConnect";
import useAuth from "../../../contexts/auth/useAuth";
import { ASSISTANT_ERROR_MAX_LENGTH } from "../../../models/assistant/assistantLimits";
import type { AssistantTask } from "../../../models/assistant/assistant";
import { QueryTarget } from "../../../models/databaseCommand/query/queryTarget";
import useTheme from "../../../contexts/theme/useTheme";
import { MONO_FONT } from "../../../utils/fonts";
import { PlanMode } from "../../../models/databaseCommand/query/planMode";
import { asksBeforeAnalyze } from "../../queryPlan/queryPlan";
import type { ParsedPlan } from "../../queryPlan/queryPlan";
import { planText } from "../../queryPlan/planText";
import useOpenQueryText from "../../../common/sharedHooks/useOpenQueryText";
import AnalyzeConfirm from "../queryBar/AnalyzeConfirm";
import QueryTargetPicker from "../queryBar/QueryTargetPicker";
import { findConnection } from "../queryBar/queryTargets";
import SaveQueryDialog from "../../savedQueries/SaveQueryDialog";
import AssistantDialog from "../../assistant/AssistantDialog";
import { assistantTexts } from "../../assistant/assistantText";
import { errorSpan, escapeMarkdown } from "./errorLocation";
import { parseRunError } from "../results/runStatus";
import { offersAnalyze, queryBarActions } from "../queryBar/queryBarActions";
import { dialectOf, featuresOf, serverTypeOf } from "../../connect/connectionFeatures";
import { lineComment, sqlDialect } from "../../../models/connect/sqlDialect";
import { getCompletionSchema, invalidateCompletionSchema } from "../completion/completionSchemaCache";
import { clearEditorTarget, setEditorTarget } from "../completion/editorTargets";

interface Props {
  databaseCommandQuery: DatabaseSQLCommandQuery;
  target: QueryTarget;
  onTargetChange: (target: QueryTarget) => void;
  // Every change of the editor's text; the workspace needs it to duplicate the tab.
  onTextChange: (text: string) => void;
  // Set here once the editor is mounted: puts the cursor on the failed run's mark (the Error tab's "Go to error").
  goToErrorRef: RefObject<(() => void) | null>;
  // Set here once the editor is mounted: opens the AI assistant in Fix mode for the failed run (the Error tab's
  // "Suggest a fix").
  suggestFixRef: RefObject<(() => void) | null>;
  // Set here once the editor is mounted: opens the AI assistant for the plan on screen (the plan viewer's "Ask AI").
  explainPlanRef: RefObject<((plan: ParsedPlan) => void) | null>;
  execute?(query: string): void;
}

// Where a run's text starts in the editor, 1-based as Monaco counts. Run and Ctrl+Enter send the whole editor.
type StartsAt = { line: number; column: number };
const WHOLE_EDITOR: StartsAt = { line: 1, column: 1 };

// A run that contains one of these words may change which tables, columns or functions exist. sp_rename is SQL Server's.
const SCHEMA_CHANGING = /\b(create|alter|drop|rename|sp_rename)\b/i;

// How the place the database reported for a failed run looks in the editor (classes in index.css).
// What the assistant dialog was opened for. explainSql and explainFromSelection are what Explain works on, read when
// the dialog opened. For Fix and ExplainPlan, the request goes where the run went, which can differ from where the tab points now,
// and replaceAt is where the failed text still is in the editor (null: the editor's text changed since the run).
interface AssistantOpen {
  initialTask: AssistantTask;
  connectionId: string;
  databaseName: string;
  explainSql: string;
  explainFromSelection: boolean;
  fix: { sql: string; error: string } | null;
  replaceAt: { offset: number; length: number } | null;
  plan: { sql: string; text: string } | null;
}

const ERROR_MARK: editor.IModelDecorationOptions = {
  inlineClassName: 'run-error-mark',
  linesDecorationsClassName: 'run-error-gutter',
  overviewRuler: { color: { id: 'editorOverviewRuler.errorForeground' }, position: editor.OverviewRulerLane.Right },
  // Typing right before or after the mark doesn't make it longer.
  stickiness: editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,
};

export default function DatabaseCommand({ databaseCommandQuery, target, onTargetChange, onTextChange, goToErrorRef, suggestFixRef, explainPlanRef }: Props) {
  const { executeDatabaseSQLCommand, cancelDatabaseSQLCommand } = useDatabaseCommandContext();
  const { command, isExecuting, error, hubStatus } = useDatabaseCommandSelector(databaseCommandQuery.id);
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { theme } = useTheme();
  const { settings } = useAuth();
  const { openQueryText } = useOpenQueryText();
  // The AI assistant (null when the server has none set up): its button and dialog only exist then.
  const assistant = settings?.assistant ?? null;
  // A tab of a disconnected server stays open (its SQL is kept) but can't run.
  const isServerConnected = databaseServerConnections.some(
    c => c.connectedResult?.connectionId === target.connectionId
  );
  const anyServerConnected = databaseServerConnections.some(c => c.connectedResult);
  const disconnectedMessage = anyServerConnected
    ? 'Disconnected. Pick a connected server to run this query.'
    : 'Disconnected. Connect to a server to run this query.';
  // Set when the database changed without the user picking it; it replaces the address until the next action.
  const [targetNote, setTargetNote] = useState<string | null>(null);
  // While the hub is (re)connecting, results could not be delivered; when disconnected, Execute reconnects first.
  const isHubBusy = hubStatus === 'connecting' || hubStatus === 'reconnecting';
  const serverType = serverTypeOf(databaseServerConnections, target.connectionId);
  const dialect = sqlDialect(serverType);
  const tsql = dialect.editorLanguage === 'sql';
  const analyzeReadOnly = dialect.analyzeReadOnly === true;
  const features = featuresOf(databaseServerConnections, target.connectionId);
  // Which actions the tab offers: what its connection's server type can do (features in the connect result) hides or
  // disables them; a disconnected tab hides nothing (see queryBarActions).
  const { canExecute, executeDisabledReason, connectionDisabledReason, showPlan, showAsk, canComplete } = queryBarActions({
    features,
    serverType, isServerConnected, isHubBusy, isExecuting, assistantOn: assistant !== null, disconnectedMessage,
  });
  const showAnalyze = offersAnalyze(features, serverType);
  // The editor's Ctrl+Enter action is bound once on mount, so it reads the current values through a ref
  // (otherwise it would keep calling the execute function and state of the first render).
  const latest = useRef({ canExecute, showPlan, showAnalyze, tsql, analyzeReadOnly, query: databaseCommandQuery, target, execute: executeDatabaseSQLCommand, suggestFix, explainPlan });
  useEffect(() => {
    latest.current = { canExecute, showPlan, showAnalyze, tsql, analyzeReadOnly, query: databaseCommandQuery, target, execute: executeDatabaseSQLCommand, suggestFix, explainPlan };
  });
  const [sqlQuery, setSqlQuery] = useState<string>(databaseCommandQuery.cmdQuery);
  // The editor, for the selection: Explain works on the selected statement.
  const editorRef = useRef<editor.IStandaloneCodeEditor | null>(null);
  // The failed run's mark. A decoration, so it moves with the text while the user types.
  const errorMarks = useRef<editor.IEditorDecorationsCollection | null>(null);
  // The mark is set in an effect, which must run again once the editor exists.
  const [editorMounted, setEditorMounted] = useState(false);
  // The statement waiting for the user's yes before Explain Analyze runs it (it may change data), and where its
  // text starts in the editor.
  const [pendingAnalyze, setPendingAnalyze] = useState<{ text: string; startsAt: StartsAt } | null>(null);
  // The Save dialog is open. It saves the whole editor text, as it is when the button is pressed.
  const [saving, setSaving] = useState(false);
  // The AI assistant dialog, when open.
  const [assistantOpen, setAssistantOpen] = useState<AssistantOpen | null>(null);
  // The editor's model URI: autocomplete finds this tab's connection and database by it (see completion/editorTargets).
  const modelUri = useRef<string | null>(null);
  // The target of the latest run that may have changed the schema, until that run is over and the names are dropped.
  const schemaChangeRun = useRef<{ connectionId: string; databaseName: string; seenRunning: boolean } | null>(null);
  // Queries opened with executeImmediately (e.g. "Select Top 100") run once when their tab opens.
  const autoRunDone = useRef(false);

  useEffect(() => {
    setSqlQuery(databaseCommandQuery.cmdQuery);
  }, [databaseCommandQuery]);

  useEffect(() => {
    if (databaseCommandQuery.executeImmediately && !autoRunDone.current) {
      autoRunDone.current = true;
      // executeDatabaseSQLCommand reports its own errors in the tab's status, so it isn't awaited.
      void executeDatabaseSQLCommand(databaseCommandQuery);
    }
  }, [databaseCommandQuery, executeDatabaseSQLCommand]);

  const source = command?.source ?? null;
  const errorOffset = command?.errorOffset ?? null;

  // Marks the place the database reported for the failed run. A new run clears it (errorOffset is null again).
  useEffect(() => {
    const marks = errorMarks.current;
    const model = editorRef.current?.getModel();
    if (!editorMounted || !marks || !model) return;
    marks.clear();
    if (!source || errorOffset === null) return;

    // Where the sent text started. If the editor no longer has that text there, it was edited while the query
    // ran, and the offsets mean something else: no mark.
    const startOffset = model.getOffsetAt({ lineNumber: source.line, column: source.column });
    if (model.getValue().substring(startOffset, startOffset + source.text.length) !== source.text) return;

    const span = errorSpan(source.text, errorOffset);
    const start = model.getPositionAt(startOffset + span.start);
    const end = model.getPositionAt(startOffset + span.end);
    marks.set([{
      range: { startLineNumber: start.lineNumber, startColumn: start.column, endLineNumber: end.lineNumber, endColumn: end.column },
      options: {
        ...ERROR_MARK,
        hoverMessage: error ? { value: escapeMarkdown(parseRunError(error).message.split('\n')[0]) } : undefined,
      },
    }]);
  }, [editorMounted, source, errorOffset, error]);

  // Tells autocomplete where this editor's tab runs, and starts loading the names so the first list is instant. A tab
  // of a disconnected server, without a database, or whose server type has no autocomplete gets no target: it only
  // completes keywords.
  const hasDatabase = target.databaseName !== '';
  useEffect(() => {
    const uri = modelUri.current;
    if (!editorMounted || !uri) return;
    if (canComplete && hasDatabase) {
      setEditorTarget(uri, { connectionId: target.connectionId, databaseName: target.databaseName });
      // Nobody waits for this, and a failure is not an error: completion falls back to keywords and tries again.
      getCompletionSchema(target.connectionId, target.databaseName).catch(() => undefined);
    } else {
      clearEditorTarget(uri);
    }
  }, [editorMounted, canComplete, hasDatabase, target.connectionId, target.databaseName]);

  useEffect(() => () => {
    if (modelUri.current) clearEditorTarget(modelUri.current);
  }, []);

  // After a run that may have changed the schema is over, the cached names are dropped, so the next list is fresh.
  useEffect(() => {
    const run = schemaChangeRun.current;
    if (!run) return;
    if (isExecuting) {
      run.seenRunning = true;
    } else if (run.seenRunning) {
      schemaChangeRun.current = null;
      invalidateCompletionSchema(run.connectionId, run.databaseName);
    }
  }, [isExecuting]);

  // The Error tab and the plan viewer can't call into a disposed editor.
  useEffect(() => () => {
    goToErrorRef.current = null;
    suggestFixRef.current = null;
    explainPlanRef.current = null;
  }, [goToErrorRef, suggestFixRef, explainPlanRef]);

  function handleEditorChange(value: string | undefined) {
    setSqlQuery(value || "");
    onTextChange(value || "");
  }

  // Runs the editor text where the tab now points (1.2d); the query object in context state is never modified.
  // plan: ask for the plan of one statement instead of running the text (Explain, Explain Analyze).
  // startsAt: where that text starts in the editor (a selection's start), for the error's place.
  function run(cmdQuery: string, plan: PlanMode | null = null, startsAt: StartsAt = WHOLE_EDITOR) {
    const { query, target: where, execute } = latest.current;
    setTargetNote(null);
    schemaChangeRun.current = SCHEMA_CHANGING.test(cmdQuery)
      ? { connectionId: where.connectionId, databaseName: where.databaseName, seenRunning: false }
      : null;
    void execute({ ...query, connectionId: where.connectionId, databaseName: where.databaseName, cmdQuery }, plan, startsAt);
  }

  // What Explain works on: the selection, or the whole editor when nothing is selected. (Run always runs the whole editor.)
  function explainText(): { text: string; startsAt: StartsAt } {
    const editorInstance = editorRef.current;
    const selection = editorInstance?.getSelection();
    if (editorInstance && selection && !selection.isEmpty()) {
      return {
        text: editorInstance.getModel()?.getValueInRange(selection) ?? '',
        startsAt: { line: selection.startLineNumber, column: selection.startColumn },
      };
    }
    return { text: editorInstance?.getValue() ?? sqlQuery, startsAt: WHOLE_EDITOR };
  }

  // Ask AI: Write SQL, or Explain what the editor has (the selection, or all of it).
  function openAssistant() {
    const selection = editorRef.current?.getSelection();
    const fromSelection = !!selection && !selection.isEmpty();
    setAssistantOpen({
      initialTask: 'Write',
      connectionId: target.connectionId,
      databaseName: target.databaseName,
      explainSql: explainText().text,
      explainFromSelection: fromSelection,
      fix: null,
      replaceAt: null,
      plan: null,
    });
  }

  // The Error tab's Suggest a fix: the failed run's text and error go to the assistant, which asks at once. Called
  // through `latest` from the ref the Error tab holds, so it sees the run on screen now.
  function suggestFix() {
    const model = editorRef.current?.getModel();
    const ranOn = command?.ranOn;
    if (!source || !ranOn || !error || !model) return;
    // The same check the error mark makes: the failed text must still be where it ran.
    const offset = model.getOffsetAt({ lineNumber: source.line, column: source.column });
    const unchanged = model.getValue().substring(offset, offset + source.text.length) === source.text;
    setAssistantOpen({
      initialTask: 'Fix',
      connectionId: ranOn.connectionId,
      databaseName: ranOn.databaseName,
      explainSql: '',
      explainFromSelection: false,
      fix: { sql: source.text, error: parseRunError(error).message.slice(0, ASSISTANT_ERROR_MAX_LENGTH) },
      replaceAt: unchanged ? { offset, length: source.text.length } : null,
      plan: null,
    });
  }

  // The plan viewer's Ask AI. Where the plan was made, not where the tab points now: the tables and indexes are there.
  function explainPlan(plan: ParsedPlan) {
    const ranOn = command?.ranOn;
    if (!source || !ranOn) return;
    setAssistantOpen({
      initialTask: 'ExplainPlan',
      connectionId: ranOn.connectionId,
      databaseName: ranOn.databaseName,
      explainSql: '',
      explainFromSelection: false,
      fix: null,
      replaceAt: null,
      plan: { sql: source.text, text: planText(plan, source.text) },
    });
  }

  // An edit the user can undo with one Ctrl+Z: the undo stops keep it from merging with typing before or after it.
  function applyAssistantEdit(range: IRange, sql: string) {
    const instance = editorRef.current;
    if (!instance) return;
    instance.pushUndoStop();
    instance.executeEdits('assistant', [{ range, text: sql, forceMoveMarkers: true }]);
    instance.pushUndoStop();
    instance.focus();
  }

  // Insert into editor: replaces the selection, or goes in at the cursor (an empty selection is the cursor). When the
  // cursor's line already has text, the SQL goes on a new line after it instead: in the middle of a line, or after a
  // "-- comment", it would be glued to that text (and a comment would swallow its first line).
  function insertAnswer(sql: string) {
    const selection = editorRef.current?.getSelection();
    const model = editorRef.current?.getModel();
    if (!selection || !model) return;
    const line = selection.positionLineNumber;
    if (selection.isEmpty() && model.getLineContent(line).trim() !== '') {
      const end = model.getLineMaxColumn(line);
      applyAssistantEdit({ startLineNumber: line, startColumn: end, endLineNumber: line, endColumn: end }, '\n' + sql);
      return;
    }
    applyAssistantEdit(selection, sql);
  }

  // Replace in editor (Fix): the failed run's text, where it was found when the dialog opened.
  function replaceFailedText(sql: string) {
    const model = editorRef.current?.getModel();
    const at = assistantOpen?.replaceAt;
    if (!model || !at) return;
    const start = model.getPositionAt(at.offset);
    const end = model.getPositionAt(at.offset + at.length);
    applyAssistantEdit({ startLineNumber: start.lineNumber, startColumn: start.column, endLineNumber: end.lineNumber, endColumn: end.column }, sql);
  }

  // Reads through `latest` like the editor's keys do, so F7 never works with an older render's state.
  function explain(plan: PlanMode) {
    if (!latest.current.canExecute || !(plan === 'Analyze' ? latest.current.showAnalyze : latest.current.showPlan)) return;
    const picked = explainText();
    if (plan === 'Analyze' && asksBeforeAnalyze(picked.text, latest.current.tsql, latest.current.analyzeReadOnly)) {
      setPendingAnalyze(picked);
      return;
    }
    run(picked.text, plan, picked.startsAt);
  }

  function handleExecute() {
    run(sqlQuery);
  }

  function handleCancel() {
    cancelDatabaseSQLCommand(databaseCommandQuery.id);
  }

  const handleEditorMount: OnMount = (mounted) => {
    editorRef.current = mounted;
    modelUri.current = mounted.getModel()?.uri.toString() ?? null;
    errorMarks.current = mounted.createDecorationsCollection();
    goToErrorRef.current = () => {
      const range = errorMarks.current?.getRange(0);
      if (!range) {
        // No mark: the text was edited while the query ran (see the effect above).
        toast.info("The editor's text changed while the query ran, so the place can't be shown.");
        return;
      }
      const position = range.getStartPosition();
      mounted.setPosition(position);
      mounted.revealPositionInCenterIfOutsideViewport(position);
      mounted.focus();
    };
    suggestFixRef.current = () => latest.current.suggestFix();
    explainPlanRef.current = plan => latest.current.explainPlan(plan);
    setEditorMounted(true);
    // addAction, not addCommand: addCommand's keys apply to every editor on the page, so the tab opened last would
    // answer Ctrl+Enter pressed in any other tab (and, once closed, send an empty query).
    const actions = [
      mounted.addAction({
        id: 'run-query',
        label: 'Run',
        keybindings: [KeyMod.CtrlCmd | KeyCode.Enter],
        run: () => {
          if (!latest.current.canExecute) return;
          run(mounted.getValue());
        },
      }),
      mounted.addAction({ id: 'explain-query', label: 'Explain', keybindings: [KeyCode.F7], run: () => explain('Estimate') }),
      mounted.addAction({ id: 'analyze-query', label: 'Explain Analyze', keybindings: [KeyMod.Shift | KeyCode.F7], run: () => explain('Analyze') }),
    ];
    // The keys are kept in a list shared by all editors, which a closed editor doesn't leave by itself.
    mounted.onDidDispose(() => actions.forEach(action => action.dispose()));
  };

  return (
    <div className="flex h-full flex-col">
      <div className="flex h-9 flex-none items-center gap-1.5 border-b border-line-subtle pl-2 pr-3">
        {/* The span carries the tooltip: a disabled button shows none in some browsers. */}
        <span className="flex" title={executeDisabledReason ?? 'Run (Ctrl+Enter)'}>
          <button
            type="button"
            onClick={handleExecute}
            disabled={!canExecute}
            className="flex h-7 items-center gap-1.5 rounded-[3px] px-2 font-medium text-success hover:bg-hover disabled:cursor-not-allowed disabled:text-fg-faint disabled:hover:bg-transparent cursor-pointer"
          >
            <LuPlay size={14} aria-hidden="true" />
            Run
          </button>
        </span>
        <button
          type="button"
          onClick={handleCancel}
          disabled={!isExecuting}
          aria-label="Stop"
          title="Stop the running query"
          className="flex size-7 items-center justify-center rounded-[3px] text-danger hover:bg-hover disabled:cursor-not-allowed disabled:text-fg-faint disabled:hover:bg-transparent cursor-pointer"
        >
          <LuSquare size={13} aria-hidden="true" />
        </button>
        <span className="mx-1 h-[18px] w-px bg-line" aria-hidden="true" />
        {showPlan && (
          <>
            <span className="flex" title={executeDisabledReason ?? 'Explain: the plan for the selected statement, or the whole editor, without running it (F7)'}>
              <button
                type="button"
                onClick={() => explain('Estimate')}
                disabled={!canExecute}
                className="flex h-7 items-center gap-1.5 rounded-[3px] px-2 font-medium text-fg hover:bg-hover disabled:cursor-not-allowed disabled:text-fg-faint disabled:hover:bg-transparent cursor-pointer"
              >
                <LuListTree size={14} aria-hidden="true" />
                Explain
              </button>
            </span>
            {showAnalyze && (
              <span className="flex" title={executeDisabledReason ?? (analyzeReadOnly
                ? 'Explain Analyze: runs the query to show real times, in a read-only transaction (Shift+F7)'
                : 'Explain Analyze: runs the statement to show real times; its changes are rolled back (Shift+F7)')}>
                <button
                  type="button"
                  onClick={() => explain('Analyze')}
                  disabled={!canExecute}
                  className="flex h-7 items-center gap-1.5 rounded-[3px] px-2 font-medium text-fg hover:bg-hover disabled:cursor-not-allowed disabled:text-fg-faint disabled:hover:bg-transparent cursor-pointer"
                >
                  <LuGauge size={14} aria-hidden="true" />
                  Analyze
                </button>
              </span>
            )}
          </>
        )}
        <span className="flex" title="Save this query">
          <button
            type="button"
            onClick={() => setSaving(true)}
            disabled={sqlQuery.trim() === ''}
            className="flex h-7 items-center gap-1.5 rounded-[3px] px-2 font-medium text-fg hover:bg-hover disabled:cursor-not-allowed disabled:text-fg-faint disabled:hover:bg-transparent cursor-pointer"
          >
            <LuBookmarkPlus size={14} aria-hidden="true" />
            Save
          </button>
        </span>
        {showAsk && (
          <span className="flex" title={connectionDisabledReason ?? (hasDatabase ? assistantTexts(dialect).title : 'Pick a database first.')}>
            <button
              type="button"
              onClick={openAssistant}
              disabled={connectionDisabledReason !== undefined || !hasDatabase}
              className="flex h-7 items-center gap-1.5 rounded-[3px] px-2 font-medium text-fg hover:bg-hover disabled:cursor-not-allowed disabled:text-fg-faint disabled:hover:bg-transparent cursor-pointer"
            >
              <LuSparkles size={14} aria-hidden="true" />
              Ask AI
            </button>
          </span>
        )}
        <span className="mx-1 h-[18px] w-px bg-line" aria-hidden="true" />
        <QueryTargetPicker
          target={target}
          locked={isExecuting}
          onChange={(next, note) => { setTargetNote(note); onTargetChange(next); }}
          onMenuOpen={() => setTargetNote(null)}
        />
        <span className="flex-1" />
        {!isServerConnected ? (
          <span className="truncate text-xs text-danger">{disconnectedMessage}</span>
        ) : targetNote ? (
          <span role="status" className="truncate text-xs text-warning">{targetNote}</span>
        ) : (
          <span className="truncate text-xs text-fg-muted">{target.address}</span>
        )}
      </div>
      <div className="min-h-0 flex-1">
        <Editor
          defaultLanguage={dialect.editorLanguage}
          language={dialect.editorLanguage}
          defaultValue={`${lineComment(dialect)} Put your query here`}
          value={sqlQuery}
          onChange={handleEditorChange}
          theme={theme === 'dark' ? MONACO_THEMES.dark : MONACO_THEMES.light}
          options={{
            minimap: { enabled: false },
            fontSize: 14,
            lineHeight: 21,
            fontFamily: MONO_FONT,
            wordWrap: "off",
            automaticLayout: true,
            scrollBeyondLastLine: false,
            padding: { top: 6 },
            // For T-SQL, SQLite and Oracle, Enter after a word typed in full makes a line break: BEGIN and END stand alone on their lines.
            acceptSuggestionOnEnter: tsql || ['sqlite', 'oracle'].includes(dialect.editorLanguage) ? 'smart' : 'on',
          }}
          onMount={handleEditorMount}
        />
      </div>
      {saving && (
        <SaveQueryDialog text={sqlQuery} tabName={databaseCommandQuery.name} onClose={() => setSaving(false)} />
      )}
      {assistant && assistantOpen && (
        <AssistantDialog
          connectionId={assistantOpen.connectionId}
          databaseName={assistantOpen.databaseName}
          texts={assistantTexts(dialectOf(databaseServerConnections, assistantOpen.connectionId))}
          providers={assistant.providers}
          initialTask={assistantOpen.initialTask}
          explainSql={assistantOpen.explainSql}
          explainFromSelection={assistantOpen.explainFromSelection}
          fix={assistantOpen.fix}
          plan={assistantOpen.plan}
          canReplace={assistantOpen.replaceAt !== null}
          onInsert={insertAnswer}
          onReplace={replaceFailedText}
          // Without the check the tab of a disconnected server would open on another one.
          onOpenInTab={findConnection(databaseServerConnections, assistantOpen.connectionId)
            ? sql => openQueryText(sql, 'AI suggestion', { connectionId: assistantOpen.connectionId, databaseName: assistantOpen.databaseName })
            : null}
          onClose={() => setAssistantOpen(null)}
        />
      )}
      {pendingAnalyze !== null && (
        <AnalyzeConfirm
          tsql={tsql}
          onConfirm={() => {
            const pending = pendingAnalyze;
            setPendingAnalyze(null);
            run(pending.text, 'Analyze', pending.startsAt);
          }}
          onClose={() => setPendingAnalyze(null)}
        />
      )}
    </div>
  );
}
