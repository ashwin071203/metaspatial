import type { ReactNode } from 'react'
import { motion } from 'motion/react'
import { AlertCircle } from 'lucide-react'
import { Logo } from '@/components/shell/Logo'
import s from './login.module.css'

// A decorative network: abstract sites and routes, not anyone's real locations.
const NODES = [
  { x: 50, y: 18 }, { x: 78, y: 66, hub: true }, { x: 38, y: 68 }, { x: 24, y: 90 },
]
const ROUTES = [[1, 2], [1, 0], [1, 3], [2, 0], [2, 3]]

/** The two-column frame shared by sign-in, first-run setup, invitations and password reset. */
export function AuthLayout({ children }: { children: ReactNode }) {
  return (
    <div className={s.page}>
      <section className={s.visual} aria-hidden>
        <div className={s.grid} />
        <div className={s.brand}><Logo size={30} /> METASPATIAL</div>
        <div className={s.network}>
          <svg viewBox="0 0 100 100" preserveAspectRatio="xMidYMid meet">
            {ROUTES.map(([a, b], i) => {
              const A = NODES[a], B = NODES[b]
              const mx = (A.x + B.x) / 2, my = (A.y + B.y) / 2 - 8
              return <path key={i} className={s.route} d={`M${A.x},${A.y} Q${mx},${my} ${B.x},${B.y}`} vectorEffect="non-scaling-stroke" style={{ animationDelay: `${i * -0.5}s` }} />
            })}
            {NODES.map((c, i) => (
              <g key={i}>
                <circle cx={c.x} cy={c.y} r={c.hub ? 2.4 : 1.6} fill={c.hub ? '#B5E33B' : '#F2557F'} />
                <circle cx={c.x} cy={c.y} r={c.hub ? 5 : 3.6} fill="none" stroke={c.hub ? '#B5E33B' : '#F2557F'} strokeOpacity="0.35" vectorEffect="non-scaling-stroke" />
              </g>
            ))}
          </svg>
        </div>
        <motion.div className={s.hero} initial={{ opacity: 0, y: 12 }} animate={{ opacity: 1, y: 0 }} transition={{ duration: 0.5, ease: [0.2, 0.8, 0.2, 1] }}>
          <h1>Your distribution network,<br />in one <em>living</em> view.</h1>
          <p>See stock, sites and shipments in 3D, plan in plain language, and approve every decision before it happens.</p>
          <div className={s.stats}>
            <div className={s.stat}><strong>3D</strong><span>Network and warehouse twin</span></div>
            <div className={s.stat}><strong>RBAC</strong><span>Roles, limits and approvals</span></div>
            <div className={s.stat}><strong>Audit</strong><span>Every change recorded</span></div>
          </div>
        </motion.div>
      </section>
      <section className={s.formSide}>
        <motion.div className={s.card} initial={{ opacity: 0, y: 10 }} animate={{ opacity: 1, y: 0 }} transition={{ duration: 0.4, delay: 0.05 }}>
          {children}
        </motion.div>
      </section>
    </div>
  )
}

export function FormError({ children }: { children: ReactNode }) {
  return <div className={s.error} role="alert"><AlertCircle size={16} style={{ flex: 'none', marginTop: 2 }} />{children}</div>
}
