import { useCallback, useEffect, useRef, useState } from 'react';
import { toast } from 'react-toastify';
import agent from '../../services/apiAgent';
import { SavedQuerySummary } from '../../models/savedQuery/savedQuery';
import { SAVED_QUERY_NAME_MAX_LENGTH, SAVED_QUERY_TEXT_MAX_LENGTH } from '../../models/savedQuery/savedQueryLimits';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import TextField from '../../ui/common/TextField';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import { findByName } from './savedQueryNames';

interface Props {
  // The whole editor text, as it is now.
  text: string;
  // The tab's title. A saved query with exactly this name is where the tab came from, so its name is offered again.
  tabName: string;
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose and doesn't need it.
interface BodyProps extends Props {
  onCloseModal?: () => void;
}

type SavedList = { state: 'loading' } | { state: 'failed' } | { state: 'loaded'; list: SavedQuerySummary[] };

function SaveQueryBody({ text, tabName, onClose }: BodyProps) {
  const [saved, setSaved] = useState<SavedList>({ state: 'loading' });
  const [name, setName] = useState('');
  const [isSaving, setIsSaving] = useState(false);
  // Once the user types, the prefilled name is no longer ours to set.
  const nameTouched = useRef(false);

  // The names are needed to tell a new query from one that is replaced.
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

  useEffect(() => {
    if (saved.state === 'loaded' && !nameTouched.current && findByName(saved.list, tabName)) {
      setName(tabName);
    }
  }, [saved, tabName]);

  const match = saved.state === 'loaded' ? findByName(saved.list, name) : undefined;
  const tooLong = text.length > SAVED_QUERY_TEXT_MAX_LENGTH;
  const canSave = saved.state === 'loaded' && name.trim() !== '' && !tooLong && !isSaving;

  async function save() {
    if (!canSave) {
      return;
    }
    setIsSaving(true);
    try {
      if (match) {
        // The existing entry keeps its own spelling: typing "top films" over "Top films" replaces the text, it doesn't rename.
        await agent.savedQueriesApi.update(match.id, { name: match.name, text });
      } else {
        await agent.savedQueriesApi.create({ name: name.trim(), text });
      }
      toast.success('Saved.');
      onClose();
    } catch {
      // The reason (name taken, limit reached...) is already a toast. The dialog stays open; the list is read again,
      // because the failure may mean another tab changed it.
      setIsSaving(false);
      load();
    }
  }

  return (
    <form
      className="flex w-[min(520px,calc(100vw-4rem))] flex-col"
      onSubmit={e => {
        e.preventDefault();
        void save();
      }}
    >
      <div className="flex flex-col gap-2 px-4 py-3">
        <div className="grid grid-cols-[max-content_minmax(0,1fr)] gap-x-3 gap-y-1">
          <TextField
            label="Name"
            type="text"
            layout="side"
            value={name}
            onChange={value => {
              nameTouched.current = true;
              setName(value);
            }}
            maxLength={SAVED_QUERY_NAME_MAX_LENGTH}
            autoComplete="off"
            autoFocus
          />
        </div>
        {tooLong ? (
          <p className="text-sm text-danger">
            This query is too long to save (the limit is {SAVED_QUERY_TEXT_MAX_LENGTH.toLocaleString('en-US')} characters).
          </p>
        ) : (
          <p className="text-xs text-fg-muted">{text.length.toLocaleString('en-US')} characters</p>
        )}
        {match && <p className="text-sm text-fg-muted">A saved query with this name exists; saving replaces it.</p>}
        {saved.state === 'failed' && (
          <Notice tone="error">
            <div className="flex items-center justify-between gap-3">
              <span>Couldn&apos;t load your saved queries.</span>
              <Button type={ButtonType.secondary} onClick={load}>Retry</Button>
            </div>
          </Notice>
        )}
      </div>
      <div className="flex justify-end gap-2 border-t border-line px-4 py-3">
        <Button type={ButtonType.secondary} onClick={onClose}>
          Cancel
        </Button>
        {/* No onClick: it is the form's submit button, so Enter in the name field saves too. */}
        <Button type={ButtonType.primary} disabled={!canSave}>
          {match ? 'Replace' : 'Save'}
        </Button>
      </div>
    </form>
  );
}

// Saves the editor's text under a name. A name that exists is replaced, after the button said so.
export default function SaveQueryDialog({ text, tabName, onClose }: Props) {
  return (
    <ModalWindow name="saveQuery" title="Save query" onClose={onClose}>
      <SaveQueryBody text={text} tabName={tabName} onClose={onClose} />
    </ModalWindow>
  );
}
