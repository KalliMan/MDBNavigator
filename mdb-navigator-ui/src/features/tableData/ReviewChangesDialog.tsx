import { useEffect, useState } from 'react';
import agent from '../../services/apiAgent';
import { getErrorMessage } from '../../utils/errorMessage';
import useOpenQueryText from '../../common/sharedHooks/useOpenQueryText';
import type { TableChange } from '../../models/tableData/tableData';
import ModalWindow from '../../ui/modalWindow/ModalWindow';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';

interface Props {
  connectionId: string;
  databaseName: string;
  schema: string;
  table: string;
  changes: TableChange[];
  // While the changes are being applied the dialog can't be closed: that wouldn't stop them, and applying again could add
  // the same rows twice. The request has a time limit, so this ends.
  applying: boolean;
  // An earlier apply may have saved these changes already: the dialog warns before they are applied again.
  mayBeSaved: boolean;
  // Runs the apply. The view closes this dialog, except when the request was refused before anything ran.
  onApply: () => void;
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose and doesn't need it.
interface BodyProps extends Props {
  onCloseModal?: () => void;
}

function ReviewBody({ connectionId, databaseName, schema, table, changes, applying, mayBeSaved, onApply, onClose }: BodyProps) {
  const [script, setScript] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const { openQueryText } = useOpenQueryText();

  // The statements come from the server, which builds them from the same changes Apply will run.
  useEffect(() => {
    let current = true;
    agent.tableDataApi.script(connectionId, databaseName, schema, table, changes)
      .then(result => { if (current) { setScript(result.script); } })
      .catch((e: unknown) => { if (current) { setError(getErrorMessage(e)); } });
    return () => { current = false; };
  }, [connectionId, databaseName, schema, table, changes]);

  function openAsScript() {
    if (script !== null && openQueryText(script, `Edit ${table}`, { connectionId, databaseName })) {
      onClose();
    }
  }

  return (
    <div className="flex w-[min(900px,calc(100vw-4rem))] flex-col">
      <p className="px-4 pt-3 text-xs text-fg-muted">
        These statements run in one transaction. If one fails, or a row was changed by someone else since it was loaded, the changes are rolled back.
      </p>
      {mayBeSaved && (
        <div className="px-4 pt-3">
          <Notice tone="error">These changes may have been saved already. Applying them again could add the same rows twice.</Notice>
        </div>
      )}
      {error ? (
        <div className="p-4"><Notice tone="error">{error}</Notice></div>
      ) : (
        <pre
          // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable script: focusable so the keyboard can scroll it
          tabIndex={0}
          aria-label="Statements"
          className="m-4 max-h-[55vh] min-h-24 overflow-auto rounded-[3px] border border-line bg-surface px-3 py-2 font-mono text-[13px] leading-5 whitespace-pre outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
        >
          {script ?? 'Loading…'}
        </pre>
      )}
      <div className="flex justify-end gap-2 border-t border-line px-4 py-3">
        <Button type={ButtonType.secondary} disabled={applying} onClick={onClose}>Cancel</Button>
        <Button type={ButtonType.secondary} disabled={script === null || applying} onClick={openAsScript}>Open as script</Button>
        <Button type={ButtonType.primary} disabled={script === null || applying} onClick={onApply}>
          {applying ? 'Applying…' : 'Apply'}
        </Button>
      </div>
    </div>
  );
}

// The statements the changes make, as the server will run them. Apply them, or open them as a script in a query tab.
export default function ReviewChangesDialog(props: Props) {
  function close() {
    if (!props.applying) {
      props.onClose();
    }
  }

  return (
    <ModalWindow name="reviewChanges" title={`Review changes · ${props.table}`} onClose={close}>
      <ReviewBody {...props} />
    </ModalWindow>
  );
}
