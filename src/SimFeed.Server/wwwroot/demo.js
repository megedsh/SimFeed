import * as maplibregl from './lib/maplibre/maplibre-gl.mjs';
import { $, attempt, client, directionOf, items, justSent, log, offset, orientationOf, state } from './state.js';
import { flown, watch, stopWatching, showTracking } from './camera.js';
import { showForm, showValues, words } from './form.js';
import './panels.js';

const map = new maplibregl.Map({
  container: 'map', style: 'https://tiles.openfreemap.org/styles/liberty', center: [9.5215, 47.14], zoom: 13,
  // The tiles come through the SimFeed server, which keeps them for the video too.
  transformRequest: url => ({ url: url.replace(/^https:\/\/tiles\.openfreemap\.org\/planet\/[^/]+\/(\d+\/\d+\/\d+)\.pbf$/, `${location.origin}/api/tiles/map/$1`) }),
});
map.addControl(new maplibregl.NavigationControl());

const flying = ['drone', 'fixedWingDrone', 'aircraft', 'boeing737', 'bigBird', 'smallBird'];

// ---- the world

async function openWorld(id) {
  state.live?.close();
  [...items.keys()].forEach(forget);
  stopWatching();
  select(undefined);
  state.worldId = id;
  history.replaceState(null, '', `#world=${id}`);
  const live = state.live = client.connect(id);
  const current = () => state.live === live;
  live.on('event', attempt(async e => {
    if (!current()) return;
    if (e.change === 'worldRemoved') return log('This world was removed.');
    if (e.change.endsWith('Removed')) return forget(e.id);
    if (items.has(e.id)) return;
    const thing = e.change === 'mountAdded' ? await client.mount(id, e.id) : await client.entity(id, e.id);
    if (current()) await take(thing);
  }));
  live.on('feedback', f => {
    if (!current()) return;
    for (const m of f.mounts) {
      const item = items.get(m.id);
      if (!item) continue;
      item.camera = m.camera;
      item.trackedEntityId = m.trackedEntityId;
      // What this page moves itself is not moved back by what the server says.
      if (!item.speed && !flown(item) && !justSent(item)) show(item, m.coordinates, m.orientation.heading);
      if (item === state.selected) showValues();
    }
    showTracking();
    drawViews();
  });
  // Hundreds of entities send thousands of messages a second, so only the newest of each is shown, once a picture.
  const moved = new Map();
  live.on('entityFeedback', f => {
    if (!current()) return;
    if (!moved.size) requestAnimationFrame(() => {
      for (const newest of current() ? moved.values() : []) {
        const item = items.get(newest.id);
        if (item && !item.speed && !justSent(item)) show(item, newest.coordinates, newest.orientation.heading);
      }
      moved.clear();
    });
    moved.set(f.id, f);
  });
  live.on('error', e => current() && log(`The server says: ${e.error}`));
  live.on('connected', on => current() && log(on ? 'Connected to the world.' : 'The live connection was lost.'));
  const world = await client.world(id);
  if (!current()) return;
  await Promise.all([...world.mounts, ...world.entities].map(take));
  if (!current()) return;
  const first = items.get((world.mounts[0] ?? world.entities[0])?.id);
  if (!first) return;
  map.jumpTo({ center: first.coordinates.slice(0, 2) });
  if (first.kind === 'camera') choose(first);
}

// Seen from above, looking north.
const shapes = { camera: 'M 5,8 H 9 V 5 L 6,0 H 16 L 13,5 V 8 H 17 V 22 H 5 Z', other: 'M 11,0 L 20,22 L 11,17 L 2,22 Z' };

