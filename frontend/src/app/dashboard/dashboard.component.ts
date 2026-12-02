import { CommonModule } from '@angular/common';
import { Component, DestroyRef, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { ActivatedRoute, ParamMap, Router, RouterLink } from '@angular/router';
import { DashboardStore } from './dashboard.store';
import { MetricChartComponent, buildTrendSeries } from './metric-chart.component';
import {
  DEFAULT_FILTERS,
  DashboardFilters,
  DashboardReading,
  METRIC_OPTIONS,
  MetricKey,
  ReadingAggregation,
  ReadingType,
  SensorTypeFilter,
  TimeRange,
  filterKey,
  formatMetricValue,
  metricOption,
  metricValueFromPayload,
} from './dashboard.models';
import { RealtimeService } from './realtime.service';

const SENSOR_TYPES: readonly { value: SensorTypeFilter; label: string }[] = [
  { value: 'air_quality', label: 'Air quality' },
  { value: 'energy', label: 'Energy' },
  { value: 'motion', label: 'Motion' },
];

const TIME_RANGES: readonly { value: TimeRange; label: string }[] = [
  { value: '24h', label: '24 hours' },
  { value: '7d', label: '7 days' },
  { value: '30d', label: '30 days' },
  { value: 'all', label: 'All time' },
];

@Component({
  selector: 'app-dashboard',
  imports: [
    CommonModule,
    MatButtonModule,
    MatFormFieldModule,
    MatSelectModule,
    MetricChartComponent,
    RouterLink,
  ],
  templateUrl: './dashboard.component.html',
  styleUrl: './dashboard.component.scss',
})
export class DashboardComponent implements OnInit, OnDestroy {
  readonly store = inject(DashboardStore);
  readonly location = signal(DEFAULT_FILTERS.location);
  readonly sensorType = signal<SensorTypeFilter>(DEFAULT_FILTERS.type);
  readonly metric = signal<MetricKey>(DEFAULT_FILTERS.metric);
  readonly timeRange = signal<TimeRange>(DEFAULT_FILTERS.range);
  readonly sensorTypes = SENSOR_TYPES;
  readonly timeRanges = TIME_RANGES;
  readonly availableLocations = computed(() => {
    const names = new Set(this.store.knownLocations());
    if (this.location()) {
      names.add(this.location());
    }
    return [...names].sort((left, right) => left.localeCompare(right));
  });
  readonly availableMetrics = computed(() => {
    return METRIC_OPTIONS.filter((option) => option.readingType === this.sensorType());
  });
  readonly selectedMetric = computed(() => metricOption(this.store.filters().metric));
  readonly primaryStat = computed(() => {
    const values = this.store.latestValues();
    const activeMetric = this.store.filters().metric;

    if (activeMetric === 'MOTION_DETECTED') {
      const active = values.filter((value) => value.booleanValue === true).length;
      return {
        label: 'Motion detected',
        value: values.length ? `${active} / ${values.length}` : '—',
        helper: 'locations reporting activity',
      };
    }

    const numericValues = values
      .map((value) => value.numericValue)
      .filter((value): value is number => value !== null);
    const average = numericValues.length
      ? numericValues.reduce((sum, value) => sum + value, 0) / numericValues.length
      : null;

    return {
      label: `Latest average · ${this.selectedMetric().label}`,
      value: formatMetricValue(average, activeMetric),
      helper: 'across reporting locations',
    };
  });
  readonly reportingLocations = computed(
    () => new Set(this.store.latestValues().map((value) => value.locationName)).size,
  );
  readonly recentReadings = computed(() => this.store.readings().slice(0, 8));
  readonly latestValues = computed(() =>
    [...this.store.latestValues()]
      .sort(
        (left, right) =>
          left.locationName.localeCompare(right.locationName) ||
          left.source.localeCompare(right.source),
      )
      .slice(0, 6),
  );
  readonly locationAggregations = computed(() =>
    [...this.store.byLocation()].sort((left, right) => right.count - left.count).slice(0, 6),
  );
  readonly typeAggregations = computed(() =>
    [...this.store.byType()].sort((left, right) => right.count - left.count),
  );
  readonly trendBucketCount = computed(
    () =>
      buildTrendSeries(this.store.byTime(), this.store.filters().metric, this.store.filters().range)
        .labels.length,
  );
  readonly lastUpdated = computed(() => {
    const timestamp = this.store.updatedAt();
    if (!timestamp) {
      return 'Waiting for data';
    }

    const date = new Date(timestamp);
    return Number.isFinite(date.getTime())
      ? new Intl.DateTimeFormat(undefined, {
          month: 'short',
          day: 'numeric',
          hour: 'numeric',
          minute: '2-digit',
        }).format(date)
      : 'Waiting for data';
  });

  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly realtime = inject(RealtimeService);
  private readonly destroyRef = inject(DestroyRef);
  private lastLoadedFilters = '';
  private initialSyncStarted = false;
  private initialSyncFallback: ReturnType<typeof setTimeout> | undefined;

  ngOnInit(): void {
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
      this.loadFromUrl(params);
    });

    this.realtime.connect({
      onEvent: (event) => this.store.acceptRealtimeEvent(event),
      onStatus: (status) => this.store.setConnectionStatus(status),
      onReconnect: () => this.synchronize(),
    });
    this.initialSyncFallback = setTimeout(() => this.synchronize(), 1_000);
  }

  ngOnDestroy(): void {
    if (this.initialSyncFallback) {
      clearTimeout(this.initialSyncFallback);
      this.initialSyncFallback = undefined;
    }
    this.store.cancelPendingRefresh();
    this.realtime.disconnect();
  }

  onLocationChange(value: string): void {
    this.location.set(value);
    this.applyFilters();
  }

  onSensorTypeChange(value: string): void {
    if (!isSensorType(value)) {
      return;
    }

    const type = value;
    this.sensorType.set(type);

    if (metricOption(this.metric()).readingType !== type) {
      const firstMetric = METRIC_OPTIONS.find((option) => option.readingType === type);
      if (firstMetric) {
        this.metric.set(firstMetric.key);
      }
    }

    this.applyFilters();
  }

  onMetricChange(value: string): void {
    if (isMetric(value)) {
      this.metric.set(value);
      this.sensorType.set(metricOption(value).readingType);
      this.applyFilters();
    }
  }

  onTimeRangeChange(range: TimeRange): void {
    this.timeRange.set(range);
    this.applyFilters();
  }

  applyFilters(): void {
    const filters = this.currentFilters();
    if (this.initialSyncStarted) {
      this.loadFilters(filters);
    }

    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: {
        location: filters.location || null,
        type: filters.type,
        metric: filters.metric,
        range: filters.range,
      },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
  }

  resetFilters(): void {
    this.location.set(DEFAULT_FILTERS.location);
    this.sensorType.set(DEFAULT_FILTERS.type);
    this.metric.set(DEFAULT_FILTERS.metric);
    this.timeRange.set(DEFAULT_FILTERS.range);
    this.applyFilters();
  }

  retry(): void {
    this.synchronize();
  }

  connectionLabel(): string {
    switch (this.store.connectionStatus()) {
      case 'connected':
        return 'Live';
      case 'connecting':
        return 'Connecting';
      case 'reconnecting':
        return 'Reconnecting';
      case 'disconnected':
        return 'Offline';
    }
  }

  readingValue(reading: DashboardReading): string {
    const activeMetric = this.store.filters().metric;
    return formatMetricValue(metricValueFromPayload(reading.payload, activeMetric), activeMetric);
  }

  formatValue(value: number | boolean | null): string {
    return formatMetricValue(value, this.store.filters().metric);
  }

  aggregationValue(aggregation: ReadingAggregation): string {
    const activeMetric = this.store.filters().metric;

    if (activeMetric === 'MOTION_DETECTED') {
      return aggregation.trueRate === null
        ? '—'
        : `${Math.round(aggregation.trueRate * 100)}% detected`;
    }

    return formatMetricValue(aggregation.average, activeMetric);
  }

  locationBarWidth(aggregation: ReadingAggregation): number {
    const maximum = Math.max(...this.store.byLocation().map((item) => item.count), 1);
    return Math.max((aggregation.count / maximum) * 100, 3);
  }

  readingTypeLabel(type: string): string {
    return SENSOR_TYPES.find((option) => option.value === type)?.label ?? type.replaceAll('_', ' ');
  }

  private loadFromUrl(params: ParamMap): void {
    const type = params.get('type');
    const metric = params.get('metric');
    const range = params.get('range');
    let nextMetric: MetricKey = metric && isMetric(metric) ? metric : DEFAULT_FILTERS.metric;
    const nextType: SensorTypeFilter =
      type && isSensorType(type) ? type : metricOption(nextMetric).readingType;

    if (metricOption(nextMetric).readingType !== nextType) {
      nextMetric =
        METRIC_OPTIONS.find((option) => option.readingType === nextType)?.key ??
        DEFAULT_FILTERS.metric;
    }

    this.location.set((params.get('location') ?? DEFAULT_FILTERS.location).trim());
    this.sensorType.set(nextType);
    this.metric.set(nextMetric);
    this.timeRange.set(range && isTimeRange(range) ? range : DEFAULT_FILTERS.range);

    const filters = this.currentFilters();
    if (filterKey(filters) !== this.lastLoadedFilters) {
      this.loadFilters(filters);
    }
  }

  private synchronize(): void {
    if (this.initialSyncFallback) {
      clearTimeout(this.initialSyncFallback);
      this.initialSyncFallback = undefined;
    }

    const filters = this.currentFilters();
    if (!this.initialSyncStarted) {
      this.initialSyncStarted = true;
      if (this.lastLoadedFilters !== filterKey(filters) || this.store.error()) {
        this.loadFilters(filters);
      }
      return;
    }

    this.loadFilters(filters);
  }

  private currentFilters(): DashboardFilters {
    return {
      location: this.location().trim(),
      type: this.sensorType(),
      metric: this.metric(),
      range: this.timeRange(),
    };
  }

  private loadFilters(filters: DashboardFilters): void {
    this.lastLoadedFilters = filterKey(filters);
    void this.store.load(filters);
  }
}

function isSensorType(value: string): value is ReadingType {
  return value === 'air_quality' || value === 'energy' || value === 'motion';
}

function isMetric(value: string): value is MetricKey {
  return METRIC_OPTIONS.some((option) => option.key === value);
}

function isTimeRange(value: string): value is TimeRange {
  return value === '24h' || value === '7d' || value === '30d' || value === 'all';
}
