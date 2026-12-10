import { AnimatePresence, motion } from 'motion/react'
import { fmt } from '@/lib/format'
import { useSimLive } from '@/features/simulation/live'
import { useTwin } from './store'
import s from './twin.module.css'

const VISIBLE = 3

/** The latest simulation events pushed while watching the twin; clicking one focuses the site or shipment involved. */
export function LiveTicker() {
  const recent = useSimLive(st => st.recent)
  const select = useTwin(st => st.select)
  const items = recent.filter(e => e.kind !== 'ClockReset').slice(0, VISIBLE)
  return (
    <div className={s.ticker} aria-live="polite" aria-label="Live simulation events">
      <AnimatePresence initial={false}>
        {items.map(e => (
          <motion.button key={e.id} layout className={s.tickerItem} data-severity={e.severity}
            initial={{ opacity: 0, x: -12 }} animate={{ opacity: 1, x: 0 }} exit={{ opacity: 0, x: -12 }} transition={{ duration: 0.25 }}
            onClick={() => {
              if (e.shipmentId) select({ kind: 'shipment', id: e.shipmentId })
              else if (e.warehouseId) select({ kind: 'warehouse', id: e.warehouseId })
            }}>
            <span className={s.tickerTime}>{fmt.time(e.occurredAt)}</span>
            <span className={s.tickerTitle}>{e.title}</span>
          </motion.button>
        ))}
      </AnimatePresence>
    </div>
  )
}
