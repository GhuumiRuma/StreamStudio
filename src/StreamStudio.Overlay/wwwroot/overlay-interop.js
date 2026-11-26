let nextId = 1;
const previews = new Map();
const audios = new Map();

export function createPreview(root, options) {
  // The page moved on before the preview started, so its box is already gone.
  if (!root) { return 0; }
  const id = nextId++;
  const handle = window.StreamStudioOverlay.create(root, options || {});
  previews.set(id, handle);
  return id;
}

export function handleMessage(id, message, previewState) {
  const handle = previews.get(id);
  if (!handle) { return; }
  if (previewState) {
    if (typeof message === 'string') { message = JSON.parse(message); }
    if (message && message.type === 'state') {
      message = { ...message, state: JSON.parse(previewState) };
    }
  }
  handle.handleMessage(message);
}

export function setOptions(id, options) {
  const handle = previews.get(id);
  if (handle) { handle.setOptions(options || {}); }
}

export function destroyPreview(id) {
  const handle = previews.get(id);
  if (handle) { handle.destroy(); previews.delete(id); }
}

export function playPreviewSound(message, baseUrl) {
  if (typeof message === 'string') { message = JSON.parse(message); }
  if (!message || message.type === 'stopSounds') { stopPreviewSounds(); return; }
  if (message.type === 'alertEnd') {
    // A skipped alert: only its own sound stops.
    if (message.stopSound && typeof message.id === 'string') { stopPreviewSound(message.id); }
    return;
  }
  if (message.type !== 'sound' || !message.mediaId) { return; }
  const id = message.playId || String(Date.now());
  const audio = new Audio(baseUrl + encodeURIComponent(message.mediaId));
  audio.volume = Math.max(0, Math.min(1, message.volume == null ? 1 : message.volume));
  audios.set(id, audio);
  audio.onended = () => audios.delete(id);
  const play = audio.play();
  if (play && play.catch) { play.catch(() => audios.delete(id)); }
}

export function stopPreviewSounds() {
  audios.forEach(audio => { try { audio.pause(); audio.currentTime = 0; } catch { } });
  audios.clear();
}

function stopPreviewSound(id) {
  const audio = audios.get(id);
  if (!audio) { return; }
  try { audio.pause(); audio.currentTime = 0; } catch { }
  audios.delete(id);
}
