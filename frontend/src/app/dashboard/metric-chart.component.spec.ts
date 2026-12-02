import { describe, expect, it } from 'vitest';
import { ReadingAggregation } from './dashboard.models';
import { buildTrendSeries } from './metric-chart.component';

function aggregation(overrides: Partial<ReadingAggregation>): ReadingAggregation {
  return {
    source: 'weakapp',
    name: null,
    type: null,
    bucketStart: null,
    metricKey: null,
    count: 1,
    sum: null,
    average: null,
    minimum: null,
    maximum: null,
    trueCount: null,
    falseCount: null,
    trueRate: null,
    ...overrides,
  };
}

describe('buildTrendSeries', () => {
  it('combines per-source buckets with count-weighted averages', () => {
    const series = buildTrendSeries(
      [
        aggregation({
          source: 'source-a',
          bucketStart: '2026-11-22T00:00:00.000Z',
          average: 10,
          count: 1,
        }),
        aggregation({
          source: 'source-b',
          bucketStart: '2026-11-22T00:00:00.000Z',
          average: 30,
          count: 3,
        }),
        aggregation({
          source: 'source-a',
          bucketStart: '2026-11-24T00:00:00.000Z',
          average: 50,
          count: 2,
        }),
      ],
      'CO2',
      'all',
    );

    expect(series.values).toEqual([25, null, 50]);
    expect(series.points.map((point) => point.bucketStart)).toEqual([
      '2026-11-22T00:00:00.000Z',
      '2026-11-23T00:00:00.000Z',
      '2026-11-24T00:00:00.000Z',
    ]);
  });

  it('weights boolean detection rates and preserves missing buckets as gaps', () => {
    const series = buildTrendSeries(
      [
        aggregation({
          source: 'source-a',
          bucketStart: '2026-11-22T00:00:00.000Z',
          trueRate: 0.2,
          count: 1,
        }),
        aggregation({
          source: 'source-b',
          bucketStart: '2026-11-22T00:00:00.000Z',
          trueRate: 0.8,
          count: 3,
        }),
        aggregation({
          source: 'source-a',
          bucketStart: '2026-11-24T00:00:00.000Z',
          trueRate: null,
          count: 2,
        }),
      ],
      'MOTION_DETECTED',
      'all',
    );

    expect(series.values).toEqual([65, null, null]);
  });
});
