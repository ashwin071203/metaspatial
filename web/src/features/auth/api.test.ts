import { describe, expect, it } from 'vitest'
import { invitationToken } from './api'

const TOKEN = 'q3Z_8kLm-0aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456'

describe('invitationToken', () => {
  it('reads the token from a full invitation link', () => {
    expect(invitationToken(`https://ops.example.com/invite/${TOKEN}`)).toBe(TOKEN)
    expect(invitationToken(`  http://localhost:5173/invite/${TOKEN}?x=1  `)).toBe(TOKEN)
  })

  it('accepts a bare token', () => {
    expect(invitationToken(TOKEN)).toBe(TOKEN)
  })

  it('rejects anything else', () => {
    expect(invitationToken('')).toBeNull()
    expect(invitationToken('hello')).toBeNull()
    expect(invitationToken('https://ops.example.com/login')).toBeNull()
  })
})
