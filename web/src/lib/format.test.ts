import { fmt } from './format'

describe('fmt', () => {
  it('formats INR in lakh/crore compact notation', () => {
    expect(fmt.inrCompact(2_405_445_250)).toBe('₹240.54Cr')
    expect(fmt.inrCompact(1_946_000)).toBe('₹19.46L')
  })
  it('formats percentages and days', () => {
    expect(fmt.percent(0.0875)).toBe('8.8%')
    expect(fmt.days(null)).toBe('—')
    expect(fmt.days(2.25)).toBe('2.3 d')
  })
  it('shows simulation time in IST', () => {
    expect(fmt.dateTime('2026-10-01T00:30:00Z')).toContain('06:00')
  })
})
