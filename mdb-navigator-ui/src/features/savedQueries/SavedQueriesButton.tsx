import { useState } from 'react';
import { LuBookmark } from 'react-icons/lu';
import TopBarButton from '../../ui/common/TopBarButton';
import SavedQueriesDialog from './SavedQueriesDialog';

// The top bar's "Saved queries" button, and the list it opens. The list hides itself while the workspace is hidden,
// like every dialog (ModalWindow, workspaceVisible.ts).
export default function SavedQueriesButton() {
  const [open, setOpen] = useState(false);

  return (
    <>
      <TopBarButton icon={<LuBookmark size={15} aria-hidden="true" />} label="Saved queries" onClick={() => setOpen(true)} />
      {open && <SavedQueriesDialog onClose={() => setOpen(false)} />}
    </>
  );
}
