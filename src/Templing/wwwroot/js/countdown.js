// The Timer page's ring (#timer-ring): the block's remaining time, drawn with the same countdown ring as the
// Metronome's rest (shapes.js), so the two look the same. It drains clockwise from 12 o'clock as the block runs.
//
// It watches the practice clock (clock.js): frame(state) on every animation frame while a run goes, and once on pause,
// stop and finish. The Timer page loads it (TimerService) and calls refresh() once it has rendered.
// host data: full 1|0, what to show with no countdown running (a full ring before a timed block, else empty)
//
// When a block ends (work turns to rest or back, or the run finishes), two echoes ripple out from the ring, as the
// beat display's bar pulse does, in the colour of what comes next. Never on opening the page.

import { svgEl, countdownRing, RING } from './shapes.js';
import * as clock from './clock.js';
import { PHASE } from './contract.js';

let view = null;  // { host, observer, ring, sonar }
let state = { phase: PHASE.stopped };
let pulseAt = null; // performance.now() when the last pulse started, while it runs

// (exported for the tests, which draw it by hand)
export function frame(s) {
    const was = state.phase;
    state = s;
    if (s.finished || (was !== s.phase && (was === PHASE.work || was === PHASE.rest) && (s.phase === PHASE.work || s.phase === PHASE.rest))) pulse();
    draw();
}
clock.watch(frame);

// Draws the ring as the run stands (the Timer page calls this once it has rendered).
export function refresh() { frame(clock.display()); }

// A block ended: ripple the ring (only if the Timer page is showing it) and buzz a phone
function pulse() {
    if (!document.getElementById('timer-ring')) return;
    try { navigator.vibrate?.([120, 60, 120]); } catch { /* not supported */ }
    if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    const running = pulseAt != null;
    pulseAt = performance.now();
    if (!running) requestAnimationFrame(drawPulse);
}

const PULSE_SEC = .7, ECHO_SEC = .14;
function drawPulse() {
    draw();
    const t0 = (performance.now() - pulseAt) / 1000;
    const sonar = view ? view.sonar : [];
    sonar.forEach((c, j) => {
        const t = t0 - j * ECHO_SEC, p = t / PULSE_SEC, on = t >= 0 && p < 1;
        c.setAttribute('opacity', on ? (Math.pow(1 - p, 1.5) * (j ? .45 : .8)).toFixed(3) : '0');
        if (on) {
            c.setAttribute('r', (RING.R + 2 + p * 20).toFixed(2));
            c.setAttribute('stroke-width', (3.2 * (1 - p) + .6).toFixed(2));
        }
    });
    if (view && t0 < PULSE_SEC + ECHO_SEC) requestAnimationFrame(drawPulse);
    else pulseAt = null;
}

function draw() {
    const host = document.getElementById('timer-ring');
    if (!host) { if (view) view.observer.disconnect(); view = null; return; }
    if (!view || view.host !== host || !host.firstChild) {
        if (view) view.observer.disconnect();
        const svg = svgEl('svg', { viewBox: '-100 -100 200 200', 'aria-hidden': 'true' });
        host.replaceChildren(svg);
        const ring = countdownRing(svg);
        const sonar = [0, 1].map(() => svgEl('circle', { class: 'cd-sonar', r: RING.R, opacity: 0 }, svg));
        view = { host, ring, sonar, observer: new MutationObserver(() => draw()) };
        view.observer.observe(host, { attributes: true, attributeFilter: ['data-full'] });
    }
    view.ring.set(fraction(state, host.dataset.full === '1'));
}

// the fraction of the current block left, or `full` with no countdown running
function fraction(s, full) {
    const left = (start, end) => end > start ? Math.max(0, Math.min(1, (end - Math.max(s.now, start)) / (end - start))) : 0;
    if (s.phase === PHASE.rest && s.restEnd != null) return left(s.restStart ?? s.now, s.restEnd);
    if (s.phase === PHASE.work && s.phaseEnd != null && s.workStart != null) return left(s.workStart, s.phaseEnd);
    return full ? 1 : 0;
}
