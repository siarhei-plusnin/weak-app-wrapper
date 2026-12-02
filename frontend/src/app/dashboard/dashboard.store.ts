import { DestroyRef, inject } from '@angular/core';
import { patchState, signalStore, withMethods, withState } from '@ngrx/signals';
import { DashboardApiService } from './dashboard.api';
import {
  ConnectionStatus,
  DEFAULT_FILTERS,
  DashboardFilters,
  DashboardReading,
  DashboardSnapshot,
  LatestMetricValue,
  MetricKey,
  ProcessedReadingEvent,
  ReadingPayload,
  filterKey,
  latestMetricValueFromReading,
  matchesDashboardFilters,
} from './dashboard.models';

const MAX_RECENT_READINGS = 250;
const MAX_SEEN_EVENT_IDS = 1_000;
const AGGREGATION_REFRESH_DELAY = 900;
const AGGREGATION_REFRESH_MAX_WAIT = 5_000;
const RANGE_REFRESH_INTERVAL = 60_000;

const EMPTY_SNAPSHOT: DashboardSnapshot = {
  readings: [],
  latestReadings: [],
  latestValues: [],
  byLocation: [],
  byType: [],
  byTime: [],
  totalCount: 0,
};

interface DashboardState extends DashboardSnapshot {
  filters: DashboardFilters;
  loadedFilters: DashboardFilters | null;
  knownLocations: string[];
  loading: boolean;
  error: string | null;
  connectionStatus: ConnectionStatus;
  updatedAt: string | null;
}

const initialState: DashboardState = {
  filters: DEFAULT_FILTERS,
  loadedFilters: null,
  knownLocations: [],
  ...EMPTY_SNAPSHOT,
  loading: false,
  error: null,
  connectionStatus: 'disconnected',
  updatedAt: null,
};

