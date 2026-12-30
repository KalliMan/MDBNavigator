import { useEffect } from "react";
import { Link } from "react-router";
import AuthLayout from "../auth/AuthLayout";
import { forgetGuestHistory } from "../queryHistory/guestHistory";
import { forgetGuestWorkspace } from "../workspace/guestWorkspace";

// Where a guest lands when the session is over: time up, Log out, or the server ended it.
export default function DemoEndedPage() {
  // The page says everything is deleted: that includes the history and the workspace this browser tab kept.
  useEffect(() => {
    forgetGuestHistory();
    forgetGuestWorkspace();
  }, []);

  return (
    <AuthLayout title="Your demo session has ended">
      <p className="text-sm text-fg">
        Thank you for trying MDB Navigator. Everything from the session (queries, results, saved connections) has been
        deleted.
      </p>
      <p className="text-sm text-fg-muted">
        A session also ends early after too many refused actions; demo access is then paused for a while.
      </p>
      <p className="text-sm text-fg">
        MDB Navigator is open source:{' '}
        <a href="https://github.com/KalliMan/MDBNavigator" className="font-medium text-accent-strong hover:underline">see it on GitHub</a>.
      </p>
      <Link to="/demo/sign-in" className="text-center text-sm font-medium text-accent-strong hover:underline">Start another session</Link>
    </AuthLayout>
  );
}
