import { AxiosError, AxiosResponse } from 'axios'
import { describe, expect, it } from 'vitest'
import { toDemoErrors } from './demoErrors'

function refused(status: number, data: unknown) {
  return new AxiosError('refused', 'ERR_BAD_REQUEST', undefined, undefined, { status, data } as AxiosResponse)
}

describe('toDemoErrors', () => {
  it('puts each error code at its field, the message field included', () => {
    const errors = toDemoErrors(refused(400, {
      errors: {
        InvalidName: ['Please enter your name.'],
        InvalidEmail: ['Please enter a valid email address.'],
        InvalidMessage: ['Please write a message (at most 4000 characters).'],
      },
    }))

    expect(errors).toEqual({
      name: 'Please enter your name.',
      email: 'Please enter a valid email address.',
      message: 'Please write a message (at most 4000 characters).',
    })
  })

  it('shows a refusal written for the visitor as it is, also for 429 and 503', () => {
    expect(toDemoErrors(refused(429, { message: 'The contact form has reached today\'s limit. Please try again tomorrow.' })))
      .toEqual({ form: 'The contact form has reached today\'s limit. Please try again tomorrow.' })
    expect(toDemoErrors(refused(503, { message: 'Your message could not be sent. Please try again later.' })))
      .toEqual({ form: 'Your message could not be sent. Please try again later.' })
  })

  it('puts an unknown error code on the whole form', () => {
    expect(toDemoErrors(refused(400, { errors: { TermsChanged: ['Please reload the page.'] } })))
      .toEqual({ form: 'Please reload the page.' })
  })
})
