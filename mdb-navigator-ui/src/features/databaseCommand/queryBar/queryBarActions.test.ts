import { describe, expect, it } from 'vitest'
import { DATABASE_FEATURES, DatabaseFeature } from '../../../models/connect/databaseFeature'
import { ServerType } from '../../../types/serverTypeOptions'
import { QueryBarState, offersAnalyze, queryBarActions } from './queryBarActions'

function state(overrides: Partial<QueryBarState> = {}): QueryBarState {
  return {
    features: new Set<DatabaseFeature>(DATABASE_FEATURES),
    serverType: ServerType.PostgreSQL,
    isServerConnected: true,
    isHubBusy: false,
    isExecuting: false,
    assistantOn: true,
    disconnectedMessage: 'Disconnected.',
    ...overrides,
  }
}

describe('queryBarActions', () => {
  it('offers PostgreSQL everything, as before', () => {
    expect(queryBarActions(state())).toEqual({
      canExecute: true,
      executeDisabledReason: undefined,
      connectionDisabledReason: undefined,
      showPlan: true,
      showAsk: true,
      canComplete: true,
    })
  })

  it("keeps a disconnected tab's buttons, disabled", () => {
    const actions = queryBarActions(state({ features: null, serverType: null, isServerConnected: false }))

    expect(actions.canExecute).toBe(false)
    expect(actions.executeDisabledReason).toBe('Disconnected.')
    expect(actions.connectionDisabledReason).toBe('Disconnected.')
    expect(actions.showPlan).toBe(true)
    expect(actions.showAsk).toBe(true)
    expect(actions.canComplete).toBe(false)
  })

  it('says the hub is connecting before anything else', () => {
    const actions = queryBarActions(state({ isHubBusy: true, features: new Set(), serverType: ServerType.MSSQLServer }))

    expect(actions.executeDisabledReason).toBe('Connecting to the server...')
  })

  it('disables Run and hides the rest for a server type without features', () => {
    const actions = queryBarActions(state({ features: new Set(), serverType: ServerType.MSSQLServer }))

    expect(actions.canExecute).toBe(false)
    expect(actions.executeDisabledReason).toBe('Not available for MS SQL Server.')
    expect(actions.connectionDisabledReason).toBeUndefined()
    expect(actions.showPlan).toBe(false)
    expect(actions.showAsk).toBe(false)
    expect(actions.canComplete).toBe(false)
  })

  it("runs but doesn't plan without Plan", () => {
    const actions = queryBarActions(state({ features: new Set(DATABASE_FEATURES.filter(f => f !== 'Plan')) }))

    expect(actions.canExecute).toBe(true)
    expect(actions.showPlan).toBe(false)
    expect(actions.showAsk).toBe(true)
  })

  it('offers SQLite Explain without Analyze', () => {
    expect(queryBarActions(state({ serverType: ServerType.SQLite })).showPlan).toBe(true)
    expect(offersAnalyze(state().features, ServerType.SQLite)).toBe(false)
  })

  it('offers Analyze for the other server types and a disconnected tab, and never without Plan', () => {
    for (const serverType of [ServerType.PostgreSQL, ServerType.MSSQLServer, ServerType.MySQL]) {
      expect(offersAnalyze(state().features, serverType)).toBe(true)
      expect(offersAnalyze(new Set(), serverType)).toBe(false)
    }
    expect(offersAnalyze(null, null)).toBe(true)
  })

  it('hides Ask AI without an assistant on the server', () => {
    expect(queryBarActions(state({ assistantOn: false })).showAsk).toBe(false)
  })

  it("doesn't run while a run is in progress", () => {
    const actions = queryBarActions(state({ isExecuting: true }))

    expect(actions.canExecute).toBe(false)
    expect(actions.executeDisabledReason).toBeUndefined()
  })
})
