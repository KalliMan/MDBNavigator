# Shared piece: top-bar tools and "open this text in a new tab"

Used by two plans built at the same time on separate branches: [1.8-query-history.md](1.8-query-history.md) and [1.10-saved-queries.md](1.10-saved-queries.md). Both branches add **exactly this code**, character for character, so that the second merge finds the same files and the same edits. Do not rename, reorder, reformat or "improve" anything here. If something here does not compile or lint, make the smallest fix and report it in your final summary so the other branch can be given the same fix.

## Why

History and saved queries are both opened from the top bar, and both open a text in a new query tab. `TopBar` is also used by the account page, which has no workspace around it, so the buttons are passed in by `App.tsx` and not built into `TopBar`.

## New files

### `mdb-navigator-ui/src/ui/common/TopBarButton.tsx`

```tsx
interface Props {
  icon: React.ReactNode;
  label: string;
  // The tooltip; the label when left out.
  title?: string;
  onClick: () => void;
}

// A quiet button in the top bar, for a workspace tool (history, saved queries).
export default function TopBarButton({ icon, label, title, onClick }: Props) {
  return (
    <button
      type="button"
      title={title ?? label}
      onClick={onClick}
      className="flex h-7 items-center gap-1.5 rounded-[3px] px-2 text-fg-muted hover:bg-hover hover:text-fg cursor-pointer"
    >
      {icon}
      <span>{label}</span>
    </button>
  );
}
```

### `mdb-navigator-ui/src/common/sharedHooks/useOpenQueryText.ts`

```ts
import useCommandQueryContext from '../../contexts/commandQuery/useCommandQueryContext';
import useDatabaseSchemaContext from '../../contexts/databaseSchema/useDatabaseSchema';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import { newQueryTarget } from '../../features/databaseCommand/queryTargets';

// Opens a text kept elsewhere (the history, a saved query) in a new query tab. Always a new tab: it never
// replaces what is in an editor.
export default function useOpenQueryText() {
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { databaseSchemas } = useDatabaseSchemaContext();
  const { lastTreeDatabase, openQueryTab } = useCommandQueryContext();

  // Where "New query" would open: the database last used in the tree, else the first connection's.
  const target = newQueryTarget(lastTreeDatabase, databaseServerConnections, databaseSchemas);

  // preferred: where the text ran before; the caller passes it only while that server is still connected.
  // name: the tab's title; empty gives a numbered "Query N".
  function openQueryText(text: string, name: string, preferred?: { connectionId: string; databaseName: string }): boolean {
    const where = preferred ?? target;
    if (!where) {
      return false;
    }
    openQueryTab(where.connectionId, where.databaseName, name, text);
    return true;
  }

  return { canOpen: target !== null, openQueryText };
}
```

## Changed files

### `mdb-navigator-ui/src/contexts/commandQuery/useCommandQueryContext.tsx`

In the object the hook returns, add one line directly after `queryForDatabase,`:

```ts
    openQueryTab,
```

Nothing else in this file changes.

### `mdb-navigator-ui/src/layout/TopBar.tsx`

Change the signature, and put the tools directly after the spacer:

```tsx
interface Props {
  // The workspace's own buttons (history, saved queries). The account page has none.
  tools?: React.ReactNode;
}

export default function TopBar({ tools }: Props) {
```

```tsx
      <div className="flex-1" />
      {tools}
```

### `mdb-navigator-ui/src/App.tsx`

`<TopBar />` becomes `<TopBar tools={...} />` with your feature's button. This one line will differ between the two branches (each passes its own button); that conflict is expected and is resolved at merge time by passing both, history first:

```tsx
<TopBar tools={<><QueryHistoryButton /><SavedQueriesButton /></>} />
```

On your branch pass only your own button, without a fragment.

## Checks

- `npm run check` with zero warnings.
- The account page (`/account`) still shows the top bar without tools.
- The top bar is above dialogs (`z-[60]` against `z-50`): a dialog opened from a tool button must not hide the top bar, and must still be closable.
