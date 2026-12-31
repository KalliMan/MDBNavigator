import { useEffect, useRef, useState } from 'react';
import { LuPause, LuPlay } from 'react-icons/lu';
import { filmedMovies, nextMovie, START_PAGE_MOVIE_SIZE, type MovieKey } from './startPageMovies';
import { focusOutlineOnPanel } from './startPageStyles';

function play(video: HTMLVideoElement | null) {
  if (!video) return;
  video.muted = true;   // browsers start only silent movies by themselves
  // A browser may still refuse: then the poster and the play button stay.
  void video.play().catch(() => {});
}

// The short movies, one after the other in a coloured panel: beside the first section's text, or under it in a narrow window.
export default function StartMovies() {
  const movies = filmedMovies();
  const [key, setKey] = useState<MovieKey>(movies[0].key);
  const [playing, setPlaying] = useState(false);
  const videoRef = useRef<HTMLVideoElement>(null);
  const goOn = useRef(false);   // the movie just chosen starts by itself
  const movie = movies.find(m => m.key === key) ?? movies[0];

  // Starts by itself, unless the visitor asked their system for less motion.
  useEffect(() => {
    const reduced = window.matchMedia('(prefers-reduced-motion: reduce)');
    const follow = () => { if (reduced.matches) videoRef.current?.pause(); else play(videoRef.current); };
    follow();
    reduced.addEventListener('change', follow);
    return () => reduced.removeEventListener('change', follow);
  }, []);

  useEffect(() => { if (goOn.current) play(videoRef.current); }, [key]);

  function show(next: MovieKey, start: boolean) {
    if (next === key) { if (start) play(videoRef.current); return; }   // one movie only: again from the start
    goOn.current = start;
    setKey(next);
  }

  return (
    <section aria-label="MDB Navigator at work" className={`${movie.panel} min-w-0 px-5 py-3.5 text-white min-[1180px]:rounded-lg transition-colors duration-500 motion-reduce:transition-none`}>
      {/* Beside the text the movie is never higher than the window: 204px is the header and the lines above and below it. */}
      <div className="mx-auto max-w-[1200px] min-[1180px]:max-w-[clamp(560px,calc((100svh-204px)*16/9),1440px)]">
        <div className="flex items-center justify-between gap-x-3.5 pb-3.5">
          {movies.length > 1 && (
            <div role="group" aria-label="Choose a movie" className="flex flex-wrap gap-x-2 max-[480px]:gap-x-1">
              {movies.map(m => (
                <button
                  key={m.key}
                  type="button"
                  aria-pressed={m.key === movie.key}
                  // A visitor who paused stays paused.
                  onClick={() => { if (movie.key !== m.key) show(m.key, playing); }}
                  className={`min-h-12 cursor-pointer rounded px-[18px] max-[480px]:px-2.5 font-semibold ${focusOutlineOnPanel} ${m.key === movie.key ? `bg-white ${m.ink}` : 'text-white'}`}
                >
                  {m.tab}
                </button>
              ))}
            </div>
          )}
          {/* Always there: what moves by itself for more than 5 seconds needs a way to stop it (WCAG 2.2.2). */}
          <button
            type="button"
            aria-label={playing ? 'Pause the movie' : 'Play the movie'}
            onClick={() => { if (playing) videoRef.current?.pause(); else play(videoRef.current); }}
            className={`ml-auto flex size-12 flex-none cursor-pointer items-center justify-center rounded ${focusOutlineOnPanel}`}
          >
            {playing ? <LuPause aria-hidden="true" size={20} /> : <LuPlay aria-hidden="true" size={20} />}
          </button>
        </div>

        {/* One element for all the movies. */}
        <video
          ref={videoRef}
          src={movie.src}
          poster={movie.poster}
          muted
          playsInline
          preload="none"
          width={START_PAGE_MOVIE_SIZE.width}
          height={START_PAGE_MOVIE_SIZE.height}
          aria-label={movie.label}
          onPlay={() => setPlaying(true)}
          onPause={() => setPlaying(false)}
          onEnded={() => show(nextMovie(movies, key), true)}
          className="block h-auto w-full rounded-md bg-white shadow-[0_18px_40px_rgba(0,0,0,0.28)]"
        />
        <p className="mt-3 text-base"><strong className="font-semibold">{movie.caption}</strong> {movie.note}</p>
      </div>
    </section>
  );
}
