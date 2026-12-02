import { TestBed } from '@angular/core/testing';
import { Apollo } from 'apollo-angular';
import { of } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { DashboardApiService } from './dashboard.api';

const emptyData = {
  readings: { items: [], totalCount: 0 },
  latestReadings: [],
  latestValues: [],
  byLocation: [],
  byType: [],
  byTime: [],
};

describe('DashboardApiService', () => {
  it('uses a non-caching network policy for rolling realtime queries', async () => {
    const query = vi.fn().mockReturnValue(of({ data: emptyData }));
    TestBed.configureTestingModule({
      providers: [{ provide: Apollo, useValue: { query } }],
    });
    const service = TestBed.inject(DashboardApiService);

    await service.load({ location: '', type: 'air_quality', metric: 'CO2', range: '24h' });

    expect(query).toHaveBeenCalledOnce();
    expect(query.mock.calls[0][0]).toMatchObject({
      fetchPolicy: 'no-cache',
      variables: {
        page: 1,
        pageSize: 100,
        bucket: 'HOUR',
        metricKey: 'CO2',
        latestLimit: 500,
      },
    });
  });

  it('uses latest metric values returned by the API', async () => {
    const latestValue = {
      readingId: 'reading-1',
      source: 'weakapp',
      name: 'Office',
      locationName: 'Office',
      type: 'air_quality',
      metricKey: 'co2',
      capturedAt: '2026-11-23T11:30:00.000Z',
      numericValue: 510,
      booleanValue: null,
    };
    const query = vi.fn().mockReturnValue(
      of({
        data: {
          ...emptyData,
          latestValues: [latestValue],
        },
      }),
    );
    TestBed.configureTestingModule({
      providers: [{ provide: Apollo, useValue: { query } }],
    });
    const service = TestBed.inject(DashboardApiService);

    const snapshot = await service.load({
      location: '',
      type: 'air_quality',
      metric: 'CO2',
      range: '24h',
    });

    expect(snapshot.latestValues).toEqual([
      {
        readingId: 'reading-1',
        source: 'weakapp',
        name: 'Office',
        locationName: 'Office',
        type: 'air_quality',
        metricKey: 'co2',
        capturedAt: '2026-11-23T11:30:00.000Z',
        numericValue: 510,
        booleanValue: null,
      },
    ]);
  });
});
