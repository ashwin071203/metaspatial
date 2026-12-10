import { useState } from 'react'
import { Link, Navigate, useLocation, useNavigate } from 'react-router'
import { useQueryClient } from '@tanstack/react-query'
import { ArrowRight, MousePointerClick } from 'lucide-react'
import { api, errorMessage } from '@/lib/api'
import { useMe } from '@/lib/queries'
import type { Me } from '@/lib/types'
import { Badge, Button, Field, inputClass } from '@/components/ui'
import { AuthLayout, FormError } from './AuthLayout'
import { useSystemStatus } from './api'
import s from './login.module.css'

export function LoginPage() {
  const { data: me } = useMe()
  const status = useSystemStatus()
  const qc = useQueryClient()
  const navigate = useNavigate()
  // Arriving from the setup page's "Sign in" link: stay here instead of bouncing back to setup.
  const stay = (useLocation().state as { stay?: boolean } | null)?.stay === true
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [demoBusy, setDemoBusy] = useState<string | null>(null)

  if (me) return <Navigate to="/" replace />
  if (status.data?.setupRequired && !stay) return <Navigate to="/setup" replace />

  // Showcase mode: one click signs in as a demo role, no password.
  async function tryDemo(demoEmail: string) {
    setDemoBusy(demoEmail)
    setError(null)
    try {
      const result = await api<Me>('/auth/demo', { method: 'POST', json: { email: demoEmail } })
      qc.setQueryData(['me'], result)
      navigate('/', { replace: true })
    } catch (err) {
      setError(errorMessage(err))
      setDemoBusy(null)
    }
  }

  async function submit(e: React.FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      const result = await api<Me>('/auth/login', { method: 'POST', json: { email, password } })
      qc.setQueryData(['me'], result)
      navigate('/', { replace: true })
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  const demo = status.data?.demoEnabled ? status.data.demoAccounts : []
  const oneClick = !!status.data?.demoOneClick && demo.length > 0
  // The fullest tour first.
  const ordered = [...demo].sort((a, b) => DEMO_ORDER.indexOf(a.roleKey ?? '') - DEMO_ORDER.indexOf(b.roleKey ?? ''))
  return (
    <AuthLayout>
      <div>
        {status.data?.demoEnabled && !oneClick && <Badge tone="live" dot>Demo data enabled on this server</Badge>}
        <h2 style={{ marginTop: status.data?.demoEnabled && !oneClick ? 14 : 0 }}>Sign in to your workspace</h2>
        <p className="muted" style={{ marginTop: 6, fontSize: 'var(--fs-sm)' }}>Use your organization account. New here? Ask your administrator for an invitation link.</p>
      </div>
      {status.data?.setupRequired && (
        <p className={s.notice} role="status">No organization has been set up on this server yet, so there are no accounts to sign in to. <Link to="/setup">Set up your organization</Link></p>
      )}
      <form className={s.form} onSubmit={submit} noValidate>
        {error && <FormError>{error}</FormError>}
        <Field label="Work email" htmlFor="email">
          <input id="email" className={inputClass} type="email" autoComplete="username" required value={email} onChange={e => setEmail(e.target.value)} />
        </Field>
        <Field label="Password" htmlFor="password">
          <input id="password" className={inputClass} type="password" autoComplete="current-password" required value={password} onChange={e => setPassword(e.target.value)} />
        </Field>
        <Button variant="primary" type="submit" loading={busy} disabled={!email || !password} icon={!busy && <ArrowRight size={15} />}>Sign in</Button>
      </form>
      <p className={s.switch}>Don't have an account? <Link to="/register">Register</Link></p>
      {oneClick && (
        <section className={s.showcase} aria-labelledby="demo-title">
          <div className={s.divider}><span>or explore without an account</span></div>
          <div className={s.showcaseHead}>
            <h3 id="demo-title">Try the demo company</h3>
            <Badge tone="warning">Fictional data</Badge>
          </div>
          <p className={s.hint}>Southern Electronics Distribution is a made-up company with simulated stock, trucks and orders. Pick a role to sign in instantly. Nothing you do here touches real data, and the simulation can be reset at any time.</p>
          <div className={s.roleGrid}>
            {ordered.map(a => (
              <button key={a.email} type="button" className={s.roleBtn} disabled={demoBusy !== null} aria-busy={demoBusy === a.email || undefined}
                onClick={() => tryDemo(a.email)}>
                <span className={s.demoRole}>{a.roleName}{a.roleKey === 'director' && <em className={s.recommended}>Start here</em>}</span>
                <span className={s.roleWhat}>{demoBusy === a.email ? 'Signing in…' : DEMO_WHAT[a.roleKey ?? ''] ?? a.email}</span>
              </button>
            ))}
          </div>
          <p className={s.hint}><MousePointerClick size={12} aria-hidden style={{ verticalAlign: -2 }} /> Each role sees different pages and can approve different amounts.</p>
        </section>
      )}
      {demo.length > 0 && !oneClick && (
        <div className={s.demo}>
          <div className="eyebrow">Demo accounts (fictional company)</div>
          <div className={s.demoList}>
            {demo.map(a => (
              <button key={a.email} type="button" className={s.demoBtn} onClick={() => { setEmail(a.email); document.getElementById('password')?.focus() }}>
                <span className={s.demoRole}>{a.roleName}</span><span className={s.demoEmail}>{a.email}</span>
              </button>
            ))}
          </div>
          <p className={s.hint}>The demo password is the <span className="mono">DEMO_PASSWORD</span> value configured on the server.</p>
        </div>
      )}
    </AuthLayout>
  )
}

const DEMO_ORDER = ['director', 'planner', 'procurement', 'logistics', 'finance', 'admin', 'viewer']

/** What each demo role is for, in a line. */
const DEMO_WHAT: Record<string, string> = {
  director: 'Gives directives to the AI workforce; approves up to ₹2.5 Cr',
  planner: 'Runs the simulation and what-if scenarios',
  procurement: 'Suppliers, quotes and purchase orders; approves up to ₹15 L',
  logistics: 'Dispatches trucks between sites; approves up to ₹5 L',
  finance: 'Spend, freight and lost margin; approves up to ₹50 L',
  admin: 'Members, roles and the audit trail',
  viewer: 'A read-only tour of everything',
}
