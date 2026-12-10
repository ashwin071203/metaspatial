import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { ArrowRight, LinkIcon } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { Button, EmptyState, Field, Skeleton, inputClass } from '@/components/ui'
import { AuthLayout, FormError } from './AuthLayout'
import { NewPassword } from './NewPassword'
import { passwordReady, useAcceptInvitation, useInvitationPreview } from './api'
import s from './login.module.css'

export function InvitePage() {
  const { token = '' } = useParams()
  const preview = useInvitationPreview(token)
  const accept = useAcceptInvitation()
  const navigate = useNavigate()
  const [password, setPassword] = useState('')

  if (preview.isPending) return <AuthLayout><Skeleton h={22} w="60%" /><Skeleton h={140} /></AuthLayout>
  if (preview.error) return (
    <AuthLayout>
      <EmptyState icon={<LinkIcon size={20} />} title="This invitation can't be used" action={<Link to="/login"><Button>Go to sign in</Button></Link>}>
        {errorMessage(preview.error)}
      </EmptyState>
    </AuthLayout>
  )

  const p = preview.data
  const ready = p.accountExists ? password.length > 0 : passwordReady(password)
  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    if (ready) accept.mutate({ token, password }, { onSuccess: () => navigate('/', { replace: true }) })
  }

  return (
    <AuthLayout>
      <div>
        <div className="eyebrow">Invitation</div>
        <h2 style={{ marginTop: 8 }}>Join {p.workspaceName}</h2>
        <p className="muted" style={{ marginTop: 6, fontSize: 'var(--fs-sm)' }}>
          {p.organizationName} invited <strong>{p.displayName}</strong> ({p.email}) as <strong>{p.roleName}</strong>. The link works until {fmt.dateTime(p.expiresAt)}.
        </p>
      </div>
      <form className={s.form} onSubmit={submit} noValidate>
        {accept.error && <FormError>{errorMessage(accept.error)}</FormError>}
        <Field label="Email" htmlFor="email"><input id="email" className={inputClass} value={p.email} readOnly autoComplete="username" /></Field>
        {p.accountExists ? (
          <>
            <Field label="Your current password" htmlFor="password">
              <input id="password" className={inputClass} type="password" autoComplete="current-password" required value={password} onChange={e => setPassword(e.target.value)} />
            </Field>
            <p className={s.hint}>You already have an account, so confirm it's you with your existing password.</p>
          </>
        ) : (
          <NewPassword label="Choose a password" value={password} onChange={setPassword} />
        )}
        <Button variant="primary" type="submit" loading={accept.isPending} disabled={!ready} icon={!accept.isPending && <ArrowRight size={15} />}>
          {p.accountExists ? 'Accept and sign in' : 'Create account and join'}
        </Button>
      </form>
    </AuthLayout>
  )
}
