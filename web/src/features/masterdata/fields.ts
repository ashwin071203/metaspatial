export type Values = Record<string, string | string[]>

export type FieldDef =
  | { key: string; label: string; type: 'text'; required?: boolean; lockedOnEdit?: boolean; placeholder?: string; hint?: string; max?: number }
  | { key: string; label: string; type: 'number'; required?: boolean; placeholder?: string; hint?: string; step?: string; integer?: boolean }
  | { key: string; label: string; type: 'select'; required?: boolean; options: { value: string; label: string }[]; hint?: string; lockedOnEdit?: boolean }
  | { key: string; label: string; type: 'multi'; required?: boolean; options: string[]; hint?: string }
  | { key: string; label: string; type: 'date' | 'datetime'; required?: boolean; hint?: string; max?: string }

/** Client-side checks mirror the server's so mistakes show before submitting; the server checks everything again. */
export function fieldProblem(f: FieldDef, v: string | string[] | undefined): string | null {
  if (f.type === 'multi') return f.required && (!Array.isArray(v) || v.length === 0) ? `Choose at least one ${f.label.toLowerCase()}.` : null
  const value = typeof v === 'string' ? v.trim() : ''
  if (!value) return f.required ? `${f.label} is required.` : null
  if (f.type === 'number') {
    const n = Number(value)
    if (!Number.isFinite(n)) return `${f.label} must be a number.`
    if (f.integer && !Number.isInteger(n)) return `${f.label} must be a whole number.`
  }
  if (f.type === 'text' && f.max && value.length > f.max) return `${f.label} can be at most ${f.max} characters.`
  return null
}

export const num = (v: string | string[] | undefined) => (typeof v === 'string' && v.trim() !== '' ? Number(v) : null)
export const str = (v: string | string[] | undefined) => (typeof v === 'string' ? v.trim() : '')
