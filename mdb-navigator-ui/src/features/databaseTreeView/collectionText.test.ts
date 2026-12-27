import { describe, expect, it } from 'vitest'
import { columnsFolderText, columnsFolderTitle, fieldShareText, fieldTitle } from './collectionText'

describe("the texts of a collection's fields", () => {
  it("says that the fields are sampled, and leaves a table's columns alone", () => {
    expect(columnsFolderText('Columns', undefined)).toBe('Columns')
    expect(columnsFolderText('Fields', 100)).toBe('Fields (sampled)')
    expect(columnsFolderText('Fields', 0)).toBe('Fields (no documents)')
  })

  it('says how many documents were read', () => {
    expect(columnsFolderTitle(100)).toBe('Found in 100 documents of the collection. Others can have more.')
    expect(columnsFolderTitle(1)).toBe('Found in 1 document of the collection. Others can have more.')
    expect(columnsFolderTitle(0)).toBeUndefined()
    expect(columnsFolderTitle(undefined)).toBeUndefined()
  })

  it('marks only a field that not all have', () => {
    expect(fieldShareText(40, 100)).toBe('40 of 100')
    expect(fieldShareText(100, 100)).toBe('')
    expect(fieldTitle('title', 'string', 40, 100)).toBe('title: string, in 40 of 100 sampled documents')
    expect(fieldTitle('title', 'string', 1, 1)).toBe('title: string, in 1 of 1 sampled document')
  })
})
