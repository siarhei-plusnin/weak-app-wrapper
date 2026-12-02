import { Injectable, inject } from '@angular/core';
import { gql } from '@apollo/client/core';
import { Apollo } from 'apollo-angular';
import { firstValueFrom } from 'rxjs';
import {
  DashboardFilters,
  DashboardSnapshot,
  TimeBucket,
  toGraphQLFilter,
} from './dashboard.models';
import { DashboardQuery, DashboardQueryVariables } from './generated/graphql';

const DASHBOARD_QUERY = gql`
  query Dashboard(
    $filter: ReadingFilterInput
    $page: Int!
    $pageSize: Int!
    $bucket: TimeBucket!
    $metricKey: MetricKey!
    $latestLimit: Int!
  ) {
    readings(filter: $filter, page: $page, pageSize: $pageSize) {
      items {
        ...DashboardReadingFields
      }
      totalCount
    }
    latestReadings(filter: $filter) {
      ...DashboardReadingFields
    }
    latestValues(metricKey: $metricKey, filter: $filter, limit: $latestLimit) {
      ...LatestMetricValueFields
    }
    byLocation: aggregationsByLocation(filter: $filter) {
      ...DashboardAggregationFields
    }
    byType: aggregationsByType(filter: $filter) {
      ...DashboardAggregationFields
    }
    byTime: aggregationsByTime(filter: $filter, bucket: $bucket) {
      ...DashboardAggregationFields
    }
  }

  fragment DashboardReadingFields on Reading {
    id
    source
    type
    name
    locationName
    capturedAt
    createdAt
    payload {
      __typename
      ... on AirQualityPayload {
        co2
        pm25
        humidity
      }
      ... on EnergyPayload {
        energy
      }
      ... on MotionPayload {
        motionDetected
      }
      ... on UnknownPayload {
        type
        json
      }
    }
  }

  fragment LatestMetricValueFields on LatestMetricValue {
    readingId
    source
    name
    locationName
    type
    metricKey
    capturedAt
    numericValue
    booleanValue
  }

  fragment DashboardAggregationFields on ReadingAggregation {
    source
    name
    type
    bucketStart
    metricKey
    count
    sum
    average
    minimum
    maximum
    trueCount
    falseCount
    trueRate
  }
`;

const PAGE_SIZE = 100;
const LATEST_VALUES_LIMIT = 500;

@Injectable({ providedIn: 'root' })
export class DashboardApiService {
  private readonly apollo = inject(Apollo);

  async load(filters: DashboardFilters): Promise<DashboardSnapshot> {
    const bucket: TimeBucket = filters.range === '30d' || filters.range === 'all' ? 'DAY' : 'HOUR';
    const variables: DashboardQueryVariables = {
      filter: {
        source: undefined,
        name: undefined,
        from: undefined,
        to: undefined,
        minValue: undefined,
        maxValue: undefined,
        ...toGraphQLFilter(filters),
      },
      page: 1,
      pageSize: PAGE_SIZE,
      bucket,
      metricKey: filters.metric,
      latestLimit: LATEST_VALUES_LIMIT,
    };
    const result = await firstValueFrom(
      this.apollo.query<DashboardQuery, DashboardQueryVariables>({
        query: DASHBOARD_QUERY,
        variables,
        fetchPolicy: 'no-cache',
      }),
    );
    const data = result.data;

    if (!data) {
      throw new Error('The readings API returned an empty response.');
    }

    return {
      readings: data.readings.items,
      latestReadings: data.latestReadings,
      latestValues: data.latestValues,
      byLocation: data.byLocation,
      byType: data.byType,
      byTime: data.byTime,
      totalCount: data.readings.totalCount,
    };
  }
}