export const DashboardStore = signalStore(
  { providedIn: 'root' },
  withState(initialState),
  withMethods((store, api = inject(DashboardApiService), destroyRef = inject(DestroyRef)) => {
    let requestVersion = 0;
    let requestEvents: DashboardReading[] = [];
    let aggregationRefreshTimer: ReturnType<typeof setTimeout> | undefined;
    let aggregationFirstEventAt: number | undefined;
    let rangeRefreshTimer: ReturnType<typeof setInterval> | undefined;
    const seenEventIds = new Set<string>();
    const seenEventOrder: string[] = [];

    const rememberEvent = (readingId: string): boolean => {
      const key = deduplicationKey(readingId);
      if (!key || seenEventIds.has(key)) {
        return false;
      }

      seenEventIds.add(key);
      seenEventOrder.push(key);

      if (seenEventOrder.length > MAX_SEEN_EVENT_IDS) {
        const oldestId = seenEventOrder.shift();
        if (oldestId) {
          seenEventIds.delete(oldestId);
        }
      }

      return true;
    };

    const load = async (filters: DashboardFilters = store.filters()): Promise<void> => {
      const version = ++requestVersion;
      const key = filterKey(filters);
      const loadedFilters = store.loadedFilters();
      const keepSnapshot = loadedFilters !== null && filterKey(loadedFilters) === key;
      requestEvents = [];

      patchState(store, {
        filters,
        ...(keepSnapshot ? {} : { ...EMPTY_SNAPSHOT, loadedFilters: null }),
        loading: true,
        error: null,
      });

      try {
        let snapshot = await api.load(filters);
        if (version !== requestVersion) {
          return;
        }

        for (const reading of requestEvents) {
          if (matchesDashboardFilters(reading, filters)) {
            snapshot = mergeSnapshotReading(snapshot, reading, filters.metric);
          }
        }
        requestEvents = [];

        snapshot.readings.forEach((reading) => rememberEvent(reading.id));
        snapshot.latestReadings.forEach((reading) => rememberEvent(reading.id));
        const knownLocations = new Set(store.knownLocations());
        snapshot.latestReadings.forEach((reading) => knownLocations.add(reading.locationName));
        snapshot.latestValues.forEach((value) => knownLocations.add(value.locationName));
        if (filters.location) {
          knownLocations.add(filters.location);
        }

        patchState(store, {
          ...snapshot,
          filters,
          loadedFilters: filters,
          knownLocations: [...knownLocations].sort((left, right) => left.localeCompare(right)),
          loading: false,
          error: null,
          updatedAt: new Date().toISOString(),
        });
        startRangeRefresh();
      } catch (error) {
        if (version !== requestVersion) {
          return;
        }

        requestEvents = [];
        patchState(store, {
          loading: false,
          error: errorMessage(error),
        });
      }
    };

    const resynchronizeAggregations = (): void => {
      const now = Date.now();
      aggregationFirstEventAt ??= now;
      const elapsed = now - aggregationFirstEventAt;
      const delay = Math.max(
        0,
        Math.min(AGGREGATION_REFRESH_DELAY, AGGREGATION_REFRESH_MAX_WAIT - elapsed),
      );

      if (aggregationRefreshTimer) {
        clearTimeout(aggregationRefreshTimer);
      }

      aggregationRefreshTimer = setTimeout(() => {
        aggregationRefreshTimer = undefined;
        aggregationFirstEventAt = undefined;
        void load(store.filters());
      }, delay);
    };

    function startRangeRefresh(): void {
      if (rangeRefreshTimer) {
        return;
      }

      rangeRefreshTimer = setInterval(() => {
        if (!store.loading() && store.loadedFilters() !== null) {
          void load(store.filters());
        }
      }, RANGE_REFRESH_INTERVAL);
    }

    destroyRef.onDestroy(() => {
      requestVersion += 1;
      if (aggregationRefreshTimer) {
        clearTimeout(aggregationRefreshTimer);
      }
      if (rangeRefreshTimer) {
        clearInterval(rangeRefreshTimer);
        rangeRefreshTimer = undefined;
      }
    });

    return {
      load,

      cancelPendingRefresh(): void {
        requestVersion += 1;
        requestEvents = [];
        aggregationFirstEventAt = undefined;
        if (aggregationRefreshTimer) {
          clearTimeout(aggregationRefreshTimer);
          aggregationRefreshTimer = undefined;
        }
        if (rangeRefreshTimer) {
          clearInterval(rangeRefreshTimer);
          rangeRefreshTimer = undefined;
        }
      },

      setConnectionStatus(connectionStatus: ConnectionStatus): void {
        patchState(store, { connectionStatus });
      },

      acceptRealtimeEvent(event: ProcessedReadingEvent): void {
        if (event.schemaVersion !== 1) {
          resynchronizeAggregations();
          return;
        }

        if (event.locationName !== undefined && event.locationName !== event.name) {
          resynchronizeAggregations();
          return;
        }

        const reading = toDashboardReading(event);
        const filters = store.filters();

        if (!reading || !matchesDashboardFilters(reading, filters)) {
          return;
        }

        const readingKey = deduplicationKey(reading.id);
        if (
          !readingKey ||
          store.readings().some((item) => deduplicationKey(item.id) === readingKey) ||
          !rememberEvent(reading.id)
        ) {
          return;
        }

        if (store.loading()) {
          requestEvents.push(reading);
        }

        const snapshot = mergeSnapshotReading(
          {
            readings: store.readings(),
            latestReadings: store.latestReadings(),
            latestValues: store.latestValues(),
            byLocation: store.byLocation(),
            byType: store.byType(),
            byTime: store.byTime(),
            totalCount: store.totalCount(),
          },
          reading,
          filters.metric,
        );
        const knownLocations = [...new Set([...store.knownLocations(), reading.locationName])].sort(
          (left, right) => left.localeCompare(right),
        );

        patchState(store, {
          ...snapshot,
          knownLocations,
          updatedAt: latestTimestamp(store.updatedAt(), reading.createdAt),
        });
        resynchronizeAggregations();
      },
    };
  }),
);

