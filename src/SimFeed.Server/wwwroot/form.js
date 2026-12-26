// The form of the selected item.
import { $, attempt, client, state } from './state.js';
import { list, moveTo, removeItem, send } from './demo.js';

/** "boundingBox" becomes "Bounding box". */
export const words = name => name === 'hud' ? 'HUD' : name[0].toUpperCase() + name.slice(1).replace(/[A-Z]/g, c => ` ${c.toLowerCase()}`);

const element = (tag, properties = {}, ...children) => {
  const made = Object.assign(document.createElement(tag), properties);
  made.append(...children);
  return made;
};

/** Shows what changes by itself. A field that is being typed in is left alone. */
export function showValues() {
  const item = state.selected;
  if (!item) return;
  const set = (id, value) => { if (document.activeElement !== $(id)) $(id).value = value; };
  set('height', Math.round(item.height * 10) / 10);
  set('heading', Math.round(item.heading * 10) / 10);
  set('speed', item.speed);
  if (item.kind !== 'camera' || !item.camera) return;
  const { pan, tilt, fieldOfView, sensor } = item.camera;
  $('angles').textContent = `Pan ${pan.toFixed(1)}° · Tilt ${tilt.toFixed(1)}° · Field of view ${fieldOfView.toFixed(1)}°`;
  set('sensor', sensor);
  set('quality', item.quality);
  const v = item.video;
  $('videoText').textContent = v ? `${v.width}×${v.height}, ${v.frameRate} fps, ${Math.round(v.bitrateKbps / 100) / 10} Mbps` : '';
}

/** Builds the form for the item that was just selected. */
export function showForm() {
  const item = state.selected;
  $('form').hidden = !item;
  $('title').textContent = item?.name ?? 'Nothing selected';
  $('weather').replaceChildren();
  $('overlays').replaceChildren();
  if (!item) return;
  const camera = item.kind === 'camera';
  $('camera').hidden = !camera;
  $('entity').hidden = camera;
  for (const id of ['sizeWidth', 'sizeHeight', 'sizeLength']) $(id).value = '';
  showValues();
  attempt(camera ? showWeather : showSize)(item);
  attempt(showOverlays)(item);
}

$('height').onchange = attempt(async () => {
  const item = state.selected;
  item.height = $('height').valueAsNumber || 0;
  await moveTo(item, item.coordinates[1], item.coordinates[0]);
});
$('heading').onchange = () => {
  state.selected.heading = $('heading').valueAsNumber || 0;
  send(state.selected, state.selected.coordinates);
};
$('speed').oninput = () => { state.selected.speed = $('speed').valueAsNumber || 0; };
$('edit').onsubmit = e => e.preventDefault();
// Enter ends the typing in a field, which sends it.
$('edit').onkeydown = e => { if (e.key === 'Enter' && e.target.matches('input')) e.target.blur(); };
$('remove').onclick = attempt(() => removeItem(state.selected));

$('sensor').onchange = attempt(async () => {
  await client.updateCamera(state.worldId, state.selected.id, { sensor: $('sensor').value });
});
$('quality').onchange = attempt(async () => {
  const item = state.selected;
  const mount = await client.updateMount(state.worldId, item.id, { quality: $('quality').value });
  Object.assign(item, { video: mount.video, quality: mount.quality });   // the video changes by itself
  if (item === state.selected) showValues();
});

// ---- paint

// The first color paints the body and the second one the details. The same color twice gives one solid color.
const palette = { own: '', black: '#1C1C1E', white: '#E8E8E6', grey: '#7A7F85', red: '#C0302A', blue: '#2458A6', green: '#3F6B3A', yellow: '#E0B52A', orange: '#D9661F', tan: '#A8916A', brown: '#5A4432' };
for (const [field, panel] of [['color', 'paint'], ['secondaryColor', 'paint2']]) {
  for (const [name, color] of Object.entries(palette)) {
    const button = element('button', { type: 'button', title: name });
    if (color) button.style.background = color; else button.textContent = name;
    // The model's own color brings its own details back too.
    const change = field === 'color' && !color ? { color: '', secondaryColor: '' } : { [field]: color };
    button.onclick = attempt(async () => { await client.updateEntity(state.worldId, state.selected.id, change); });
    $(panel).append(button);
  }
}

