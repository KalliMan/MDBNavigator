import { useEffect, useId, useRef, useState } from 'react';
import type { KeyboardEvent } from 'react';
import { AxiosError } from 'axios';
import { toast } from 'react-toastify';
import agent from '../../services/apiAgent';
import type { AssistantAnswer, AssistantRequest, AssistantTask } from '../../models/assistant/assistant';
import { ASSISTANT_QUESTION_MAX_LENGTH } from '../../models/assistant/assistantLimits';
import { copyText } from '../../utils/clipboard';
import { getResponseErrorMessage } from '../../utils/errorMessage';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Kbd from '../../ui/common/Kbd';
import Notice from '../../ui/common/Notice';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import { cannotAsk, cleanAnswerText, CUT_OFF_NOTICE, planSentToNotice, problemNotice, sentToNotice } from './assistantText';
import type { AssistantTexts } from './assistantText';

interface Props {
  connectionId: string;
  databaseName: string;
  // In the words of the connection's server type.
  texts: AssistantTexts;
  // The AI services the text goes to, in order (the server's settings), for the notice.
  providers: string[];
  // 'Write' from Ask AI, 'Fix' from the Error tab's Suggest a fix, 'ExplainPlan' from the plan viewer's Ask AI.
  initialTask: AssistantTask;
  // What Explain works on: the selection, or the whole editor (as the Explain button picks it).
  explainSql: string;
  explainFromSelection: boolean;
  // Set for 'Fix': the failed run's text and its error.
  fix: { sql: string; error: string } | null;
  // Set for 'ExplainPlan': the SQL whose plan it is, and the plan as it is sent.
  plan: { sql: string; text: string } | null;
  // Fix: the editor still has the failed text where it ran, so it can be replaced.
  canReplace: boolean;
  // Replace the selection, or insert at the cursor.
  onInsert: (sql: string) => void;
  // Fix: replace the failed run's text.
  onReplace: (sql: string) => void;
  // ExplainPlan: opens the proposed SQL in a new tab on the server where the plan was made. null: that server isn't connected any more.
  onOpenInTab: ((sql: string) => void) | null;
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose and doesn't need it.
interface BodyProps extends Props {
  onCloseModal?: () => void;
}

// The preview of the SQL Explain will send: long statements are cut, the dialog isn't a second editor.
const PREVIEW_LINES = 8;

function previewOf(sql: string): string {
  const lines = sql.split('\n');
  return lines.length > PREVIEW_LINES ? `${lines.slice(0, PREVIEW_LINES).join('\n')}\n…` : sql;
}

// The server's explanation (a used-up allowance, no AI service answering...), or a plain fallback.
function messageOf(error: unknown): string {
  return error instanceof AxiosError && error.response
    ? getResponseErrorMessage(error.response.data, error.response.status)
    : 'Something went wrong.';
}

function AssistantBody({
  connectionId, databaseName, texts, providers, initialTask, explainSql, explainFromSelection, fix, plan, canReplace,
  onInsert, onReplace, onOpenInTab, onClose,
}: BodyProps) {
  const ids = useId();
  const [task, setTask] = useState<AssistantTask>(initialTask);
  const [question, setQuestion] = useState('');
  const [answer, setAnswer] = useState<AssistantAnswer | null>(null);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  // "Copied" for two seconds: the app has no other sign that a copy worked.
  const [copied, setCopied] = useState(false);
  // The latest request: an answer for an older one (the mode changed, or the dialog closed) is dropped. Nothing is
  // aborted: the server has already spent the allowance.
  const requestId = useRef(0);
  // False once the dialog is closed: an answer still on its way is dropped. (An effect, not a check on unmount alone,
  // so that StrictMode's mount, unmount, mount in development ends with the dialog open.)
  const open = useRef(true);
  useEffect(() => {
    open.current = true;
    return () => { open.current = false; };
  }, []);

  const input = { question, sql: (task === 'Fix' ? fix?.sql : task === 'ExplainPlan' ? plan?.sql : explainSql) ?? '', error: fix?.error ?? '' };
  const reason = cannotAsk(task, input);

  function ask(asked: AssistantTask) {
    if (busy || cannotAsk(asked, input) !== null) {
      return;
    }
    const request: AssistantRequest = { database: databaseName, task: asked };
    if (asked === 'Write') {
      request.question = question.trim();
    } else {
      request.sql = input.sql;
      if (asked === 'Fix') request.error = fix?.error;
      if (asked === 'ExplainPlan') request.plan = plan?.text;
    }
    const id = ++requestId.current;
    setBusy(true);
    setErrorMessage(null);
    agent.assistantApi.ask(connectionId, request)
      .then(result => {
        if (!open.current || requestId.current !== id) return;
        // See cleanAnswerText: what is shown, copied and inserted is the cleaned text.
        setAnswer({ ...result, text: cleanAnswerText(result.text), sql: result.sql === null ? null : cleanAnswerText(result.sql) });
        setBusy(false);
      })
      .catch((e: unknown) => {
        if (!open.current || requestId.current !== id) return;
        setErrorMessage(messageOf(e));
        setBusy(false);
      });
  }

  // Suggest a fix asks as soon as it opens: the failed text and its error are all it needs. (A plan waits for a click: the user should see
  // first what is sent.) Once; the ref keeps a
  // StrictMode re-run of the effect from sending a second request (and using up a second allowance).
  const askedOnOpen = useRef(false);
  useEffect(() => {
    if (initialTask === 'Fix' && !askedOnOpen.current) {
      askedOnOpen.current = true;
      ask('Fix');
    }
    // Only on open. ask reads the state of the render the dialog opened in, which is all Fix needs.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    if (!copied) return;
    const timeout = setTimeout(() => setCopied(false), 2000);
    return () => clearTimeout(timeout);
  }, [copied]);

  function changeTask(next: AssistantTask) {
    // An answer belongs to the mode that asked for it.
    requestId.current++;
    setTask(next);
    setAnswer(null);
    setErrorMessage(null);
    setBusy(false);
  }

  function handleCopy(sql: string) {
    void copyText(sql)
      .then(() => setCopied(true))
      .catch(() => toast.error("Couldn't copy to the clipboard. It needs HTTPS or localhost."));
  }

  function handleQuestionKeyDown(e: KeyboardEvent<HTMLTextAreaElement>) {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
      e.preventDefault();
      ask('Write');
    }
  }

