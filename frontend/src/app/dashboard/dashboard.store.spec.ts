import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { DashboardApiService } from './dashboard.api';
import {
  DashboardFilters,
  DashboardSnapshot,
  LatestMetricValue,
  ProcessedReadingEvent,
} from './dashboard.models';
import { DashboardStore } from './dashboard.store';

const filters: DashboardFilters = {
  location: '',
  type: 'air_quality',
  metric: 'CO2',
  range: '24h',
};

const emptySnapshot: DashboardSnapshot = {
  readings: [],
  latestReadings: [],
  latestValues: [],
  byLocation: [],
  byType: [],
  byTime: [],
  totalCount: 0,
};

function event(overrides: Partial<ProcessedReadingEvent> = {}): ProcessedReadingEvent {
  return {
    schemaVersion: 1,
    readingId: 'reading-live-1',
    source: 'weakapp',
    type: 'air_quality',
    name: 'Office',
    locationName: 'Office',
    capturedAt: '2026-11-24T08:33:32.208Z',
    processedAt: '2026-11-24T08:33:33.208Z',
    payload: { co2: 525 },
    ...overrides,
  };
}

function deferred<T>(): { promise: Promise<T>; resolve: (value: T) => void } {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((resolvePromise) => {
    resolve = resolvePromise;
  });
  return { promise, resolve };
}

describe('DashboardStore', () => {
  let store: InstanceType<typeof DashboardStore>;
  let api: { load: ReturnType<typeof vi.fn> };

  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-11-24T08:33:34.000Z'));
    api = { load: vi.fn().mockResolvedValue(emptySnapshot) };
    TestBed.configureTestingModule({
      providers: [{ provide: DashboardApiService, useValue: api }],
    });
    store = TestBed.inject(DashboardStore);
  });

  afterEach(() => {
    vi.clearAllTimers();
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('appends a matching event, suppresses duplicate IDs, and keeps the server count authoritative', () => {
    const readingEvent = event();

    store.acceptRealtimeEvent(readingEvent);
    store.acceptRealtimeEvent({ ...readingEvent, readingId: 'READING-LIVE-1' });

    expect(store.readings()).toHaveLength(1);
    expect(store.readings()[0].id).toBe('reading-live-1');
    expect(store.latestValues()).toHaveLength(1);
    expect(store.latestValues()[0].numericValue).toBe(525);
    expect(store.latestValues()[0].metricKey).toBe('co2');
    expect(store.totalCount()).toBe(0);
    expect(store.knownLocations()).toContain('Office');
  });

  it('throttles legacy invalidation events instead of issuing a request per message', async () => {
    store.acceptRealtimeEvent({ schemaVersion: 0 });
    store.acceptRealtimeEvent({ schemaVersion: 0 });

    expect(api.load).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(900);
    expect(api.load).toHaveBeenCalledOnce();
  });

  it('clears the previous snapshot when filters change', async () => {
    const snapshot: DashboardSnapshot = {
      ...emptySnapshot,
      readings: [
        {
          id: 'reading-1',
          source: 'weakapp',
          type: 'air_quality',
          name: 'Office',
          locationName: 'Office',
          capturedAt: '2026-11-24T08:00:00.000Z',
          createdAt: '2026-11-24T08:00:01.000Z',
          payload: { __typename: 'AirQualityPayload', co2: 500 },
        },
      ],
      totalCount: 1,
    };
    api.load.mockResolvedValueOnce(snapshot);
    await store.load(filters);
    expect(store.readings()).toHaveLength(1);

    const pending = deferred<DashboardSnapshot>();
    api.load.mockReturnValueOnce(pending.promise);
    const energyFilters: DashboardFilters = { ...filters, type: 'energy', metric: 'ENERGY' };
    const loading = store.load(energyFilters);

    expect(store.filters()).toEqual(energyFilters);
    expect(store.loadedFilters()).toBeNull();
    expect(store.readings()).toEqual([]);
    expect(store.totalCount()).toBe(0);

    pending.resolve(emptySnapshot);
    await loading;
    expect(store.loadedFilters()).toEqual(energyFilters);
  });

  it('merges realtime events accepted while a GraphQL request is in flight', async () => {
    const pending = deferred<DashboardSnapshot>();
    api.load.mockReturnValueOnce(pending.promise);
    const loading = store.load(filters);

    store.acceptRealtimeEvent(event());
    pending.resolve(emptySnapshot);
    await loading;

    expect(store.readings().map((reading) => reading.id)).toEqual(['reading-live-1']);
    expect(store.latestValues()[0].numericValue).toBe(525);
  });

  it('normalizes timestamp precision and uses reading IDs to break millisecond ties', async () => {
    const latestValue: LatestMetricValue = {
      readingId: 'reading-b',
      source: 'weakapp',
      name: 'Office',
      locationName: 'Office',
      type: 'air_quality',
      metricKey: 'co2',
      capturedAt: '2026-11-24T08:33:32.208Z',
      numericValue: 500,
      booleanValue: null,
    };
    api.load.mockResolvedValueOnce({
      ...emptySnapshot,
      latestValues: [latestValue],
      latestReadings: [
        {
          id: 'reading-b',
          source: 'weakapp',
          type: 'air_quality',
          name: 'Office',
          locationName: 'Office',
          capturedAt: latestValue.capturedAt,
          createdAt: latestValue.capturedAt,
          payload: { __typename: 'AirQualityPayload', co2: 500 },
        },
      ],
    });
    await store.load(filters);

    store.acceptRealtimeEvent(
      event({
        readingId: 'reading-f',
        capturedAt: '2026-11-24T08:33:32.2083837Z',
        payload: { co2: 525 },
      }),
    );

    expect(store.latestValues()[0].readingId).toBe('reading-f');
    expect(store.latestReadings()[0].id).toBe('reading-f');
    expect(store.readings()[0].capturedAt).toBe('2026-11-24T08:33:32.208Z');
  });

  it('guarantees an aggregation refresh under a sustained event stream', async () => {
    for (let index = 0; index < 11; index += 1) {
      store.acceptRealtimeEvent(
        event({
          readingId: `reading-${index}`,
          capturedAt: new Date(Date.now() - 60_000 + index * 500).toISOString(),
        }),
      );
      await vi.advanceTimersByTimeAsync(500);
    }

    expect(api.load).toHaveBeenCalledOnce();
  });

  it('refreshes rolling ranges periodically when no events arrive', async () => {
    await store.load(filters);
    expect(api.load).toHaveBeenCalledOnce();

    await vi.advanceTimersByTimeAsync(60_000);
    expect(api.load).toHaveBeenCalledTimes(2);
  });

  it('stops periodic refresh when the dashboard is destroyed', async () => {
    await store.load(filters);
    expect(api.load).toHaveBeenCalledOnce();

    store.cancelPendingRefresh();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(api.load).toHaveBeenCalledOnce();
  });

  it('cancels a pending aggregation refresh when the dashboard is destroyed', async () => {
    store.acceptRealtimeEvent(event());
    store.cancelPendingRefresh();

    await vi.advanceTimersByTimeAsync(900);
    expect(api.load).not.toHaveBeenCalled();
  });
});
