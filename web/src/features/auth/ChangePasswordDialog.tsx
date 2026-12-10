import { useState } from 'react'
import { errorMessage } from '@/lib/api'
import { Button, Field, inputClass } from '@/components/ui'
import { Modal } from '@/components/ui/Modal'
import { toast } from '@/components/ui/toast'
import { FormError } from './AuthLayout'
import { NewPassword } from './NewPassword'
import { passwordReady, useChangePassword } from './api'

export function ChangePasswordDialog({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const change = useChangePassword()
  const [current, setCurrent] = useState('')
  const [password, setPassword] = useState('')
  const close = (o: boolean) => {
    if (!o) { setCurrent(''); setPassword(''); change.reset() }
    onOpenChange(o)
  }
  const ready = current.length > 0 && passwordReady(password)
  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    if (ready) change.mutate({ currentPassword: current, newPassword: password }, {
      onSuccess: () => { toast.success('Password changed'); close(false) },
    })
  }
  return (
    <Modal open={open} onOpenChange={close} title="Change password">
      <form onSubmit={submit} style={{ display: 'grid', gap: 12 }} noValidate>
        {change.error && <FormError>{errorMessage(change.error)}</FormError>}
        <Field label="Current password" htmlFor="current-password">
          <input id="current-password" className={inputClass} type="password" autoComplete="current-password" value={current} onChange={e => setCurrent(e.target.value)} />
        </Field>
        <NewPassword label="New password" value={password} onChange={setPassword} />
        <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 8, marginTop: 6 }}>
          <Button variant="ghost" type="button" onClick={() => close(false)}>Cancel</Button>
          <Button variant="primary" type="submit" disabled={!ready} loading={change.isPending}>Change password</Button>
        </div>
      </form>
    </Modal>
  )
}
