import { createContext } from 'react';

// Whether the workspace is on screen. It stays mounted but hidden while another page shows (sign-in after an expired
// session, the account page), and a dialog renders into document.body, outside the hidden part: ModalWindow reads this
// so that a dialog opened in the workspace never shows over those pages. It comes back with the workspace.
// True by default: a dialog outside the workspace (and in tests) is always shown.
export const WorkspaceVisibleContext = createContext(true);
