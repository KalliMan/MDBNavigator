import { describe, expect, it, vi } from 'vitest'
import type { CompletionSchema } from '../../../models/schema/completion/completionSchema'
import { COMPLETION_SCHEMA_MAX_AGE_MS, COMPLETION_SCHEMA_RETRY_AFTER_FAILURE_MS, getCompletionSchema, invalidateCompletionSchema } from './completionSchemaCache'

const schemaOf = (databaseName: string): CompletionSchema => ({
  connectionId: 'c', databaseName, searchPath: [], schemas: [], relations: [], functions: [], truncated: false,
})

// Each test uses its own connection id: the cache is module-level state.
describe('completionSchemaCache', () => {
  it('loads once for two calls', async () => {
    const load = vi.fn((_c: string, db: string) => Promise.resolve(schemaOf(db)))

    const [first, second] = await Promise.all([
      getCompletionSchema('once', 'db', load), getCompletionSchema('once', 'db', load)])
    await getCompletionSchema('once', 'db', load)

    expect(load).toHaveBeenCalledTimes(1)
    expect(first).toBe(second)
  })

  it('keeps a database apart from another one of the same connection', async () => {
    const load = vi.fn((_c: string, db: string) => Promise.resolve(schemaOf(db)))

    await getCompletionSchema('apart', 'one', load)
    await getCompletionSchema('apart', 'two', load)

    expect(load).toHaveBeenCalledTimes(2)
  })

  it('keeps a failed load for the retry pause, then tries again', async () => {
    const load = vi.fn<(c: string, db: string) => Promise<CompletionSchema>>()
      .mockRejectedValueOnce(new Error('down'))
      .mockResolvedValueOnce(schemaOf('db'))
    let time = 1_000
    const now = () => time

    await expect(getCompletionSchema('fails', 'db', load, now)).rejects.toThrow('down')
    // Let the cache's own handler on the rejected promise run first.
    await Promise.resolve()
    time += COMPLETION_SCHEMA_RETRY_AFTER_FAILURE_MS - 1
    await expect(getCompletionSchema('fails', 'db', load, now)).rejects.toThrow('down')
    expect(load).toHaveBeenCalledTimes(1)

    time += 1
    await expect(getCompletionSchema('fails', 'db', load, now)).resolves.toEqual(schemaOf('db'))
    expect(load).toHaveBeenCalledTimes(2)
  })

  it('keeps a list that lacks columns for the moment as short as a failed load', async () => {
    const load = vi.fn<(c: string, db: string) => Promise<CompletionSchema>>()
      .mockResolvedValueOnce({ ...schemaOf('db'), columnsMissingForNow: true })
      .mockResolvedValue(schemaOf('db'))
    let time = 1_000
    const now = () => time

    await getCompletionSchema('forNow', 'db', load, now)
    await Promise.resolve()
    time += COMPLETION_SCHEMA_RETRY_AFTER_FAILURE_MS - 1
    expect(await getCompletionSchema('forNow', 'db', load, now)).toHaveProperty('columnsMissingForNow', true)
    expect(load).toHaveBeenCalledTimes(1)

    time += 1
    expect(await getCompletionSchema('forNow', 'db', load, now)).toEqual(schemaOf('db'))
    await Promise.resolve()
    time += COMPLETION_SCHEMA_MAX_AGE_MS - 1
    await getCompletionSchema('forNow', 'db', load, now)
    expect(load).toHaveBeenCalledTimes(2)
  })

  it('tries a failed load again at once after invalidate', async () => {
    const load = vi.fn<(c: string, db: string) => Promise<CompletionSchema>>()
      .mockRejectedValueOnce(new Error('down'))
      .mockResolvedValueOnce(schemaOf('db'))

    await expect(getCompletionSchema('failsInval', 'db', load)).rejects.toThrow('down')
    await Promise.resolve()
    invalidateCompletionSchema('failsInval')

    await expect(getCompletionSchema('failsInval', 'db', load)).resolves.toEqual(schemaOf('db'))
    expect(load).toHaveBeenCalledTimes(2)
  })

  it('loads again once the entry is older than the maximum age', async () => {
    const load = vi.fn((_c: string, db: string) => Promise.resolve(schemaOf(db)))
    let time = 1_000
    const now = () => time

    await getCompletionSchema('expires', 'db', load, now)
    await Promise.resolve()
    time += COMPLETION_SCHEMA_MAX_AGE_MS - 1
    await getCompletionSchema('expires', 'db', load, now)
    expect(load).toHaveBeenCalledTimes(1)

    time += 1
    await getCompletionSchema('expires', 'db', load, now)
    expect(load).toHaveBeenCalledTimes(2)
  })

  it('loads again after invalidate, for one database or for the whole connection', async () => {
    const load = vi.fn((_c: string, db: string) => Promise.resolve(schemaOf(db)))
    await getCompletionSchema('inval', 'one', load)
    await getCompletionSchema('inval', 'two', load)

    invalidateCompletionSchema('inval', 'one')
    await getCompletionSchema('inval', 'one', load)
    await getCompletionSchema('inval', 'two', load)
    expect(load).toHaveBeenCalledTimes(3)

    invalidateCompletionSchema('inval')
    await getCompletionSchema('inval', 'one', load)
    await getCompletionSchema('inval', 'two', load)
    expect(load).toHaveBeenCalledTimes(5)
  })
})
