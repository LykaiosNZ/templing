// The beat display (the Metronome page's BeatDisplay component): a strip and/or a ring of segments, one per click (or
// per beat), with a wider gap between beats. Segments fill as the bar plays and reset when the next bar starts. And the
// flash behind the tempo on each beat (BeatFlash).
//
// Each is a view mounted on the element its component hands it (mount / mountFlash), which watches the click itself
// (metronome.js watchBeats): any number can be drawn at once, and the metronome knows none of them. The element's data-*
// attributes, rendered by the component, carry the user's Settings > Metronome choices and the meter to show while
// stopped; a change to them redraws.
//
// beat display data: style strip|ring|both · fill click|sweep · newbar clear|fade|empty · pulse 0|subtle|medium|strong ·
//                    mark, subsShow, thin, paused 0|1 · beats, subs: the loaded section's meter (until a click says otherwise)
// flash data:        flash, mark 0|1

import { svgEl, shape, setD, sector, bar, RING, countdownRing, countdownBar } from './shapes.js';
import { watchBeats } from './metronome.js';
import { PHASE } from './contract.js';

const WATCHED = ['data-style', 'data-fill', 'data-newbar', 'data-pulse', 'data-mark', 'data-subs-show', 'data-thin', 'data-beats', 'data-subs', 'data-paused'];

// the pulse at each intensity: brightness, line width and how far it spreads, as a share of the full (strong) pulse
const PULSE = { subtle: { op: .35, sw: .5, far: .55 }, medium: { op: .6, sw: .75, far: .8 }, strong: { op: 1, sw: 1, far: 1 } };

const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)');

// ------------------------------------------------------------------ views
// Draws a beat display into `host`, following the click. Returns the view: dispose() stops it and empties the host.
export function mount(host) {
    const v = {
        host,
        last: null,                   // the click sounding now: { time, dur, beat, sub, subs, beats, counting }
        state: { phase: PHASE.stopped }, // from the clock: { phase, now, sound, paused, restStart, restEnd }
        bars: 0,                      // work bars started since the run (or the round) began, for "empty out" and "fade"
        sonarAt: null,                // when the last bar started, for the pulse
        sig: null,                    // what the segments were built for
    };
    const observer = new MutationObserver(() => draw(v));
    observer.observe(host, { attributes: true, attributeFilter: WATCHED });
    const unwatch = watchBeats({
        click: e => click(v, e),
        frame: s => frame(v, s),
        restart: () => { forget(v); draw(v); },
        shift: d => shift(v, d),
    });
    return { dispose() { unwatch(); observer.disconnect(); host.replaceChildren(); } };
}

// The glow behind the tempo (Settings > Metronome: Flash on each beat) on each beat, stronger on beat 1 while Mark the
// first beat is on. Returns the view: dispose() stops it.
export function mountFlash(el) {
    const unwatch = watchBeats({
        beat(b) {
            const d = el.dataset;
            if (d.flash !== '1') return;
            el.classList.remove('flash', 'flash-accent');
            void el.offsetWidth; // start the animation again
            el.classList.add(b.beat === 0 && d.mark === '1' ? 'flash-accent' : 'flash');
        },
    });
    return { dispose() { unwatch(); } };
}

function click(v, e) {
    if (!v.last || v.last.counting !== !!e.counting) v.bars = 0;
    if (e.beat === 0 && e.sub === 0) {
        if (!e.counting) v.bars++;
        v.sonarAt = e.time;
    }
    v.last = { time: e.time, dur: e.dur, beat: e.beat, sub: e.sub, subs: e.subs, beats: e.beats, counting: !!e.counting };
}

function frame(v, s) {
    v.state = s;
    if (s.phase === PHASE.rest || s.phase === PHASE.stopped) forget(v);
    draw(v);
}

// nothing is sounding until the next click (a restart, a section jump, a rest, a stop)
function forget(v) { v.last = null; v.bars = 0; v.sonarAt = null; }

