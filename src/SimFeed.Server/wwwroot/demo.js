import * as maplibregl from './lib/maplibre/maplibre-gl.mjs';
import { SimFeedClient, VideoPlayer } from './simfeed/index.js';

const $ = id => document.getElementById(id);
const client = new SimFeedClient();
const map = new maplibregl.Map({
  container: 'map', style: 'https://tiles.openfreemap.org/styles/liberty', center: [9.5215, 47.14], zoom: 13,
  // The tiles come through the SimFeed server, which keeps them for the video too.
  transformRequest: url => ({ url: url.replace(/^https:\/\/tiles\.openfreemap\.org\/planet\/[^/]+\/(\d+\/\d+\/\d+)\.pbf$/, `${location.origin}/api/tiles/map/$1`) }),
});
map.addControl(new maplibregl.NavigationControl());

/** What is in the world: id -> { kind, name, coordinates [longitude, latitude, altitude], heading, height, speed, marker, streams, camera } */
const items = new Map();
let worldId, live, selected, watching, player;

const flying = ['drone', 'fixedWingDrone', 'aircraft', 'boeing737', 'bigBird', 'smallBird'];
const say = text => { $('message').textContent = text; };
const attempt = action => async (...args) => {
  try { await action(...args); } catch (e) { say(e.message); }
};

// ---- the world

async function openWorld(id) {
  live?.close();
  player?.stop();
  [...items.keys()].forEach(forget);
  watching = player = undefined;
  select(undefined);
  worldId = id;
  history.replaceState(null, '', `#world=${id}`);
  live = client.connect(id);
  live.on('event', attempt(async e => {
    if (e.change === 'worldRemoved') return say('This world was removed.');
    if (e.change.endsWith('Removed')) return forget(e.id);
    if (!items.has(e.id)) await take(e.change === 'mountAdded' ? await client.mount(worldId, e.id) : await client.entity(worldId, e.id));
  }));
  live.on('feedback', f => {
    for (const m of f.mounts) {
      const item = items.get(m.id);
      if (!item) continue;
      item.camera = m.camera;
      item.trackedEntityId = m.trackedEntityId;
      if (m.id === watching) $('sensor').value = m.camera.sensor;
      if (!item.speed) show(item, m.coordinates, m.orientation.heading);
    }
  });
  live.on('error', e => console.warn(e.error));
  const world = await client.world(id);
  await Promise.all([...world.mounts, ...world.entities].map(take));
  const first = world.mounts[0] ?? world.entities[0];
  if (first) map.jumpTo({ center: first.coordinates.slice(0, 2) });
  if (world.mounts[0]) watch(world.mounts[0].id);
  else say('Add a camera on the map, or pick one from the list.');
}

async function take(thing) {
  const kind = thing.streams ? 'camera' : thing.model;
  const element = document.createElement('div');
  element.className = `marker ${kind}`;
  element.title = thing.name;
  const marker = new maplibregl.Marker({ element, draggable: true }).setLngLat(thing.coordinates.slice(0, 2)).addTo(map);
  const item = { id: thing.id, kind, name: thing.name, coordinates: thing.coordinates, heading: thing.orientation.heading, height: 0, speed: 0, marker, streams: thing.streams, camera: thing.camera };
  items.set(thing.id, item);
  marker.on('dragstart', () => select(item));
  marker.on('dragend', attempt(async () => {
    const { lat, lng } = marker.getLngLat().wrap();
    await moveTo(item, lat, lng);
  }));
  element.addEventListener('click', e => { e.stopPropagation(); select(item); });
  item.height = thing.coordinates[2] - (await client.terrain(thing.coordinates[1], thing.coordinates[0])).groundAltitude;
  list();
  return item;
}

function forget(id) {
  const item = items.get(id);
  if (!item) return;
  item.marker.remove();
  items.delete(id);
  if (selected === item) select(undefined);
  if (watching === id) {
    player?.stop();
    watching = player = undefined;
    say('This camera was removed.');
  }
  list();
}

function show(item, coordinates, heading) {
  item.coordinates = coordinates;
  item.heading = heading;
  item.marker.setLngLat(coordinates.slice(0, 2));
  if (item === selected && document.activeElement !== $('heading')) $('heading').value = Math.round(heading);
}

