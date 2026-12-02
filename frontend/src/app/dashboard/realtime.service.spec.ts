import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { RealtimeService } from './realtime.service';

type Listener = (event: unknown) => void;

class MockWebSocket {
  static instances: MockWebSocket[] = [];

  readonly listeners = new Map<string, Set<Listener>>();

  constructor(readonly url: string) {
    MockWebSocket.instances.push(this);
  }

  addEventListener(type: string, listener: Listener): void {
    const listeners = this.listeners.get(type) ?? new Set<Listener>();
    listeners.add(listener);
    this.listeners.set(type, listeners);
  }

  close(): void {
    this.emit('close', {});
  }

  emit(type: string, event: unknown): void {
    this.listeners.get(type)?.forEach((listener) => listener(event));
  }
}

describe('RealtimeService reconnect backoff', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.spyOn(Math, 'random').mockReturnValue(0);
    MockWebSocket.instances = [];
    vi.stubGlobal('WebSocket', MockWebSocket);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    vi.useRealTimers();
  });

  it('keeps increasing backoff when a connection opens and immediately closes', async () => {
    const service = new RealtimeService();
    service.connect({
      onEvent: vi.fn(),
      onStatus: vi.fn(),
      onReconnect: vi.fn(),
    });

    MockWebSocket.instances[0].emit('open', {});
    MockWebSocket.instances[0].emit('close', {});
    await vi.advanceTimersByTimeAsync(1_000);
    expect(MockWebSocket.instances).toHaveLength(2);

    MockWebSocket.instances[1].emit('open', {});
    MockWebSocket.instances[1].emit('close', {});
    await vi.advanceTimersByTimeAsync(1_999);
    expect(MockWebSocket.instances).toHaveLength(2);

    await vi.advanceTimersByTimeAsync(1);
    expect(MockWebSocket.instances).toHaveLength(3);
    service.disconnect();
  });
});
