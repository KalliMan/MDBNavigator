import { describe, expect, it } from 'vitest';
import { COLUMN_NAMES, COMPARISON, DATABASES } from './databases';

// Every text of one database, whatever its place.
const textsOf = (database: (typeof DATABASES)[number]) => [
  database.name, database.card.versions, database.card.text, database.title, database.description, database.heading, database.lead,
  ...database.facts.flatMap(fact => [fact.name, fact.text]),
  ...database.works.flatMap(group => [group.title, ...group.features.flatMap(feature => [feature.name, feature.text])]),
  ...database.later, ...database.know, database.move.title, database.move.text,
];

describe('DATABASES', () => {
  it('has six databases, each id once', () => {
    expect(DATABASES).toHaveLength(6);
    expect(new Set(DATABASES.map(database => database.id)).size).toBe(6);
  });

  it('has titles and descriptions that search engines show whole', () => {
    for (const { title, description } of DATABASES) {
      expect(title.length, title).toBeLessThanOrEqual(60);
      expect(description.length, description).toBeLessThanOrEqual(160);
    }
  });

  // A backtick without its partner would show the rest of the text as code.
  it('closes every backtick', () => {
    const texts = [...DATABASES.flatMap(textsOf), ...COMPARISON.flatMap(row => [row.feature, ...row.cells])];
    for (const text of texts) {
      expect((text.split('`').length - 1) % 2, text).toBe(0);
    }
  });

  it('fills every part of a page', () => {
    for (const { name, works, later, know, facts } of DATABASES) {
      expect(works, name).toHaveLength(3);
      for (const group of works) {
        expect(group.features.length, name).toBeGreaterThan(0);
      }
      expect(later.length, name).toBeGreaterThan(0);
      expect(know.length, name).toBeGreaterThan(0);
      expect(facts.length, name).toBeGreaterThan(0);
    }
  });
});

describe('COMPARISON', () => {
  it('has a column for each database', () => {
    expect(COLUMN_NAMES).toHaveLength(DATABASES.length);
    for (const { feature, cells } of COMPARISON) {
      expect(cells, feature).toHaveLength(DATABASES.length);
    }
  });

  it('says "No" about the live demo exactly where the page has no demo button', () => {
    const demo = COMPARISON.find(row => row.feature === 'In the live demo');
    expect(demo?.cells.map(cell => cell !== 'No')).toEqual(DATABASES.map(database => database.inDemo));
  });
});
