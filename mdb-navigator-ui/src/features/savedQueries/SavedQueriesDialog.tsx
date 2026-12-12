import { useCallback, useEffect, useState } from 'react';
import { toast } from 'react-toastify';
import useOpenQueryText from '../../common/sharedHooks/useOpenQueryText';
import agent from '../../services/apiAgent';
import { SavedQuerySummary } from '../../models/savedQuery/savedQuery';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import TextInput from '../../ui/common/TextInput';
import ModalWindow from '../../ui/modalWindow/ModalWindow';

interface Props {
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose and doesn't need it.
interface BodyProps extends Props {
  onCloseModal?: () => void;
}

type SavedList = { state: 'loading' } | { state: 'failed' } | { state: 'loaded'; list: SavedQuerySummary[] };

// The server writes its times in UTC; one read from the database comes without the "Z", which the browser would
// take as local time.
function changedOn(updatedAtUtc: string): string {
  const hasZone = /(Z|[+-]\d\d:\d\d)$/i.test(updatedAtUtc);
  return new Date(hasZone ? updatedAtUtc : `${updatedAtUtc}Z`).toLocaleDateString();
}

function SavedQueriesBody({ onClose }: BodyProps) {
  const { canOpen, openQueryText } = useOpenQueryText();
  const [saved, setSaved] = useState<SavedList>({ state: 'loading' });
  const [search, setSearch] = useState('');
  // The row that asks "Delete?" in place, and the one being opened (its text is fetched first).
  const [confirmingId, setConfirmingId] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);

  const load = useCallback(() => {
    setSaved({ state: 'loading' });
    agent.savedQueriesApi.list()
      .then(list => setSaved({ state: 'loaded', list }))
      // apiAgent already showed a toast; the dialog says it too and offers Retry.
      .catch(() => setSaved({ state: 'failed' }));
  }, []);

  useEffect(() => {
    load();
  }, [load]);

  async function open(entry: SavedQuerySummary) {
    if (!canOpen || busyId) {
      return;
    }
    setBusyId(entry.id);
    try {
      const query = await agent.savedQueriesApi.get(entry.id);
      if (openQueryText(query.text, query.name)) {
        onClose();
        return;
      }
      toast.error('Connect to a server first.');
    } catch {
      // Already explained by apiAgent's toast.
    }
    setBusyId(null);
  }

  async function remove(entry: SavedQuerySummary) {
    setConfirmingId(null);
    setBusyId(entry.id);
    try {
      await agent.savedQueriesApi.remove(entry.id);
      setSaved(current => current.state === 'loaded'
        ? { state: 'loaded', list: current.list.filter(q => q.id !== entry.id) }
        : current);
    } catch {
      // Already explained by apiAgent's toast; the row stays.
    }
    setBusyId(null);
  }

  const wanted = search.trim().toLowerCase();
  const all = saved.state === 'loaded' ? saved.list : [];
  const shown = wanted
    ? all.filter(q => q.name.toLowerCase().includes(wanted) || q.preview.toLowerCase().includes(wanted))
    : all;

  return (
    <div className="flex h-[70vh] w-[min(760px,calc(100vw-4rem))] flex-col">
      <div className="flex flex-none items-center gap-3 border-b border-line px-4 py-3">
        <div className="min-w-0 flex-1">
          <label htmlFor="savedQueriesSearch" className="sr-only">Search saved queries</label>
          <TextInput
            id="savedQueriesSearch"
            type="text"
            value={search}
            onChange={setSearch}
            placeholder="Search by name or text"
            autoComplete="off"
            autoFocus
          />
        </div>
        {saved.state === 'loaded' && (
          <span className="flex-none text-sm text-fg-muted">
            {wanted ? `${shown.length} of ${all.length}` : `${all.length} saved`}
          </span>
        )}
      </div>

      <div className="rounded-scrollbar min-h-0 flex-1 overflow-y-auto">
        {saved.state === 'loading' && <p className="px-4 py-3 text-fg-muted">Loading…</p>}
        {saved.state === 'failed' && (
          <div className="p-4">
            <Notice tone="error">
              <div className="flex items-center justify-between gap-3">
                <span>Couldn&apos;t load your saved queries.</span>
                <Button type={ButtonType.secondary} onClick={load}>Retry</Button>
              </div>
            </Notice>
          </div>
        )}
        {saved.state === 'loaded' && all.length === 0 && (
          <p className="px-4 py-3 text-fg-muted">Nothing saved yet. Use Save in the query bar.</p>
        )}
        {saved.state === 'loaded' && all.length > 0 && shown.length === 0 && (
          <p className="px-4 py-3 text-fg-muted">No saved query matches.</p>
        )}
        <ul>
          {shown.map(entry => (
            <li
              key={entry.id}
              onDoubleClick={() => void open(entry)}
              className="flex items-center gap-3 border-b border-line-subtle px-4 py-2 hover:bg-hover"
            >
              <div className="min-w-0 flex-1">
                <div className="truncate">{entry.name}</div>
                <div className="truncate font-mono text-xs text-fg-muted">{entry.preview}</div>
              </div>
              <span className="flex-none text-xs text-fg-muted">{changedOn(entry.updatedAtUtc)}</span>
              {confirmingId === entry.id ? (
                <div className="flex flex-none items-center gap-2">
                  <span>Delete?</span>
                  <Button type={ButtonType.danger} onClick={() => void remove(entry)}>Yes</Button>
                  <Button type={ButtonType.secondary} onClick={() => setConfirmingId(null)}>No</Button>
                </div>
              ) : (
                <div className="flex flex-none items-center gap-2">
                  {/* The span carries the tooltip: a disabled button shows none in some browsers. */}
                  <span className="flex" title={canOpen ? undefined : 'Connect to a server first.'}>
                    <Button type={ButtonType.secondary} disabled={!canOpen || busyId !== null} onClick={() => void open(entry)}>
                      Open
                    </Button>
                  </span>
                  <Button type={ButtonType.secondary} disabled={busyId !== null} onClick={() => setConfirmingId(entry.id)}>
                    Delete
                  </Button>
                </div>
              )}
            </li>
          ))}
        </ul>
      </div>
    </div>
  );
}

// The user's saved queries: search, open one in a new tab, delete one.
export default function SavedQueriesDialog({ onClose }: Props) {
  return (
    <ModalWindow name="savedQueries" title="Saved queries" onClose={onClose}>
      <SavedQueriesBody onClose={onClose} />
    </ModalWindow>
  );
}
