import { useId, useState } from 'react';
import type { KeyboardEvent } from 'react';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import { lineBreakOf, withLineBreak } from './lineBreaks';

interface Props {
  columnName: string;
  dataTypeName: string;
  // The cell's current value; null is SQL NULL.
  value: string | null;
  nullable: boolean;
  // See SqlDialect.keepLineBreaks.
  keepLineBreaks: boolean;
  // Only called when the text was changed; leaving it alone closes the dialog without a change.
  onOk: (value: string) => void;
  onSetNull: () => void;
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose and doesn't need it.
interface BodyProps extends Omit<Props, 'columnName' | 'dataTypeName'> {
  columnName: string;
  onCloseModal?: () => void;
}

function CellEditBody({ columnName, value, nullable, keepLineBreaks, onOk, onSetNull, onClose }: BodyProps) {
  const [text, setText] = useState(value ?? '');
  // Whether the user typed anything: a NULL cell opened and closed again stays NULL, not an empty string.
  const [touched, setTouched] = useState(false);
  const fieldId = useId();
  const { lineBreak, mixed } = lineBreakOf(value);

  function ok() {
    if (touched) {
      onOk(keepLineBreaks ? withLineBreak(text, lineBreak) : text);
    } else {
      onClose();
    }
  }

  function handleKeyDown(e: KeyboardEvent<HTMLTextAreaElement>) {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
      e.preventDefault();
      ok();
    }
  }

  return (
    <div className="flex w-[min(720px,calc(100vw-4rem))] flex-col">
      <div className="flex flex-col gap-1 px-4 pt-3">
        <label htmlFor={fieldId} className="sr-only">Value of {columnName}</label>
        <textarea
          id={fieldId}
          aria-describedby={`${fieldId}-note`}
          value={text}
          rows={12}
          spellCheck={false}
          placeholder={value === null && !touched ? 'NULL' : undefined}
          onChange={e => { setText(e.target.value); setTouched(true); }}
          onKeyDown={handleKeyDown}
          className="block max-h-[60vh] min-h-24 w-full resize-y rounded-[3px] border border-line bg-canvas px-2 py-1.5 font-mono text-[13px] leading-5 text-fg outline-none placeholder:italic placeholder:text-fg-muted focus:border-accent focus:ring-2 focus:ring-accent/30"
        />
        <span id={`${fieldId}-note`} className="text-xs text-fg-muted">
          {keepLineBreaks && mixed
            ? 'This value has more than one kind of line break: a change makes them all CR LF.'
            : 'Line breaks are kept.'} Ctrl+Enter is OK.
        </span>
      </div>
      <div className="flex items-center justify-between gap-2 px-4 py-3">
        <Button type={ButtonType.secondary} disabled={!nullable} title={nullable ? undefined : 'This column does not allow NULL.'}
          onClick={onSetNull}>
          Set NULL
        </Button>
        <div className="flex gap-2">
          <Button type={ButtonType.secondary} onClick={onClose}>Cancel</Button>
          <Button type={ButtonType.primary} onClick={ok}>OK</Button>
        </div>
      </div>
    </div>
  );
}

// A long or multi-line value is edited here, in a textarea; a text input would drop its line breaks.
export default function CellEditDialog({ columnName, dataTypeName, value, nullable, keepLineBreaks, onOk, onSetNull, onClose }: Props) {
  return (
    <ModalWindow name="cellEdit" title={`${columnName} (${dataTypeName})`} onClose={onClose}>
      <CellEditBody columnName={columnName} value={value} nullable={nullable} keepLineBreaks={keepLineBreaks}
        onOk={onOk} onSetNull={onSetNull} onClose={onClose} />
    </ModalWindow>
  );
}
