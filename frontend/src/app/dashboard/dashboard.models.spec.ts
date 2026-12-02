import {
  DashboardFilters,
  DashboardReading,
  formatMetricValue,
  matchesDashboardFilters,
  metricValueFromPayload,
  toGraphQLFilter,
} from './dashboard.models';

describe('dashboard data helpers', () => {
  const filters: DashboardFilters = {
    location: '  Office  ',
    type: 'air_quality',
    metric: 'CO2',
    range: '24h',
  };

  it('builds API filters from the dashboard selections', () => {
    const now = new Date('2026-11-23T12:00:00.000Z');
    const apiFilter = toGraphQLFilter(filters, now);

    expect(apiFilter).toEqual({
      name: 'Office',
      type: 'air_quality',
      metricKey: 'CO2',
      from: '2026-11-22T12:00:00.000Z',
      to: '2026-11-23T12:00:00.000Z',
    });
  });

  it('matches realtime readings against the selected location, type, metric, and range', () => {
    const reading: DashboardReading = {
      id: 'reading-1',
      source: 'weakapp',
      type: 'air_quality',
      name: 'Office',
      locationName: 'Office',
      capturedAt: '2026-11-23T11:30:00.000Z',
      createdAt: '2026-11-23T11:31:00.000Z',
      payload: { __typename: 'AirQualityPayload', co2: 510 },
    };

    expect(matchesDashboardFilters(reading, filters, new Date('2026-11-23T12:00:00.000Z'))).toBe(
      true,
    );
    expect(
      matchesDashboardFilters(
        { ...reading, name: 'Kitchen' },
        filters,
        new Date('2026-11-23T12:00:00.000Z'),
      ),
    ).toBe(false);
    expect(
      matchesDashboardFilters(
        { ...reading, capturedAt: '2026-11-21T11:30:00.000Z' },
        filters,
        new Date('2026-11-23T12:00:00.000Z'),
      ),
    ).toBe(false);
  });

  it('keeps boolean metrics boolean and formats them as states', () => {
    expect(metricValueFromPayload({ motionDetected: false }, 'MOTION_DETECTED')).toBe(false);
    expect(formatMetricValue(false, 'MOTION_DETECTED')).toBe('Clear');
    expect(formatMetricValue(true, 'MOTION_DETECTED')).toBe('Detected');
  });

  it('treats nullable GraphQL payloads as missing values', () => {
    expect(metricValueFromPayload(null, 'CO2')).toBeNull();
    expect(metricValueFromPayload(undefined, 'CO2')).toBeNull();
  });
});