async function take(thing) {
  if (items.has(thing.id)) return items.get(thing.id);   // the event and the answer to the request both bring it
  const camera = !!thing.streams;
  const element = document.createElement('div');
  element.className = `marker ${camera ? 'camera' : thing.model}`;
  element.title = thing.name;
  element.innerHTML = `<svg width="22" height="22" viewBox="0 0 22 22"><path d="${camera ? shapes.camera : shapes.other}"/></svg>`;
  const marker = new maplibregl.Marker({ element, draggable: true, rotationAlignment: 'map' }).setLngLat(thing.coordinates.slice(0, 2)).addTo(map);
  const item = {
    id: thing.id, kind: camera ? 'camera' : thing.model, name: thing.name, coordinates: thing.coordinates, heading: thing.orientation.heading,
    height: 0, speed: 0, sentAt: -Infinity, marker,
    streams: thing.streams, camera: thing.camera, video: thing.video, quality: thing.quality, trackedEntityId: thing.trackedEntityId,
    minFieldOfView: thing.minFieldOfView, maxFieldOfView: thing.maxFieldOfView, minPan: thing.minPan, maxPan: thing.maxPan, minTilt: thing.minTilt, maxTilt: thing.maxTilt,
  };
  items.set(thing.id, item);
  marker.setRotation(directionOf(item));
  marker.on('dragstart', () => choose(item));
  // It moves in the video while it is dragged, and ends at its height above the ground where it is dropped.
  marker.on('drag', () => {
    const { lat, lng } = marker.getLngLat().wrap();
    send(item, [lng, lat, item.coordinates[2]]);
  });
  marker.on('dragend', attempt(async () => {
    const { lat, lng } = marker.getLngLat().wrap();
    await moveTo(item, lat, lng);
  }));
  element.addEventListener('click', e => { e.stopPropagation(); choose(item); });
  list();
  drawViews();
  item.height = thing.coordinates[2] - (await client.terrain(thing.coordinates[1], thing.coordinates[0])).groundAltitude;
  if (item === state.selected) showValues();
  return item;
}

function forget(id) {
  const item = items.get(id);
  if (!item) return;
  item.marker.remove();
  items.delete(id);
  if (state.selected === item) select(undefined);
  if (state.watching === id) stopWatching('This camera was removed.');
  list();
  drawViews();
}

export function show(item, coordinates, heading) {
  item.coordinates = coordinates;
  item.heading = heading;
  item.marker.setLngLat(coordinates.slice(0, 2));
  item.marker.setRotation(directionOf(item));
  if (item === state.selected) showValues();
  if (item.kind === 'camera') drawViews();
}

/** Heights are always above the ellipsoid, so ask for the ground there first. */
export async function moveTo(item, latitude, longitude) {
  const { groundAltitude } = await client.terrain(latitude, longitude);
  if (items.get(item.id) !== item) return;   // removed, or another world is open and may have the same id
  send(item, [longitude, latitude, groundAltitude + item.height]);
}

export function send(item, coordinates) {
  item.sentAt = performance.now();
  show(item, coordinates, item.heading);
  if (item.kind === 'camera') state.live.moveMount(item.id, coordinates, orientationOf(item));
  else state.live.moveEntity(item.id, coordinates, orientationOf(item));
}

// ---- the list

const bin = '<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.3"><path d="M2 4h12M6 4V2h4v2M4 4l1 10h6l1-10M7 6.500v5M9 6.500v5"/></svg>';

export function list() {
  $('items').replaceChildren(...[...items.values()].map(item => {
    const name = document.createElement('button');
    name.type = 'button';
    name.className = 'name';
    name.textContent = `${item.name}${item.id === state.watching ? ' (on screen)' : ''}`;
    name.setAttribute('aria-pressed', item === state.selected);
    name.onclick = () => choose(item);
    const remove = document.createElement('button');
    remove.type = 'button';
    remove.className = 'delete';
    remove.title = 'Delete';
    remove.setAttribute('aria-label', `Delete ${item.name}`);
    remove.innerHTML = bin;
    remove.onclick = attempt(() => removeItem(item));
    const row = document.createElement('li');
    row.append(name, remove);
    return row;
  }));
}

export async function removeItem(item) {
  if (item.kind === 'camera') await client.deleteMount(state.worldId, item.id);
  else await client.deleteEntity(state.worldId, item.id);
}

function select(item) {
  if (item === state.selected) return;
  // What was typed is sent while the item that it belongs to is still the selected one.
  if ($('edit').contains(document.activeElement)) document.activeElement.blur();
  state.selected?.marker.getElement().classList.remove('selected');
  state.selected = item;
  item?.marker.getElement().classList.add('selected');
  list();
  showForm();
}

/** Selects an item, and puts it on screen when it is a camera. */
export function choose(item) {
  select(item);
  if (item.kind === 'camera') attempt(watch)(item.id);
}

// ---- what a camera sees, as a sector on the map

