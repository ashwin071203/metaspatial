import { useState } from 'react'
import { Link, Navigate, useNavigate } from 'react-router'
import { ArrowRight } from 'lucide-react'
import { useMe } from '@/lib/queries'
import { Button, Field, inputClass } from '@/components/ui'
import { AuthLayout, FormError } from './AuthLayout'
import { invitationToken, useSystemStatus } from './api'
import s from './login.module.css'

/**
 * Registration. There is no public sign-up: an administrator invites each person, and the invitation link is where the
 * account is created. This page takes that link; on an empty installation it points to first-run setup instead.
 */
export function RegisterPage() {
  const { data: me } = useMe()
  const status = useSystemStatus()
  const navigate = useNavigate()
  const [link, setLink] = useState('')
  const [error, setError] = useState<string | null>(null)

  if (me) return <Navigate to="/" replace />

  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    const token = invitationToken(link)
    if (!token) { setError('That does not look like an invitation link. It looks like …/invite/ followed by a long code.'); return }
    navigate(`/invite/${encodeURIComponent(token)}`)
  }

  return (
    <AuthLayout>
      <div>
        <div className="eyebrow">Register</div>
        <h2 style={{ marginTop: 8 }}>Create your account</h2>
        <p className="muted" style={{ marginTop: 6, fontSize: 'var(--fs-sm)' }}>
          Accounts are created from an invitation, so only people your organization adds can join. Ask your administrator for one (Members &amp; Roles → Invite someone), then open the link or paste it here.
        </p>
      </div>
      {status.data?.setupRequired && (
        <p className={s.notice} role="status">This server has no organization yet. The first person registers by setting it up and becomes its administrator. <Link to="/setup">Set up your organization</Link></p>
      )}
      <form className={s.form} onSubmit={submit} noValidate>
        {error && <FormError>{error}</FormError>}
        <Field label="Invitation link" htmlFor="invite-link">
          <input id="invite-link" className={inputClass} autoComplete="off" spellCheck={false} value={link}
            onChange={e => { setLink(e.target.value); setError(null) }} placeholder="https://…/invite/…" />
        </Field>
        <Button variant="primary" type="submit" disabled={!link.trim()} icon={<ArrowRight size={15} />}>Continue</Button>
      </form>
      <p className={s.switch}>Already have an account? <Link to="/login" state={{ stay: true }}>Sign in</Link></p>
    </AuthLayout>
  )
}
