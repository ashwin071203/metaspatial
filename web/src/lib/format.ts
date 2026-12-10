const inrCompact = new Intl.NumberFormat('en-IN', { style: 'currency', currency: 'INR', notation: 'compact', maximumFractionDigits: 2 })
const inr = new Intl.NumberFormat('en-IN', { style: 'currency', currency: 'INR', maximumFractionDigits: 0 })
const num = new Intl.NumberFormat('en-IN')
const num1 = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 1 })
const istDateTime = new Intl.DateTimeFormat('en-IN', { timeZone: 'Asia/Kolkata', day: '2-digit', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit', hour12: false })
const istTime = new Intl.DateTimeFormat('en-IN', { timeZone: 'Asia/Kolkata', hour: '2-digit', minute: '2-digit', hour12: false })
const istShort = new Intl.DateTimeFormat('en-IN', { timeZone: 'Asia/Kolkata', day: '2-digit', month: 'short', hour: '2-digit', minute: '2-digit', hour12: false })

export const fmt = {
  inrCompact: (v: number) => inrCompact.format(v),
  inr: (v: number) => inr.format(v),
  number: (v: number) => num.format(v),
  decimal: (v: number) => num1.format(v),
  percent: (v: number, digits = 1) => `${(v * 100).toFixed(digits)}%`,
  days: (v: number | null) => (v === null ? '—' : `${num1.format(v)} d`),
  m3: (v: number) => `${num.format(Math.round(v))} m³`,
  km: (v: number) => `${num.format(v)} km`,
  hours: (v: number) => `${num1.format(v)} h`,
  dateTime: (iso: string) => `${istDateTime.format(new Date(iso))} IST`,
  time: (iso: string) => istTime.format(new Date(iso)),
  short: (iso: string) => istShort.format(new Date(iso)),
  kpi(value: number, format: 'currency' | 'percent' | 'number' | 'days') {
    switch (format) {
      case 'currency': return inrCompact.format(value)
      case 'percent': return `${(value * 100).toFixed(1)}%`
      case 'days': return `${num1.format(value)} d`
      default: return num.format(value)
    }
  },
}

export const titleCase = (s: string) => s.replace(/([a-z])([A-Z])/g, '$1 $2')