// a pause of d seconds ended
function shift(v, d) {
    if (v.last) v.last.time += d;
    if (v.sonarAt != null) v.sonarAt += d;
}

// ------------------------------------------------------------------ drawing
const clamp01 = x => Math.max(0, Math.min(1, x));
const setOp = (e, o) => { if (!e) return; const v = o.toFixed(3); if (e._o !== v) { e._o = v; e.setAttribute('opacity', v); } };
const setText = (e, t) => { if (e && e.textContent !== t) e.textContent = t; };
// m:ss / h:mm:ss, as Stats.Clock
const clockText = s => {
    s = Math.max(0, Math.ceil(s - 1e-6));
    const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, ss = String(s % 60).padStart(2, '0');
    return h ? `${h}:${String(m).padStart(2, '0')}:${ss}` : `${m}:${ss}`;
};

// (re)builds the segments when what they're built for changed
function ensure(v) {
    const host = v.host, d = host.dataset;
    const beats = v.last ? v.last.beats : Math.max(1, +d.beats || 4);
    const subs = v.last ? v.last.subs : Math.max(1, +d.subs || 1);
    const sig = [d.style, d.mark, d.subsShow, d.thin, beats, subs].join('|');
    if (v.sig !== sig || !host.firstChild) { v.sig = sig; build(v, beats, subs); }
}

