import StartFeatures from '../components/StartFeatures';
import TryTheDemo from '../components/TryTheDemo';
import { container } from '../components/startPageStyles';

export default function FeaturesPage() {
  return (
    <>
      <div className={`${container} pt-[clamp(24px,3.4vw,44px)]`}>
        <h1 className="mb-4 text-balance text-[clamp(36px,4.9vw,62px)] font-bold leading-[1.05] tracking-[-0.025em]">
          What MDB Navigator does
        </h1>
        <p className="max-w-[760px] text-[19px] leading-normal text-fg-muted">
          An open-source SQL client that runs in your browser, for PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle,
          SQLite and MongoDB.
        </p>
      </div>
      <StartFeatures />
      <TryTheDemo />
    </>
  );
}