// ---- size

// The sizes of UsualSize in the contracts, which the server does not tell.
const usualSizes = {
  vehicle: [4.5, 1.8, 1.5], truck: [8, 2.5, 3.2], person: [0.65, 0.6, 1.8], aircraft: [15, 11, 4], boeing737: [39.5, 35.8, 12.5], drone: [1.2, 1.2, 0.4],
  ship: [60, 11, 18], fixedWingDrone: [1.8, 2.9, 0.6], boat: [7, 2.5, 2.2], bigBird: [0.9, 2.2, 0.35], smallBird: [0.22, 0.36, 0.09], personGroup: [3, 3, 1.8],
};
const writeSize = ({ length, width, height }) => {
  $('sizeLength').value = Math.round(length * 1000) / 1000;
  $('sizeWidth').value = Math.round(width * 1000) / 1000;
  $('sizeHeight').value = Math.round(height * 1000) / 1000;
};

/** Asks the server for the size, because another program may have changed it. */
async function showSize(item) {
  const { size } = await client.entity(state.worldId, item.id);
  item.size = size;
  if (item === state.selected && !$('size').contains(document.activeElement)) writeSize(size);
}

for (const id of ['sizeWidth', 'sizeHeight', 'sizeLength']) {
  $(id).onchange = attempt(async () => {
    const item = state.selected;
    const [length, width, height] = usualSizes[item.kind] ?? [2, 2, 2];
    const size = { length: $('sizeLength').valueAsNumber || length, width: $('sizeWidth').valueAsNumber || width, height: $('sizeHeight').valueAsNumber || height };
    writeSize(size);   // at once, because the next field may be left before the server answers
    try {
      item.size = (await client.updateEntity(state.worldId, item.id, { size })).size;
    } catch (e) {
      if (item === state.selected && item.size) writeSize(item.size);   // back to what the server has
      throw e;
    }
  });
}

// ---- weather

/** The server's height of clouds that nobody has set, in metres above the ground. */
const usualCloudHeight = 1500;

async function showWeather(item) {
  const mount = await client.mount(state.worldId, item.id);   // another program may have changed it
  const { groundAltitude: ground } = await client.terrain(mount.coordinates[1], mount.coordinates[0]);
  if (item !== state.selected) return;
  const w = mount.camera.weather, worldId = state.worldId;
  const percent = v => `${Math.round(v * 100)}%`, degrees = v => `${Math.round(v)}°`;
  const slide = (name, format, min, max, step, value, change) => {
    const text = element('span');
    const slider = element('input', { type: 'range', min, max, step, value });
    const write = () => { text.textContent = `${name}: ${format(slider.valueAsNumber)}`; };
    write();
    let sending = false;
    slider.oninput = attempt(async () => {
      write();
      if (sending) return;   // the one that is sending takes the newest value next
      sending = true;
      try {
        let sent;
        do {
          sent = slider.valueAsNumber;
          await client.updateCamera(worldId, item.id, { weather: change(sent) });
        } while (sent !== slider.valueAsNumber);
      } finally { sending = false; }
    });
    return element('label', {}, text, slider);
  };
  $('weather').replaceChildren(
    element('strong', { textContent: 'Weather' }),
    slide('Cloud cover', percent, 0, 1, 0.01, w.cloudCover, v => ({ cloudCover: v })),
    slide('Clouds above ground', v => `${Math.round(v)} m`, 200, 8000, 10, w.cloudAltitude == null ? usualCloudHeight : w.cloudAltitude - ground, v => ({ cloudAltitude: ground + v })),
    slide('Cloud speed', v => `${Math.round(v)} m/s`, 0, 100, 1, w.cloudSpeed, v => ({ cloudSpeed: v })),
    slide('Clouds drift to', degrees, 0, 359, 1, w.cloudHeading, v => ({ cloudHeading: v })),
    slide('Sunlight', percent, 0, 2, 0.01, w.sunlight, v => ({ sunlight: v })),
    slide('Sun direction', degrees, 0, 359, 1, w.sunAzimuth ?? 0, v => ({ sunAzimuth: v })),
    slide('Sun height', degrees, 0, 90, 1, w.sunElevation ?? 0, v => ({ sunElevation: v })),
    slide('Shadows', percent, 0, 1, 0.01, w.shadows, v => ({ shadows: v })),
  );
}

