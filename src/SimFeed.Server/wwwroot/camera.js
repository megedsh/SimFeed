// The video of one camera, and everything that turns, zooms and moves it: the mouse, the buttons and the keys.
import { VideoPlayer } from './simfeed/index.js';
import { $, attempt, client, directionOf, items, log, offset, state } from './state.js';
import { choose, list, send } from './demo.js';
import { showValues } from './form.js';

let player;
/** Cameras whose stream was stopped by hand. Only the button starts it again. */
const stoppedStreams = new Set();
const say = text => { $('message').textContent = text; };
const watched = () => items.get(state.watching);

// ---- the video

export async function watch(id) {
  if (state.watching === id) return;
  stopWatching();
  state.watching = id;
  list();
  const item = items.get(id);
  $('watched').textContent = item.name;
  $('stream').hidden = $('save').hidden = false;
  showTracking();
  if (stoppedStreams.has(id)) return stopStream();
  startStream();
}

export function stopWatching(why = 'Add a camera on the map, or pick one from the list.') {
  player?.stop();
  player = state.watching = undefined;
  aim = undefined;
  turned = aimChanged = false;   // or the wheel would end the tracking of the next camera
  $('watched').textContent = 'No camera';
  $('untrack').hidden = $('stream').hidden = $('save').hidden = true;
  say(why);
}

function startStream() {
  $('stream').textContent = 'Stop stream';
  player = new VideoPlayer($('video'), watched().streams.webRtc, (playerState, reason) => {
    say({ connecting: 'Starting the camera…', playing: '', stopped: '', waiting: `${reason} Trying again.` }[playerState]);
  });
}

function stopStream() {
  player?.stop();
  player = undefined;
  $('stream').textContent = 'Start stream';
  say('Stream stopped');
}

$('stream').onclick = () => {
  if (player) {
    stoppedStreams.add(state.watching);
    stopStream();
  } else {
    stoppedStreams.delete(state.watching);
    startStream();
  }
};

$('save').onclick = attempt(async () => {
  const name = watched().name;
  const response = await fetch(client.snapshotUrl(state.worldId, state.watching));
  if (!response.ok) throw new Error((await response.json().catch(() => ({}))).error ?? response.statusText);
  const link = document.createElement('a');
  link.href = URL.createObjectURL(await response.blob());
  link.download = `${name}.jpg`;
  link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 10000);
});

// ---- tracking

export function showTracking() {
  const tracked = watched()?.trackedEntityId;
  $('untrack').hidden = !tracked;
  if (tracked) $('untrack').textContent = `Stop tracking ${items.get(tracked)?.name ?? tracked}`;
}

async function stopTracking(mount) {
  await client.stopTracking(state.worldId, mount.id);
  mount.trackedEntityId = undefined;
  showTracking();
}

$('untrack').onclick = attempt(() => stopTracking(watched()));

/** Tracks what is at a place in the picture, from 0, 0 to 1, 1. */
async function track(x, y) {
  const mount = watched();
  if (!mount || x < 0 || x > 1 || y < 0 || y > 1) return;
  mount.trackedEntityId = (await client.track(state.worldId, mount.id, { x, y })).trackedEntityId;
  aim = undefined;
  turned = false;
  showTracking();
  log(`${mount.name} tracks ${items.get(mount.trackedEntityId)?.name ?? mount.trackedEntityId}. Drag the video to stop.`);
}

// ---- turning and zooming

const zoomPerNotch = 1.15, stillPixels = 4;
let aim, aimedAt = 0, turned = false, aimChanged = false, aiming = false;
const clamp = (value, min, max) => Math.min(max, Math.max(min, value));

/** Moves the camera as if the picture is held: the distance is in widths of the picture. */
function turn(right, down, zoomSteps) {
  const mount = watched(), now = mount?.camera;
  if (!now) return;
  // Feedback runs a little behind, so a movement goes on from where it was, not from the last feedback.
  if (!aim || performance.now() - aimedAt > 700) aim = { pan: now.pan, tilt: now.tilt, fieldOfView: now.fieldOfView };
  // While the server turns the camera, only the zoom goes on from here.
  if (mount.trackedEntityId && !turned) Object.assign(aim, { pan: now.pan, tilt: now.tilt });
  turned ||= right !== 0 || down !== 0;
  aimedAt = performance.now();
  aim.pan -= right * aim.fieldOfView;
  if (!(mount.minPan <= -180 && mount.maxPan >= 180)) aim.pan = clamp(aim.pan, mount.minPan, mount.maxPan);
  aim.tilt = clamp(aim.tilt + down * aim.fieldOfView, mount.minTilt, mount.maxTilt);
  aim.fieldOfView = clamp(aim.fieldOfView * zoomPerNotch ** -zoomSteps, mount.minFieldOfView, mount.maxFieldOfView);
  aimChanged = true;
  if (!aiming) void sendAim();
}

