import { container, sectionHeading, textLink } from '../components/startPageStyles';

// GitHub Pages shows this page for every address it has no file for.
export default function NotFoundPage() {
  return (
    <div className={`${container} py-[clamp(48px,8vw,120px)]`}>
      <h1 className={`${sectionHeading} mb-4`}>This page doesn't exist</h1>
      <a href="/" className={`${textLink} text-accent-strong underline`}>Go to the front page</a>
    </div>
  );
}
