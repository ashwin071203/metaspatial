import { useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router'
import { useQueryClient } from '@tanstack/react-query'
import { ArrowRight, LinkIcon } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { keys } from '@/lib/queries'
import { Button, EmptyState } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import { AuthLayout, FormError } from './AuthLayout'
import { NewPassword } from './NewPassword'
import { passwordReady, useResetPassword } from './api'
import s from './login.module.css'

export function ResetPasswordPage() {
  const [params] = useSearchParams()
  const userId = params.get('user') ?? ''
  const token = params.get('token') ?? ''
  const reset = useResetPassword()
  const qc = useQueryClient()
  const navigate = useNavigate()
  const [password, setPassword] = useState('')

  if (!userId || !token) return (
    <AuthLayout>
      <EmptyState icon={<LinkIcon size={20} />} title="This reset link is incomplete" action={<Link to="/login"><Button>Go to sign in</Button></Link>}>
        Copy the whole link your administrator sent you, or ask them for a new one.
      </EmptyState>
    </AuthLayout>
  )

  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    if (!passwordReady(password)) return
    reset.mutate({ userId, token, newPassword: password }, {
      onSuccess: () => {
        qc.setQueryData(keys.me, null)
        toast.success('Password changed', 'Sign in with your new password.')
        navigate('/login', { replace: true })
      },
    })
  }

  return (
    <AuthLayout>
      <div>
        <div className="eyebrow">Password reset</div>
        <h2 style={{ marginTop: 8 }}>Choose a new password</h2>
        <p className="muted" style={{ marginTop: 6, fontSize: 'var(--fs-sm)' }}>The link can be used once and expires 24 hours after your administrator created it.</p>
      </div>
      <form className={s.form} onSubmit={submit} noValidate>
        {reset.error && <FormError>{errorMessage(reset.error)}</FormError>}
        <NewPassword label="New password" value={password} onChange={setPassword} />
        <Button variant="primary" type="submit" loading={reset.isPending} disabled={!passwordReady(password)} icon={!reset.isPending && <ArrowRight size={15} />}>Set password</Button>
      </form>
    </AuthLayout>
  )
}
