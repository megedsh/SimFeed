import type {
  CameraOverlay, CreateEntityRequest, CreateMountRequest, Entity, EntityOverlay, Mount, OverlayLook, ServerStatus, TerrainHeight, TrackRequest,
  UpdateCameraRequest, UpdateEntityRequest, UpdateMountRequest, World,
} from './contracts.js';
import { WorldConnection } from './connection.js';

/** The server refused a request. The message says why. */
export class SimFeedError extends Error {
  constructor(readonly status: number, message: string) { super(message); }
}

/** The HTTP part of SimFeed. For live movement use `connect`, and for video use `VideoPlayer` with `mount.streams.webRtc`. */
export class SimFeedClient {
  private readonly server: string;

  /** @param server Such as http://localhost:8080. Left out, the server that this page came from. */
  constructor(server: string = location.origin) { this.server = server.replace(/\/+$/, ''); }

  status() { return this.json<ServerStatus>('GET', '/api/status'); }

  /** The ground height at a place. Add to groundAltitude to put something above the ground. */
  terrain(latitude: number, longitude: number) { return this.json<TerrainHeight>('GET', `/api/terrain?latitude=${latitude}&longitude=${longitude}`); }

  createWorld(name?: string) { return this.json<World>('POST', '/api/worlds', { name }); }
  world(worldId: string) { return this.json<World>('GET', path(worldId)); }
  deleteWorld(worldId: string) { return this.send('DELETE', path(worldId)); }

  entities(worldId: string) { return this.json<Entity[]>('GET', path(worldId, 'entities')); }
  entity(worldId: string, id: string) { return this.json<Entity>('GET', path(worldId, 'entities', id)); }
  addEntity(worldId: string, entity: CreateEntityRequest) { return this.json<Entity>('POST', path(worldId, 'entities'), entity); }
  updateEntity(worldId: string, id: string, change: UpdateEntityRequest) { return this.json<Entity>('PATCH', path(worldId, 'entities', id), change); }
  deleteEntity(worldId: string, id: string) { return this.send('DELETE', path(worldId, 'entities', id)); }

  /** Shows something about an entity in every video that sees it. Adding it again changes how it looks. */
  addEntityOverlay(worldId: string, id: string, overlay: EntityOverlay, look: OverlayLook = {}, mountId?: string) { return this.json<Entity>('PUT', entityOverlay(worldId, id, overlay, mountId), look); }
  /** With a mount, removes what only that camera shows. Without one, removes what all of them show. */
  removeEntityOverlay(worldId: string, id: string, overlay: EntityOverlay, mountId?: string) { return this.json<Entity>('DELETE', entityOverlay(worldId, id, overlay, mountId)); }

  /** Writes something about a camera in its own video. Adding it again changes how it looks. */
  addCameraOverlay(worldId: string, mountId: string, overlay: CameraOverlay, look: OverlayLook = {}) { return this.json<Mount>('PUT', `${path(worldId, 'mounts', mountId)}/overlays/${overlay}`, look); }
  removeCameraOverlay(worldId: string, mountId: string, overlay: CameraOverlay) { return this.json<Mount>('DELETE', `${path(worldId, 'mounts', mountId)}/overlays/${overlay}`); }

  mounts(worldId: string) { return this.json<Mount[]>('GET', path(worldId, 'mounts')); }
  mount(worldId: string, id: string) { return this.json<Mount>('GET', path(worldId, 'mounts', id)); }
  addMount(worldId: string, mount: CreateMountRequest) { return this.json<Mount>('POST', path(worldId, 'mounts'), mount); }
  updateMount(worldId: string, id: string, change: UpdateMountRequest) { return this.json<Mount>('PATCH', path(worldId, 'mounts', id), change); }
  updateCamera(worldId: string, mountId: string, change: UpdateCameraRequest) { return this.json<Mount>('PATCH', `${path(worldId, 'mounts', mountId)}/camera`, change); }
  deleteMount(worldId: string, id: string) { return this.send('DELETE', path(worldId, 'mounts', id)); }

  /**
   * Keeps an entity in the middle of the camera's picture, or whatever is at a place in it: x and y go from 0 to 1. The live
   * feedback has the pan and tilt. It ends with stopTracking, when somebody pans or tilts the camera, and when the entity is removed.
   */
  track(worldId: string, mountId: string, what: TrackRequest) { return this.json<Mount>('PUT', `${path(worldId, 'mounts', mountId)}/tracking`, what); }
  stopTracking(worldId: string, mountId: string) { return this.json<Mount>('DELETE', `${path(worldId, 'mounts', mountId)}/tracking`); }

  /** The address of a JPEG of what the camera sees now. */
  snapshotUrl(worldId: string, mountId: string) { return `${this.server}${path(worldId, 'mounts', mountId)}/snapshot.jpg`; }

  /** Opens the live connection of a world. */
  connect(worldId: string) { return new WorldConnection(`${this.server.replace(/^http/, 'ws')}/ws/worlds/${encodeURIComponent(worldId)}`); }

  private async json<T>(method: string, path: string, body?: unknown) { return await (await this.send(method, path, body)).json() as T; }

  private async send(method: string, path: string, body?: unknown) {
    const response = await fetch(this.server + path, {
      method, ...(body === undefined ? {} : { headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) }),
    });
    if (response.ok) return response;
    const error = await response.json().then((e: { error?: string }) => e.error, () => undefined);
    throw new SimFeedError(response.status, error ?? response.statusText);
  }
}

const path = (worldId: string, list?: string, id?: string) =>
  `/api/worlds/${encodeURIComponent(worldId)}${list ? `/${list}` : ''}${id === undefined ? '' : `/${encodeURIComponent(id)}`}`;

const entityOverlay = (worldId: string, id: string, overlay: EntityOverlay, mountId?: string) =>
  `${path(worldId, 'entities', id)}/overlays/${overlay}${mountId === undefined ? '' : `?mountId=${encodeURIComponent(mountId)}`}`;