// ---- overlays

const cameraOverlays = ['fieldOfView', 'position', 'height', 'direction', 'hud', 'text'];
const entityOverlays = ['id', 'position', 'velocity', 'boundingBox', 'classification', 'text'];
const overlayColors = { Green: '#40FF60', Yellow: '#FFD040', Red: '#FF6050', Blue: '#60B0FF', White: '#FFFFFF' };
let overlayColor = overlayColors.Green;
/** The camera that the switches of an entity are for. Undefined is all of them. */
let overlayCamera;

const check = (name, on, change) => {
  const box = element('input', { type: 'checkbox', checked: on });
  box.onchange = attempt(async () => {
    try { await change(box.checked); } catch (e) { box.checked = !box.checked; throw e; }
  });
  return element('label', { className: 'check' }, box, words(name));
};

/** What an overlay says. Enter or leaving the field sends it. */
const label = (value, about, change) => {
  const box = element('input', { className: 'text', value: value ?? '', maxLength: 100, title: about, placeholder: about });
  box.onchange = attempt(() => change(box.value));
  return box;
};

/** Asks the server which overlays the item has, because another program may have changed them. */
async function showOverlays(item) {
  const worldId = state.worldId;
  const title = element('strong', { textContent: 'Show in the video' });
  if (item.kind === 'camera') {
    const mount = await client.mount(worldId, item.id);
    const on = new Set(mount.overlays.map(o => o.overlay));
    if (item !== state.selected) return;
    $('overlays').replaceChildren(title, ...cameraOverlays.map(overlay => check(overlay, on.has(overlay), show => show
      ? client.addCameraOverlay(worldId, item.id, overlay)
      : client.removeCameraOverlay(worldId, item.id, overlay))),
      label(mount.text, 'Any text.', text => client.updateMount(worldId, item.id, { text })));
    return;
  }
  const [entity, cameras] = await Promise.all([client.entity(worldId, item.id), client.mounts(worldId)]);
  if (item !== state.selected) return;
  if (!cameras.some(c => c.id === overlayCamera)) overlayCamera = undefined;
  const camera = overlayCamera;
  const where = element('select', { ariaLabel: 'Which cameras show it' }, new Option('In all cameras', ''), ...cameras.map(c => new Option(`Only in ${c.name}`, c.id)));
  where.value = camera ?? '';
  where.onchange = () => {
    overlayCamera = where.value || undefined;
    attempt(showOverlays)(item);
  };
  const on = new Set(entity.overlays.filter(o => (o.mountId ?? undefined) === camera).map(o => o.overlay));
  const switches = entityOverlays.flatMap(overlay => {
    const box = check(overlay, on.has(overlay), async show => {
      if (show) await client.addEntityOverlay(worldId, item.id, overlay, { color: overlayColor }, camera);
      else await client.removeEntityOverlay(worldId, item.id, overlay, camera);
      if (show) on.add(overlay); else on.delete(overlay);
    });
    if (overlay === 'classification') return [box, label(entity.classification, 'Empty says what the model is.', classification => client.updateEntity(worldId, item.id, { classification }))];
    if (overlay === 'text') return [box, label(entity.text, 'Any text.', text => client.updateEntity(worldId, item.id, { text }))];
    return [box];
  });
  const colors = element('div', { className: 'swatches' }, ...Object.entries(overlayColors).map(([name, color]) => {
    const button = element('button', { type: 'button', className: 'swatch', title: name, ariaLabel: `${name} overlays` });
    button.style.background = color;
    button.onclick = attempt(async () => {
      overlayColor = color;
      for (const overlay of on) await client.addEntityOverlay(worldId, item.id, overlay, { color }, camera);   // adding it again changes how it looks
    });
    return button;
  }));
  $('overlays').replaceChildren(title, where, ...switches, colors);
}
