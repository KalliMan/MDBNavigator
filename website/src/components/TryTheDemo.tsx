import { GITHUB_URL, TRY_DEMO_URL } from '../site';
import { container, focusOutlineOnPanel, largeLink } from './startPageStyles';

// The closing section of each page: the header has no button for the demo.
export default function TryTheDemo() {
  return (
    <section className="bg-panel-blue text-white">
      <div className={`${container} flex flex-wrap items-center justify-between gap-x-12 gap-y-6 py-[clamp(44px,5vw,76px)]`}>
        <h2 className="min-w-0 flex-[1_1_420px] text-balance text-[clamp(32px,4vw,50px)] font-bold leading-[1.08] tracking-[-0.02em]">
          Try it on a sample database now
        </h2>
        <div className="flex flex-wrap gap-3">
          <a href={TRY_DEMO_URL} className={`${largeLink} bg-white text-[#1e3a8a] ${focusOutlineOnPanel}`}>Try the demo</a>
          <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={`${largeLink} border border-white ${focusOutlineOnPanel}`}>
            View on GitHub
          </a>
        </div>
      </div>
    </section>
  );
}
