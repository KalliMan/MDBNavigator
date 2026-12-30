import { LuTriangleAlert } from 'react-icons/lu';

// A message box: an error, a warning, a neutral note or a success.
export default function Notice({ tone, children }: React.PropsWithChildren<{ tone: 'error' | 'warning' | 'info' | 'success' }>) {
  const styles = {
    error: 'border-danger/30 bg-danger-soft text-danger',
    // The text keeps its own color, which reads well on the tint in both themes; the icon says that it is a warning.
    warning: 'flex items-start gap-2 border-warning/30 bg-warning/10 text-fg',
    info: 'border-line bg-surface text-fg',
    success: 'border-success/30 bg-success-soft text-success',
  };
  return (
    <div role={tone === 'error' ? 'alert' : 'status'} className={`rounded-[3px] border px-3 py-2 break-words ${styles[tone]}`}>
      {tone === 'warning' ? (
        <>
          <LuTriangleAlert size={14} aria-hidden="true" className="mt-[3px] flex-none text-warning" />
          <div className="min-w-0">{children}</div>
        </>
      ) : children}
    </div>
  );
}
