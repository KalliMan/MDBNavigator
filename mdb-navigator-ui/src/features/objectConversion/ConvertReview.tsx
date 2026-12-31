import type { IconType } from 'react-icons';
import { LuCircleAlert, LuInfo, LuTriangleAlert } from 'react-icons/lu';
import type { QueryTarget } from '../../models/databaseCommand/query/queryTarget';
import type { ConversionCheck, ConversionCheckKind } from '../../models/objectConversion/objectConversion';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import HighlightedCode from '../databaseCommand/editor/HighlightedCode';
import TablePlace from '../tableCopy/TablePlace';
import { KIND_WORDS } from './convertForm';
import { newKind, type ReviewedConversion } from './convertState';

// Each kind has its own word and shape, not only its color.
const CHECKS: Record<ConversionCheckKind, { icon: IconType; className: string }> = {
  Missing: { icon: LuTriangleAlert, className: 'text-warning' },
  Changed: { icon: LuInfo, className: 'text-fg-muted' },
  Check: { icon: LuCircleAlert, className: 'text-fg-muted' },
};

// What the user should check, in the review and again in the report once it is created.
export function ConversionChecks({ checks }: { checks: ConversionCheck[] }) {
  return (
    <ul className="flex flex-col gap-1 text-sm">
      {checks.map((check, i) => {
        const { icon: Icon, className } = CHECKS[check.kind];
        return (
          // Two checks can have the same text; the list never changes.
          <li key={i} className="flex items-start gap-1.5">
            <Icon size={14} aria-hidden="true" className={`mt-[3px] flex-none ${className}`} />
            <span className="min-w-0 [overflow-wrap:anywhere]">
              <span className={`font-semibold ${className}`}>{check.kind}:</span> {check.text}
            </span>
          </li>
        );
      })}
    </ul>
  );
}

interface Props {
  reviewed: ReviewedConversion;
  source: QueryTarget;
  sourceName: string;
  target: QueryTarget;
  targetName: string;
  // The target's Monaco language: the script has the editor's colours.
  language: string;
  // Create was clicked: nothing can be clicked.
  creating: boolean;
  onOpenAsScript: () => void;
  onBack: () => void;
  onCreate: () => void;
}

// The step between the form and the target database: what to check, and the new statement. Nothing has run yet.
export default function ConvertReview({
  reviewed, source, sourceName, target, targetName, language, creating, onOpenAsScript, onBack, onCreate,
}: Props) {
  const { request, conversion } = reviewed;
  const { checks, script, statement, whyNotCreate, provider, schemaTruncated } = conversion;
  const canCreate = statement !== null;

  return (
    // As high as the window allows, as Copy Table's review: the title and the buttons stay on screen.
    <div className="flex max-h-[calc(100dvh-6.5rem-3px)] w-[min(860px,calc(100vw-4rem))] flex-col">
      <div className="flex min-h-0 flex-col gap-3 overflow-y-auto px-4 py-3">
        {/* Takes the focus when the review appears, so a screen reader starts here and a second Enter doesn't create unread. */}
        <h2 data-review-heading tabIndex={-1} className="font-semibold outline-none">
          Review the new {KIND_WORDS[newKind(request.kind, checks)]}
        </h2>
        <div className="flex flex-col gap-1">
          <TablePlace label="From" place={source} table={sourceName} />
          <TablePlace label="To" place={target} table={targetName} />
        </div>
        {checks.length > 0 && <ConversionChecks checks={checks} />}
        <pre
          // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable script: focusable so the keyboard can scroll it
          tabIndex={0}
          role="region"
          aria-label="New script"
          className="max-h-[45vh] min-h-24 flex-none select-text overflow-auto whitespace-pre rounded-[3px] border border-line bg-canvas px-3 py-2 font-mono text-[13px] leading-5 outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
        >
          {script !== null && <HighlightedCode text={script} language={language} />}
        </pre>
        <p className="text-xs text-fg-muted">
          Written by {provider}. It was not run or tested.
          {schemaTruncated && ' Only part of the tables was sent.'}
        </p>
      </div>
      {request.replace && canCreate && (
        <p className="px-4 pb-2 text-sm [overflow-wrap:anywhere]">This replaces {targetName}.</p>
      )}
      <div data-actions className="flex flex-none flex-wrap items-center justify-end gap-2 border-t border-line px-4 py-3">
        {!canCreate && whyNotCreate !== null && (
          <div className="min-w-0 flex-1 basis-64 text-xs"><Notice tone="info">{whyNotCreate}</Notice></div>
        )}
        <Button type={ButtonType.secondary} disabled={creating} onClick={onOpenAsScript}>Open as script</Button>
        <Button type={ButtonType.secondary} disabled={creating} onClick={onBack}>Back</Button>
        {canCreate && (
          <Button type={ButtonType.primary} disabled={creating} onClick={onCreate}>
            {creating ? 'Creating…' : request.replace ? 'Replace' : 'Create'}
          </Button>
        )}
      </div>
    </div>
  );
}
