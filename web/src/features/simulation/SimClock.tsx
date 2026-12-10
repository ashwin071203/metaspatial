import { useState } from 'react'
import * as Dropdown from '@radix-ui/react-dropdown-menu'
import * as Dialog from '@radix-ui/react-dialog'
import { Check, ChevronDown, Pause, Play, RotateCcw, SkipForward } from 'lucide-react'
import { useWorkspace } from '@/app/workspace'
import { fmt } from '@/lib/format'
import { P } from '@/lib/permissions'
import { Button, Tip, cx } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import { speedLabel, useSimNow, useSimLive, type LinkStatus } from './live'
import { useSimulationControl } from './useSimulationLink'
import s from './simulation.module.css'

const LINK_TEXT: Record<LinkStatus, string> = {
  connecting: 'Connecting to the live simulation…',
  live: 'Live: updates are pushed from the simulation engine.',
  reconnecting: 'Connection lost. Reconnecting…',
  offline: 'Offline: live updates are unavailable. Data refreshes when you navigate.',
}

export function SimClock() {
  const { ctx, can } = useWorkspace()
  const state = useSimLive(st => st.state)
  const link = useSimLive(st => st.link)
  const now = useSimNow()
  const control = useSimulationControl(ctx.workspaceId)
  const [confirmReset, setConfirmReset] = useState(false)
  const canRun = can(P.simulationRun)
  const running = state?.running ?? false
  const busy = control.isPending

  const shown = now ?? Date.parse(ctx.simulationTime)
  const status = link !== 'live' && link !== 'connecting' ? 'offline' : running ? 'running' : 'paused'
  const statusText = status === 'offline' ? (link === 'reconnecting' ? 'Reconnecting' : 'Offline') : running ? speedLabel(state!.speed) : 'Paused'

  const run = (body: Parameters<typeof control.mutate>[0], done?: string, after?: () => void) =>
    control.mutate(body, { onSuccess: () => { if (done) toast.success(done); after?.() } })

  return (
    <div className={s.clock} data-status={status}>
      <Tip content={<>Simulation clock (IST). {LINK_TEXT[link]}</>}>
        <span className={s.clockFace} aria-live="off">
          <span className={s.statusDot} aria-hidden />
          <span className={cx('mono', s.time)}>{fmt.dateTime(new Date(shown).toISOString())}</span>
          <span className={s.statusText}>{statusText}</span>
        </span>
      </Tip>

      {canRun && state && (
        <>
          <Button variant="ghost" size="sm" iconOnly disabled={busy}
            aria-label={running ? 'Pause simulation' : 'Run simulation'}
            icon={running ? <Pause size={14} /> : <Play size={14} />}
            onClick={() => run(running ? { action: 'pause' } : { action: 'play' })} />
          <Dropdown.Root>
            <Dropdown.Trigger asChild>
              <Button variant="ghost" size="sm" iconOnly aria-label="Simulation options" icon={<ChevronDown size={14} />} disabled={busy} />
            </Dropdown.Trigger>
            <Dropdown.Portal>
              <Dropdown.Content className={s.menu} align="end" sideOffset={6}>
                <div className={cx('eyebrow', s.menuLabel)}>Speed</div>
                {state.allowedSpeeds.map(sp => (
                  <Dropdown.Item key={sp} className={s.menuItem} onSelect={() => run({ action: 'speed', speed: sp })}>
                    <span className={s.menuGrow}>{speedLabel(sp)}</span>
                    <span className={s.menuMeta}>{describeSpeed(sp)}</span>
                    {sp === state.speed ? <Check size={14} color="var(--highlight-500)" /> : <span style={{ width: 14 }} />}
                  </Dropdown.Item>
                ))}
                <div className={s.menuSep} />
                <div className={cx('eyebrow', s.menuLabel)}>Step {running && <span className={s.menuMeta}>· pause first</span>}</div>
                <Dropdown.Item className={s.menuItem} disabled={running} onSelect={() => run({ action: 'step', stepMinutes: 60 })}>
                  <SkipForward size={14} /> <span className={s.menuGrow}>Advance 1 hour</span>
                </Dropdown.Item>
                <Dropdown.Item className={s.menuItem} disabled={running} onSelect={() => run({ action: 'step', stepMinutes: 1440 })}>
                  <SkipForward size={14} /> <span className={s.menuGrow}>Advance 1 day</span>
                </Dropdown.Item>
                <div className={s.menuSep} />
                <Dropdown.Item className={cx(s.menuItem, s.danger)} onSelect={() => setConfirmReset(true)}>
                  <RotateCcw size={14} /> <span className={s.menuGrow}>Reset to baseline…</span>
                </Dropdown.Item>
              </Dropdown.Content>
            </Dropdown.Portal>
          </Dropdown.Root>
        </>
      )}

      <Dialog.Root open={confirmReset} onOpenChange={setConfirmReset}>
        <Dialog.Portal>
          <Dialog.Overlay className={s.overlay} />
          <Dialog.Content className={s.dialog}>
            <Dialog.Title className={s.dialogTitle}>Reset the simulation?</Dialog.Title>
            <Dialog.Description className={s.dialogText}>
              Stock, fleet and shipments return to the baseline captured
              {state?.baselineTime ? <> at <strong className="mono">{fmt.dateTime(state.baselineTime)}</strong></> : ' when the workspace was seeded'}.
              The activity history is cleared for everyone in this workspace. The reset is recorded in the audit log.
            </Dialog.Description>
            <div className={s.dialogActions}>
              <Dialog.Close asChild><Button variant="ghost">Cancel</Button></Dialog.Close>
              <Button variant="danger" disabled={busy} loading={busy} onClick={() => run({ action: 'reset' }, 'Simulation reset to baseline', () => setConfirmReset(false))}>Reset simulation</Button>
            </div>
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>
    </div>
  )
}

/** Speed is simulated seconds per real second, i.e. simulated minutes per real minute. */
function describeSpeed(speed: number) {
  const hours = speed / 60
  return hours < 24 ? `${hours} h per real min` : `${+(hours / 24).toFixed(1)} days per real min`
}
