import {
  AfterViewInit,
  Component,
  ElementRef,
  Input,
  OnChanges,
  OnDestroy,
  ViewChild,
} from '@angular/core';
import {
  CategoryScale,
  Chart,
  ChartOptions,
  Filler,
  LineController,
  LineElement,
  LinearScale,
  PointElement,
  Tooltip,
} from 'chart.js';
import {
  MetricKey,
  ReadingAggregation,
  TimeRange,
  formatMetricValue,
  metricOption,
  rangeStart,
} from './dashboard.models';

Chart.register(
  LineController,
  LineElement,
  PointElement,
  LinearScale,
  CategoryScale,
  Tooltip,
  Filler,
);

const HOUR = 60 * 60 * 1_000;
const DAY = 24 * HOUR;

export interface TrendPoint {
  bucketStart: string;
  label: string;
  value: number | null;
}

export interface TrendSeries {
  points: TrendPoint[];
  labels: string[];
  values: (number | null)[];
}

@Component({
  selector: 'app-metric-chart',
  template: `
    <canvas #canvas role="img" [attr.aria-label]="ariaLabel"></canvas>
    <table class="visually-hidden">
      <caption>
        {{
          metricLabel()
        }}
        trend data
      </caption>
      <thead>
        <tr>
          <th scope="col">Time bucket</th>
          <th scope="col">Value</th>
        </tr>
      </thead>
      <tbody>
        @for (point of accessiblePoints; track point.bucketStart) {
          <tr>
            <th scope="row">{{ point.label }}</th>
            <td>{{ accessibleValue(point.value) }}</td>
          </tr>
        }
      </tbody>
    </table>
  `,
  styles: [
    `
      :host {
        display: block;
        height: 100%;
        min-height: 0;
      }

      canvas {
        width: 100%;
        height: 100%;
      }
    `,
  ],
})
export class MetricChartComponent implements AfterViewInit, OnChanges, OnDestroy {
  @Input({ required: true }) aggregations: ReadingAggregation[] = [];
  @Input({ required: true }) metric: MetricKey = 'CO2';
  @Input({ required: true }) range: TimeRange = '24h';

  @ViewChild('canvas') private canvas?: ElementRef<HTMLCanvasElement>;

  readonly accessiblePoints: TrendPoint[] = [];
  ariaLabel = 'Metric averages over time';

  private chart?: Chart<'line', (number | null)[], string>;

  ngAfterViewInit(): void {
    this.render();
  }

  ngOnChanges(): void {
    this.render();
  }

  ngOnDestroy(): void {
    this.chart?.destroy();
  }

  metricLabel(): string {
    return metricOption(this.metric).label;
  }

  accessibleValue(value: number | null): string {
    if (value === null) {
      return 'No data';
    }

    return this.metric === 'MOTION_DETECTED'
      ? `${Math.round(value)}% detected`
      : `${formatMetricValue(value, this.metric)} average`;
  }

  private render(): void {
    const canvas = this.canvas?.nativeElement;
    if (!canvas) {
      return;
    }

    const series = buildTrendSeries(this.aggregations, this.metric, this.range);
    const isBooleanMetric = this.metric === 'MOTION_DETECTED';
    const populatedBuckets = series.values.filter((value) => value !== null).length;
    this.accessiblePoints.splice(0, this.accessiblePoints.length, ...series.points);
    this.ariaLabel = `${metricOption(this.metric).label} over ${this.range}: ${series.values.length} time buckets, ${populatedBuckets} with data.`;

    if (!this.chart) {
      this.chart = new Chart<'line', (number | null)[], string>(canvas, {
        type: 'line',
        data: {
          labels: series.labels,
          datasets: [
            {
              label: isBooleanMetric
                ? 'Motion detected'
                : `${metricOption(this.metric).label} average`,
              data: series.values,
              borderColor: '#3b8c72',
              backgroundColor: 'rgba(59, 140, 114, 0.12)',
              borderWidth: 2,
              fill: true,
              tension: 0.35,
              pointRadius: series.values.length > 24 ? 0 : 3,
              pointHoverRadius: 5,
              pointBackgroundColor: '#ffffff',
              pointBorderColor: '#3b8c72',
              spanGaps: false,
            },
          ],
        },
        options: this.chartOptions(isBooleanMetric),
      });
      return;
    }

    this.chart.data.labels = series.labels;
    this.chart.data.datasets[0].data = series.values;
    this.chart.data.datasets[0].label = isBooleanMetric
      ? 'Motion detected'
      : `${metricOption(this.metric).label} average`;
    this.chart.data.datasets[0].pointRadius = series.values.length > 24 ? 0 : 3;
    this.chart.options = this.chartOptions(isBooleanMetric);
    this.chart.update('none');
  }

