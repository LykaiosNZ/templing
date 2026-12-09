// The Timer page's ring (the CountdownRing component): the block's remaining time, drawn with the same countdown ring as
// the Metronome's rest (shapes.js), so the two look the same. It drains clockwise from 12 o'clock as the block runs.
//
// A view mounted on the element its component hands it (mount), which watches the practice clock itself (clock.js):
// frame(state) on every animation frame while a run goes, and once on pause, stop and finish.
// host data: full 1|0, what to show with no countdown running (a full ring before a timed block, else empty)
//
// When a block ends (work turns to rest or back, or the run finishes), two echoes ripple out from the ring, as the
// beat display's bar pulse does, in the colour of what comes next. Never on opening the page.

import { svgEl, countdownRing, RING } from './shapes.js';
import * as clock from './clock.js';
import { PHASE } from './contract.js';

const PULSE_SEC = .7, ECHO_SEC = .14;

// Draws a countdown ring into `host`, following the clock. Returns the view: frame(state) draws a state by hand (the
// tests), dispose() stops it and empties the host.
export function mount(host) {
    const svg = svgEl('svg', { viewBox: '-100 -100 200 200', 'aria-hidden': 'true' });
    host.replaceChildren(svg);
    const v = {
        host,
        ring: countdownRing(svg),
        sonar: [0, 1].map(() => svgEl('circle', { class: 'cd-sonar', r: RING.R, opacity: 0 }, svg)),
        state: { phase: PHASE.stopped },
        pulseAt: null, // performance.now() when the last pulse started, while it runs
        live: true,
    };
    const observer = new MutationObserver(() => draw(v));
    observer.observe(host, { attributes: true, attributeFilter: ['data-full'] });
    const unwatch = clock.watch(s => frame(v, s));
    frame(v, clock.display());
    return {
        frame: s => frame(v, s),
        dispose() { v.live = false; unwatch(); observer.disconnect(); host.replaceChildren(); },
    };
}

function frame(v, s) {
    const was = v.state.phase;
    v.state = s;
    if (s.finished || (was !== s.phase && (was === PHASE.work || was === PHASE.rest) && (s.phase === PHASE.work || s.phase === PHASE.rest))) pulse(v);
    draw(v);
}

// A block ended: ripple the ring and buzz a phone
function pulse(v) {
    try { navigator.vibrate?.([120, 60, 120]); } catch { /* not supported */ }
    if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    const running = v.pulseAt != null;
    v.pulseAt = performance.now();
    if (!running) requestAnimationFrame(() => drawPulse(v));
}

function drawPulse(v) {
    if (!v.live) { v.pulseAt = null; return; }
    draw(v);
    const t0 = (performance.now() - v.pulseAt) / 1000;
    v.sonar.forEach((c, j) => {
        const t = t0 - j * ECHO_SEC, p = t / PULSE_SEC, on = t >= 0 && p < 1;
        c.setAttribute('opacity', on ? (Math.pow(1 - p, 1.5) * (j ? .45 : .8)).toFixed(3) : '0');
        if (on) {
            c.setAttribute('r', (RING.R + 2 + p * 20).toFixed(2));
            c.setAttribute('stroke-width', (3.2 * (1 - p) + .6).toFixed(2));
        }
    });
    if (t0 < PULSE_SEC + ECHO_SEC) requestAnimationFrame(() => drawPulse(v));
    else v.pulseAt = null;
}

function draw(v) {
    v.ring.set(fraction(v.state, v.host.dataset.full === '1'));
}

// the fraction of the current block left, or `full` with no countdown running
function fraction(s, full) {
    const left = (start, end) => end > start ? Math.max(0, Math.min(1, (end - Math.max(s.now, start)) / (end - start))) : 0;
    if (s.phase === PHASE.rest && s.restEnd != null) return left(s.restStart ?? s.now, s.restEnd);
    if (s.phase === PHASE.work && s.phaseEnd != null && s.workStart != null) return left(s.workStart, s.phaseEnd);
    return full ? 1 : 0;
}
