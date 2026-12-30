import { useCallback, useEffect, useRef, useState } from "react";
import { LuChevronDown, LuMoon, LuSun } from "react-icons/lu";
import { Link, useNavigate } from "react-router";
import useOutsideClick from "../common/sharedHooks/useOutsideClick";
import useAuth from "../contexts/auth/useAuth";
import useTheme from "../contexts/theme/useTheme";
import DemoCountdown from "../features/demo/DemoCountdown";
import { menuItems, moveMenuFocus } from "../ui/contextMenu/menuKeys";

interface Props {
  // The workspace's own buttons (history, saved queries). The account page has none.
  tools?: React.ReactNode;
}

export default function TopBar({ tools }: Props) {
  const { status, user, signOut } = useAuth();
  // Time up: sign out like Log out, which ends the session on the server and leads to /demo/ended.
  const endDemo = useCallback(() => void signOut(), [signOut]);

  // Above dialogs (ModalWindow is z-50): the connect dialog is mandatory while there is no connection, and
  // Log out must stay reachable. data-above-dialogs: it sits above dialogs, so the keyboard may reach it as the mouse
  // can; a dialog's Tab cycle includes it (see ModalWindow).
  return (
    <header data-above-dialogs className="relative z-[60] flex h-9 flex-none items-center gap-2 border-b border-line bg-chrome px-2">
      {/* Back to the workspace from the account page; in the workspace it leads where you already are. */}
      <Link to="/" className="flex items-center gap-2 pl-1 pr-2">
        <img src="/icon.svg" alt="" className="h-5 w-5" />
        <span className="font-semibold">MDB Navigator</span>
      </Link>
      <div className="flex-1" />
      {tools}
      {status === 'local' && (
        <span className="rounded-[3px] border border-line bg-surface px-1.5 py-0.5 text-xs text-fg-muted" title="Running without sign-in (Auth:Mode = None)">
          Local mode
        </span>
      )}
      {/* A new tab: leaving the workspace would lose the guest's work. */}
      {user?.guest && (
        <a href="/contact" target="_blank" rel="noopener" className="rounded-[3px] px-1.5 py-1 text-fg-muted hover:bg-hover hover:text-fg">
          Contact me<span className="sr-only"> (opens in a new tab)</span>
        </a>
      )}
      {user?.guest && <DemoCountdown secondsLeft={user.guest.secondsLeft} onEnd={endDemo} />}
      <ThemeToggle />
      {user && (user.guest
        ? <UserMenu label={user.guest.name} detail="Demo session" signOutText="End the demo" />
        : <UserMenu label={user.email} detail={signInMethodText(user.signInMethod)} signOutText="Log out" showAccount />)}
    </header>
  );
}

function signInMethodText(signInMethod: string | null) {
  if (!signInMethod) {
    return null;
  }
  return signInMethod === 'Password' ? 'Signed in with a password' : `Signed in with ${signInMethod}`;
}

function ThemeToggle() {
  const { theme, toggleTheme } = useTheme();
  const label = theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme';

  return (
    <button
      type="button"
      aria-label={label}
      title={label}
      onClick={toggleTheme}
      className="flex size-7 items-center justify-center rounded-[3px] text-fg-muted hover:bg-hover hover:text-fg cursor-pointer"
    >
      {theme === 'dark' ? <LuSun size={15} aria-hidden="true" /> : <LuMoon size={15} aria-hidden="true" />}
    </button>
  );
}

interface UserMenuProps {
  // The email, or a demo guest's name (a guest's email is made up).
  label: string;
  detail: string | null;
  signOutText: string;
  // A demo guest has no account page.
  showAccount?: boolean;
}

function UserMenu({ label, detail, signOutText, showAccount = false }: UserMenuProps) {
  const { signOut } = useAuth();
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const close = useCallback(() => setOpen(false), []);
  const ref = useOutsideClick(close);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);

  // Opening by keyboard (or mouse) puts the focus on the first item, as the ARIA menu pattern asks.
  useEffect(() => {
    if (open && menuRef.current) {
      menuItems(menuRef.current)[0]?.focus();
    }
  }, [open]);

  // On each item, not on the menu div: jsx-a11y wants a focusable element behind a key handler on role="menu", and the
  // menu itself is never focused (the items are). The keys bubble up from the focused item either way.
  function handleMenuKeyDown(e: React.KeyboardEvent<HTMLButtonElement>) {
    if (menuRef.current && moveMenuFocus(menuRef.current, e.key)) {
      e.preventDefault();
    } else if (e.key === 'Escape') {
      e.preventDefault();
      setOpen(false);
      buttonRef.current?.focus();
    } else if (e.key === 'Tab') {
      // The focus goes back to the button first: the menu is removed, and Tab then carries on from the button
      // instead of from a vanished element.
      setOpen(false);
      buttonRef.current?.focus();
    }
  }

  return (
    <div ref={ref} className="relative">
      <button
        ref={buttonRef}
        type="button"
        aria-haspopup="menu"
        aria-expanded={open}
        onClick={() => setOpen(o => !o)}
        className="flex h-7 items-center gap-2 rounded-[3px] px-1.5 text-fg hover:bg-hover cursor-pointer"
      >
        <span className="flex size-5 items-center justify-center rounded-full bg-accent text-[11px] font-semibold uppercase text-on-accent" aria-hidden="true">
          {label.charAt(0)}
        </span>
        <span className="max-w-56 truncate">{label}</span>
        <LuChevronDown size={14} className="text-fg-muted" aria-hidden="true" />
      </button>

      {open && (
        <div ref={menuRef} role="menu" className="absolute right-0 top-full z-50 mt-1 w-64 rounded border border-line bg-canvas py-1 shadow-lg">
          <div className="border-b border-line-subtle px-3 py-2">
            <p className="truncate font-medium text-fg">{label}</p>
            {detail && <p className="text-xs text-fg-muted">{detail}</p>}
          </div>
          {showAccount && (
            <button
              type="button"
              role="menuitem"
              tabIndex={-1}
              onKeyDown={handleMenuKeyDown}
              onClick={() => { setOpen(false); void navigate('/account'); }}
              className="h-8 w-full px-3 text-left text-fg hover:bg-hover cursor-pointer"
            >
              Account
            </button>
          )}
          <button
            type="button"
            role="menuitem"
            tabIndex={-1}
            onKeyDown={handleMenuKeyDown}
            onClick={() => void signOut()}
            className="h-8 w-full px-3 text-left text-fg hover:bg-hover cursor-pointer"
          >
            {signOutText}
          </button>
        </div>
      )}
    </div>
  );
}
