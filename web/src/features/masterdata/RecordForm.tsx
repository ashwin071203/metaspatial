import { useState } from 'react'
import { errorMessage } from '@/lib/api'
import { Button, Field, inputClass, selectClass } from '@/components/ui'
import { Modal } from '@/components/ui/Modal'
import { FormError } from '@/features/auth/AuthLayout'
import { fieldProblem, str, type FieldDef, type Values } from './fields'
import s from './masterdata.module.css'

export function RecordForm({ open, title, description, fields, initial, editing, submitLabel, onClose, onSubmit, pending, error }: {
  open: boolean; title: string; description?: string; fields: FieldDef[]; initial: Values; editing: boolean; submitLabel: string
  onClose: () => void; onSubmit: (v: Values) => void; pending: boolean; error: unknown
}) {
  const [values, setValues] = useState<Values>(initial)
  const [touched, setTouched] = useState(false)
  const problems = fields.map(f => fieldProblem(f, values[f.key])).filter(Boolean) as string[]
  const set = (k: string, v: string | string[]) => setValues(prev => ({ ...prev, [k]: v }))
  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    setTouched(true)
    if (problems.length === 0) onSubmit(values)
  }

  return (
    <Modal open={open} onOpenChange={o => { if (!o) onClose() }} title={title} description={description} width={560}
      footer={<>
        <Button onClick={onClose}>Cancel</Button>
        <Button variant="primary" type="submit" form="record-form" loading={pending}>{submitLabel}</Button>
      </>}>
      <form id="record-form" className={s.form} onSubmit={submit} noValidate>
        {fields.map(f => {
          const id = `f-${f.key}`
          const locked = editing && 'lockedOnEdit' in f && f.lockedOnEdit
          const v = values[f.key]
          const problem = touched ? fieldProblem(f, v) : null
          return (
            <div key={f.key} className={f.type === 'multi' ? s.full : undefined}>
              <Field label={`${f.label}${f.required ? '' : ' (optional)'}`} htmlFor={id}>
                {f.type === 'select' ? (
                  <select id={id} className={selectClass} value={str(v)} disabled={locked} onChange={e => set(f.key, e.target.value)} aria-invalid={!!problem}>
                    {!f.required && <option value="">—</option>}
                    {f.required && !str(v) && <option value="" disabled>Choose…</option>}
                    {f.options.map(o => <option key={o.value} value={o.value}>{o.label}</option>)}
                  </select>
                ) : f.type === 'multi' ? (
                  <div className={s.multi} role="group" aria-label={f.label}>
                    {f.options.length === 0 && <span className={s.hint}>Add categories first.</span>}
                    {f.options.map(o => {
                      const on = Array.isArray(v) && v.includes(o)
                      return (
                        <label key={o} className={on ? s.pillOn : s.pill}>
                          <input type="checkbox" checked={on} onChange={() => set(f.key, on ? (v as string[]).filter(x => x !== o) : [...(Array.isArray(v) ? v : []), o])} />
                          {o}
                        </label>
                      )
                    })}
                  </div>
                ) : f.type === 'date' || f.type === 'datetime' ? (
                  <input id={id} className={inputClass} type={f.type === 'date' ? 'date' : 'datetime-local'} value={str(v)} max={f.max} aria-invalid={!!problem}
                    onChange={e => set(f.key, e.target.value)} />
                ) : (
                  <input id={id} className={inputClass} value={str(v)} disabled={locked} placeholder={'placeholder' in f ? f.placeholder : undefined}
                    inputMode={f.type === 'number' ? 'decimal' : undefined} aria-invalid={!!problem}
                    onChange={e => set(f.key, e.target.value)} />
                )}
              </Field>
              {problem ? <span className={s.problem}>{problem}</span> : f.hint ? <span className={s.hint}>{f.hint}</span> : null}
            </div>
          )
        })}
      </form>
      {!!error && <FormError>{errorMessage(error)}</FormError>}
    </Modal>
  )
}
