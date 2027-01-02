import { LuCheck, LuCircleDashed } from 'react-icons/lu';
import TextWithCode from '../components/TextWithCode';
import TryTheDemo from '../components/TryTheDemo';
import { container, focusOutline, primaryLink, secondaryLink, sectionHeading, textLink } from '../components/startPageStyles';
import type { DatabaseInfo } from '../databases';
import { GITHUB_URL, TRY_DEMO_URL } from '../site';

const inlineLink = `font-semibold text-accent-strong underline ${focusOutline}`;
// The two columns "Still to come" and "Good to know": the same space above, so their headings stand in a line.
const columnSpace = 'py-[clamp(20px,2.5vw,30px)]';

// The page of one database. All its text is data in databases.ts.
export default function DatabasePage({ database }: { database: DatabaseInfo }) {
  const { heading, lead, facts, works, later, know, move, inDemo, picture } = database;
  return (
    <>
      <div className={`${container} pt-[clamp(12px,2vw,24px)] pb-[clamp(44px,5vw,76px)]`}>
        <a href="/databases/" className={`${textLink} text-[15px] text-accent-strong underline`}>All databases</a>
        <h1 className="mt-2 mb-4 text-balance text-[clamp(36px,4.9vw,62px)] font-bold leading-[1.05] tracking-[-0.025em]">
          <TextWithCode text={heading} />
        </h1>
        <p className="max-w-[760px] text-[19px] leading-normal text-fg-muted"><TextWithCode text={lead} /></p>
        <div className="mt-5 flex flex-wrap gap-3">
          <a href="/#run" className={primaryLink}>Run it yourself</a>
          {inDemo
            ? <a href={TRY_DEMO_URL} className={secondaryLink}>Try the demo</a>
            : <a href="/copy-tables/" className={secondaryLink}>Move tables to or from it</a>}
        </div>

        <dl className="mt-8 grid grid-cols-[repeat(auto-fit,minmax(min(100%,300px),1fr))] gap-x-10 gap-y-4 border-y border-line py-5">
          {facts.map(({ name, text }) => (
            <div key={name}>
              <dt className="text-[15px] text-fg-muted"><TextWithCode text={name} /></dt>
              <dd className="font-semibold"><TextWithCode text={text} /></dd>
            </div>
          ))}
        </dl>

        {picture && <img src={picture.src} width={picture.width} height={picture.height} alt={picture.alt} loading="lazy" className="mt-8 block h-auto w-full rounded-md border border-line" />}

        <h2 className={`${sectionHeading} mt-14 mb-5`}>What works today</h2>
        <div className="grid grid-cols-[repeat(auto-fit,minmax(min(100%,300px),1fr))] gap-x-10 gap-y-8">
          {works.map(group => (
            <div key={group.title}>
              <h3 className="mb-3 text-xl font-bold"><TextWithCode text={group.title} /></h3>
              <ul className="flex flex-col gap-3 text-base">
                {group.features.map(({ name, text }) => (
                  <li key={name} className="flex gap-3">
                    <LuCheck aria-hidden="true" size={18} className="mt-[3px] flex-none text-accent-strong" />
                    <span className="min-w-0">
                      <strong className="font-semibold"><TextWithCode text={name} />.</strong> <TextWithCode text={text} />
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>

        <div className="mt-14 grid grid-cols-[repeat(auto-fit,minmax(min(100%,420px),1fr))] items-start gap-x-14 gap-y-6">
          <div className={`rounded-md bg-accent/10 px-[clamp(20px,2.5vw,30px)] ${columnSpace}`}>
            <h2 className={`${sectionHeading} mb-1`}>Still to come</h2>
            <p className="mb-4 text-fg-muted">In no fixed order, and without dates.</p>
            <ul className="flex flex-col gap-3">
              {later.map(text => (
                <li key={text} className="flex gap-3">
                  <LuCircleDashed aria-hidden="true" size={16} className="mt-[5px] flex-none text-fg-muted" />
                  <span className="min-w-0"><TextWithCode text={text} /></span>
                </li>
              ))}
            </ul>
            <a href={`${GITHUB_URL}/blob/master/docs/ROADMAP.md`} target="_blank" rel="noopener noreferrer" className={`${textLink} mt-2 font-semibold text-accent-strong underline`}>
              The whole roadmap on GitHub
            </a>
          </div>
          <div className={columnSpace}>
            <h2 className={`${sectionHeading} mb-4`}>Good to know</h2>
            <ul className="flex list-disc flex-col gap-3 pl-[22px]">
              {know.map(text => <li key={text}><TextWithCode text={text} /></li>)}
            </ul>
          </div>
        </div>

        <h2 className={`${sectionHeading} mt-14 mb-3.5`}><TextWithCode text={move.title} /></h2>
        <p className="max-w-[760px]">
          <TextWithCode text={move.text} /> <a href="/copy-tables/" className={inlineLink}>See how it works</a>
        </p>
      </div>
      <TryTheDemo />
    </>
  );
}
