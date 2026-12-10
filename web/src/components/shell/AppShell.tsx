import { useEffect, useRef, useState } from 'react'
import { NavLink, Outlet, useLocation, useNavigate, useParams } from 'react-router'
import * as Dropdown from '@radix-ui/react-dropdown-menu'
import { AnimatePresence, motion } from 'motion/react'
import { useQueryClient } from '@tanstack/react-query'
import { Building2, Check, ChevronsUpDown, KeyRound, LogOut, Menu, PanelLeftClose, PanelLeftOpen, Search } from 'lucide-react'
import { useWorkspace } from '@/app/workspace'
import { useUi } from '@/app/ui-store'
import { api } from '@/lib/api'
import { fmt } from '@/lib/format'
import { P } from '@/lib/permissions'
import { useMe } from '@/lib/queries'
import { Badge, Button, Tip, cx, inputClass } from '@/components/ui'
import { SimClock } from '@/features/simulation/SimClock'
import { useSimulationLink } from '@/features/simulation/useSimulationLink'
import { ApprovalsCount } from '@/features/approvals/ApprovalsCount'
import { ChangePasswordDialog } from '@/features/auth/ChangePasswordDialog'
import { Logo } from './Logo'
import { NAV, findNav } from './nav'
import s from './shell.module.css'

export function AppShell() {
  const { ctx, can } = useWorkspace()
  useSimulationLink(ctx.workspaceId, can(P.networkRead))
  const { sidebarCollapsed, mobileNavOpen, setMobileNav } = useUi()
  const location = useLocation()
  useEffect(() => setMobileNav(false), [location.pathname, setMobileNav])

  return (
    <div className={cx(s.shell, sidebarCollapsed && s.collapsed)}>
      <Sidebar />
      <AnimatePresence>
        {mobileNavOpen && (
          <motion.div className={s.backdrop} initial={{ opacity: 0 }} animate={{ opacity: 1 }} exit={{ opacity: 0 }} onClick={() => setMobileNav(false)} />
        )}
      </AnimatePresence>
      <div className={s.main}>
        <Topbar />
        <main className={s.content} id="main">
          <AnimatePresence mode="wait">
            <motion.div key={location.pathname.split('/').slice(0, 4).join('/')} style={{ height: '100%' }}
              initial={{ opacity: 0, y: 6 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -4 }}
              transition={{ duration: 0.2, ease: [0.2, 0.8, 0.2, 1] }}>
              <Outlet />
            </motion.div>
          </AnimatePresence>
        </main>
      </div>
    </div>
  )
}

function Sidebar() {
  const { can, ctx } = useWorkspace()
  const { sidebarCollapsed, toggleSidebar, mobileNavOpen } = useUi()
  return (
    <aside className={cx(s.sidebar, mobileNavOpen && s.sidebarOpen)} aria-label="Primary">
      <div className={s.brand}><span className={s.brandMark}><Logo /></span><span className={s.brandName}>METASPATIAL</span></div>
      <motion.nav className={s.navScroll} layoutScroll>
        {NAV.map(section => {
          const items = section.items.filter(i => can(i.permission) && (ctx.isSimulated || !i.simulatedOnly))
          if (!items.length) return null
          return (
            <div key={section.label} className={s.section}>
              <div className={cx('eyebrow', s.sectionLabel)}>{section.label}</div>
              {items.map(item => {
                const link = (
                  <NavLink key={item.to} to={item.to} className={({ isActive }) => cx(s.navLink, isActive && s.navActive)}>
                    {({ isActive }) => (
                      <>
                        {isActive && <motion.span layoutId="nav-indicator" className={s.navIndicator} transition={{ type: 'spring', bounce: 0.12, duration: 0.4 }} />}
                        <item.icon size={17} className={s.navIcon} aria-hidden />
                        <span className={s.navLabel}>{item.label}</span>
                        {item.to === 'approvals' && <ApprovalsCount className={s.navCount} />}
                      </>
                    )}
                  </NavLink>
                )
                // The tooltip trigger wraps a plain element: Radix's Slot cannot merge NavLink's function className.
                return sidebarCollapsed ? <Tip key={item.to} side="right" content={item.label}><div className={s.tipWrap}>{link}</div></Tip> : link
              })}
            </div>
          )
        })}
      </motion.nav>
      <div className={s.sideFooter}>
        {ctx.isSimulated ? (
          <div className={s.simNote}>
            <Badge tone="live" dot>Sim</Badge>
            <span className={s.simLong}>{ctx.sharedDemo
              ? 'Shared demo of a fictional company: operations are simulated, and people, roles and master data are read-only so every visitor gets the same demo.'
              : 'Demo workspace: all operations are simulated and do not represent real enterprise activity.'}</span>
            <span className={s.simShort}>Simulated data</span>
          </div>
        ) : (
          <div className={s.simNote}>
            <Badge tone="success" dot>Live</Badge>
            <span className={s.simLong}>Records in this workspace are your organization's own data, in real time.</span>
            <span className={s.simShort}>Live data</span>
          </div>
        )}
        <Button variant="ghost" size="sm" iconOnly className={cx(s.collapseBtn, s.desktopOnly)} onClick={toggleSidebar}
          aria-label={sidebarCollapsed ? 'Expand sidebar' : 'Collapse sidebar'}
          icon={sidebarCollapsed ? <PanelLeftOpen size={16} /> : <PanelLeftClose size={16} />} />
      </div>
    </aside>
  )
}

