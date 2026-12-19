import { describe, expect, it } from 'vitest'
import { newQueryText } from './newQueryText'

describe('newQueryText', () => {
  it('names the schema where the server type has schemas', () => {
    expect(newQueryText('public', true)).toBe('SELECT * FROM public.{TableName}')
  })

  it('leaves a placeholder when no schema is known', () => {
    expect(newQueryText('', true)).toBe('SELECT * FROM {Schema}.{TableName}')
  })

  it('is only the table where a database has no schemas inside it', () => {
    expect(newQueryText('sakila', false)).toBe('SELECT * FROM {TableName}')
    expect(newQueryText('', false)).toBe('SELECT * FROM {TableName}')
  })
})
