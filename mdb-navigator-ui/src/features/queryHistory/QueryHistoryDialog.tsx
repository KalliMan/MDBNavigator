import { useEffect, useMemo, useState } from 'react';
import { toast } from 'react-toastify';
import useOpenQueryText from '../../common/sharedHooks/useOpenQueryText';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Select from '../../ui/common/Select';
import TextInput from '../../ui/common/TextInput';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import { copyText } from '../../utils/clipboard';
import { connectionAddress } from '../../utils/connectionColor';
import { HISTORY_MAX_ENTRIES, HistoryEntry } from './historyEntry';
import { clearHistory, filterHistory, historyServers, loadHistory, removeEntry, saveHistory } from './historyStore';
import useHistoryStorage from './useHistoryStorage';

interface Props {
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose.
interface BodyProps extends Props {
  onCloseModal?: () => void;
}

const ALL_SERVERS = '';

// The first two lines with something on them, each cut by the row's width.
function previewLines(text: string): string[] {
  return text.split('\n').map(line => line.trim()).filter(line => line.length > 0).slice(0, 2);
}

function durationText(ms: number): string {
  return ms < 1000 ? `${ms} ms` : `${(ms / 1000).toFixed(1)} s`;
}

// Where and when it ran, and how it ended, in one muted line.
function detailParts(entry: HistoryEntry): string[] {
  const parts = [new Date(entry.ranAtUtc).toLocaleString(), `${entry.serverName} · ${entry.databaseName}`];
  if (entry.plan) {
    parts.push('Explain');
  }
  if (entry.elapsedMs !== null) {
    parts.push(durationText(entry.elapsedMs));
  }
  if (entry.rowCount !== null && entry.rowCount > 0) {
    parts.push(`${entry.rowCount.toLocaleString('en-US')} ${entry.rowCount === 1 ? 'row' : 'rows'}`);
  }
  return parts;
}

function QueryHistoryBody({ onClose }: BodyProps) {
  const history = useHistoryStorage();
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { canOpen, openQueryText } = useOpenQueryText();

  // Read when the dialog opens (it is only mounted while open); Delete and Clear write through the store.
  const [entries, setEntries] = useState<HistoryEntry[]>(() => history ? loadHistory(history.storage, history.key) : []);
  const [search, setSearch] = useState('');
  const [address, setAddress] = useState(ALL_SERVERS);
  // null: the first row of the list.
  const [pickedId, setPickedId] = useState<string | null>(null);
  const [confirmingClear, setConfirmingClear] = useState(false);
  const [copied, setCopied] = useState(false);

  const servers = useMemo(() => historyServers(entries), [entries]);
  const shown = useMemo(() => filterHistory(entries, search, address === ALL_SERVERS ? null : address), [entries, search, address]);
  const selected = shown.find(e => e.id === pickedId) ?? shown[0] ?? null;

  useEffect(() => {
    if (!copied) {
      return;
    }
    const timeout = setTimeout(() => setCopied(false), 2000);
    return () => clearTimeout(timeout);
  }, [copied]);

  // Where the text ran before, while that server is still connected.
  function preferredFor(entry: HistoryEntry) {
    const connected = databaseServerConnections.find(c => c.connectedResult && connectionAddress(c.connectedResult) === entry.address);
    return connected?.connectedResult
      ? { connectionId: connected.connectedResult.connectionId, databaseName: entry.databaseName }
      : undefined;
  }
  const canOpenSelected = !!selected && (canOpen || !!preferredFor(selected));

  function handleSearch(value: string) {
    setSearch(value);
    setPickedId(null);
  }

  function handleServer(value: string) {
    setAddress(value);
    setPickedId(null);
  }

  function open(entry: HistoryEntry) {
    if (openQueryText(entry.text, '', preferredFor(entry))) {
      onClose();
    }
  }

  function handleCopy(entry: HistoryEntry) {
    void copyText(entry.text)
      .then(() => setCopied(true))
      .catch(() => toast.error("Couldn't copy to the clipboard. It needs HTTPS or localhost."));
  }

  function handleDelete(entry: HistoryEntry) {
    // The row below takes its place, else the one above.
    const index = shown.findIndex(e => e.id === entry.id);
    const next = shown[index + 1] ?? shown[index - 1] ?? null;
    const left = removeEntry(entries, entry.id);
    setEntries(history ? saveHistory(history.storage, history.key, left) : left);
    setPickedId(next ? next.id : null);
  }

  function handleClear() {
    if (history) {
      clearHistory(history.storage, history.key);
    }
    setEntries([]);
    setPickedId(null);
    setConfirmingClear(false);
  }

  return (
    <div className="flex h-[70vh] w-[min(960px,calc(100vw-4rem))] flex-col">
      <div className="flex flex-none items-center gap-3 border-b border-line px-4 py-2">
        <div className="min-w-0 flex-1">
          <label htmlFor="history-search" className="sr-only">Search the history</label>
          <TextInput id="history-search" type="text" value={search} onChange={handleSearch} autoFocus autoComplete="off"
            placeholder="Search the text, server or database" />
        </div>
        <div className="w-56 flex-none">
          <label htmlFor="history-server" className="sr-only">Server</label>
          <Select id="history-server" value={address} onChange={handleServer}
            values={[{ text: 'All servers', value: ALL_SERVERS }, ...servers.map(s => ({ text: s.serverName, value: s.address }))]} />
        </div>
        {/* Of the runs kept, not of the limit: "1 of 200" read as 200 runs with one match. */}
        <span className="flex-none text-fg-muted">
          {shown.length === entries.length
            ? `${entries.length} ${entries.length === 1 ? 'run' : 'runs'}`
            : `${shown.length} of ${entries.length}`}
        </span>
      </div>

      <div className="flex min-h-0 flex-1">
        <div className="rounded-scrollbar w-[360px] flex-none overflow-y-auto border-r border-line bg-surface">
          {shown.length === 0 && (
            <p className="px-4 py-3 text-fg-muted">
              {entries.length === 0 ? 'Nothing here yet. Queries you run are listed here.' : 'No run matches.'}
            </p>
          )}
          {shown.map(entry => {
            const isSelected = entry.id === selected?.id;
            const failed = entry.status === 'Failed';
            const parts = detailParts(entry);
            return (
              <button
                key={entry.id}
                type="button"
                aria-pressed={isSelected}
                onClick={() => setPickedId(entry.id)}
                onDoubleClick={() => open(entry)}
                className={`block w-full cursor-pointer border-b border-line-subtle px-3 py-1.5 text-left ${isSelected ? 'bg-selected text-on-selected' : 'hover:bg-hover'}`}
              >
                <span className="block font-mono text-[13px] leading-5">
                  {previewLines(entry.text).map((line, i) => <span key={i} className="block truncate">{line}</span>)}
                </span>
                <span className={`block break-words text-xs ${isSelected ? '' : 'text-fg-muted'}`}>
                  {parts[0]} · {parts[1]}
                  {entry.status !== 'Completed' && (
                    <> · <span className={failed && !isSelected ? 'text-danger' : ''}>{entry.status}</span></>
                  )}
                  {parts.slice(2).map(part => ` · ${part}`).join('')}
                </span>
              </button>
            );
          })}
        </div>

        <div className="flex min-w-0 flex-1 flex-col">
          <pre className="rounded-scrollbar min-h-0 flex-1 select-text overflow-auto whitespace-pre-wrap break-words px-4 py-3 font-mono text-[13px] leading-5">
            {selected?.text ?? ''}
          </pre>
          <div className="flex flex-none items-center gap-2 border-t border-line px-4 py-2">
            <Button type={ButtonType.primary} disabled={!canOpenSelected} onClick={() => selected && open(selected)}
              title={!selected || canOpenSelected ? undefined : 'Connect to a server first.'}>
              Open in new tab
            </Button>
            <Button type={ButtonType.secondary} disabled={!selected} onClick={() => selected && handleCopy(selected)}>
              {copied ? 'Copied' : 'Copy'}
            </Button>
            <Button type={ButtonType.secondary} disabled={!selected} onClick={() => selected && handleDelete(selected)}>
              Delete
            </Button>
          </div>
        </div>
      </div>

      <div className="flex flex-none items-center justify-between gap-3 border-t border-line px-4 py-2">
        <span className="text-fg-muted">Kept in this browser only, up to {HISTORY_MAX_ENTRIES} runs.</span>
        {confirmingClear ? (
          <span className="flex items-center gap-2">
            <span>Clear all {entries.length}?</span>
            <Button type={ButtonType.danger} onClick={handleClear}>Yes</Button>
            <Button type={ButtonType.secondary} onClick={() => setConfirmingClear(false)}>No</Button>
          </span>
        ) : (
          <Button type={ButtonType.secondary} disabled={entries.length === 0} onClick={() => setConfirmingClear(true)}>
            Clear history
          </Button>
        )}
      </div>
    </div>
  );
}

// The list of the last runs of this browser: search it, read one in full, copy it, or open it in a new tab.
export default function QueryHistoryDialog({ onClose }: Props) {
  return (
    <ModalWindow name="queryHistory" title="Query history" onClose={onClose}>
      <QueryHistoryBody onClose={onClose} />
    </ModalWindow>
  );
}