/** Heights are always above the ellipsoid, so ask for the ground there first. */
async function moveTo(item, latitude, longitude) {
  const { groundAltitude } = await client.terrain(latitude, longitude);
  send(item, [longitude, latitude, groundAltitude + item.height]);
}

function send(item, coordinates) {
  show(item, coordinates, item.heading);
  const orientation = { heading: item.heading, pitch: 0, roll: 0 };
  if (item.kind === 'camera') live.moveMount(item.id, coordinates, orientation);
  else live.moveEntity(item.id, coordinates, orientation);
}

// ---- the list and the form

function list() {
  $('items').replaceChildren(...[...items.values()].map(item => {
    const button = document.createElement('button');
    button.type = 'button';
    button.textContent = `${item.name}${item.id === watching ? ' (on screen)' : ''}`;
    button.setAttribute('aria-pressed', item === selected);
    button.onclick = () => { select(item); if (item.kind === 'camera') watch(item.id); };
    const row = document.createElement('li');
    row.append(button);
    return row;
  }));
}

function select(item) {
  selected?.marker.getElement().classList.remove('selected');
  selected = item;
  item?.marker.getElement().classList.add('selected');
  $('edit').hidden = !item;
  $('paint').hidden = $('paint2').hidden = item?.kind === 'camera';
  if (item) {
    $('title').textContent = item.name;
    $('height').value = Math.round(item.height * 10) / 10;
    $('heading').value = Math.round(item.heading);
    $('speed').value = item.speed;
  }
  list();
}

$('height').onchange = attempt(async () => {
  selected.height = $('height').valueAsNumber || 0;
  await moveTo(selected, selected.coordinates[1], selected.coordinates[0]);
});
$('heading').onchange = () => {
  selected.heading = $('heading').valueAsNumber || 0;
  send(selected, selected.coordinates);
};
$('speed').oninput = () => { selected.speed = $('speed').valueAsNumber || 0; };
// The first color paints the body and the second one the details. The same color twice gives one solid color.
const palette = { own: '', black: '#1C1C1E', white: '#E8E8E6', grey: '#7A7F85', red: '#C0302A', blue: '#2458A6', green: '#3F6B3A', yellow: '#E0B52A', orange: '#D9661F', tan: '#A8916A', brown: '#5A4432' };
for (const [field, panel] of [['color', 'paint'], ['secondaryColor', 'paint2']]) {
  for (const [name, color] of Object.entries(palette)) {
    const button = document.createElement('button');
    button.type = 'button';
    button.title = name;
    if (color) button.style.background = color; else button.textContent = name;
    // The model's own color brings its own details back too.
    const change = field === 'color' && !color ? { color: '', secondaryColor: '' } : { [field]: color };
    button.onclick = attempt(async () => { await client.updateEntity(worldId, selected.id, change); });
    $(panel).append(button);
  }
}
$('remove').onclick = attempt(async () => {
  if (selected.kind === 'camera') await client.deleteMount(worldId, selected.id);
  else await client.deleteEntity(worldId, selected.id);
});
$('edit').onsubmit = e => e.preventDefault();

// Moves everything that has a speed, ten times a second. The server makes it smooth.
let last = performance.now();
setInterval(() => {
  const now = performance.now(), seconds = (now - last) / 1000;
  last = now;
  for (const item of items.values()) {
    if (!item.speed) continue;
    const metres = item.speed / 3.6 * seconds, angle = item.heading * Math.PI / 180, [longitude, latitude, altitude] = item.coordinates;
    send(item, [
      longitude + metres * Math.sin(angle) / (111320 * Math.cos(latitude * Math.PI / 180)),
      latitude + metres * Math.cos(angle) / 111320,
      altitude,
    ]);
  }
}, 100);

// Things that move over the ground follow it. Aircraft, drones and birds keep their altitude.
setInterval(() => {
  for (const item of items.values())
    if (item.speed && !flying.includes(item.kind) && item.kind !== 'camera')
      client.terrain(item.coordinates[1], item.coordinates[0]).then(t => { item.coordinates = [item.coordinates[0], item.coordinates[1], t.groundAltitude + item.height]; }, () => {});
}, 500);

// ---- the map

