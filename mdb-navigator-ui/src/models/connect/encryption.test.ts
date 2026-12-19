import { describe, expect, it } from 'vitest'
import { ConnectionEncryption, EncryptionMode, checksCertificate, isHostName, isWeakerThan } from './encryption'

function enc(encryption: EncryptionMode, trustServerCertificate: boolean, hostNameInCertificate: string | null = null): ConnectionEncryption {
  return { encryption, trustServerCertificate, hostNameInCertificate }
}

const prefer = enc('prefer', true)
const require_ = enc('require', true)
const verifyFull = enc('verify-full', false)
const mandatoryTrusting = enc('mandatory', true)
const mandatoryChecking = enc('mandatory', false)
const strict = enc('strict', false)

describe('checksCertificate', () => {
  it('is true for what does not trust the certificate', () => {
    expect([prefer, require_, verifyFull, mandatoryTrusting, mandatoryChecking, strict].map(checksCertificate))
      .toEqual([false, false, true, false, true, true])
  })
})

describe('isWeakerThan', () => {
  // As the table in ConnectionEncryptionTests on the server: Prefer 0; Require and trusting Mandatory 1; checking 2.
  it.each([
    ['prefer', prefer, require_, true],
    ['prefer', prefer, verifyFull, true],
    ['require', require_, verifyFull, true],
    ['require', require_, prefer, false],
    ['require', require_, require_, false],
    ['verify-full', verifyFull, require_, false],
    ['verify-full', verifyFull, verifyFull, false],
    ['trusting mandatory', mandatoryTrusting, mandatoryChecking, true],
    ['trusting mandatory', mandatoryTrusting, mandatoryTrusting, false],
    ['checking mandatory', mandatoryChecking, mandatoryTrusting, false],
    ['checking mandatory', mandatoryChecking, strict, false],
    ['strict', strict, mandatoryChecking, false],
    ['strict', strict, mandatoryTrusting, false],
    ['trusting mandatory', mandatoryTrusting, strict, true],
  ])('%s against another choice', (_name, choice, other, weaker) => {
    expect(isWeakerThan(choice, other)).toBe(weaker)
  })

  it('counts another certificate name as weaker, ignoring case', () => {
    expect(isWeakerThan(enc('strict', false, 'a.example.com'), enc('strict', false, 'b.example.com'))).toBe(true)
    expect(isWeakerThan(enc('strict', false, 'A.example.com'), enc('strict', false, 'a.example.com'))).toBe(false)
  })

  it('counts a name where there was none as weaker, and no name where there was one too', () => {
    expect(isWeakerThan(mandatoryChecking, enc('mandatory', false, 'a.example.com'))).toBe(true)
    expect(isWeakerThan(enc('mandatory', false, 'a.example.com'), mandatoryChecking)).toBe(true)
  })

  it('does not compare names when one of them does not check', () => {
    expect(isWeakerThan(mandatoryTrusting, enc('mandatory', true, 'a.example.com'))).toBe(false)
  })
})

describe('isHostName', () => {
  it('accepts letters, digits, dots, hyphens and underscores', () => {
    expect(isHostName('db-1_a.Example.com')).toBe(true)
  })

  it.each(['', ' a', 'a b', 'ä.example.com', 'a/b', 'a:1', '*.example.com'])('refuses "%s"', value => {
    expect(isHostName(value)).toBe(false)
  })

  it('accepts 253 characters and refuses 254', () => {
    expect(isHostName('a'.repeat(253))).toBe(true)
    expect(isHostName('a'.repeat(254))).toBe(false)
  })
})