function build(v, beats, subs) {
    const host = v.host, d = host.dataset;
    const style = d.style || 'strip';
    const vs = d.subsShow === '1' ? subs : 1; // segments per beat
    const thin = d.thin === '1' && vs > 1;
    const mark = d.mark === '1';
    host.replaceChildren();
    Object.assign(v, { beats, subs, vs, segs: [], ring: null, strip: null, labels: [], center: null });

    const attrs = shape;
    const layers = svg => ({
        track: svgEl('g', { class: 'bd-segs' }, svg), ghost: svgEl('g', { class: 'bd-segs bd-ghosts' }, svg),
        fill: svgEl('g', { class: 'bd-segs' }, svg), hit: svgEl('g', { class: 'bd-segs' }, svg),
    });

    // ring: viewBox -100..100, starting at 12 o'clock with half a beat gap either side
    if (style !== 'strip') {
        const wrap = document.createElement('div');
        wrap.className = 'bd-ring';
        host.appendChild(wrap);
        const svg = svgEl('svg', { viewBox: '-100 -100 200 200' }, wrap);
        const center = document.createElement('div');
        center.className = 'bd-center';
        wrap.appendChild(center);
        const R = RING.R, rBeat = RING.r, rSub = thin ? 82 : RING.r;
        let gS = 2.6, gB = 8;
        const gaps = beats * gB + beats * (vs - 1) * gS;
        if (gaps > 130) { gS *= 130 / gaps; gB *= 130 / gaps; }
        const segA = (360 - beats * gB - beats * (vs - 1) * gS) / (beats * vs);
        const L = layers(svg);
        let a = -90 + gB / 2;
        for (let b = 0; b < beats; b++) for (let s = 0; s < vs; s++) {
            const r = s === 0 ? rBeat : rSub;
            const one = mark && b === 0 ? ' one' : '';
            svgEl('path', { ...attrs('bd-track' + one), d: sector(a, a + segA, R, r) }, L.track);
            v.segs.push({ isBeat: s === 0, ring: {
                a0: a, a1: a + segA, r,
                ghost: svgEl('path', attrs('bd-ghost'), L.ghost),
                fill: svgEl('path', attrs('bd-fill'), L.fill),
                hit: svgEl('path', { ...attrs('bd-hit'), d: sector(a, a + segA, R, r), opacity: 0 }, L.hit),
            } });
            a += segA + (s === vs - 1 ? gB : gS);
        }
        const sonar = svgEl('g', { class: 'bd-segs' }, svg);
        const rest = svgEl('g', { class: 'bd-rest' }, svg);
        v.ring = {
            R, rBeat, ghosts: L.ghost,
            sonar: [0, 1].map(() => svgEl('circle', { class: 'bd-sonar', r: R, opacity: 0 }, sonar)),
            rest: countdownRing(rest, R, rBeat),
        };
        v.center = center;
    }

    // strip: viewBox 600 x 30; with the ring hidden, beat numbers underneath
    if (style !== 'ring') {
        const W = 600, H = 30;
        const wrap = document.createElement('div');
        wrap.className = 'bd-strip';
        host.appendChild(wrap);
        const svg = svgEl('svg', { viewBox: `0 0 ${W} ${H}` }, wrap);
        let sS = 4, sB = 14;
        const gaps = (beats - 1) * sB + beats * (vs - 1) * sS;
        if (gaps > W * .3) { sS *= W * .3 / gaps; sB *= W * .3 / gaps; }
        const segW = (W - gaps) / (beats * vs);
        const labels = style === 'strip' ? document.createElement('div') : null;
        if (labels) { labels.className = 'bd-labels'; wrap.appendChild(labels); }
        const L = layers(svg);
        let x = 0, i = 0;
        for (let b = 0; b < beats; b++) {
            const bx = x;
            for (let s = 0; s < vs; s++, i++) {
                const h = s === 0 || !thin ? H : H * .62, y = (H - h) / 2;
                const one = mark && b === 0 ? ' one' : '';
                svgEl('path', { ...attrs('bd-track' + one), d: bar(x, x + segW, y, h) }, L.track);
                if (!v.segs[i]) v.segs[i] = { isBeat: s === 0 };
                v.segs[i].strip = {
                    x0: x, x1: x + segW, y, h,
                    ghost: svgEl('path', attrs('bd-ghost'), L.ghost),
                    fill: svgEl('path', attrs('bd-fill'), L.fill),
                    hit: svgEl('path', { ...attrs('bd-hit'), d: bar(x, x + segW, y, h), opacity: 0 }, L.hit),
                };
                x += segW + (s === vs - 1 ? sB : sS);
            }
            if (labels) {
                const span = document.createElement('span');
                span.textContent = b + 1;
                span.style.left = (bx / W * 100) + '%';
                span.style.width = ((x - sB - bx) / W * 100) + '%';
                labels.appendChild(span);
                v.labels.push(span);
            }
        }
        const sonar = svgEl('g', { class: 'bd-segs' }, svg);
        const rest = svgEl('g', { class: 'bd-rest' }, svg);
        v.strip = {
            W, H, ghosts: L.ghost,
            sonar: [0, 1].map(() => svgEl('rect', { class: 'bd-sonar', opacity: 0 }, sonar)),
            rest: countdownBar(rest, W, H),
        };
    }
    v.cb = undefined;
}

