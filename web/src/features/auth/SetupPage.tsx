import { useState } from 'react'
import { Link, Navigate, useNavigate } from 'react-router'
import { ArrowRight, KeyRound } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { useMe } from '@/lib/queries'
import { Button, Field, Skeleton, inputClass } from '@/components/ui'
import { AuthLayout, FormError } from './AuthLayout'
import { NewPassword } from './NewPassword'
import { passwordReady, useSetup, useSystemStatus } from './api'
import s from './login.module.css'

/** First-run setup: only reachable while the installation has no organization. */
export function SetupPage() {
  const { data: me } = useMe()
  const status = useSystemStatus()
  const setup = useSetup()
  const navigate = useNavigate()
  const [f, setF] = useState({ setupCode: '', organizationName: '', adminName: '', adminEmail: '' })
  const [password, setPassword] = useState('')
  const set = (k: keyof typeof f) => (e: React.ChangeEvent<HTMLInputElement>) => setF(v => ({ ...v, [k]: e.target.value }))

  if (status.isPending) return <AuthLayout><Skeleton h={22} w="60%" /><Skeleton h={180} /></AuthLayout>
  if (!status.data?.setupRequired) return <Navigate to={me ? '/' : '/login'} replace />

  const needsCode = status.data.setupCodeRequired !== false
  const filled = Object.entries(f).every(([k, v]) => (k === 'setupCode' && !needsCode) || v.trim()) && passwordReady(password)
  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    if (!filled) return
    setup.mutate({ ...f, adminPassword: password }, { onSuccess: () => navigate('/', { replace: true }) })
  }

  return (
    <AuthLayout>
      <div>
        <div className="eyebrow">First-run setup</div>
        <h2 style={{ marginTop: 8 }}>Set up your organization</h2>
        <p className="muted" style={{ marginTop: 6, fontSize: 'var(--fs-sm)' }}>
          This installation is empty. Name your organization and create the administrator account that manages access. You can invite your team afterwards.
        </p>
      </div>
      <form className={s.form} onSubmit={submit} noValidate>
        {setup.error && <FormError>{errorMessage(setup.error)}</FormError>}
        {needsCode && <>
          <Field label="Setup code" htmlFor="setup-code">
            <input id="setup-code" className={inputClass} required autoComplete="off" spellCheck={false} value={f.setupCode} onChange={set('setupCode')}
              placeholder="XXXX-XXXX-XXXX" aria-describedby="setup-code-hint" />
          </Field>
          <p id="setup-code-hint" className={s.hint}><KeyRound size={12} aria-hidden style={{ verticalAlign: -2 }} /> Printed in the API server's log at start-up (or the <span className="mono">SETUP_CODE</span> you configured). It stops working once setup is done.</p>
        </>}
        <Field label="Organization name" htmlFor="org">
          <input id="org" className={inputClass} required autoComplete="organization" value={f.organizationName} onChange={set('organizationName')} placeholder="e.g. Acme Distribution Pvt Ltd" />
        </Field>
        <Field label="Your name" htmlFor="name">
          <input id="name" className={inputClass} required autoComplete="name" value={f.adminName} onChange={set('adminName')} />
        </Field>
        <Field label="Your work email" htmlFor="email">
          <input id="email" className={inputClass} type="email" required autoComplete="username" value={f.adminEmail} onChange={set('adminEmail')} />
        </Field>
        <NewPassword value={password} onChange={setPassword} />
        <Button variant="primary" type="submit" loading={setup.isPending} disabled={!filled} icon={!setup.isPending && <ArrowRight size={15} />}>Create organization</Button>
      </form>
      <p className={s.switch}>Already have an account? <Link to="/login" state={{ stay: true }}>Sign in</Link></p>
    </AuthLayout>
  )
}
