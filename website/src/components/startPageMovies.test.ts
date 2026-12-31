import { describe, expect, it } from 'vitest';
import { filmedMovies, nextMovie, START_PAGE_MOVIES } from './startPageMovies';

describe('filmedMovies', () => {
  it('leaves out what is not filmed', () => {
    const movies = START_PAGE_MOVIES.map(movie => ({ ...movie, filmed: movie.key === 'copy' }));
    expect(filmedMovies(movies).map(movie => movie.key)).toEqual(['copy']);
  });
});

describe('nextMovie', () => {
  it('goes through all four and starts again', () => {
    expect(nextMovie(START_PAGE_MOVIES, 'ai')).toBe('slow');
    expect(nextMovie(START_PAGE_MOVIES, 'slow')).toBe('copy');
    expect(nextMovie(START_PAGE_MOVIES, 'copy')).toBe('convert');
    expect(nextMovie(START_PAGE_MOVIES, 'convert')).toBe('ai');
  });

  it('gives the same movie when there is only one', () => {
    expect(nextMovie(START_PAGE_MOVIES.filter(movie => movie.key === 'copy'), 'copy')).toBe('copy');
  });
});
