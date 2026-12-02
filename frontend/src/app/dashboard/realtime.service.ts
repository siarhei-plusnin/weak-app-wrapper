import { Injectable } from '@angular/core';
import { ConnectionStatus, ProcessedReadingEvent } from './dashboard.models';

interface RealtimeHandlers {
  onEvent(event: ProcessedReadingEvent): void;
  onStatus(status: ConnectionStatus): void;
  onReconnect(): void;
}

@Injectable({ providedIn: 'root' })
export class RealtimeService {
  private socket: WebSocket | null = null;
  private reconnectTimer: ReturnType<typeof setTimeout> | undefined;
  private connectionStableTimer: ReturnType<typeof setTimeout> | undefined;
  private handlers: RealtimeHandlers | null = null;
  private retryCount = 0;
  private running = false;

  connect(handlers: RealtimeHandlers): void {
    this.disconnect();
    this.handlers = handlers;
    this.running = true;
    this.retryCount = 0;
    this.open();
  }

  disconnect(): void {
    this.running = false;

    if (this.reconnectTimer) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = undefined;
    }

    if (this.connectionStableTimer) {
      clearTimeout(this.connectionStableTimer);
      this.connectionStableTimer = undefined;
    }

    const socket = this.socket;
    this.socket = null;
    socket?.close(1000, 'Dashboard disconnected');
    this.handlers?.onStatus('disconnected');
    this.handlers = null;
  }

  private open(): void {
    if (!this.running) {
      return;
    }

    this.handlers?.onStatus(this.retryCount === 0 ? 'connecting' : 'reconnecting');

    const protocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const socket = new WebSocket(`${protocol}//${window.location.host}/ws`);
    this.socket = socket;

    socket.addEventListener('open', () => {
      if (socket !== this.socket) {
        return;
      }

      this.connectionStableTimer = setTimeout(() => {
        this.connectionStableTimer = undefined;
        this.retryCount = 0;
      }, 10_000);
      this.handlers?.onStatus('connected');
      this.handlers?.onReconnect();
    });

    socket.addEventListener('message', (message) => {
      if (socket !== this.socket) {
        return;
      }

      try {
        this.handlers?.onEvent(JSON.parse(String(message.data)) as ProcessedReadingEvent);
      } catch {
        this.handlers?.onEvent({ schemaVersion: 0 });
      }
    });

    socket.addEventListener('close', () => {
      if (socket === this.socket) {
        if (this.connectionStableTimer) {
          clearTimeout(this.connectionStableTimer);
          this.connectionStableTimer = undefined;
        }
        this.socket = null;
        this.scheduleReconnect();
      }
    });

    socket.addEventListener('error', () => {
      if (socket === this.socket) {
        socket.close();
      }
    });
  }

  private scheduleReconnect(): void {
    if (!this.running) {
      return;
    }

    this.handlers?.onStatus('reconnecting');
    const delay = Math.min(1_000 * 2 ** this.retryCount, 30_000) + Math.floor(Math.random() * 250);
    this.retryCount += 1;
    this.reconnectTimer = setTimeout(() => {
      this.reconnectTimer = undefined;
      this.open();
    }, delay);
  }
}
