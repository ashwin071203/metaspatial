import { arc, project, quad } from './geo'

describe('network projection', () => {
  it('places Hyderabad north of Chennai and Coimbatore west of Chennai', () => {
    const [chnX, chnZ] = project(12.9675, 79.9419)
    const [, hydZ] = project(17.2403, 78.4294)
    const [cbeX] = project(11.051, 77.0844)
    expect(hydZ).toBeLessThan(chnZ) // north is -z
    expect(cbeX).toBeLessThan(chnX)
  })
  it('quadratic curve passes through its endpoints', () => {
    const a: [number, number] = [0, 0], b: [number, number] = [10, 0], c: [number, number] = [5, 5]
    expect(quad(a, c, b, 0)).toEqual(a)
    expect(quad(a, c, b, 1)).toEqual(b)
  })
  it('raises longer lanes higher', () => {
    expect(arc([0, 0], [30, 0]).height).toBeGreaterThan(arc([0, 0], [10, 0]).height)
  })
})
