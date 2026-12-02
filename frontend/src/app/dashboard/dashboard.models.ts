import type {
  MetricKey as GraphQLMetricKey,
  TimeBucket as GraphQLTimeBucket,
} from './generated/graphql';

export type MetricKey = GraphQLMetricKey;
export type ReadingType = 'air_quality' | 'energy' | 'motion';
export type SensorTypeFilter = ReadingType;
export type TimeRange = '24h' | '7d' | '30d' | 'all';
export type TimeBucket = GraphQLTimeBucket;
export type ConnectionStatus = 'connecting' | 'connected' | 'reconnecting' | 'disconnected';

export interface MetricOption {
  key: MetricKey;
  label: string;
  field: string;
  readingType: ReadingType;
  valueType: 'number' | 'boolean';
  decimals: number;
}

export const METRIC_OPTIONS: readonly MetricOption[] = [
  {
    key: 'CO2',
    label: 'CO₂',
    field: 'co2',
    readingType: 'air_quality',
    valueType: 'number',
    decimals: 0,
  },
  {
    key: 'PM25',
    label: 'PM2.5',
    field: 'pm25',
    readingType: 'air_quality',
    valueType: 'number',
    decimals: 1,
  },
  {
    key: 'HUMIDITY',
    label: 'Humidity',
    field: 'humidity',
    readingType: 'air_quality',
    valueType: 'number',
    decimals: 1,
  },
  {
    key: 'ENERGY',
    label: 'Energy',
    field: 'energy',
    readingType: 'energy',
    valueType: 'number',
    decimals: 2,
  },
  {
    key: 'MOTION_DETECTED',
    label: 'Motion',
    field: 'motionDetected',
    readingType: 'motion',
    valueType: 'boolean',
    decimals: 0,
  },
];

export interface DashboardFilters {
  location: string;
  type: SensorTypeFilter;
  metric: MetricKey;
  range: TimeRange;
}

export const DEFAULT_FILTERS: DashboardFilters = {
  location: '',
  type: 'air_quality',
  metric: 'CO2',
  range: '24h',
};

export function filterKey(filters: DashboardFilters): string {
  return JSON.stringify([filters.location.trim(), filters.type, filters.metric, filters.range]);
}

export interface GraphQLReadingFilter {
  name?: string;
  type: ReadingType;
  metricKey: MetricKey;
  from?: string;
  to?: string;
}

export interface ReadingPayload {
  __typename: string;
  co2?: number | null;
  pm25?: number | null;
  humidity?: number | null;
  energy?: number | null;
  motionDetected?: boolean | null;
  [key: string]: unknown;
}

export interface DashboardReading {
  id: string;
  source: string;
  type: string;
  name: string;
  locationName: string;
  capturedAt: string;
  createdAt: string;
  payload: ReadingPayload | null;
}

export interface LatestMetricValue {
  readingId: string;
  source: string;
  name: string;
  locationName: string;
  type: string;
  metricKey: string;
  capturedAt: string;
  numericValue: number | null;
  booleanValue: boolean | null;
}

export interface ReadingAggregation {
  source: string;
  name: string | null;
  type: string | null;
  bucketStart: string | null;
  metricKey: string | null;
  count: number;
  sum: number | null;
  average: number | null;
  minimum: number | null;
  maximum: number | null;
  trueCount: number | null;
  falseCount: number | null;
  trueRate: number | null;
}

export interface DashboardSnapshot {
  readings: DashboardReading[];
  latestReadings: DashboardReading[];
  latestValues: LatestMetricValue[];
  byLocation: ReadingAggregation[];
  byType: ReadingAggregation[];
  byTime: ReadingAggregation[];
  totalCount: number;
}

export interface ProcessedReadingEvent {
  schemaVersion: number;
  readingId?: string;
  source?: string;
  type?: string;
  name?: string;
  locationName?: string;
  capturedAt?: string;
  processedAt?: string;
  payload?: Record<string, unknown> | null;
}

export function metricOption(metric: MetricKey): MetricOption {
  return METRIC_OPTIONS.find((option) => option.key === metric) ?? METRIC_OPTIONS[0];
}

export function metricValueFromPayload(
  payload: Record<string, unknown> | null | undefined,
  metric: MetricKey,
): number | boolean | null {
  if (!payload) {
    return null;
  }

  const option = metricOption(metric);
  const value = payload[option.field];

  if (option.valueType === 'boolean') {
    return typeof value === 'boolean' ? value : null;
  }

  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

export function latestMetricValueFromReading(
  reading: DashboardReading,
  metric: MetricKey,
): LatestMetricValue | null {
  const value = metricValueFromPayload(reading.payload, metric);
  if (value === null) {
    return null;
  }

  return {
    readingId: reading.id,
    source: reading.source,
    name: reading.name,
    locationName: reading.locationName,
    type: reading.type,
    metricKey: metricOption(metric).field,
    capturedAt: reading.capturedAt,
    numericValue: typeof value === 'number' ? value : null,
    booleanValue: typeof value === 'boolean' ? value : null,
  };
}

export function rangeStart(range: TimeRange, now: Date): Date | null {
  switch (range) {
    case '24h':
      return new Date(now.getTime() - 24 * 60 * 60 * 1_000);
    case '7d':
      return new Date(now.getTime() - 7 * 24 * 60 * 60 * 1_000);
    case '30d':
      return new Date(now.getTime() - 30 * 24 * 60 * 60 * 1_000);
    case 'all':
      return null;
  }
}

export function toGraphQLFilter(filters: DashboardFilters, now = new Date()): GraphQLReadingFilter {
  const filter: GraphQLReadingFilter = { metricKey: filters.metric, type: filters.type };
  const location = filters.location.trim();

  if (location) {
    filter.name = location;
  }

  const start = rangeStart(filters.range, now);

  if (start) {
    filter.from = start.toISOString();
    filter.to = now.toISOString();
  }

  return filter;
}

export function matchesDashboardFilters(
  reading: Pick<DashboardReading, 'name' | 'type' | 'capturedAt' | 'payload'>,
  filters: DashboardFilters,
  now = new Date(),
): boolean {
  const location = filters.location.trim();

  if (location && reading.name !== location) {
    return false;
  }

  if (reading.type !== filters.type) {
    return false;
  }

  const capturedAt = new Date(reading.capturedAt).getTime();
  const nowTimestamp = now.getTime();
  const start = rangeStart(filters.range, now)?.getTime();

  if (!Number.isFinite(capturedAt) || (start !== undefined && capturedAt < start)) {
    return false;
  }

  if (filters.range !== 'all' && capturedAt > nowTimestamp) {
    return false;
  }

  return metricValueFromPayload(reading.payload, filters.metric) !== null;
}

export function formatMetricValue(value: number | boolean | null, metric: MetricKey): string {
  if (value === null) {
    return '—';
  }

  if (typeof value === 'boolean') {
    return value ? 'Detected' : 'Clear';
  }

  return new Intl.NumberFormat('en-US', {
    maximumFractionDigits: metricOption(metric).decimals,
    minimumFractionDigits: 0,
  }).format(value);
}
