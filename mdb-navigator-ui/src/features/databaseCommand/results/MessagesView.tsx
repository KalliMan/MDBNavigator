import { useMemo } from 'react';
import { NoticeMessage, RunMessage } from '../../../models/databaseCommand/result/runMessage';
import { elapsedText, orderMessages, severityClass, showStatementNumber, statementPreview, statementResultText } from './runMessages';

interface Props {
  messages: RunMessage[];
  // How many messages arrived after the tab's limit and were not kept.
  messagesDropped: number;
  // How many statements the run's script has; null when the server has not said (no StatementStarted yet).
  statementCount: number | null;
  // The text that ran, for the preview of each statement.
  sourceText: string;
  // What the run changed is counted in documents (MongoDB), not in records.
  documents: boolean;
}

// What each statement of the run did (rows or records, time) and what the database said while it ran (RAISE NOTICE,
// warnings), one block per statement. Plain text, all of it selectable.
export default function MessagesView({ messages, messagesDropped, statementCount, sourceText, documents }: Props) {
  // Messages only ever get appended, so this runs once per flush of the buffer.
  const blocks = useMemo(() => {
    const ordered = orderMessages(messages);
    const groups: { statementIndex: number; notices: NoticeMessage[]; finished: Extract<RunMessage, { kind: 'statement' }> | null }[] = [];
    for (const message of ordered) {
      let group = groups[groups.length - 1];
      if (!group || group.statementIndex !== message.statementIndex) {
        group = { statementIndex: message.statementIndex, notices: [], finished: null };
        groups.push(group);
      }
      if (message.kind === 'notice') {
        group.notices.push(message);
      } else {
        group.finished = message;
      }
    }
    return groups;
  }, [messages]);

  // A script of one statement needs no "Statement 1" in front of its line.
  const numbered = showStatementNumber(statementCount, messages);

  return (
    <div className="h-full select-text overflow-auto px-5 py-3 font-mono text-[13px] leading-5">
      {blocks.map(block => {
        const { finished } = block;
        const header = finished
          ? [
              numbered ? `Statement ${block.statementIndex + 1}` : null,
              `line ${finished.line}`,
              statementResultText(finished, documents),
              elapsedText(finished.elapsedMs),
            ].filter(part => part !== null).join(' · ')
          // Still running, or failed: a notice carries no line.
          : `Statement ${block.statementIndex + 1}`;
        const preview = finished ? statementPreview(sourceText, finished.offset) : '';

        return (
          <div key={block.statementIndex} className="mb-3">
            <div className="flex items-baseline gap-3">
              <span className="flex-none font-semibold text-fg">{header}</span>
              {preview && <span className="min-w-0 truncate text-fg-muted" title={preview}>{preview}</span>}
            </div>
            {block.notices.map((notice, index) => (
              <div key={index} className="mt-0.5 pl-4">
                <div className="flex items-baseline gap-2">
                  <span className={`flex-none text-[11px] font-semibold ${severityClass(notice.severity)}`}>
                    {notice.severity}
                  </span>
                  <span className="min-w-0 whitespace-pre-wrap break-words">{notice.message}</span>
                </div>
                {notice.detail && <div className="whitespace-pre-wrap break-words pl-4 text-fg-muted">Detail: {notice.detail}</div>}
                {notice.hint && <div className="whitespace-pre-wrap break-words pl-4 text-fg-muted">Hint: {notice.hint}</div>}
              </div>
            ))}
          </div>
        );
      })}
      {messagesDropped > 0 && (
        <div className="text-fg-muted">{messagesDropped.toLocaleString('en-US')} more messages were not kept.</div>
      )}
    </div>
  );
}
