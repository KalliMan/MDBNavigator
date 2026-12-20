import { describe, expect, it } from 'vitest'
import { CellValue } from '../../models/databaseCommand/result/cellValue'
import { buildView, SortState } from './rowView'

const asc: SortState = { column: 0, direction: 'asc' }
const desc: SortState = { column: 0, direction: 'desc' }

// The column's values in displayed order.
function sorted(values: CellValue[], sort: SortState): CellValue[] {
  const view = buildView(values.map(v => [v]), ['DateTime'], null, '', sort)
  return Array.from(view ?? [], i => values[i])
}

describe("sorting MySQL's time (from -838:59:59 to 838:59:59, so its text has no fixed width)", () => {
  const shuffled = ['100:00:00', '99:00:00', '-838:59:59', '-00:00:01', '00:00:00', '15:19:01.5', '15:19:01']
  const ascending = ['-838:59:59', '-00:00:01', '00:00:00', '15:19:01', '15:19:01.5', '99:00:00', '100:00:00']

  it('puts negative times first, then by hours, then by the rest', () => {
    expect(sorted(shuffled, asc)).toEqual(ascending)
  })

  it('turns round when descending', () => {
    expect(sorted(shuffled, desc)).toEqual([...ascending].reverse())
  })

  it('puts the more negative of two negative times first, fractions included', () => {
    expect(sorted(['-01:00:00', '-00:30:00.5', '-00:30:00', '-02:00:00'], asc))
      .toEqual(['-02:00:00', '-01:00:00', '-00:30:00.5', '-00:30:00'])
  })
})

describe('sorting the other dates and times', () => {
  it("keeps the order of dates and timestamps by their text", () => {
    expect(sorted(['2026-12-19 10:00:00', '2026-01-02', '0000-00-00', '2026-01-01 23:59:59.5'], asc))
      .toEqual(['0000-00-00', '2026-01-01 23:59:59.5', '2026-01-02', '2026-12-19 10:00:00'])
  })

  it("keeps the order of PostgreSQL's and SQL Server's times", () => {
    expect(sorted(['23:59:59', '00:00:00', '12:30:00.25', '12:30:00'], asc))
      .toEqual(['00:00:00', '12:30:00', '12:30:00.25', '23:59:59'])
    // A time with an offset isn't one of MySQL's: it is compared as text, as before.
    expect(sorted(['12:00:00+02', '09:00:00+02', '10:00:00+01'], asc))
      .toEqual(['09:00:00+02', '10:00:00+01', '12:00:00+02'])
  })
})
