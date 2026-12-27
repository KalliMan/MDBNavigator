import axios, { AxiosError, AxiosHeaders, type InternalAxiosRequestConfig } from 'axios'
import { toast } from 'react-toastify'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import agent from './apiAgent'

// Too many requests for names (the server's schema-reads limit): what the user sees of it.
describe('a refusal of the rate limit', () => {
  const adapter = axios.defaults.adapter
  const message = 'Too many requests. Please try again in 30 seconds.'

  beforeEach(() => {
    vi.stubGlobal('sessionStorage', { getItem: () => 'tab', setItem: () => undefined })
    vi.spyOn(toast, 'error').mockImplementation(() => 'id')
    axios.defaults.adapter = (config: InternalAxiosRequestConfig) => {
      const response = { data: { statusCode: 429, message }, status: 429, statusText: 'Too Many Requests', headers: new AxiosHeaders({ 'Retry-After': '30' }), config }
      return Promise.reject(new AxiosError('Request failed with status code 429', AxiosError.ERR_BAD_REQUEST, config, null, response))
    }
  })

  afterEach(() => {
    axios.defaults.adapter = adapter
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
  })

  // Nobody asked for the names: the editor did. It offers the keywords and asks again later (completionSchemaCache).
  it('says nothing for autocomplete', async () => {
    await expect(agent.databaseSchemaApi.fetchCompletionSchema('c', 'shop')).rejects.toMatchObject({ response: { status: 429 } })
    expect(toast.error).not.toHaveBeenCalled()
  })

  it('says it once for a script from the menu', async () => {
    await expect(agent.databaseCommandApi.getInsertTableScript('c', 'shop', 'shop', 'films')).rejects.toMatchObject({ response: { status: 429 } })
    expect(vi.mocked(toast.error).mock.calls).toEqual([[message]])
  })
})