/** A mouse reports more often than the camera needs, so only the newest direction is sent. */
async function sendAim() {
  aiming = true;
  while (aimChanged) {
    const mount = watched();
    // Telemetry does not end the tracking, so the first direction by hand waits until it has ended.
    if (mount && turned && mount.trackedEntityId) {
      await attempt(stopTracking)(mount);
      if (watched() !== mount) continue;   // another camera is on screen now, and may have been turned already
      if (mount.trackedEntityId) {
        aim = undefined;
        turned = aimChanged = false;
        break;
      }
    }
    aimChanged = false;
    // A camera that holds an azimuth and elevation is let go by hand, and not by the wheel.
    const hold = turned ? false : undefined;
    turned = false;
    if (mount && aim) state.live.pointCamera(mount.id, { pan: aim.pan, tilt: aim.tilt, fieldOfView: aim.fieldOfView, hold });
    await new Promise(done => setTimeout(done, 30));
  }
  aiming = false;
}

/** The picture keeps its shape, so it may be narrower or lower than its place. */
function picture() {
  const video = $('video'), box = video.getBoundingClientRect(), shape = video.videoWidth / video.videoHeight || 16 / 9;
  const width = Math.max(1, Math.min(box.width, box.height * shape)), height = width / shape;
  return { width, height, left: box.left + (box.width - width) / 2, top: box.top + (box.height - height) / 2 };
}

const screen = $('screen');
/** The camera on screen is the one that the mouse moves, so it is the selected one too. */
function selectWatched() {
  const mount = watched();
  if (mount && state.selected !== mount) choose(mount);
}
let grip;
screen.onpointerdown = e => {
  if (e.button !== 0 || !watched()) return;
  document.activeElement?.blur();   // the keys are for the camera again, not for a text box
  selectWatched();
  screen.setPointerCapture(e.pointerId);
  grip = { x: e.clientX, y: e.clientY, moving: false };
};
screen.onpointermove = e => {
  // A click is never quite still, and must not turn a camera that tracks something.
  if (!grip || !grip.moving && Math.hypot(e.clientX - grip.x, e.clientY - grip.y) < stillPixels) return;
  // While a camera holds its azimuth, its pan changes with the mount, so an earlier turn of the wheel does not know it.
  if (!grip.moving && watched()?.camera?.hold) aim = undefined;
  const { width } = picture();
  turn((e.clientX - grip.x) / width, (e.clientY - grip.y) / width, 0);
  grip = { x: e.clientX, y: e.clientY, moving: true };
};
screen.onpointerup = screen.onpointercancel = () => { grip = undefined; };
screen.ondblclick = attempt(async e => {
  if (!player || !$('video').videoWidth) return;   // nothing to point at, such as when the stream is stopped
  const at = picture();
  await track((e.clientX - at.left) / at.width, (e.clientY - at.top) / at.height);
});
screen.addEventListener('wheel', e => {
  if (!watched()) return;
  e.preventDefault();
  selectWatched();
  turn(0, 0, -e.deltaY / (e.deltaMode === 1 ? 3 : 100));
}, { passive: false });

// ---- buttons that are held

let padRates, keyRates, sentRates = false;
const selectedCamera = () => state.selected?.kind === 'camera' ? state.selected : undefined;

/** It has to be repeated for as long as a button or key is held. */
function sendPtz() {
  const camera = selectedCamera(), rates = padRates ?? keyRates;
  if (!camera?.camera || !rates && !sentRates) return;
  sentRates = !!rates;
  const speed = camera.camera.fieldOfView / 3;   // slower when zoomed in, so that it feels the same
  const [pan, tilt, zoom] = rates ?? [0, 0, 0];
  state.live.sendPtz({ mountId: camera.id, panRate: pan * speed, tiltRate: tilt * speed, zoomRate: zoom });
}
setInterval(sendPtz, 100);

