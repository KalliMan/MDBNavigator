import { describe, expect, it } from 'vitest';
import { moviesFor, nextMovie } from './startPageMovies';

const keys = (hasAssistant: boolean) => moviesFor(hasAssistant).map(movie => movie.key);

describe('moviesFor', () => {
  it('gives the three movies in the order they play', () => {
    expect(keys(true)).toEqual(['ai', 'copy', 'convert']);
  });

  it('leaves out the movies that need an AI service', () => {
    expect(keys(false)).toEqual(['copy']);
  });
});

describe('nextMovie', () => {
  it('goes through the movies and starts again', () => {
    const movies = moviesFor(true);
    expect(nextMovie(movies, 'ai')).toBe('copy');
    expect(nextMovie(movies, 'copy')).toBe('convert');
    expect(nextMovie(movies, 'convert')).toBe('ai');
  });

  it('gives the same movie when there is only one', () => {
    expect(nextMovie(moviesFor(false), 'copy')).toBe('copy');
  });
});
