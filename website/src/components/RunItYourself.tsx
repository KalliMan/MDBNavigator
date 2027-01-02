import { useEffect, useRef, useState } from 'react';
import { container, focusOutline, focusOutlineOnPanel, sectionHeading } from './startPageStyles';

// The same lines as in the README, "Run it with Docker": change both together. They build the app, because no image of it
// is published yet.
const RUN_COMMANDS = `git clone https://github.com/KalliMan/MDBNavigator.git
cd MDBNavigator
docker compose up --build`;

const QUESTIONS = [
  {
    question: 'What does the AI assistant see?',
    answer: "Your question or query, and the names of your tables and columns. For a failed query it also gets the error, and for a plan its text. It doesn't get the rows of your tables. In your own copy the assistant is off until you add an AI service.",
  },
  { question: 'Is it free?', answer: "Yes. The code is open source under the Apache 2.0 licence, for your own computer or a server. One part that it uses isn't open source: Oracle's driver. It is free too, and you can build the app without it." },
  { question: 'Can I use my own database in the demo?', answer: "No. A public server shouldn't ask for your database password. Run your own copy for that." },
  { question: 'Which versions does it work with?', answer: 'PostgreSQL, MS SQL Server 2019 or later, MySQL 8.4 or later, MariaDB 11.4 or later, Oracle Database 19c or later (tested on 21 and 23, not on 19c), MongoDB 8.0, FerretDB 2.7, and SQLite files.' },
];

const BUTTON_TEXT = { ready: 'Copy the commands', copied: 'Copied', failed: 'Select and copy the lines' };

// A guest reaches only the samples, and a public server must not take anyone's database password. Their own databases
// they connect from their own copy.
export default function RunItYourself() {
  const [copyState, setCopyState] = useState<'ready' | 'copied' | 'failed'>('ready');
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);

  useEffect(() => () => clearTimeout(timer.current), []);

  function show(state: 'copied' | 'failed', milliseconds: number) {
    setCopyState(state);
    clearTimeout(timer.current);
    timer.current = setTimeout(() => setCopyState('ready'), milliseconds);
  }

  async function copyCommands() {
    try {
      // Throws without HTTPS or localhost too: navigator.clipboard is missing there.
      await navigator.clipboard.writeText(RUN_COMMANDS);
      show('copied', 2000);
    } catch {
      // The button says what to do instead, long enough to be read.
      show('failed', 4000);
    }
  }

  return (
    <section id="run" className={`${container} flex scroll-mt-4 flex-wrap items-start gap-x-[72px] gap-y-9 py-[clamp(48px,6vw,88px)]`}>
      <div className="min-w-0 flex-[1_1_400px]">
        <h2 className={`${sectionHeading} mb-3.5`}>Run it on your own computer</h2>
        <p className="mb-5 text-fg-muted">
          The demo connects only to its samples. For your own databases, start your own copy, and your passwords stay
          with you. You need Docker and Git.
        </p>
        <div className="rounded-md border border-line bg-[#1e1f22] px-5 py-[18px] text-[#dfe1e5]">
          {/* The lines wrap, so there is no region to scroll. */}
          <pre className="select-text whitespace-pre-wrap break-words font-mono text-[15px] leading-[1.8]">{RUN_COMMANDS}</pre>
          <button
            type="button"
            onClick={() => void copyCommands()}
            className={`mt-3.5 min-h-11 cursor-pointer rounded border border-[#6f737a] px-4 text-[15px] font-semibold text-white ${focusOutlineOnPanel}`}
          >
            <span aria-live="polite">{BUTTON_TEXT[copyState]}</span>
          </button>
        </div>
        <p className="mt-3.5 text-[15px] text-fg-muted">
          The first start takes a few minutes. Then open http://localhost:8080; the README has the sign-in and how to
          reach a database on the same computer.{' '}
          <a
            href="https://github.com/KalliMan/MDBNavigator#run-it-with-docker"
            target="_blank"
            rel="noopener noreferrer"
            className={`font-medium text-accent-strong underline ${focusOutline}`}
          >
            More in the README
          </a>
        </p>
      </div>
      <div className="min-w-0 flex-[1_1_400px]">
        <h2 className={`${sectionHeading} mb-3.5`}>Questions</h2>
        {QUESTIONS.map(({ question, answer }, index) => (
          <details key={question} open={index === 0} className="border-t border-line py-3 last:border-b">
            <summary className={`min-h-7 cursor-pointer font-semibold ${focusOutline}`}>{question}</summary>
            <p className="mt-2 mb-1 text-base text-fg-muted">{answer}</p>
          </details>
        ))}
      </div>
    </section>
  );
}
