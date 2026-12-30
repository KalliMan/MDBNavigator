import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import { ConversionChecks } from './ConvertReview';
import { createReport, type ConvertOutcome } from './convertState';

interface Props {
  outcome: ConvertOutcome;
  // The new object's name as it is shown, with its schema where there is one.
  targetName: string;
  // Opens a text in a query tab on the target.
  onOpenScript: (script: string) => void;
  onBack: () => void;
  onClose: () => void;
}

// How it ended: no script, or what Create did.
export default function ConvertResult({ outcome, targetName, onOpenScript, onBack, onClose }: Props) {
  const create = outcome.type === 'create' ? outcome : null;
  const report = create ? createReport(create.result, targetName, create.reviewed.request.replace) : null;
  const status = create?.result.status;
  const oldDefinition = create?.result.oldDefinition ?? null;
  // Back to the form without a script, and to the review after a failed creation.
  const canGoBack = !create || status === 'Failed';

  return (
    <div className="flex max-h-[calc(100dvh-6.5rem-3px)] w-[min(560px,calc(100vw-4rem))] flex-col">
      <div className="flex min-h-0 flex-col gap-2 overflow-y-auto px-4 py-3">
        {outcome.type === 'notConverted' ? (
          <>
            <Notice tone="error"><span className="[overflow-wrap:anywhere]">Not converted: {outcome.reason}</span></Notice>
            {outcome.checks.length > 0 && <ConversionChecks checks={outcome.checks} />}
          </>
        ) : report && (
          <>
            {/* A database's DETAIL and HINT come on lines of their own. */}
            <Notice tone={report.tone}><span className="whitespace-pre-wrap [overflow-wrap:anywhere]">{report.text}</span></Notice>
            {status === 'Created' && <p className="text-sm">The database may check the body only when it runs, so try it before you rely on it.</p>}
            {outcome.result.note !== null && (
              <Notice tone="info"><span className="[overflow-wrap:anywhere]">{outcome.result.note}</span></Notice>
            )}
            {status === 'Created' && outcome.reviewed.conversion.checks.length > 0 && (
              <ConversionChecks checks={outcome.reviewed.conversion.checks} />
            )}
          </>
        )}
      </div>
      <div data-actions className="flex flex-none flex-wrap justify-end gap-2 border-t border-line px-4 py-3">
        {canGoBack && <Button type={ButtonType.secondary} onClick={onBack}>Back</Button>}
        {create && status === 'Failed' && (
          <Button type={ButtonType.secondary} onClick={() => onOpenScript(create.reviewed.conversion.script)}>Open as script</Button>
        )}
        {oldDefinition !== null && (
          <Button type={ButtonType.secondary} onClick={() => onOpenScript(oldDefinition)}>Open the old definition</Button>
        )}
        <Button type={canGoBack ? ButtonType.secondary : ButtonType.primary} onClick={onClose}>Close</Button>
      </div>
    </div>
  );
}
