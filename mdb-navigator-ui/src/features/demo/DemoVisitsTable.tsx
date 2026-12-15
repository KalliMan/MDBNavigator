import { useEffect, useState } from "react";
import { DemoDay } from "../../models/demo/demoVisits";
import authApi from "../../services/authApi";
import Button from "../../ui/common/Button";
import { ButtonType } from "../../ui/common/ButtonType.enum";
import Notice from "../../ui/common/Notice";
import { toAuthErrors } from "../auth/authErrors";

const DAYS_AT_FIRST = 7;

// The day is in UTC, so it is also written in UTC: the browser's own time zone could show the day before.
const dayFormat = new Intl.DateTimeFormat('en-GB', { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' });

// How many people looked at the public demo, per day: for the admin, on the account page.
export default function DemoVisitsTable() {
  const [days, setDays] = useState<DemoDay[] | null>(null);
  const [error, setError] = useState<string>();
  const [showAll, setShowAll] = useState(false);

  useEffect(() => {
    authApi.getDemoVisits()
      .then(visits => setDays(visits.days))
      .catch((err: unknown) => setError(toAuthErrors(err).form));
  }, []);

  if (error) return <Notice tone="error">{error}</Notice>;
  if (!days) return <p className="text-sm text-fg-muted">Loading…</p>;

  return (
    <>
      <table className="w-full text-sm tabular-nums">
        <thead>
          <tr className="border-b border-line text-right text-fg-muted">
            <th scope="col" className="py-1 text-left font-medium">Day (UTC)</th>
            <th scope="col" className="py-1 font-medium">Page opened</th>
            <th scope="col" className="py-1 font-medium">Visitors</th>
            <th scope="col" className="py-1 font-medium">Links sent</th>
            <th scope="col" className="py-1 font-medium">Demos started</th>
          </tr>
        </thead>
        <tbody>
          {(showAll ? days : days.slice(0, DAYS_AT_FIRST)).map(day => (
            <tr key={day.day} className="border-b border-line text-right">
              <th scope="row" className="py-1 text-left font-normal">{dayFormat.format(new Date(day.day))}</th>
              <td>{day.pageOpens}</td>
              <td>{day.visitors}</td>
              <td>{day.linksSent}</td>
              <td>{day.demoStarts}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <p className="text-xs text-fg-muted">
        Visitors is an estimate: no cookies or addresses are stored, and some bots are counted.
      </p>
      {!showAll && days.length > DAYS_AT_FIRST && (
        <div>
          <Button type={ButtonType.secondary} onClick={() => setShowAll(true)}>Show {days.length} days</Button>
        </div>
      )}
    </>
  );
}