$('tool').onchange = () => map.getContainer().classList.toggle('adding', $('tool').value !== '');
map.on('click', attempt(async e => {
  const kind = $('tool').value;
  if (!kind) return;
  if (!worldId) await openWorld((await client.createWorld()).id);
  const { lat: latitude, lng: longitude } = e.lngLat.wrap();
  const { groundAltitude } = await client.terrain(latitude, longitude);
  const count = [...items.values()].filter(i => i.kind === kind).length + 1;
  const label = kind.replace(/[A-Z]/g, c => ` ${c.toLowerCase()}`);
  const name = `${label[0].toUpperCase()}${label.slice(1)} ${count}`;
  if (kind === 'camera') {
    const mount = await client.addMount(worldId, { name, coordinates: [longitude, latitude, groundAltitude + 60], camera: { pan: 0, tilt: -15, fieldOfView: 60 } });
    watch(mount.id);
  } else await client.addEntity(worldId, { name, model: kind, coordinates: [longitude, latitude, groundAltitude + (flying.includes(kind) ? 40 : 0)], stickToGround: !flying.includes(kind) });
}));

// ---- the video

async function watch(id) {
  if (watching === id) return;
  player?.stop();
  watching = id;
  const mount = await client.mount(worldId, id);
  if (watching !== id) return;
  $('sensor').value = mount.camera.sensor;
  player = new VideoPlayer($('video'), mount.streams.webRtc, (state, reason) => {
    say({ connecting: 'Starting the camera…', playing: '', stopped: '', waiting: `${reason} Trying again.` }[state]);
  });
  list();
}

$('sensor').onchange = attempt(async () => {
  if (watching) await client.updateCamera(worldId, watching, { sensor: $('sensor').value });
});

let grip;
const screen = $('screen');
screen.onpointerdown = e => {
  const camera = items.get(watching)?.camera;
  if (!camera) return;
  screen.setPointerCapture(e.pointerId);
  grip = { x: e.clientX, y: e.clientY, ...camera };
};
screen.onpointermove = e => {
  if (!grip) return;
  if (items.get(watching)?.trackedEntityId) {
    // Telemetry does not end the tracking of an entity, so turning by hand starts from where the camera is when it has ended.
    const mine = grip;
    Object.assign(mine, { x: e.clientX, y: e.clientY });
    mine.stopping ??= client.stopTracking(worldId, watching).then(m => {
      Object.assign(mine, { pan: m.camera.pan, tilt: m.camera.tilt });
      const item = items.get(m.id);
      if (item) item.trackedEntityId = undefined;
    }, e => say(e.message));
    return;
  }
  const degrees = grip.fieldOfView / screen.clientWidth;
  live.pointCamera(watching, { pan: grip.pan - (e.clientX - grip.x) * degrees, tilt: grip.tilt + (e.clientY - grip.y) * degrees });
};
screen.onpointerup = screen.onpointercancel = () => { grip = undefined; };
screen.addEventListener('wheel', e => {
  const mount = items.get(watching), camera = mount?.camera;
  if (!camera) return;
  e.preventDefault();
  camera.fieldOfView = Math.min(mount.maxFieldOfView, Math.max(mount.minFieldOfView, camera.fieldOfView * Math.exp(e.deltaY * 0.001)));
  live.pointCamera(watching, { fieldOfView: camera.fieldOfView });
}, { passive: false });

// ---- the header

$('new').onclick = attempt(async () => openWorld((await client.createWorld()).id));
$('share').onclick = attempt(async () => {
  if (!worldId) return say('Make a world first.');
  await navigator.clipboard.writeText(location.href);
  $('share').textContent = 'Copied';
  setTimeout(() => { $('share').textContent = 'Copy link to this world'; }, 1500);
});
async function status() {
  try {
    const s = await client.status();
    $('status').textContent = `${s.gpu} · GPU ${Math.round(s.gpuLoad * 100)}%, CPU ${Math.round(s.cpuLoad * 100)}% · ${s.activeStreams} of ${s.maxActiveStreams} cameras on${s.qualityReduction ? ` · quality reduced by ${s.qualityReduction}` : ''}${s.atLimit ? ' · at its limit' : ''}`;
  } catch { $('status').textContent = 'The server does not answer.'; }
  setTimeout(status, 2000);
}
void status();

const id = new URLSearchParams(location.hash.slice(1)).get('world');
if (id) attempt(openWorld)(id);
