/**
 * Same validated pair as the Scenario Studio chart (lightness band, chroma, CVD separation and contrast on the dark surface):
 * lime for what actually sold, pink for what the model predicted. The interval is the forecast hue at low opacity, and the
 * backtest is dashed, so the three forecast layers differ by more than colour.
 */
export const SERIES = { actual: '#7FAE1A', forecast: '#F2557F' } as const
