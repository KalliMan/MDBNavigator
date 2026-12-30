import authApi from "../../services/authApi";

let counted = false;

// Tells the server that the start page or the invite form was opened, once per page load (going from one to the other is not
// another visit). Nobody waits for it, and a failure doesn't matter to the visitor.
export function countVisit() {
  if (counted) return;
  counted = true;
  authApi.demoVisit().catch(() => undefined);
}