  const modeName = `${ids}-mode`;
  const questionId = `${ids}-question`;
  const sendLabel = task === 'Write' ? texts.write : task === 'Explain' ? 'Explain' : task === 'Fix' ? 'Suggest a fix' : 'Explain the plan';
  const firstErrorLine = fix?.error.split('\n')[0] ?? '';

  return (
    <div className="flex w-[min(640px,calc(100vw-4rem))] flex-col">
      <div className="flex flex-col gap-3 px-4 py-3">
        {(task === 'Write' || task === 'Explain') && (
          <fieldset disabled={busy} className="m-0 flex min-w-0 gap-4 border-0 p-0">
            <legend className="sr-only">What the assistant does</legend>
            {([['Write', texts.write], ['Explain', 'Explain query']] as [AssistantTask, string][]).map(([value, text]) => (
              <div key={value} className="flex items-center gap-2">
                <input
                  id={`${modeName}-${value}`}
                  type="radio"
                  name={modeName}
                  value={value}
                  checked={task === value}
                  onChange={() => changeTask(value)}
                  className="size-4 flex-none cursor-pointer accent-accent disabled:cursor-not-allowed"
                />
                <label htmlFor={`${modeName}-${value}`} className="cursor-pointer">{text}</label>
              </div>
            ))}
          </fieldset>
        )}

        {task === 'Write' && (
          <div className="flex flex-col gap-1">
            <label htmlFor={questionId} className="font-medium text-fg">Describe the query</label>
            <textarea
              id={questionId}
              value={question}
              rows={4}
              maxLength={ASSISTANT_QUESTION_MAX_LENGTH}
              spellCheck
              autoFocus
              placeholder="Films longer than two hours, with their category"
              onChange={e => setQuestion(e.target.value)}
              onKeyDown={handleQuestionKeyDown}
              className="block max-h-[40vh] min-h-20 w-full resize-y rounded-[3px] border border-line bg-canvas px-2 py-1.5 text-fg outline-none placeholder:text-fg-faint focus:border-accent focus:ring-2 focus:ring-accent/30"
            />
            <span className="text-xs text-fg-muted">The assistant sees your {texts.names} names. <Kbd>Ctrl+Enter</Kbd> sends.</span>
          </div>
        )}

        {task === 'Explain' && (
          <div className="flex flex-col gap-1">
            <span className="font-medium text-fg">{explainFromSelection ? 'Selected text' : 'Whole editor'}</span>
            {explainSql.trim() === ''
              ? <p className="text-fg-muted">The editor is empty.</p>
              : <pre className="max-h-48 select-text overflow-auto whitespace-pre rounded-[3px] border border-line bg-surface px-3 py-2 font-mono text-[13px] leading-5">{previewOf(explainSql)}</pre>}
          </div>
        )}

        {task === 'Fix' && fix && (
          <div className="flex flex-col gap-1">
            <span className="font-medium text-fg">The query failed</span>
            <p className="break-words rounded-[3px] border border-danger/30 bg-danger-soft px-3 py-2 font-mono text-[13px] leading-5 text-danger">{firstErrorLine}</p>
          </div>
        )}

        {task === 'ExplainPlan' && plan && (
          <div className="flex flex-col gap-1">
            <span className="font-medium text-fg">What is sent about the plan</span>
            {/* All of it, not a preview: this is what leaves the browser. */}
            <pre
              // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable text: focusable so the keyboard can scroll it
              tabIndex={0}
              role="region"
              aria-label="Plan text"
              className="max-h-48 select-text overflow-auto whitespace-pre rounded-[3px] border border-line bg-surface px-3 py-2 font-mono text-[13px] leading-5 outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
            >
              {plan.text}
            </pre>
          </div>
        )}

        {/* The busy text is announced; the button says it too, for the eye. */}
        <p role="status" className="sr-only">{busy ? 'Waiting for the AI service.' : ''}</p>

        {errorMessage !== null && <Notice tone="error">{errorMessage}</Notice>}

        {/* Always in the page, so a screen reader announces the answer when it arrives. */}
        <div className="flex flex-col gap-2" aria-live="polite">
          {answer && (
            <>
              {answer.cutOff && <Notice tone="warning">{CUT_OFF_NOTICE}</Notice>}
              {answer.sql && (
                <pre className="max-h-64 select-text overflow-auto whitespace-pre rounded-[3px] border border-line bg-surface px-3 py-2 font-mono text-[13px] leading-5">{answer.sql}</pre>
              )}
              {answer.problem && <p className="select-text break-words text-warning">{problemNotice(answer.problem)}</p>}
              {answer.text !== '' && <p className="select-text whitespace-pre-wrap break-words">{answer.text}</p>}
              <p className="text-xs text-fg-muted">
                Answered by {answer.provider}
                {answer.schemaTruncated && `. Only part of this database's ${texts.tables} was sent.`}
              </p>
            </>
          )}
        </div>
      </div>

      {reason !== null && !busy && task !== 'Fix' && (
        <p className="px-4 pb-2 text-xs text-fg-muted">{reason}</p>
      )}
      <div className="flex flex-wrap items-center justify-end gap-2 border-t border-line px-4 py-3">
        <Button type={ButtonType.secondary} onClick={onClose}>Close</Button>
        {answer?.sql && (
          <Button type={ButtonType.secondary} onClick={() => handleCopy(answer.sql ?? '')}>{copied ? 'Copied' : 'Copy'}</Button>
        )}
        <Button
          type={answer?.sql ? ButtonType.secondary : ButtonType.primary}
          disabled={busy || reason !== null}
          title={reason ?? undefined}
          onClick={() => ask(task)}
        >
          {busy ? 'Thinking…' : sendLabel}
        </Button>
        {answer?.sql && task === 'Write' && (
          <Button type={ButtonType.primary} onClick={() => { onInsert(answer.sql ?? ''); onClose(); }}>Insert into editor</Button>
        )}
        {answer?.sql && task === 'Fix' && (
          <Button
            type={ButtonType.primary}
            disabled={!canReplace}
            title={canReplace ? undefined : "The editor's text changed since the run"}
            onClick={() => { onReplace(answer.sql ?? ''); onClose(); }}
          >
            Replace in editor
          </Button>
        )}
        {answer?.sql && task === 'ExplainPlan' && (
          <Button
            type={ButtonType.primary}
            disabled={onOpenInTab === null}
            title={onOpenInTab === null ? 'The server is no longer connected.' : undefined}
            onClick={() => { onOpenInTab?.(answer.sql ?? ''); onClose(); }}
          >
            Open in new tab
          </Button>
        )}
      </div>
      <p className="border-t border-line-subtle px-4 py-2 text-xs text-fg-muted">
        {task === 'ExplainPlan' ? planSentToNotice(providers) : sentToNotice(providers, texts.names)}
      </p>
    </div>
  );
}

const TITLES: Record<AssistantTask, string> = { Write: 'Ask AI', Explain: 'Ask AI', Fix: 'Fix with AI', ExplainPlan: 'Ask AI about this plan' };

// The AI assistant: write SQL from a request, explain a query, (from the Error tab) suggest a fix for a failed one, or (from the plan viewer) say
// what is slow in a plan. What it answers only goes into an editor, never into a run: there is no Run button here on purpose.
export default function AssistantDialog(props: Props) {
  return (
    <ModalWindow name="assistant" title={TITLES[props.initialTask]} onClose={props.onClose}>
      <AssistantBody {...props} />
    </ModalWindow>
  );
}
