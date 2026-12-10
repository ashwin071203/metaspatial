import { useState } from 'react'
import { Eye, EyeOff } from 'lucide-react'
import { Field, inputClass } from '@/components/ui'
import { passwordProblem } from './api'
import s from './login.module.css'

/**
 * A new password with the server's rules shown as you type. One field with a show/hide toggle instead of a second
 * "confirm" field: people can check what they typed without typing it twice.
 */
export function NewPassword({ value, onChange, label = 'Password' }: { value: string; onChange: (v: string) => void; label?: string }) {
  const [shown, setShown] = useState(false)
  const problem = value ? passwordProblem(value) : null
  return (
    <>
      <Field label={label} htmlFor="new-password">
        <div className={s.reveal}>
          <input id="new-password" className={inputClass} type={shown ? 'text' : 'password'} autoComplete="new-password" required value={value}
            spellCheck={false} aria-describedby="password-rules" aria-invalid={!!problem || undefined} onChange={e => onChange(e.target.value)} />
          <button type="button" className={s.revealBtn} onClick={() => setShown(v => !v)} aria-pressed={shown}
            aria-label={shown ? 'Hide password' : 'Show password'} title={shown ? 'Hide password' : 'Show password'}>
            {shown ? <EyeOff size={15} aria-hidden /> : <Eye size={15} aria-hidden />}
          </button>
        </div>
      </Field>
      <p id="password-rules" className={problem ? s.ruleBad : s.hint}>{problem ?? 'At least 10 characters, with upper and lower case letters, a digit and a symbol.'}</p>
    </>
  )
}
