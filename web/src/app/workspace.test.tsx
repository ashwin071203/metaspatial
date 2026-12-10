import { render, screen } from '@testing-library/react'
import { WorkspaceProvider, useWorkspace } from './workspace'
import type { WorkspaceContext } from '@/lib/types'

const ctx: WorkspaceContext = {
  workspaceId: 'w', workspaceName: 'W', organizationId: 'o', organizationName: 'O', currency: 'INR', simulationTime: '2026-10-01T00:30:00Z',
  isSimulated: true, roleKey: 'viewer', roleName: 'Viewer', approvalLimit: 0, permissions: ['inventory.read'],
}

function Probe() {
  const { can } = useWorkspace()
  return <span>{can('inventory.read') ? 'read' : 'no-read'}|{can('members.manage') ? 'manage' : 'no-manage'}</span>
}

it('exposes permission checks from the workspace context', () => {
  render(<WorkspaceProvider ctx={ctx}><Probe /></WorkspaceProvider>)
  expect(screen.getByText('read|no-manage')).toBeInTheDocument()
})
