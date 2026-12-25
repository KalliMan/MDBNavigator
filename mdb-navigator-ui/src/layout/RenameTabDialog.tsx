import { useState } from 'react';
import Button from '../ui/common/Button';
import { ButtonType } from '../ui/common/ButtonType.enum';
import TextField from '../ui/common/TextField';
import ModalWindow from '../ui/modalWindow/ModalWindow';
import { TAB_TITLE_MAX_LENGTH } from './tabArrangement';

interface Props {
  title: string;
  onRename: (title: string) => void;
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose and doesn't need it.
interface BodyProps extends Props {
  onCloseModal?: () => void;
}

function RenameTabBody({ title, onRename, onClose }: BodyProps) {
  const [name, setName] = useState(title);
  const canRename = name.trim() !== '';

  return (
    <form
      className="flex w-[min(420px,calc(100vw-4rem))] flex-col"
      onSubmit={e => {
        e.preventDefault();
        if (!canRename) {
          return;
        }
        onRename(name.trim());
        onClose();
      }}
    >
      <div className="grid grid-cols-[max-content_minmax(0,1fr)] gap-x-3 gap-y-1 px-4 py-3">
        <TextField label="Name" type="text" layout="side" value={name} onChange={setName}
          maxLength={TAB_TITLE_MAX_LENGTH} autoComplete="off" autoFocus />
      </div>
      <div className="flex justify-end gap-2 border-t border-line px-4 py-3">
        <Button type={ButtonType.secondary} onClick={onClose}>
          Cancel
        </Button>
        {/* No onClick: it is the form's submit button, so Enter in the name field renames too. */}
        <Button type={ButtonType.primary} disabled={!canRename}>
          Rename
        </Button>
      </div>
    </form>
  );
}

// Renames the tab only. A saved query keeps its name.
export default function RenameTabDialog({ title, onRename, onClose }: Props) {
  return (
    <ModalWindow name="renameTab" title="Rename tab" onClose={onClose}>
      <RenameTabBody title={title} onRename={onRename} onClose={onClose} />
    </ModalWindow>
  );
}