function draw(v) {
    ensure(v);
    const host = v.host, d = host.dataset, s = v.state, last = v.last;
    const now = s.now ?? 0; // the run's time, for the rest countdown
    const heard = s.sound ?? now; // the audio clock, for the clicks
    const paused = d.paused === '1';

    // rest: one countdown in place of the segments
    if (s.phase === PHASE.rest) {
        if (host.dataset.phase !== PHASE.rest) host.dataset.phase = PHASE.rest;
        const total = (s.restEnd ?? 0) - (s.restStart ?? 0);
        const left = Math.max(0, (s.restEnd ?? 0) - Math.max(now, s.restStart ?? now));
        const f = total > 0 ? clamp01(left / total) : 0;
        v.ring?.rest.set(f);
        v.strip?.rest.set(f);
        setText(v.center, clockText(left));
        return;
    }

    const playing = s.phase !== PHASE.stopped && last;
    const phase = !playing ? PHASE.stopped : last.counting ? PHASE.countin : PHASE.work;
    if (host.dataset.phase !== phase) host.dataset.phase = phase;

    // how far through the bar, in segments
    let level = 0, start = -1, frac = 0;
    if (playing) {
        const span = last.counting ? v.vs : v.vs / v.subs;
        start = last.counting ? last.beat * v.vs : (last.beat * v.subs + last.sub) * v.vs / v.subs;
        frac = last.dur > 0 ? clamp01((heard - last.time) / last.dur) : 1;
        level = d.fill === 'sweep' ? start + span * frac : Math.ceil(start + span - 1e-6);
    }
    const empties = playing && phase === PHASE.work && d.newbar === 'empty' && v.bars % 2 === 0; // every other bar
    const ghost = playing && phase === PHASE.work && d.newbar === 'fade' && v.bars > 1 ? Math.max(0, 1 - level / v.vs) * .5 : 0;
    if (v.ring) setOp(v.ring.ghosts, ghost);
    if (v.strip) setOp(v.strip.ghosts, ghost);

    // the segment whose click just sounded lights up and fades over the click
    const motion = !reduceMotion.matches && !paused;
    const hitSeg = playing && Math.abs(start - Math.round(start)) < 1e-6 ? Math.round(start) : -1;

    v.segs.forEach((seg, i) => {
        const f = clamp01(level - i);
        const [a, b] = empties ? [f, 1] : [0, f];
        const hit = motion && i === hitSeg ? Math.pow(1 - frac, 2.2) * (seg.isBeat ? .85 : .55) : 0;
        if (seg.ring) {
            const g = seg.ring, span = g.a1 - g.a0;
            setD(g.fill, b > a ? sector(g.a0 + span * a, g.a0 + span * b, v.ring.R, g.r) : '');
            if (ghost > 0) setD(g.ghost, f < 1 ? sector(g.a0 + span * f, g.a1, v.ring.R, g.r) : '');
            setOp(g.hit, hit);
        }
        if (seg.strip) {
            const g = seg.strip, w = g.x1 - g.x0;
            setD(g.fill, b > a ? bar(g.x0 + w * a, g.x0 + w * b, g.y, g.h) : '');
            if (ghost > 0) setD(g.ghost, f < 1 ? bar(g.x0 + w * f, g.x1, g.y, g.h) : '');
            setOp(g.hit, hit);
        }
    });

    // the pulse: two echoes ripple out as a bar starts
    const pk = PULSE[d.pulse]; // undefined while off ('0')
    const t0 = playing && motion && pk && v.sonarAt != null ? heard - v.sonarAt : -1;
    for (let j = 0; j < 2; j++) {
        const t = t0 - j * .14, p = t / .7, on = t0 >= 0 && t >= 0 && p < 1;
        const op = on ? Math.pow(1 - p, 1.5) * (j ? .45 : .8) * pk.op : 0, sw = on ? ((3.2 * (1 - p) + .6) * pk.sw).toFixed(2) : 0;
        if (v.ring) {
            const c = v.ring.sonar[j];
            if (on) { c.setAttribute('r', (v.ring.R + 2 + p * 24 * pk.far).toFixed(2)); c.setAttribute('stroke-width', sw); }
            setOp(c, op);
        }
        if (v.strip) {
            const r = v.strip.sonar[j];
            if (on) {
                const g = 2 + p * 16 * pk.far;
                r.setAttribute('x', -g); r.setAttribute('y', -g);
                r.setAttribute('width', v.strip.W + 2 * g); r.setAttribute('height', v.strip.H + 2 * g);
                r.setAttribute('rx', (5 + g * .7).toFixed(1)); r.setAttribute('stroke-width', sw);
            }
            setOp(r, op);
        }
    }

    // ring centre: the beat (beats left while counting in); beat numbers under a lone strip
    setText(v.center, !playing ? '' : String(last.counting ? last.beats - last.beat : last.beat + 1));
    const cb = playing ? last.beat : -1;
    if (v.cb !== cb) {
        v.cb = cb;
        v.labels.forEach((e, i) => { e.className = i === cb ? 'on' : i < cb ? 'past' : ''; });
    }
}