function Topbar() {
  const { ctx, can } = useWorkspace()
  const { setMobileNav } = useUi()
  const location = useLocation()
  const segment = location.pathname.split('/')[3] ?? 'twin'
  const current = findNav(segment)

  return (
    <header className={s.topbar}>
      <Button variant="ghost" iconOnly className={s.mobileOnly} onClick={() => setMobileNav(true)} aria-label="Open navigation" icon={<Menu size={18} />} />
      <nav className={s.crumbs} aria-label="Breadcrumb">
        <span>{ctx.organizationName}</span><span aria-hidden>/</span><strong>{current?.label ?? 'Workspace'}</strong>
      </nav>
      <div className={s.spacer} />
      {can(P.inventoryRead) && <GlobalSearch />}
      {ctx.isSimulated && <SimClock />}
      <WorkspaceSwitcher />
      <UserMenu />
    </header>
  )
}

function GlobalSearch() {
  const navigate = useNavigate()
  const { workspaceId } = useParams()
  const [q, setQ] = useState('')
  const ref = useRef<HTMLInputElement>(null)
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === '/' && !(e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement)) { e.preventDefault(); ref.current?.focus() }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [])
  return (
    <form className={s.search} role="search" onSubmit={e => {
      e.preventDefault()
      if (q.trim()) navigate(`/w/${workspaceId}/inventory?search=${encodeURIComponent(q.trim())}`)
    }}>
      <Search size={14} className={s.searchIcon} />
      <input ref={ref} className={inputClass} placeholder="Search SKUs and products" value={q} onChange={e => setQ(e.target.value)} aria-label="Search SKUs and products" />
      <kbd className={s.kbd}>/</kbd>
    </form>
  )
}

function WorkspaceSwitcher() {
  const { ctx } = useWorkspace()
  const { data: me } = useMe()
  const navigate = useNavigate()
  return (
    <Dropdown.Root>
      <Dropdown.Trigger className={cx(s.trigger, s.wsTrigger, s.desktopOnly)} aria-label="Switch workspace">
        <Building2 size={16} color="var(--accent-300)" />
        <span className={s.wsName}>{ctx.workspaceName}</span>
        <ChevronsUpDown size={14} color="var(--muted)" />
      </Dropdown.Trigger>
      <Dropdown.Portal>
        <Dropdown.Content className={s.menu} align="end" sideOffset={6}>
          <div className={cx('eyebrow', s.menuLabel)}>Workspaces</div>
          {me?.memberships.map(m => (
            <Dropdown.Item key={m.workspaceId} className={s.menuItem} onSelect={() => navigate(`/w/${m.workspaceId}/twin`)}>
              <div style={{ flex: 1 }}>
                <div>{m.workspaceName}</div>
                <div className={s.menuMeta}>{m.organizationName} · {m.roleName}</div>
              </div>
              {m.workspaceId === ctx.workspaceId && <Check size={14} color="var(--highlight-500)" />}
            </Dropdown.Item>
          ))}
        </Dropdown.Content>
      </Dropdown.Portal>
    </Dropdown.Root>
  )
}

function UserMenu() {
  const { ctx } = useWorkspace()
  const { data: me } = useMe()
  const qc = useQueryClient()
  const navigate = useNavigate()
  const [changing, setChanging] = useState(false)
  const initials = (me?.displayName ?? '?').split(' ').map(p => p[0]).slice(0, 2).join('')
  const signOut = async () => {
    await api('/auth/logout', { method: 'POST' }).catch(() => undefined)
    qc.clear()
    navigate('/login', { replace: true })
  }
  return (
    <>
    <Dropdown.Root>
      <Dropdown.Trigger className={s.trigger} aria-label="Account menu">
        <span className={s.avatar}>{initials}</span>
        <span className={s.who}><div className={s.whoName}>{me?.displayName}</div><div className={s.whoRole}>{ctx.roleName}</div></span>
      </Dropdown.Trigger>
      <Dropdown.Portal>
        <Dropdown.Content className={s.menu} align="end" sideOffset={6}>
          <div className={s.menuLabel}>
            <div style={{ fontWeight: 600 }}>{me?.displayName}</div>
            <div className={s.menuMeta}>{me?.email}</div>
            <div style={{ marginTop: 8 }}><Badge tone="info">{ctx.roleName}</Badge></div>
            {ctx.approvalLimit > 0 && <div className={s.menuMeta} style={{ marginTop: 6 }}>Approval limit {fmt.inr(ctx.approvalLimit)}</div>}
          </div>
          <div className={s.menuSep} />
          <Dropdown.Item className={s.menuItem} onSelect={() => setChanging(true)}><KeyRound size={15} /> Change password</Dropdown.Item>
          <Dropdown.Item className={s.menuItem} onSelect={signOut}><LogOut size={15} /> Sign out</Dropdown.Item>
        </Dropdown.Content>
      </Dropdown.Portal>
    </Dropdown.Root>
    <ChangePasswordDialog open={changing} onOpenChange={setChanging} />
    </>
  )
}
