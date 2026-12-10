import { Fragment, useEffect, useMemo, useState } from 'react'
import { useParams } from 'react-router'
import { motion } from 'motion/react'
import { Lock, Save, UserPlus, Users } from 'lucide-react'
import { useAssignRole, useMembers, usePermissionCatalog, useRoles, useUpdateRole } from '@/lib/queries'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { useWorkspace } from '@/app/workspace'
import { useMe } from '@/lib/queries'
import { P } from '@/lib/permissions'
import type { Role } from '@/lib/types'
import { Badge, Button, EmptyState, Skeleton, Tip, cx, inputClass, selectClass } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import t from '@/components/table/table.module.css'
import { InviteDialog, LinkDialog, MemberActions, PendingInvitations, type SharedLink } from './MemberDialogs'
import s from './admin.module.css'

export default function AdminPage() {
  const [tab, setTab] = useState<'members' | 'roles'>('members')
  return (
    <div className={t.page}>
      <header className={t.header}>
        <div>
          <div className="eyebrow">Govern</div>
          <h1 style={{ marginTop: 6 }}>Members & roles</h1>
          <p>Who can do what in this workspace. Every change is enforced by the server and recorded in the audit trail.</p>
        </div>
      </header>
      <div className={s.tabs} role="tablist">
        {(['members', 'roles'] as const).map(k => (
          <button key={k} role="tab" aria-selected={tab === k} className={cx(s.tab, tab === k && s.tabActive)} onClick={() => setTab(k)}>
            {k === 'members' ? 'Members' : 'Roles & permissions'}
            {tab === k && <motion.span layoutId="admin-tab" className={s.tabLine} />}
          </button>
        ))}
      </div>
      {tab === 'members' ? <Members /> : <RolesMatrix />}
    </div>
  )
}

function Members() {
  const { workspaceId = '' } = useParams()
  const { can } = useWorkspace()
  const { data: me } = useMe()
  const members = useMembers(workspaceId)
  const roles = useRoles(workspaceId)
  const assign = useAssignRole(workspaceId)
  const manage = can(P.membersManage)
  const [inviting, setInviting] = useState(false)
  const [link, setLink] = useState<SharedLink | null>(null)
  const cols = manage ? 4 : 3

  if (members.error) return <EmptyState title="Could not load members">{errorMessage(members.error)}</EmptyState>
  return (
    <>
    {manage && (
      <div className={s.toolbar}>
        <p>People join with an invitation link you share with them; no email server is needed.</p>
        <Button variant="primary" icon={<UserPlus size={14} />} disabled={!roles.data} onClick={() => setInviting(true)}>Invite someone</Button>
      </div>
    )}
    <div className={t.wrap}>
      <table className={t.table}>
        <thead><tr><th>Member</th><th>Role</th><th>Joined</th>{manage && <th aria-label="Actions" />}</tr></thead>
        <tbody>
          {members.isPending ? Array.from({ length: 6 }).map((_, i) => <tr key={i}><td colSpan={cols}><Skeleton h={14} /></td></tr>) : members.data.map(m => {
            const self = m.userId === me?.userId
            return (
              <tr key={m.memberId}>
                <td>
                  <div className={s.who}>
                    <span className={s.av}>{m.displayName.split(' ').map(p => p[0]).slice(0, 2).join('')}</span>
                    <div className={t.product}><span>{m.displayName} {self && <Badge tone="info">You</Badge>}</span><small className="mono">{m.email}</small></div>
                  </div>
                </td>
                <td>
                  {manage && !self ? (
                    <select className={cx(selectClass, s.roleSelect)} value={m.roleId} disabled={assign.isPending} aria-label={`Role for ${m.displayName}`}
                      onChange={e => assign.mutate({ memberId: m.memberId, roleId: e.target.value }, {
                        onSuccess: r => toast.success('Role updated', `${r.displayName} is now ${r.roleName}.`),
                      })}>
                      {roles.data?.map(r => <option key={r.id} value={r.id}>{r.name}</option>)}
                    </select>
                  ) : (
                    <Tip content={self ? 'You cannot change your own role.' : 'Requires the members.manage permission.'}>
                      <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}><Badge tone="neutral">{m.roleName}</Badge>{manage && <Lock size={12} color="var(--faint)" />}</span>
                    </Tip>
                  )}
                </td>
                <td className="muted">{new Date(m.joinedAt).toLocaleDateString('en-IN', { day: '2-digit', month: 'short', year: 'numeric' })}</td>
                {manage && <td className={s.rowActions}>{!self && <MemberActions workspaceId={workspaceId} member={m} onLink={setLink} />}</td>}
              </tr>
            )
          })}
        </tbody>
      </table>
      {members.data?.length === 0 && <EmptyState icon={<Users size={20} />} title="No members yet" />}
    </div>
    {manage && <PendingInvitations workspaceId={workspaceId} onLink={setLink} />}
    {manage && roles.data && <InviteDialog workspaceId={workspaceId} roles={roles.data} open={inviting} onOpenChange={setInviting} onCreated={setLink} />}
    <LinkDialog link={link} onClose={() => setLink(null)} />
    </>
  )
}