for (const button of $('pad').children) {
  const rates = button.dataset.rates.split(',').map(Number);
  button.onpointerdown = e => {
    if (e.button !== 0) return;
    button.setPointerCapture(e.pointerId);
    padRates = rates;
    aim = undefined;
    sendPtz();
  };
  button.onpointerup = button.onpointercancel = button.onlostpointercapture = () => {
    if (padRates !== rates) return;
    padRates = undefined;
    sendPtz();
  };
}

// ---- the keys

const usualSpeed = 4, speeds = [1, 2, 5, 10, 20, 50, 100, 200, 500];   // metres per second
const climbShare = 0.5;
/** Metres above the ground. The server draws no camera lower than this, whatever its altitude says. */
const lowestHeight = 1;
const cameraKeys = ['KeyW', 'KeyA', 'KeyS', 'KeyD', 'KeyQ', 'KeyE', 'KeyR', 'KeyF', 'KeyC', 'ShiftLeft'];
const held = new Set();
let flownItem, ground, askingForGround = false, steeredAt = performance.now();

const flySpeed = () => speeds[$('fly').value];
function showFlySpeed() { $('flyText').textContent = `${Math.round(flySpeed() * 36) / 10} km/h (${flySpeed()} m/s)`; }
$('fly').value = usualSpeed;
$('fly').oninput = showFlySpeed;
showFlySpeed();

const typing = () => document.activeElement?.matches('textarea, input:not([type=range], [type=checkbox])');

addEventListener('keydown', e => {
  // With Ctrl, Alt or the Windows key, the key is a shortcut of the browser.
  if (!cameraKeys.includes(e.code) || e.ctrlKey || e.altKey || e.metaKey || typing() || !selectedCamera()) return;
  held.add(e.code);   // by its place on the keyboard, so that it works in every language
  e.preventDefault();   // so that the letters do not also pick an entry in a list
});
addEventListener('keyup', e => held.delete(e.code));
addEventListener('blur', () => held.clear());

/** The camera that the keys move now, or have just moved. */
export function flown(item) { return item === flownItem; }

async function steer() {
  const now = performance.now(), seconds = Math.min(0.2, (now - steeredAt) / 1000);
  steeredAt = now;
  const camera = !typing() ? selectedCamera() : undefined;
  const axis = (plus, minus) => camera ? held.has(plus) - held.has(minus) : 0;
  const forward = axis('KeyW', 'KeyS'), right = axis('KeyD', 'KeyA'), up = axis('ShiftLeft', 'KeyC');
  const pan = axis('KeyE', 'KeyQ'), tilt = axis('KeyR', 'KeyF');

  if (pan || tilt) {
    keyRates = [pan, tilt, 0];
    aim = undefined;
    sendPtz();
  } else if (keyRates) {
    keyRates = undefined;
    sendPtz();
  }

  const stopped = flownItem;
  flownItem = forward || right || up ? camera : undefined;
  if (flownItem) {
    const item = flownItem;
    if (item !== stopped) ground = undefined;
    const metres = flySpeed() * seconds;
    let [longitude, latitude, altitude] = item.coordinates;
    if (forward || right) [longitude, latitude] = offset(item.coordinates, directionOf(item) + Math.atan2(right, forward) * 180 / Math.PI, metres);
    altitude += up * climbShare * metres;
    if (up) {
      // Below the ground the picture would stand still, and going up would first have to make up for all of that.
      if (ground !== undefined) altitude = Math.max(altitude, ground + lowestHeight);
      void findGround(item);
    }
    send(item, [longitude, latitude, altitude]);
  }
  // The ground is different where it went, so the height in the form is found again.
  if (!stopped || stopped === flownItem || !items.has(stopped.id)) return;
  const [longitude, latitude] = stopped.coordinates;
  const { groundAltitude } = await client.terrain(latitude, longitude);
  if (items.get(stopped.id) !== stopped) return;
  if (flownItem !== stopped && stopped.coordinates[2] < groundAltitude + lowestHeight) send(stopped, [longitude, latitude, groundAltitude + lowestHeight]);
  stopped.height = stopped.coordinates[2] - groundAltitude;
  if (stopped === state.selected) showValues();
}
setInterval(attempt(steer), 50);

/** Asks for the ground below a camera that goes up or down, one question at a time. */
async function findGround(item) {
  if (askingForGround) return;
  askingForGround = true;
  try {
    const [longitude, latitude] = item.coordinates;
    const answer = await client.terrain(latitude, longitude);
    if (flownItem === item) ground = answer.groundAltitude;
  } catch { /* it is asked again at the next step, and when the camera stops, which shows what went wrong */ }
  finally { askingForGround = false; }
}
