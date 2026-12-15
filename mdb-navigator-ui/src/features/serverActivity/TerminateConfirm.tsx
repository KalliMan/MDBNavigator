import ModalWindow from '../../ui/modalWindow/ModalWindow';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';

interface Props {
  pid: number;
  userName: string | null;
  // Rolling back can take long (SqlDialect.slowRollback).
  slowRollback: boolean;
  onConfirm: () => void;
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose and doesn't need it.
interface BodyProps extends Props {
  onCloseModal?: () => void;
}

function TerminateConfirmBody({ pid, userName, slowRollback, onConfirm, onClose }: BodyProps) {
  return (
    <div className="flex w-[min(480px,calc(100vw-4rem))] flex-col">
      <p className="px-4 py-3 leading-5">
        End session {pid}{userName ? ` of ${userName}` : ''}? Its open transaction is rolled back and its connection is closed.
        {slowRollback && ' The rollback can take as long as the changes took and can\'t be stopped; until it is done, the session keeps its locks.'}
      </p>
      <div className="flex justify-end gap-2 border-t border-line px-4 py-3">
        <Button type={ButtonType.secondary} onClick={onClose}>
          Cancel
        </Button>
        <Button type={ButtonType.danger} onClick={onConfirm}>
          End session
        </Button>
      </div>
    </div>
  );
}

// Asked before a session is ended: it can't be undone. Confirm ends it; closing the dialog any other way does nothing.
export default function TerminateConfirm({ pid, userName, slowRollback, onConfirm, onClose }: Props) {
  return (
    <ModalWindow name="terminateConfirm" title="End this session?" onClose={onClose}>
      <TerminateConfirmBody pid={pid} userName={userName} slowRollback={slowRollback} onConfirm={onConfirm} onClose={onClose} />
    </ModalWindow>
  );
}
