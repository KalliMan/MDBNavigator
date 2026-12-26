import { useCallback, useEffect, useState } from "react";
import { Link, useSearchParams } from "react-router";
import useAuth from "../../contexts/auth/useAuth";
import { AccountInfo } from "../../models/auth/auth";
import authApi, { linkProviderUrl } from "../../services/authApi";
import { accountLinkError, AuthErrors, toAuthErrors } from "../auth/authErrors";
import TopBar from "../../layout/TopBar";
import Button from "../../ui/common/Button";
import { ButtonType } from "../../ui/common/ButtonType.enum";
import { buttonClass } from "../../ui/common/controlStyles";
import Notice from "../../ui/common/Notice";
import TextField from "../../ui/common/TextField";
import { hasErrors, PASSWORD_MIN_LENGTH, validateAuthFields } from "../auth/authValidation";
import ProviderLogo from "../auth/ProviderLogo";
import { clearHistory, historyKey } from "../queryHistory/historyStore";
import { forgetWorkspace } from "../workspace/workspaceStore";
import DemoVisitsTable from "../demo/DemoVisitsTable";

// The signed-in user's own account: password, sign-in providers, deletion.
// ?linked= and ?error= come back from linking a provider (a round trip through the provider).
export default function AccountPage() {
  const { settings, user } = useAuth();
  const [searchParams] = useSearchParams();
  const [account, setAccount] = useState<AccountInfo | null>(null);
  const [loadError, setLoadError] = useState<string>();

  const load = useCallback(async () => {
    try {
      setAccount(await authApi.getAccount());
      setLoadError(undefined);
    } catch (error) {
      setLoadError(toAuthErrors(error).form);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  const linked = searchParams.get('linked');
  const linkError = accountLinkError(searchParams.get('error'));
  const providers = settings?.providers ?? [];

  return (
    <div className="flex h-screen flex-col bg-surface text-fg">
      <TopBar />
      <div className="rounded-scrollbar min-h-0 flex-1 overflow-y-auto">
        <main className="mx-auto grid max-w-xl gap-4 px-4 py-6">
          <div className="flex items-center justify-between">
            <h1 className="text-lg font-semibold">Your account</h1>
            <Link to="/" className="font-medium text-accent-strong hover:underline">Back to the workspace</Link>
          </div>

          {linked && <Notice tone="success">{linked} is now linked to your account.</Notice>}
          {linkError && <Notice tone="error">{linkError}</Notice>}
          {loadError && <Notice tone="error">{loadError}</Notice>}

          {account && (
            <>
              <Section title="Email">
                <p className="text-sm text-fg">{account.email}</p>
                {user?.signInMethod && (
                  <p className="text-xs text-fg-muted">
                    This session: {user.signInMethod === 'Password' ? 'signed in with a password' : `signed in with ${user.signInMethod}`}
                  </p>
                )}
              </Section>

              <PasswordSection hasPassword={account.hasPassword} onChanged={load} />

              {(providers.length > 0 || account.linkedProviders.length > 0) && (
                <ProvidersSection account={account} providers={providers} onChanged={load} />
              )}

              {user?.isAdmin && settings?.demo && (
                <Section title="Demo visits">
                  <DemoVisitsTable />
                </Section>
              )}

              <DeleteSection account={account} />
            </>
          )}
        </main>
      </div>
    </div>
  );
}

function Section({ title, tone, children }: React.PropsWithChildren<{ title: string; tone?: 'danger' }>) {
  return (
    <section className={`grid gap-3 rounded-md border bg-canvas p-5 shadow-sm ${tone === 'danger' ? 'border-danger/30' : 'border-line'}`}>
      <h2 className={`text-base font-semibold ${tone === 'danger' ? 'text-danger' : 'text-fg'}`}>{title}</h2>
      {children}
    </section>
  );
}

// Change the password, or set a first one for an account created through a provider.
function PasswordSection({ hasPassword, onChanged }: { hasPassword: boolean; onChanged: () => Promise<void> }) {
  const [currentPassword, setCurrentPassword] = useState('');
  const [password, setPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [errors, setErrors] = useState<AuthErrors>({});
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    const found = validateAuthFields({ newPassword: password, confirmPassword });
    if (hasPassword && currentPassword.length === 0) {
      found.currentPassword = 'Please enter your current password.';
    }
    setErrors(found);
    setDone(false);
    if (hasErrors(found)) {
      return;
    }

    setBusy(true);
    try {
      await authApi.setPassword(hasPassword ? currentPassword : null, password);
      setCurrentPassword('');
      setPassword('');
      setConfirmPassword('');
      setDone(true);
      await onChanged();
    } catch (error) {
      setErrors(toAuthErrors(error));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Section title={hasPassword ? 'Change password' : 'Set a password'}>
      {!hasPassword && (
        <p className="text-sm text-fg-muted">You sign in through a provider. A password lets you sign in without it, too.</p>
      )}
      <form className="grid gap-3" onSubmit={e => void submit(e)} noValidate>
        {/* Identity re-checks other sessions against the account's security stamp every 30 minutes (its default). */}
        {done && <Notice tone="success">Your password is saved. Your other sessions are signed out within 30 minutes.</Notice>}
        {errors.form && <Notice tone="error">{errors.form}</Notice>}
        <div className="grid max-w-xs gap-3">
          {hasPassword && (
            <TextField layout="stacked" label="Current password" type="password" autoComplete="current-password"
              value={currentPassword} error={errors.currentPassword} onChange={setCurrentPassword} />
          )}
          <TextField layout="stacked" label="New password" hint={`At least ${PASSWORD_MIN_LENGTH} characters`} type="password" autoComplete="new-password"
            value={password} error={errors.password} onChange={setPassword} />
          <TextField layout="stacked" label="Repeat new password" type="password" autoComplete="new-password"
            value={confirmPassword} error={errors.confirmPassword} onChange={setConfirmPassword} />
        </div>
        <div>
          <Button type={ButtonType.primary} disabled={busy}>
            {busy ? 'Please wait…' : hasPassword ? 'Change password' : 'Set password'}
          </Button>
        </div>
      </form>
    </Section>
  );
}

// Every configured provider: linked ones can be unlinked, the others linked.
function ProvidersSection({ account, providers, onChanged }: { account: AccountInfo; providers: string[]; onChanged: () => Promise<void> }) {
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState<string | null>(null);
  // A provider can be linked even if the server no longer offers it for sign-in; it can still be unlinked.
  const all = [...new Set([...providers, ...account.linkedProviders])].sort();

  async function unlink(provider: string) {
    setBusy(provider);
    setError(undefined);
    try {
      await authApi.unlinkProvider(provider);
      await onChanged();
    } catch (e) {
      setError(toAuthErrors(e).form);
    } finally {
      setBusy(null);
    }
  }

  return (
    <Section title="Sign-in providers">
      {error && <Notice tone="error">{error}</Notice>}
      <ul className="grid gap-2">
        {all.map(provider => {
          const isLinked = account.linkedProviders.includes(provider);
          return (
            <li key={provider} className="flex items-center justify-between rounded-[3px] border border-line px-3 py-2">
              <span className="flex items-center gap-3 text-sm text-fg">
                <ProviderLogo provider={provider} />
                {provider}
                {isLinked && <span className="rounded bg-success-soft px-2 py-0.5 text-xs text-success">Linked</span>}
              </span>
              {isLinked ? (
                <Button type={ButtonType.secondary} disabled={busy !== null} onClick={() => void unlink(provider)}>Unlink</Button>
              ) : providers.includes(provider) && (
                <a href={linkProviderUrl(provider)} className={buttonClass(ButtonType.secondary)}>Link</a>
              )}
            </li>
          );
        })}
      </ul>
    </Section>
  );
}

// Deleting asks for proof that the owner is at the keyboard: the password, or the email for an account without one.
function DeleteSection({ account }: { account: AccountInfo }) {
  const [open, setOpen] = useState(false);
  const [proof, setProof] = useState('');
  const [errors, setErrors] = useState<AuthErrors>({});
  const [busy, setBusy] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    if (proof.trim().length === 0) {
      setErrors(account.hasPassword ? { currentPassword: 'Please enter your password.' } : { email: 'Please type your email address.' });
      return;
    }

    setBusy(true);
    setErrors({});
    try {
      await authApi.deleteAccount(account.hasPassword ? { password: proof } : { email: proof });
      // The query history is kept in this browser under the account's email; it goes with the account. Other
      // browsers keep theirs until it is cleared there (docs/security.md says so).
      try {
        clearHistory(window.localStorage, historyKey(account.email.toLowerCase()));
      } catch {
        // The browser refuses its storage: then there is no history to clear.
      }
      // The stored workspace (1.13) goes with the account too.
      forgetWorkspace(account.email.toLowerCase());
      // A full reload: nothing of the deleted account stays in memory.
      window.location.assign('/login?deleted=1');
    } catch (error) {
      setErrors(toAuthErrors(error));
      setBusy(false);
    }
  }

  return (
    <Section title="Delete account" tone="danger">
      <p className="text-sm text-fg-muted">
        Your account and its sign-in providers are deleted for good, and your open database connections are closed.
        Your databases themselves are not touched.
      </p>
      {!open ? (
        <div><Button type={ButtonType.secondary} onClick={() => setOpen(true)}>Delete my account…</Button></div>
      ) : (
        <form className="grid gap-3" onSubmit={e => void submit(e)} noValidate>
          {errors.form && <Notice tone="error">{errors.form}</Notice>}
          <div className="max-w-xs">
            {account.hasPassword ? (
              <TextField layout="stacked" label="Your password" type="password" autoComplete="current-password" autoFocus
                value={proof} error={errors.currentPassword} onChange={setProof} />
            ) : (
              <TextField layout="stacked" label={`Type ${account.email} to confirm`} type="email" autoComplete="off" autoFocus
                value={proof} error={errors.email} onChange={setProof} />
            )}
          </div>
          <div className="flex gap-2">
            <Button type={ButtonType.danger} disabled={busy}>{busy ? 'Please wait…' : 'Delete my account'}</Button>
            <Button type={ButtonType.secondary} disabled={busy} onClick={() => { setOpen(false); setProof(''); setErrors({}); }}>Cancel</Button>
          </div>
        </form>
      )}
    </Section>
  );
}