  private chartOptions(isBooleanMetric: boolean): ChartOptions<'line'> {
    return {
      responsive: true,
      maintainAspectRatio: false,
      animation: window.matchMedia?.('(prefers-reduced-motion: reduce)').matches
        ? false
        : undefined,
      interaction: {
        intersect: false,
        mode: 'index',
      },
      plugins: {
        legend: { display: false },
        tooltip: {
          displayColors: false,
          callbacks: {
            label: (context) => this.accessibleValue(context.parsed.y),
          },
        },
      },
      scales: {
        x: {
          grid: { display: false },
          border: { display: false },
          ticks: {
            color: '#5f7168',
            maxTicksLimit: this.range === '24h' ? 8 : 7,
            maxRotation: 0,
          },
        },
        y: {
          beginAtZero: isBooleanMetric,
          max: isBooleanMetric ? 100 : undefined,
          grid: { color: 'rgba(25, 56, 48, 0.07)' },
          border: { display: false },
          ticks: {
            color: '#5f7168',
            callback: (value) => (isBooleanMetric ? `${value}%` : String(value)),
          },
        },
      },
    };
  }
}

export function buildTrendSeries(
  aggregations: ReadingAggregation[],
  metric: MetricKey,
  range: TimeRange,
  now = new Date(),
): TrendSeries {
  const bucketSize = range === '30d' || range === 'all' ? DAY : HOUR;
  const weightedBuckets = new Map<string, { total: number; weight: number }>();
  const returnedBucketStarts = new Set<string>();

  for (const aggregation of aggregations) {
    if (aggregation.bucketStart === null || aggregation.count <= 0) {
      continue;
    }

    const bucketTime = Date.parse(aggregation.bucketStart);
    if (!Number.isFinite(bucketTime)) {
      continue;
    }

    const bucketStart = truncateToBucket(bucketTime, bucketSize).toISOString();
    returnedBucketStarts.add(bucketStart);
    const value =
      metric === 'MOTION_DETECTED'
        ? aggregation.trueRate === null
          ? null
          : aggregation.trueRate * 100
        : aggregation.average;
    if (value === null || !Number.isFinite(value)) {
      continue;
    }

    const current = weightedBuckets.get(bucketStart) ?? { total: 0, weight: 0 };
    current.total += value * aggregation.count;
    current.weight += aggregation.count;
    weightedBuckets.set(bucketStart, current);
  }

  const returnedBuckets = [...returnedBucketStarts].sort();
  if (returnedBuckets.length === 0) {
    return { points: [], labels: [], values: [] };
  }

  const rangeStartTime = rangeStart(range, now)?.getTime();
  const endTime =
    range === 'all'
      ? Date.parse(returnedBuckets[returnedBuckets.length - 1])
      : truncateToBucket(now.getTime(), bucketSize).getTime();
  const startTime =
    rangeStartTime === undefined
      ? Date.parse(returnedBuckets[0])
      : truncateToBucket(rangeStartTime, bucketSize).getTime();
  const points: TrendPoint[] = [];

  for (let time = startTime; time <= endTime; time += bucketSize) {
    const bucketStart = new Date(time).toISOString();
    const weighted = weightedBuckets.get(bucketStart);
    points.push({
      bucketStart,
      label: formatBucket(bucketStart, range),
      value: weighted && weighted.weight > 0 ? weighted.total / weighted.weight : null,
    });
  }

  return {
    points,
    labels: points.map((point) => point.label),
    values: points.map((point) => point.value),
  };
}

function truncateToBucket(timestamp: number, bucketSize: number): Date {
  const date = new Date(timestamp);
  if (bucketSize === DAY) {
    date.setUTCHours(0, 0, 0, 0);
  } else {
    date.setUTCMinutes(0, 0, 0);
  }
  return date;
}

function formatBucket(value: string, range: TimeRange): string {
  const date = new Date(value);
  const options: Intl.DateTimeFormatOptions =
    range === '24h'
      ? { hour: 'numeric' }
      : range === '7d'
        ? { weekday: 'short', hour: 'numeric' }
        : { month: 'short', day: 'numeric' };

  return new Intl.DateTimeFormat(undefined, options).format(date);
}
