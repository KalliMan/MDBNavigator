import { useState } from 'react';
import { LuBookmark } from 'react-icons/lu';
import { useLocation } from 'react-router';
import TopBarButton from '../../ui/common/TopBarButton';
import SavedQueriesDialog from './SavedQueriesDialog';

// The top bar's "Saved queries" button, and the list it opens.
export default function SavedQueriesButton() {
  const [open, setOpen] = useState(false);
  // The workspace stays mounted but hidden while another page (sign-in, account) shows, and a dialog renders into
  // document.body, outside the hidden part: it must not show over those pages.
  const { pathname } = useLocation();

  return (
    <>
      <TopBarButton icon={<LuBookmark size={15} aria-hidden="true" />} label="Saved queries" onClick={() => setOpen(true)} />
      {open && pathname === '/' && <SavedQueriesDialog onClose={() => setOpen(false)} />}
    </>
  );
}
