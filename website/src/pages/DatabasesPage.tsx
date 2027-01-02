import DatabaseLogo from '../components/DatabaseLogo';
import ScrollTable from '../components/ScrollTable';
import TextWithCode from '../components/TextWithCode';
import TryTheDemo from '../components/TryTheDemo';
import { container, focusOutline, sectionHeading } from '../components/startPageStyles';
import { COLUMN_NAMES, COMPARISON, DATABASES, NOT_YET, YES, databasePath, type DatabaseId } from '../databases';

const LOGOS: Record<DatabaseId, React.ComponentProps<typeof DatabaseLogo>['name']> = {
  postgresql: 'PostgreSQL',
  'sql-server': 'MS SQL Server',
  mysql: 'MySQL',
  oracle: 'Oracle',
  sqlite: 'SQLite',
  mongodb: 'MongoDB',
};

const headCell = 'border-b border-line bg-surface px-3.5 py-3 align-bottom font-semibold';
const cell = 'border-b border-line-subtle px-3.5 py-[11px] align-top group-last:border-b-0';

// "Yes" in the text's colour, what is still to come stands out, and everything else is quieter.
function cellColor(value: string) {
  if (value === NOT_YET) return 'bg-accent/10 font-semibold text-accent-strong';
  return value === YES ? '' : 'text-fg-muted';
}

export default function DatabasesPage() {
  return (
    <>
      <div className={`${container} pt-[clamp(24px,3.4vw,44px)] pb-[clamp(44px,5vw,76px)]`}>
        <h1 className="mb-4 text-balance text-[clamp(36px,4.9vw,62px)] font-bold leading-[1.05] tracking-[-0.025em]">
          Seven databases, one way of working
        </h1>
        <p className="max-w-[760px] text-[19px] leading-normal text-fg-muted">
          What MDB Navigator can do with each database today, and what is still missing.
        </p>

        <div className="mt-10 grid grid-cols-[repeat(auto-fit,minmax(min(100%,320px),1fr))] gap-x-10 gap-y-8">
          {DATABASES.map(({ id, name, card }) => (
            <div key={id} className="border-t border-line pt-6">
              <h2 className="mb-3 text-xl font-bold">
                {/* Not inline: on a line of text, each kind of logo would make the line a few pixels higher or lower. */}
                <a href={databasePath(id)} className={`flex min-h-8 w-fit items-center gap-3 text-accent-strong ${focusOutline}`}>
                  <DatabaseLogo name={LOGOS[id]} />
                  <span className="underline underline-offset-4">{name}</span>
                </a>
              </h2>
              <p className="mb-1.5 text-base font-semibold"><TextWithCode text={card.versions} /></p>
              <p className="text-base text-fg-muted"><TextWithCode text={card.text} /></p>
            </div>
          ))}
        </div>

        <h2 className={`${sectionHeading} mt-[clamp(40px,5vw,64px)] mb-4`}>Side by side</h2>
        <ScrollTable label="Features of each database" minWidth="min-w-[1040px]">
          <thead>
            <tr>
              <th scope="col" className={`${headCell} w-[28%]`}>Feature</th>
              {COLUMN_NAMES.map(name => <th key={name} scope="col" className={`${headCell} w-[12%]`}>{name}</th>)}
            </tr>
          </thead>
          <tbody>
            {COMPARISON.map(({ feature, cells }) => (
              <tr key={feature} className="group">
                <th scope="row" className={`${cell} font-semibold`}><TextWithCode text={feature} /></th>
                {cells.map((value, index) => (
                  <td key={COLUMN_NAMES[index]} className={`${cell} ${cellColor(value)}`}><TextWithCode text={value} /></td>
                ))}
              </tr>
            ))}
          </tbody>
        </ScrollTable>
        <p className="mt-4 max-w-[820px] text-[15px] text-fg-muted">
          <strong className="font-semibold text-fg">If allowed:</strong> SQLite files can be changed once the
          administrator of your copy switches it on. <strong className="font-semibold text-fg">Not yet:</strong> on the
          list, without a date. Each database's own page has the details.
        </p>
      </div>
      <TryTheDemo />
    </>
  );
}
