import { useMemo } from 'react'
import { useQuery } from '@tanstack/react-query'
import { useParams } from 'react-router'
import { api, ws } from '@/lib/api'
import type { NetworkSnapshot } from '@/lib/types'
import { project } from '@/features/twin/geo'
import { useTwin } from '@/features/twin/store'

/** The route the selected truck has actually driven, in map units; empty unless it has GPS. */
export function useRoute(data: NetworkSnapshot): [number, number][] {
  const { workspaceId = '' } = useParams()
  const selection = useTwin(st => st.selection)
  const id = selection?.kind === 'shipment' ? selection.id : ''
  const gps = data.shipments.find(x => x.id === id)?.gps
  const q = useQuery({
    queryKey: ['ws', workspaceId, 'route', id], enabled: !!gps, refetchInterval: gps?.sharing ? 60_000 : false,
    queryFn: () => api<{ latitude: number; longitude: number }[]>(ws(workspaceId, `/logistics/shipments/${id}/route`)),
  })
  // Ends at the latest position, so the line never lags behind the truck between refreshes.
  return useMemo(() => (gps && q.data ? [...q.data, gps].map(p => project(p.latitude, p.longitude)) : []), [gps, q.data])
}
