import type { EnuVector, EntityFeedbackMessage, EventMessage, ErrorMessage, FeedbackMessage, GeoPosition, Orientation, PtzMessage, TelemetryMessage } from './contracts.js';

export interface WorldConnectionEvents {
  /** Mounts and cameras that changed. After every (re)connection, the first one has them all. */
  feedback: FeedbackMessage;
  /** An entity that moved or turned, however it was moved. The newest of each entity comes last. */
  entityFeedback: EntityFeedbackMessage;
  /** Something was added to the world or removed from it. */
  event: EventMessage;
  /** The server could not use a message. */
  error: ErrorMessage;
  connected: boolean;
}

/**
 * The live connection to one world: send telemetry and camera movement, receive feedback and events.
 * It connects again by itself when it is lost.
 */
export class WorldConnection {
  private socket?: WebSocket;
  private timer?: ReturnType<typeof setTimeout>;
  private wait = 250;
  private closed = false;
  private readonly listeners: { [K in keyof WorldConnectionEvents]?: Set<(value: WorldConnectionEvents[K]) => void> } = {};

  constructor(private readonly address: string) { this.open(); }

  get connected() { return this.socket?.readyState === WebSocket.OPEN; }

  /** Calls the listener from now on. Returns a function that stops it. */
  on<K extends keyof WorldConnectionEvents>(name: K, listener: (value: WorldConnectionEvents[K]) => void): () => void {
    const set: Set<(value: WorldConnectionEvents[K]) => void> = (this.listeners[name] as typeof set | undefined) ?? new Set();
    (this.listeners as Record<string, unknown>)[name] = set;
    set.add(listener);
    return () => { set.delete(listener); };
  }

  /** Sends movement. False when there is no connection: old positions are not worth keeping. */
  sendTelemetry(telemetry: Omit<TelemetryMessage, 'type'>) { return this.send({ type: 'telemetry', ...telemetry }); }

  /** Turns or zooms a camera at a steady speed. Repeat it at least every second for as long as it should go on. */
  sendPtz(ptz: Omit<PtzMessage, 'type'>) { return this.send({ type: 'ptz', ...ptz }); }

  moveEntity(id: string, coordinates: GeoPosition, orientation?: Orientation, velocityEnu?: EnuVector) { return this.sendTelemetry({ entities: [{ id, coordinates, orientation, velocityEnu }] }); }
  moveMount(id: string, coordinates: GeoPosition, orientation?: Orientation) { return this.sendTelemetry({ mounts: [{ id, coordinates, orientation }] }); }
  pointCamera(mountId: string, camera: { pan?: number; tilt?: number; azimuth?: number; elevation?: number; hold?: boolean; fieldOfView?: number }) { return this.sendTelemetry({ cameras: [{ mountId, ...camera }] }); }

  close() {
    this.closed = true;
    clearTimeout(this.timer);
    this.socket?.close();
  }

  private send(message: object) {
    if (this.socket?.readyState !== WebSocket.OPEN) return false;
    this.socket.send(JSON.stringify(message));
    return true;
  }

  private open() {
    const socket = this.socket = new WebSocket(this.address);
    let opened = false;
    socket.onopen = () => {
      opened = true;
      this.wait = 250;
      this.emit('connected', true);
    };
    socket.onmessage = e => {
      const message = JSON.parse(e.data as string) as FeedbackMessage | EntityFeedbackMessage | EventMessage | ErrorMessage;
      if (message.type === 'event' && message.change === 'worldRemoved') this.closed = true; // there is nothing to connect to again
      if (message.type === 'feedback') this.emit('feedback', message);
      else if (message.type === 'entity-feedback') this.emit('entityFeedback', message);
      else if (message.type === 'event') this.emit('event', message);
      else if (message.type === 'error') this.emit('error', message);
    };
    socket.onclose = () => {
      if (opened) this.emit('connected', false);
      if (this.closed) return;
      this.timer = setTimeout(() => this.open(), this.wait);
      this.wait = Math.min(this.wait * 2, 5000);
    };
  }

  private emit<K extends keyof WorldConnectionEvents>(name: K, value: WorldConnectionEvents[K]) {
    this.listeners[name]?.forEach(listener => listener(value));
  }
}
