import { WorldConnection } from './connection.js';
/** The server refused a request. The message says why. */
export class SimFeedError extends Error {
    status;
    constructor(status, message) {
        super(message);
        this.status = status;
    }
}
/** The HTTP part of SimFeed. For live movement use `connect`, and for video use `VideoPlayer` with `mount.streams.webRtc`. */
export class SimFeedClient {
    server;
    /** @param server Such as http://localhost:8080. Left out, the server that this page came from. */
    constructor(server = location.origin) { this.server = server.replace(/\/+$/, ''); }
    status() { return this.json('GET', '/api/status'); }
    /** The ground height at a place. Add to groundAltitude to put something above the ground. */
    terrain(latitude, longitude) { return this.json('GET', `/api/terrain?latitude=${latitude}&longitude=${longitude}`); }
    createWorld(name) { return this.json('POST', '/api/worlds', { name }); }
    world(worldId) { return this.json('GET', path(worldId)); }
    deleteWorld(worldId) { return this.send('DELETE', path(worldId)); }
    entities(worldId) { return this.json('GET', path(worldId, 'entities')); }
    entity(worldId, id) { return this.json('GET', path(worldId, 'entities', id)); }
    addEntity(worldId, entity) { return this.json('POST', path(worldId, 'entities'), entity); }
    updateEntity(worldId, id, change) { return this.json('PATCH', path(worldId, 'entities', id), change); }
    deleteEntity(worldId, id) { return this.send('DELETE', path(worldId, 'entities', id)); }
    /** Shows something about an entity in every video that sees it. Adding it again changes how it looks. */
    addEntityOverlay(worldId, id, overlay, look = {}, mountId) { return this.json('PUT', entityOverlay(worldId, id, overlay, mountId), look); }
    /** With a mount, removes what only that camera shows. Without one, removes what all of them show. */
    removeEntityOverlay(worldId, id, overlay, mountId) { return this.json('DELETE', entityOverlay(worldId, id, overlay, mountId)); }
    /** Writes something about a camera in its own video. Adding it again changes how it looks. */
    addCameraOverlay(worldId, mountId, overlay, look = {}) { return this.json('PUT', `${path(worldId, 'mounts', mountId)}/overlays/${overlay}`, look); }
    removeCameraOverlay(worldId, mountId, overlay) { return this.json('DELETE', `${path(worldId, 'mounts', mountId)}/overlays/${overlay}`); }
    mounts(worldId) { return this.json('GET', path(worldId, 'mounts')); }
    mount(worldId, id) { return this.json('GET', path(worldId, 'mounts', id)); }
    addMount(worldId, mount) { return this.json('POST', path(worldId, 'mounts'), mount); }
    updateMount(worldId, id, change) { return this.json('PATCH', path(worldId, 'mounts', id), change); }
    updateCamera(worldId, mountId, change) { return this.json('PATCH', `${path(worldId, 'mounts', mountId)}/camera`, change); }
    deleteMount(worldId, id) { return this.send('DELETE', path(worldId, 'mounts', id)); }
    /**
     * Keeps an entity in the middle of the camera's picture, or whatever is at a place in it: x and y go from 0 to 1. The live
     * feedback has the pan and tilt. It ends with stopTracking, when somebody pans or tilts the camera, and when the entity is removed.
     */
    track(worldId, mountId, what) { return this.json('PUT', `${path(worldId, 'mounts', mountId)}/tracking`, what); }
    stopTracking(worldId, mountId) { return this.json('DELETE', `${path(worldId, 'mounts', mountId)}/tracking`); }
    /** The address of a JPEG of what the camera sees now. */
    snapshotUrl(worldId, mountId) { return `${this.server}${path(worldId, 'mounts', mountId)}/snapshot.jpg`; }
    /** Opens the live connection of a world. */
    connect(worldId) { return new WorldConnection(`${this.server.replace(/^http/, 'ws')}/ws/worlds/${encodeURIComponent(worldId)}`); }
    async json(method, path, body) { return await (await this.send(method, path, body)).json(); }
    async send(method, path, body) {
        const response = await fetch(this.server + path, {
            method, ...(body === undefined ? {} : { headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) }),
        });
        if (response.ok)
            return response;
        const error = await response.json().then((e) => e.error, () => undefined);
        throw new SimFeedError(response.status, error ?? response.statusText);
    }
}
const path = (worldId, list, id) => `/api/worlds/${encodeURIComponent(worldId)}${list ? `/${list}` : ''}${id === undefined ? '' : `/${encodeURIComponent(id)}`}`;
const entityOverlay = (worldId, id, overlay, mountId) => `${path(worldId, 'entities', id)}/overlays/${overlay}${mountId === undefined ? '' : `?mountId=${encodeURIComponent(mountId)}`}`;