function mergeSnapshotReading(
  snapshot: DashboardSnapshot,
  reading: DashboardReading,
  metric: MetricKey,
): DashboardSnapshot {
  const latestValue = latestMetricValueFromReading(reading, metric);
  if (!latestValue) {
    return snapshot;
  }
  const currentLatestValue = snapshot.latestValues.find(
    (item) =>
      item.source === latestValue.source &&
      item.name === latestValue.name &&
      item.type === latestValue.type,
  );
  const latestValues =
    !currentLatestValue ||
    isNewerReading(
      latestValue.readingId,
      latestValue.capturedAt,
      currentLatestValue.readingId,
      currentLatestValue.capturedAt,
    )
      ? [
          latestValue,
          ...snapshot.latestValues.filter(
            (item) =>
              item.source !== latestValue.source ||
              item.name !== latestValue.name ||
              item.type !== latestValue.type,
          ),
        ].sort(compareLatestValues)
      : snapshot.latestValues;
  const currentLatestReading = snapshot.latestReadings.find(
    (item) =>
      item.source === reading.source && item.name === reading.name && item.type === reading.type,
  );
  const latestReadings =
    !currentLatestReading ||
    isNewerReading(
      reading.id,
      reading.capturedAt,
      currentLatestReading.id,
      currentLatestReading.capturedAt,
    )
      ? [
          reading,
          ...snapshot.latestReadings.filter(
            (item) =>
              item.source !== reading.source ||
              item.name !== reading.name ||
              item.type !== reading.type,
          ),
        ].sort(compareReadings)
      : snapshot.latestReadings;
  const readings = [reading, ...snapshot.readings.filter((item) => item.id !== reading.id)]
    .sort(compareReadings)
    .slice(0, MAX_RECENT_READINGS);

  return {
    ...snapshot,
    readings,
    latestReadings,
    latestValues,
  };
}

function toDashboardReading(event: ProcessedReadingEvent): DashboardReading | null {
  if (
    !isNonEmptyString(event.readingId) ||
    !isNonEmptyString(event.source) ||
    !isNonEmptyString(event.type) ||
    !isNonEmptyString(event.name) ||
    !isNonEmptyString(event.capturedAt) ||
    !isRecord(event.payload)
  ) {
    return null;
  }

  const capturedAt = Date.parse(event.capturedAt);
  if (!Number.isFinite(capturedAt)) {
    return null;
  }

  const processedAt = event.processedAt ? Date.parse(event.processedAt) : Number.NaN;
  const payloadType =
    event.type === 'air_quality'
      ? 'AirQualityPayload'
      : event.type === 'energy'
        ? 'EnergyPayload'
        : event.type === 'motion'
          ? 'MotionPayload'
          : 'UnknownPayload';
  const payload: ReadingPayload = { ...event.payload, __typename: payloadType };
  const normalizedCapturedAt = new Date(capturedAt).toISOString();

  return {
    id: event.readingId,
    source: event.source,
    type: event.type,
    name: event.name,
    locationName: event.locationName ?? event.name,
    capturedAt: normalizedCapturedAt,
    createdAt: new Date(Number.isFinite(processedAt) ? processedAt : capturedAt).toISOString(),
    payload,
  };
}

function isNewerReading(
  candidateId: string,
  candidateCapturedAt: string,
  currentId: string,
  currentCapturedAt: string,
): boolean {
  const timeDifference = timestampMillis(candidateCapturedAt) - timestampMillis(currentCapturedAt);
  return (
    timeDifference > 0 || (timeDifference === 0 && compareIdsDescending(candidateId, currentId) > 0)
  );
}

function compareReadings(left: DashboardReading, right: DashboardReading): number {
  const timeDifference = timestampMillis(right.capturedAt) - timestampMillis(left.capturedAt);
  return timeDifference || compareIdsDescending(right.id, left.id);
}

function compareLatestValues(left: LatestMetricValue, right: LatestMetricValue): number {
  const timeDifference = timestampMillis(right.capturedAt) - timestampMillis(left.capturedAt);
  return timeDifference || compareIdsDescending(right.readingId, left.readingId);
}

function compareIdsDescending(left: string, right: string): number {
  return left.toLowerCase().localeCompare(right.toLowerCase());
}

function timestampMillis(value: string): number {
  const timestamp = Date.parse(value);
  return Number.isFinite(timestamp) ? timestamp : 0;
}

function latestTimestamp(current: string | null, candidate: string): string {
  return !current || timestampMillis(candidate) > timestampMillis(current) ? candidate : current;
}

function deduplicationKey(readingId: string): string {
  return readingId.trim().toLowerCase();
}

function isNonEmptyString(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function errorMessage(error: unknown): string {
  console.error('Unable to load dashboard readings.', error);
  return 'Unable to load readings. Check your connection and try again.';
}
