import authApi from "../../services/authApi";

let counted = false;

// Tells the server that the start page was opened, once per page load (coming back to it from the invite form is not
// another visit). Nobody waits for it, and a failure doesn't matter to the visitor.
export function countVisit() {
  if (counted) return;
  counted = true;
  authApi.demoVisit().catch(() => undefined);
}
