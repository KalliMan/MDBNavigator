import { useState } from 'react';
import { LuHistory } from 'react-icons/lu';
import TopBarButton from '../../ui/common/TopBarButton';
import QueryHistoryDialog from './QueryHistoryDialog';

// The top bar's History button; it renders the dialog while it is open.
export default function QueryHistoryButton() {
  const [open, setOpen] = useState(false);

  return (
    <>
      <TopBarButton icon={<LuHistory size={15} aria-hidden="true" />} label="History" title="Query history" onClick={() => setOpen(true)} />
      {open && <QueryHistoryDialog onClose={() => setOpen(false)} />}
    </>
  );
}