let viewsDrawn = false;
function drawViews() {
  if (viewsDrawn) return;
  viewsDrawn = true;
  requestAnimationFrame(() => {
    viewsDrawn = false;
    map.getSource('views')?.setData({
      type: 'FeatureCollection',
      features: [...items.values()].filter(i => i.kind === 'camera' && i.camera).map(item => {
        const from = item.coordinates.slice(0, 2), steps = 16;
        const arc = Array.from({ length: steps + 1 }, (_, i) => offset(from, directionOf(item) + item.camera.fieldOfView * (i / steps - 0.5), 1000));
        item.marker.setRotation(directionOf(item));
        return { type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [[from, ...arc, from]] } };
      }),
    });
  });
}
map.on('load', () => {
  map.addSource('views', { type: 'geojson', data: { type: 'FeatureCollection', features: [] } });
  map.addLayer({ id: 'views', type: 'fill', source: 'views', paint: { 'fill-color': '#4169e1', 'fill-opacity': 0.27 } });
  map.addLayer({ id: 'views-edge', type: 'line', source: 'views', paint: { 'line-color': '#4169e1', 'line-opacity': 0.65 } });
  drawViews();
});

// Moves everything that has a speed, ten times a second. The server makes it smooth.
let last = performance.now();
setInterval(() => {
  const now = performance.now(), seconds = (now - last) / 1000;
  last = now;
  for (const item of items.values()) {
    if (item.speed) send(item, [...offset(item.coordinates, item.heading, item.speed / 3.6 * seconds), item.coordinates[2]]);
  }
}, 100);

// Things that move over the ground follow it. Aircraft, drones and birds keep their altitude.
setInterval(() => {
  for (const item of items.values())
    if (item.speed && !flying.includes(item.kind) && item.kind !== 'camera')
      client.terrain(item.coordinates[1], item.coordinates[0]).then(t => { item.coordinates = [item.coordinates[0], item.coordinates[1], t.groundAltitude + item.height]; }, () => {});
}, 500);

// ---- adding

$('tool').onchange = () => map.getContainer().classList.toggle('adding', $('tool').value !== '');
map.on('click', attempt(async e => {
  const kind = $('tool').value;
  if (!kind) return;
  if (!state.worldId) await openWorld((await client.createWorld()).id);
  const { worldId, live } = state;
  const { lat: latitude, lng: longitude } = e.lngLat.wrap();
  const { groundAltitude } = await client.terrain(latitude, longitude);
  const count = [...items.values()].filter(i => i.kind === kind).length + 1;
  const name = `${words(kind)} ${count}`;
  const added = kind === 'camera'
    ? await client.addMount(worldId, { name, coordinates: [longitude, latitude, groundAltitude + 60], camera: { pan: 0, tilt: -15, fieldOfView: 60 } })
    : await client.addEntity(worldId, { name, model: kind, coordinates: [longitude, latitude, groundAltitude + (flying.includes(kind) ? 40 : 0)], stickToGround: !flying.includes(kind) });
  if (state.live !== live) return;   // another world was opened meanwhile
  await take(added);
  if (state.live === live && items.has(added.id)) choose(items.get(added.id));
}));

// ---- the header

$('new').onclick = attempt(async () => openWorld((await client.createWorld()).id));
$('share').onclick = attempt(async () => {
  if (!state.worldId) return log('Make a world first.');
  await navigator.clipboard.writeText(location.href);
  $('share').textContent = 'Copied';
  setTimeout(() => { $('share').textContent = 'Copy link to this world'; }, 1500);
});
async function status() {
  try {
    const s = await client.status();
    const streams = s.streams.map(x => `${x.mountName} ${Math.round(x.framesPerSecond)} fps, GPU ${x.gpuMilliseconds.toFixed(1)} ms, CPU ${x.cpuMilliseconds.toFixed(1)} ms, ${x.viewers} viewers`).join(' · ');
    $('status').textContent = `${s.gpu} · ${s.encoder} · GPU ${Math.round(s.gpuLoad * 100)}%, CPU ${Math.round(s.cpuLoad * 100)}% · ${s.activeStreams} of ${s.maxActiveStreams} cameras on${s.qualityReduction ? ` · quality reduced by ${s.qualityReduction}` : ''}${s.atLimit ? ' · at its limit' : ''}`;
    $('status').title = streams;
  } catch { $('status').textContent = 'The server does not answer.'; }
  setTimeout(status, 2000);
}
void status();

function openFromAddress() {
  const id = new URLSearchParams(location.hash.slice(1)).get('world');
  if (id && id !== state.worldId) attempt(openWorld)(id);
}
addEventListener('hashchange', openFromAddress);   // a link to another world, pasted into this page
openFromAddress();
