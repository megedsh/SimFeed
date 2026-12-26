// What the parts of the demo page share.
import { SimFeedClient } from './simfeed/index.js';

export const $ = id => document.getElementById(id);
export const client = new SimFeedClient();

/**
 * What is in the world: id -> { id, kind, name, coordinates [longitude, latitude, altitude], heading, height, speed, marker, … }.
 * A camera also has streams, camera, video, quality and its limits.
 */
export const items = new Map();

/** The world that is open, its live connection, the selected item and the camera whose video is on screen. */
export const state = { worldId: undefined, live: undefined, selected: undefined, watching: undefined };

export function log(text) {
  const line = document.createElement('li');
  line.textContent = `${new Date().toLocaleTimeString()} ${text}`;
  $('log').prepend(line);
  while ($('log').children.length > 200) $('log').lastChild.remove();
}

/** Runs an action of the user, and shows what went wrong if it fails. */
export const attempt = action => async (...args) => {
  try { await action(...args); } catch (e) { log(e.message); }
};

/** The server's feedback runs behind, so it must not pull back what this page has just moved. */
export const justSent = item => performance.now() - item.sentAt < 700;

export const orientationOf = item => ({ heading: item.heading, pitch: 0, roll: 0 });

export const normalize = degrees => ((degrees % 360) + 360) % 360;

/** Where it looks on the map: for a camera, the heading of the mount and its own pan. */
export const directionOf = item => normalize(item.heading + (item.camera?.pan ?? 0));

/** A place some metres away, in a direction clockwise from north. Returns [longitude, latitude]. */
export function offset([longitude, latitude], bearing, metres) {
  const angle = bearing * Math.PI / 180;
  return [
    longitude + metres * Math.sin(angle) / (111320 * Math.cos(latitude * Math.PI / 180)),
    latitude + metres * Math.cos(angle) / 111320,
  ];
}
