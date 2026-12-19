import { describe, expect, it } from 'vitest'
import { fullTypeName, shortTypeName } from './columnTypeText'

// MySQL and MariaDB send a column's whole type as the server writes it.
describe('the types of MySQL and MariaDB', () => {
  it.each([
    ["enum('PG-13')", "enum('PG-13')"],
    ["enum('A','b''c')", "enum('A','b''c')"],
    ["set('a','B')", "set('a','B')"],
  ])('keeps the case of the values in %s', (dataType, expected) => {
    expect(shortTypeName(dataType)).toBe(expected)
    expect(fullTypeName(dataType)).toBe(expected)
  })

  it('leaves "int unsigned" as it is', () => {
    expect(shortTypeName('int unsigned')).toBe('int unsigned')
    expect(fullTypeName('int unsigned')).toBe('int unsigned')
    expect(shortTypeName('bigint(20) unsigned')).toBe('bigint(20) unsigned')
  })

  it('still lower-cases a type without values', () => {
    expect(shortTypeName('VARCHAR(10)')).toBe('varchar(10)')
  })
})
