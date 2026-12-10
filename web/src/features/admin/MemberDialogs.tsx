import { useState } from 'react'
import { Check, Copy, KeyRound, RotateCw, UserPlus, UserX, XCircle } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import type { Invitation, Member, Role } from '@/lib/types'
import { Badge, Button, EmptyState, Field, Skeleton, Tip, inputClass, selectClass, type Tone } from '@/components/ui'
import { Modal } from '@/components/ui/Modal'
import { toast } from '@/components/ui/toast'
import { FormError } from '@/features/auth/AuthLayout'
import { useInvitations, useInvite, useRemoveMember, useRenewInvitation, useResetLink, useRevokeInvitation } from '@/features/auth/api'
import t from '@/components/table/table.module.css'
import s from './admin.module.css'

/** A one-time link to hand to someone. The server stores only a hash, so it cannot be shown again. */
export interface SharedLink { title: string; who: string; path: string; expiresAt: string; purpose: string }

export function LinkDialog({ link, onClose }: { link: SharedLink | null; onClose: () => void }) {
  const [copied, setCopied] = useState(false)
  const url = link ? `${window.location.origin}${link.path}` : ''
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(url)
      setCopied(true)
      setTimeout(() => setCopied(false), 2000)
    } catch {
      toast.error('Could not copy', 'Select the link and copy it manually.')
    }
  }
  return (
    <Modal open={!!link} onOpenChange={o => { if (!o) { setCopied(false); onClose() } }} title={link?.title ?? ''} width={520}
      description={link && <>Send this link to <strong>{link.who}</strong> privately (for example by your company chat or email). {link.purpose} It works until {fmt.dateTime(link.expiresAt)}. <strong>It is shown only now</strong>; if it is lost, create a new one.</>}
      footer={<Button variant="primary" onClick={onClose}>Done</Button>}>
      <div className={s.linkRow}>
        <input className={inputClass} value={url} readOnly aria-label="Link" onFocus={e => e.currentTarget.select()} />
        <Button icon={copied ? <Check size={14} /> : <Copy size={14} />} onClick={copy}>{copied ? 'Copied' : 'Copy'}</Button>
      </div>
    </Modal>
  )
}

export function InviteDialog({ workspaceId, roles, open, onOpenChange, onCreated }: {
  workspaceId: string; roles: Role[]; open: boolean; onOpenChange: (o: boolean) => void; onCreated: (link: SharedLink) => void
}) {
  const invite = useInvite(workspaceId)
  const [email, setEmail] = useState('')
  const [name, setName] = useState('')
  const [roleId, setRoleId] = useState('')
  const role = roleId || roles.find(r => r.key === 'viewer')?.id || roles[0]?.id || ''
  const close = (o: boolean) => {
    if (!o) { setEmail(''); setName(''); setRoleId(''); invite.reset() }
    onOpenChange(o)
  }
  const ready = /.+@.+\..+/.test(email.trim()) && name.trim().length > 0 && !!role
  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    if (!ready) return
    invite.mutate({ email: email.trim(), displayName: name.trim(), roleId: role }, {
      onSuccess: r => {
        close(false)
        onCreated({ title: 'Invitation created', who: `${r.invitation.displayName} (${r.invitation.email})`, path: r.linkPath, expiresAt: r.invitation.expiresAt,
          purpose: `They will set a password and join as ${r.invitation.roleName}.` })
      },
    })
  }
  return (
    <Modal open={open} onOpenChange={close} title="Invite someone" description="They get a one-time link to create their account and join this workspace with the role you choose.">
      <form onSubmit={submit} style={{ display: 'grid', gap: 12 }} noValidate>
        {invite.error && <FormError>{errorMessage(invite.error)}</FormError>}
        <Field label="Work email" htmlFor="invite-email"><input id="invite-email" className={inputClass} type="email" value={email} onChange={e => setEmail(e.target.value)} /></Field>
        <Field label="Name" htmlFor="invite-name"><input id="invite-name" className={inputClass} value={name} onChange={e => setName(e.target.value)} /></Field>
        <Field label="Role" htmlFor="invite-role">
          <select id="invite-role" className={selectClass} value={role} onChange={e => setRoleId(e.target.value)}>
            {roles.map(r => <option key={r.id} value={r.id}>{r.name}</option>)}
          </select>
        </Field>
        <p className="muted" style={{ fontSize: 'var(--fs-xs)', margin: 0 }}>{roles.find(r => r.id === role)?.description}</p>
        <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 8, marginTop: 6 }}>
          <Button variant="ghost" type="button" onClick={() => close(false)}>Cancel</Button>
          <Button variant="primary" type="submit" icon={<UserPlus size={14} />} disabled={!ready} loading={invite.isPending}>Create invitation</Button>
        </div>
      </form>
    </Modal>
  )
}