function RolesMatrix() {
  const { workspaceId = '' } = useParams()
  const { can } = useWorkspace()
  const roles = useRoles(workspaceId)
  const catalog = usePermissionCatalog(workspaceId)
  const update = useUpdateRole(workspaceId)
  const editable = can(P.rolesManage)
  const [draft, setDraft] = useState<Record<string, { permissions: Set<string>; approvalLimit: number }>>({})

  useEffect(() => {
    if (roles.data) setDraft(Object.fromEntries(roles.data.map(r => [r.id, { permissions: new Set(r.permissions), approvalLimit: r.approvalLimit }])))
  }, [roles.data])

  const modules = useMemo(() => {
    const m = new Map<string, { key: string; description: string }[]>()
    catalog.data?.forEach(p => m.set(p.module, [...(m.get(p.module) ?? []), p]))
    return [...m.entries()]
  }, [catalog.data])

  const isDirty = (r: Role) => {
    const d = draft[r.id]
    if (!d) return false
    return d.approvalLimit !== r.approvalLimit || d.permissions.size !== r.permissions.length || r.permissions.some(p => !d.permissions.has(p))
  }

  const toggle = (roleId: string, key: string) => setDraft(d => {
    const next = new Set(d[roleId].permissions)
    if (next.has(key)) next.delete(key); else next.add(key)
    return { ...d, [roleId]: { ...d[roleId], permissions: next } }
  })

  if (roles.error || catalog.error) return <EmptyState title="Could not load roles">{errorMessage(roles.error ?? catalog.error)}</EmptyState>
  if (roles.isPending || catalog.isPending || !Object.keys(draft).length) return <Skeleton h={420} />

  return (
    <div className={t.wrap} style={{ maxHeight: 'calc(100vh - 260px)' }}>
      <table className={s.matrix}>
        <thead>
          <tr>
            <th>Permission</th>
            {roles.data.map(r => (
              <th key={r.id} className={cx(isDirty(r) && s.dirty)}>
                <div className={s.roleHead}>
                  <Tip content={<>{r.description}<div style={{ marginTop: 6 }}>{r.memberCount} member(s)</div></>}><span className={s.roleName}>{r.name}</span></Tip>
                  {r.key === 'admin' ? <Badge tone="neutral">Protected</Badge> : (
                    <input className={cx(inputClass, s.limit, 'mono')} type="number" min={0} step={50000} disabled={!editable}
                      aria-label={`${r.name} approval limit`} title="Approval limit (INR)" value={draft[r.id].approvalLimit}
                      onChange={e => setDraft(d => ({ ...d, [r.id]: { ...d[r.id], approvalLimit: Math.max(0, Number(e.target.value)) } }))} />
                  )}
                  {editable && r.key !== 'admin' && (
                    <Button size="sm" variant={isDirty(r) ? 'primary' : 'ghost'} disabled={!isDirty(r)} loading={update.isPending && update.variables?.roleId === r.id}
                      icon={<Save size={12} />} onClick={() => update.mutate(
                        { roleId: r.id, permissions: [...draft[r.id].permissions], approvalLimit: draft[r.id].approvalLimit },
                        { onSuccess: x => toast.success('Role saved', `${x.name}: ${x.permissions.length} permissions, limit ${fmt.inr(x.approvalLimit)}.`) })}>
                      Save
                    </Button>
                  )}
                </div>
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {modules.map(([module, perms]) => (
            <Fragment key={module}>
              <tr className={s.moduleRow}><td colSpan={roles.data.length + 1}>{module}</td></tr>
              {perms.map(p => (
                <tr key={p.key}>
                  <td><div className={s.perm}><span>{p.description}</span><small className="mono">{p.key}</small></div></td>
                  {roles.data.map(r => (
                    <td key={r.id}>
                      <input type="checkbox" className={s.check} checked={draft[r.id].permissions.has(p.key)}
                        disabled={!editable || r.key === 'admin'} onChange={() => toggle(r.id, p.key)}
                        aria-label={`${r.name}: ${p.description}`} />
                    </td>
                  ))}
                </tr>
              ))}
            </Fragment>
          ))}
        </tbody>
      </table>
    </div>
  )
}
