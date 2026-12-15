// GET /api/demo/visits: the public demo's last 30 days, newest first. Days are in UTC.
export interface DemoVisits {
  days: DemoDay[];
}

export interface DemoDay {
  // ISO date, e.g. '2026-12-15'.
  day: string;
  pageOpens: number;
  // An estimate: a browser is counted once a day, and again after a restart of the server.
  visitors: number;
  linksSent: number;
  demoStarts: number;
}
