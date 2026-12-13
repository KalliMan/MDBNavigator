import ModalWindow from '../ui/modalWindow/ModalWindow';
import Button from '../ui/common/Button';
import { ButtonType } from '../ui/common/ButtonType.enum';

interface Props {
  text: string;
  // The danger button: what confirming does ("Close tab", "Discard").
  confirmLabel: string;
  onConfirm: () => void;
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose and doesn't need it.
interface BodyProps extends Props {
  onCloseModal?: () => void;
}

function DiscardChangesConfirmBody({ text, confirmLabel, onConfirm, onClose }: BodyProps) {
  return (
    <div className="flex w-[min(480px,calc(100vw-4rem))] flex-col">
      <p className="px-4 py-3 leading-5">{text}</p>
      <div className="flex justify-end gap-2 border-t border-line px-4 py-3">
        <Button type={ButtonType.secondary} onClick={onClose}>
          Keep editing
        </Button>
        <Button type={ButtonType.danger} onClick={onConfirm}>
          {confirmLabel}
        </Button>
      </div>
    </div>
  );
}

// Asked before changes that were not saved are thrown away (closing a tab, reloading, discarding). Confirm throws them
// away; closing the dialog any other way keeps them.
export default function DiscardChangesConfirm({ text, confirmLabel, onConfirm, onClose }: Props) {
  return (
    <ModalWindow name="discardChangesConfirm" title="Discard changes?" onClose={onClose}>
      <DiscardChangesConfirmBody text={text} confirmLabel={confirmLabel} onConfirm={onConfirm} onClose={onClose} />
    </ModalWindow>
  );
}
