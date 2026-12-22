import { describe, expect, it } from 'vitest'
import { objectText } from './objectText'

describe('objectText', () => {
  it('names the schema where the server type has schemas', () => {
    expect(objectText('public', 'film', true)).toBe('public.film')
  })

  it('leaves it out where a database has none inside it', () => {
    expect(objectText('sakila', 'film', false)).toBe('film')
  })
})
