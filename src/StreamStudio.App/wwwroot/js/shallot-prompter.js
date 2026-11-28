const instances = new WeakMap();

export function attach(target, speed) {
    const viewport = resolve(target);
    if (!viewport) return;
    detach(viewport);
    viewport.scrollTop = 0;
    instances.set(viewport, {
        speed: Number.isFinite(speed) ? speed : 42,
        playing: false,
        timer: 0,
        previous: 0,
    });
}

export function play(target) {
    const viewport = resolve(target);
    if (!viewport) return;
    const state = instances.get(viewport);
    if (!state || state.playing) return;
    state.playing = true;
    state.previous = 0;
    state.timer = setInterval(() => tick(viewport, state, performance.now()), 16);
}

export function pause(target) {
    const viewport = resolve(target);
    if (!viewport) return;
    const state = instances.get(viewport);
    if (!state) return;
    state.playing = false;
    clearInterval(state.timer);
    state.timer = 0;
    state.previous = 0;
}

export function reset(target) {
    const viewport = resolve(target);
    if (!viewport) return;
    pause(viewport);
    viewport.scrollTop = 0;
}

export function setSpeed(target, speed) {
    const viewport = resolve(target);
    if (!viewport) return;
    const state = instances.get(viewport);
    if (state && Number.isFinite(speed)) state.speed = Math.max(1, speed);
}

export function detach(target) {
    const viewport = resolve(target);
    if (!viewport) return;
    const state = instances.get(viewport);
    if (!state) return;
    state.playing = false;
    clearInterval(state.timer);
    state.previous = 0;
    instances.delete(viewport);
}

export async function clearPrivateContent(viewportId, editorId) {
    const viewport = resolve(viewportId);
    if (viewport) {
        detach(viewport);
        viewport.replaceChildren();
    }
    const editor = resolve(editorId);
    if (editor) editor.value = '';
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
}

function tick(viewport, state, time) {
    if (!state.playing) return;
    if (state.previous !== 0) {
        const elapsed = Math.min((time - state.previous) / 1000, 0.1);
        viewport.scrollTop += state.speed * elapsed;
    }
    state.previous = time;
    if (viewport.scrollTop + viewport.clientHeight >= viewport.scrollHeight - 2) {
        pause(viewport);
        return;
    }
}

function resolve(target) {
    return typeof target === 'string' ? document.getElementById(target) : target;
}
