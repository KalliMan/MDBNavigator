import { useState } from "react";
import { Link, useSearchParams } from "react-router";
import useAuth from "../../contexts/auth/useAuth";
import authApi from "../../services/authApi";
import Notice from "../../ui/common/Notice";
import AuthLayout from "../auth/AuthLayout";
import { SubmitButton } from "../auth/AuthControls";
import { forgetGuestHistory } from "../queryHistory/guestHistory";
import { forgetGuestWorkspace } from "../workspace/guestWorkspace";
import { toDemoErrors } from "./demoErrors";
import { demoServerNames, joinNames } from "./demoSamples";

// /demo/start?token=...: the emailed link opens this page. Nothing happens until Start is pressed: a mail scanner that
// opens the link uses nothing, and the session's minutes start when the visitor is ready.
export default function DemoStartPage() {
  const { settings } = useAuth();
  const [searchParams] = useSearchParams();
  const token = searchParams.get('token') ?? '';
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const minutes = settings?.demo?.sessionMinutes ?? 10;
  const servers = demoServerNames(settings?.demo);
  // Two or three: the demo has no more kinds.
  const samples = servers.length > 1
    ? `${servers.length === 2 ? 'two' : 'three'} sample databases (${joinNames(servers)})`
    : 'a sample database';
  const violationsBeforeBlock = settings?.demo?.violationsBeforeBlock ?? 20;
  const blockHours = settings?.demo?.blockHours ?? 24;

  async function start(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(undefined);
    try {
      await authApi.demoStart(token);
      // An earlier session's history and workspace in this tab (one that ended without its end page being shown) go too.
      forgetGuestHistory();
      forgetGuestWorkspace();
      // A full load: whatever this tab had open (another guest, another account) is gone, and the workspace starts
      // fresh for the guest.
      window.location.assign('/');
    } catch (err) {
      setError(toDemoErrors(err).form);
      setBusy(false);
    }
  }

  return (
    <AuthLayout title="Start the demo">
      {token ? (
        <form className="grid gap-4" onSubmit={e => void start(e)}>
          <p className="text-sm text-fg">
            Your session lasts {minutes} minutes and starts when you press Start. You are connected to {samples},
            where you can run any query that reads data.
          </p>
          <p className="text-sm text-fg-muted">
            Refused actions (writes, permission errors, refused connections, limits reached) are counted: after{' '}
            {violationsBeforeBlock}, the session ends and demo access is paused for {blockHours} hours.
          </p>
          {/* The workspace needs a wide screen (the tree alone takes 350 px), and invite links are often opened on a
              phone. Said here, before Start: until then nothing is used, and the same link opens on a computer. */}
          <div className="lg:hidden">
            <Notice tone="info">
              MDBNavigator needs a computer-sized screen. On a phone or a small window, open this link on a computer
              instead: your session has not started yet, and the link still works there.
            </Notice>
          </div>
          {error && <Notice tone="error">{error}</Notice>}
          <SubmitButton busy={busy}>Start</SubmitButton>
        </form>
      ) : (
        <Notice tone="error">This link is incomplete. Please open the whole link from the email.</Notice>
      )}
      <Link to="/demo/sign-in" className="text-center text-sm font-medium text-accent-strong hover:underline">Ask for a new link</Link>
    </AuthLayout>
  );
}
