import { forwardRef, useEffect, useRef, useState, type ButtonHTMLAttributes, type ReactNode } from 'react'
import * as Tooltip from '@radix-ui/react-tooltip'
import { animate, motion, useMotionValue, useReducedMotion, useTransform } from 'motion/react'
import s from './ui.module.css'

const cx = (...c: (string | false | null | undefined)[]) => c.filter(Boolean).join(' ')

/* Button */
type ButtonProps = ButtonHTMLAttributes<HTMLButtonElement> & {
  variant?: 'primary' | 'secondary' | 'ghost' | 'danger'
  size?: 'sm' | 'md'
  loading?: boolean
  icon?: ReactNode
  iconOnly?: boolean
}
export const Button = forwardRef<HTMLButtonElement, ButtonProps>(function Button(
  { variant = 'secondary', size = 'md', loading, icon, iconOnly, className, children, disabled, ...rest }, ref) {
  return (
    <button ref={ref} className={cx(s.btn, s[variant], size === 'sm' && s.sm, iconOnly && s.iconOnly, className)}
      disabled={disabled || loading} aria-busy={loading || undefined} {...rest}>
      {loading ? <span className={s.spinner} aria-hidden /> : icon}
      {children}
    </button>
  )
})

/* Badge */
export type Tone = 'neutral' | 'info' | 'live' | 'success' | 'warning' | 'danger'
export function Badge({ tone = 'neutral', dot, pulse, children, title }: { tone?: Tone; dot?: boolean; pulse?: boolean; children: ReactNode; title?: string }) {
  return (
    <span className={cx(s.badge, s[`badge-${tone}`])} title={title}>
      {dot && <span className={cx(s.dot, pulse && s.pulse)} aria-hidden />}
      {children}
    </span>
  )
}

/* Panel */
export function Panel({ title, subtitle, actions, children, flush, className }: {
  title?: ReactNode; subtitle?: ReactNode; actions?: ReactNode; children: ReactNode; flush?: boolean; className?: string
}) {
  return (
    <section className={cx(s.panel, className)}>
      {(title || actions) && (
        <header className={s.panelHead}>
          <div>
            {title && <h2 className={s.panelTitle}>{title}</h2>}
            {subtitle && <p className={s.panelSub}>{subtitle}</p>}
          </div>
          {actions}
        </header>
      )}
      <div className={cx(s.panelBody, flush && s.flush)}>{children}</div>
    </section>
  )
}

/* Skeleton */
export function Skeleton({ w = '100%', h = 12, style }: { w?: number | string; h?: number | string; style?: React.CSSProperties }) {
  return <span className={s.skeleton} style={{ width: w, height: h, ...style }} aria-hidden />
}

/* Meter */
export function Meter({ value, tone, label }: { value: number; tone?: 'accent' | 'highlight' | 'success' | 'warning' | 'danger'; label?: string }) {
  const pct = Math.max(0, Math.min(1, value))
  const auto = pct >= 0.95 ? 'danger' : pct >= 0.85 ? 'warning' : 'accent'
  const color = { accent: 'var(--accent-400)', highlight: 'var(--highlight-500)', success: 'var(--success)', warning: 'var(--warning)', danger: 'var(--danger)' }[tone ?? auto]
  return (
    <div className={s.meter} role="meter" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(pct * 100)} aria-label={label}>
      <div className={s.meterFill} style={{ width: `${pct * 100}%`, background: color }} />
    </div>
  )
}

/* Empty state */
export function EmptyState({ icon, title, children, action }: { icon?: ReactNode; title: string; children?: ReactNode; action?: ReactNode }) {
  return (
    <div className={s.empty}>
      {icon && <div className={s.emptyIcon}>{icon}</div>}
      <div className={s.emptyTitle}>{title}</div>
      {children && <div className={s.emptyText}>{children}</div>}
      {action}
    </div>
  )
}

/* Tooltip */
export function Tip({ content, children, side = 'top' }: { content: ReactNode; children: ReactNode; side?: 'top' | 'bottom' | 'left' | 'right' }) {
  return (
    <Tooltip.Root delayDuration={250}>
      <Tooltip.Trigger asChild>{children}</Tooltip.Trigger>
      <Tooltip.Portal>
        <Tooltip.Content className={s.tip} side={side} sideOffset={6} collisionPadding={12}>{content}</Tooltip.Content>
      </Tooltip.Portal>
    </Tooltip.Root>
  )
}
export const TipProvider = Tooltip.Provider

/* Animated number — eases between values, respects reduced motion. */
export function AnimatedNumber({ value, format }: { value: number; format: (v: number) => string }) {
  const reduce = useReducedMotion()
  const mv = useMotionValue(value)
  const text = useTransform(mv, v => format(v))
  const first = useRef(true)
  useEffect(() => {
    if (reduce || first.current) { mv.set(value); first.current = false; return }
    const c = animate(mv, value, { duration: 0.6, ease: [0.2, 0.8, 0.2, 1] })
    return () => c.stop()
  }, [value, reduce]) // eslint-disable-line react-hooks/exhaustive-deps
  return <motion.span>{text}</motion.span>
}

/* Form controls */
export function Field({ label, htmlFor, children }: { label: string; htmlFor?: string; children: ReactNode }) {
  return <div className={s.field}><label className={s.label} htmlFor={htmlFor}>{label}</label>{children}</div>
}
export const inputClass = s.input
export const selectClass = s.select

/* Segmented control with an animated active pill */
export function Segmented<T extends string>({ value, onChange, options, label }: {
  value: T; onChange: (v: T) => void; options: { value: T; label: ReactNode; icon?: ReactNode }[]; label: string
}) {
  const [id] = useState(() => `seg-${Math.random().toString(36).slice(2)}`)
  return (
    <div className={s.segmented} role="radiogroup" aria-label={label}>
      {options.map(o => (
        <button key={o.value} role="radio" aria-checked={o.value === value} className={cx(s.segment, o.value === value && s.segmentActive)}
          onClick={() => onChange(o.value)}>
          {o.value === value && <motion.span layoutId={id} className={s.segmentPill} transition={{ type: 'spring', bounce: 0.15, duration: 0.35 }} />}
          <span className={s.segmentLabel}>{o.icon}{o.label}</span>
        </button>
      ))}
    </div>
  )
}

export { cx }
