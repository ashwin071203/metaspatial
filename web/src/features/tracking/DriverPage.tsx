import { useEffect, useState } from 'react'
import { useLocation } from 'react-router'
import { useQuery } from '@tanstack/react-query'
import { LinkIcon, MapPin, Square } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { Badge, Button, EmptyState, Skeleton } from '@/components/ui'
import { AuthLayout, FormError } from '@/features/auth/AuthLayout'
import { ago } from './gps'
import { driverApi, useDriverSharing, type DriverTrip } from './useDriverSharing'
import s from './tracking.module.css'

/** The page a driver opens from the dispatcher's link: no account, one trip, and nothing is shared until they press Start. */
export default function DriverPage() {
  const token = useLocation().hash.slice(1)
  return <AuthLayout key={token}><Trip token={token} /></AuthLayout>
}

function Trip({ token }: { token: string }) {
  const q = useQuery({ queryKey: ['driver-trip', token], queryFn: () => driverApi<DriverTrip>(token, '/trip'), staleTime: Infinity })
  const { state, start, stop } = useDriverSharing(token)
  const [, tick] = useState(0)
  useEffect(() => {
    const id = window.setInterval(() => tick(n => n + 1), 10_000)
    return () => window.clearInterval(id)
  }, [])

  if (q.isPending) return <><Skeleton h={22} w="60%" /><Skeleton h={140} /></>
  if (q.error) return (
    <EmptyState icon={<LinkIcon size={20} />} title="This link can't be used" action={<Button onClick={() => void q.refetch()}>Try again</Button>}>{errorMessage(q.error)}</EmptyState>
  )
  if (state.ended) return <EmptyState icon={<MapPin size={20} />} title="Location sharing is off">{state.ended}</EmptyState>

  const t = q.data
  return (
    <>
      <div>
        <div className="eyebrow">{t.company}</div>
        <h2 style={{ marginTop: 8 }}>Trip {t.number}</h2>
      </div>
      <dl className={s.trip}>
        <div><dt>From</dt><dd>{t.fromName}</dd></div>
        <div><dt>To</dt><dd>{t.toName}</dd></div>
        <div><dt>Truck</dt><dd>{t.vehicleRegistration}</dd></div>
        <div><dt>Expected</dt><dd>{fmt.short(t.eta)}</dd></div>
      </dl>

      {state.problem && <FormError>{state.problem}</FormError>}

      {state.on ? (
        <>
          <div className={s.status} role="status">
            <Badge tone="success" dot pulse>Sharing your location</Badge>
            <span>{state.sentAt ? `Last sent ${ago(state.sentAt)}` : 'Finding your position…'}
              {state.accuracyM !== null && ` · accurate to ${fmt.number(Math.round(state.accuracyM))} m`}
              {state.queued > 0 && ` · ${state.queued} waiting to send`}</span>
          </div>
          <p className={s.note}><strong>Keep this page open with the screen on.</strong> Sharing pauses if you lock the phone or switch to another app. Set it up before you drive, and do not use the phone while driving.</p>
          <Button className={s.big} icon={<Square size={15} />} onClick={() => void stop()}>Stop sharing</Button>
        </>
      ) : (
        <>
          <p className={s.note}>
            {t.company} is asking to see where this truck is during this trip. Your position, speed and direction are sent every 15 seconds, only
            while sharing is on. It ends when the delivery is recorded, you can stop at any time, and the positions are deleted after {t.retentionDays} days.
          </p>
          <Button variant="primary" className={s.big} loading={state.busy} icon={<MapPin size={16} />} onClick={() => void start()}>Start sharing my location</Button>
        </>
      )}
    </>
  )
}