const inviteTone: Record<Invitation['status'], Tone> = { Pending: 'info', Expired: 'warning', Revoked: 'neutral', Accepted: 'success' }

export function PendingInvitations({ workspaceId, onLink }: { workspaceId: string; onLink: (link: SharedLink) => void }) {
  const list = useInvitations(workspaceId, true)
  const renew = useRenewInvitation(workspaceId)
  const revoke = useRevokeInvitation(workspaceId)
  if (list.isPending) return <Skeleton h={60} />
  if (list.error) return <EmptyState title="Could not load invitations">{errorMessage(list.error)}</EmptyState>
  if (list.data.length === 0) return null
  return (
    <section className={s.invites} aria-label="Invitations">
      <h2 className={s.subhead}>Invitations</h2>
      <div className={t.wrap}>
        <table className={t.table}>
          <thead><tr><th>Person</th><th>Role</th><th>Status</th><th>Expires</th><th>Invited by</th><th aria-label="Actions" /></tr></thead>
          <tbody>
            {list.data.map(i => (
              <tr key={i.id}>
                <td><div className={t.product}><span>{i.displayName}</span><small className="mono">{i.email}</small></div></td>
                <td><Badge>{i.roleName}</Badge></td>
                <td><Badge tone={inviteTone[i.status]}>{i.status}</Badge></td>
                <td className="muted">{fmt.short(i.expiresAt)}</td>
                <td className="muted">{i.invitedBy}</td>
                <td className={s.rowActions}>
                  <Tip content="Create a new link (the old one stops working)">
                    <Button size="sm" variant="ghost" icon={<RotateCw size={13} />} loading={renew.isPending && renew.variables === i.id}
                      onClick={() => renew.mutate(i.id, {
                        onSuccess: r => onLink({ title: 'New invitation link', who: `${r.invitation.displayName} (${r.invitation.email})`, path: r.linkPath,
                          expiresAt: r.invitation.expiresAt, purpose: `They will join as ${r.invitation.roleName}.` }),
                      })}>New link</Button>
                  </Tip>
                  {i.status === 'Pending' && (
                    <Button size="sm" variant="ghost" icon={<XCircle size={13} />} loading={revoke.isPending && revoke.variables === i.id}
                      onClick={() => revoke.mutate(i.id, { onSuccess: () => toast.success('Invitation withdrawn', i.email) })}>Withdraw</Button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  )
}

export function MemberActions({ workspaceId, member, onLink }: { workspaceId: string; member: Member; onLink: (link: SharedLink) => void }) {
  const reset = useResetLink(workspaceId)
  const remove = useRemoveMember(workspaceId)
  const [confirming, setConfirming] = useState(false)
  return (
    <>
      <Tip content="Create a one-time password reset link for this person">
        <Button size="sm" variant="ghost" icon={<KeyRound size={13} />} loading={reset.isPending}
          onClick={() => reset.mutate(member.memberId, {
            onSuccess: r => onLink({ title: 'Password reset link', who: `${member.displayName} (${member.email})`, path: r.linkPath, expiresAt: r.expiresAt,
              purpose: 'They will choose a new password; their current password and every signed-in session stop working once they do. For safety, approving or committing spend is paused for 24 hours after the reset.' }),
          })}>Reset link</Button>
      </Tip>
      <Button size="sm" variant="ghost" icon={<UserX size={13} />} onClick={() => setConfirming(true)}>Remove</Button>
      <Modal open={confirming} onOpenChange={setConfirming} title={`Remove ${member.displayName}?`}
        description={<>They lose access to this workspace immediately. Their past actions stay in the audit trail. You can invite them again later.</>}
        footer={<>
          <Button variant="ghost" onClick={() => setConfirming(false)}>Cancel</Button>
          <Button variant="danger" loading={remove.isPending} onClick={() => remove.mutate(member.memberId, {
            onSuccess: () => { setConfirming(false); toast.success('Member removed', member.email) },
          })}>Remove member</Button>
        </>} />
    </>
  )
}
