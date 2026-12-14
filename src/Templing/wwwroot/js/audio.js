// Templing's sound output, shared by the practice clock (clock.js: its cues) and the metronome (metronome.js: its
// clicks): one AudioContext, the volume, the scheduler's tick, the click samples and the cue tones.

let ctx = null;
let master = null;
let volume = 1;

// ------------------------------------------------------------------ the clock
// The run's clock (seconds), or 0 before anything has played: the audio clock, so clicks land where they're scheduled,
// moved on by however far it has fallen behind real time. An audio clock can run slow or stop: Chrome hands a page
// that's making no sound (the Timer, a silent rest) a stand-in output after a few seconds, and in a hidden or covered
// window that stand-in kept time at about 3/4 speed, so a 5:00 countdown took 6:40. A device another app takes over
// stops it outright. So every second or more the audio clock is held to performance.now(): if it ran less than 95%
// of that (a slip, not the jitter of an output's buffers or the small drift of a sound card's own clock), the
// shortfall is added to `lag`. Sounds are scheduled at their time less the lag (at), on the audio clock as it is.
// The console says when a slip starts and when it's over (how far behind it fell, and the sounds dropped meanwhile).
let lag = 0;
let mark = null; // { audio, wall, dropped }: the two clocks, and the sounds dropped so far, when last compared
let slip = null; // while the audio clock is slipping: { since (performance.now()), behind (seconds), dropped }
let dropped = 0; // sounds dropped because they couldn't play on time (onTime)
const COMPARE_MS = 1000;
const SLIP = 0.95;
let lastAudio = -1, movedAt = 0; // the audio clock as last read, and performance.now() when it last moved
const STILL_MS = 250; // an output moves its clock on every 10-20 ms: still for longer, it has stopped

export function now() {
    if (!ctx) return 0;
    const a = ctx.currentTime, w = performance.now();
    if (a !== lastAudio) { lastAudio = a; movedAt = w; }
    if (!mark) mark = { audio: a, wall: w, dropped };
    else if (w - mark.wall >= COMPARE_MS) {
        const real = (w - mark.wall) / 1000, ran = a - mark.audio;
        if (ran < real * SLIP) {
            lag += real - ran;
            if (!slip) {
                slip = { since: mark.wall, behind: 0, dropped: mark.dropped };
                console.warn(`[audio] the audio clock ran at ${Math.round(ran / real * 100)}% of real time: keeping real time`);
            }
            slip.behind += real - ran;
        } else if (slip) {
            console.info(`[audio] the audio clock is keeping time again: it fell ${slip.behind.toFixed(1)} s behind`
                + ` over ${((mark.wall - slip.since) / 1000).toFixed(0)} s, and ${dropped - slip.dropped} sounds were dropped`);
            slip = null;
        }
        mark = { audio: a, wall: w, dropped };
    }
    return a + lag;
}

// A time on the run's clock, on the audio clock (where a sound is scheduled).
const at = t => t - lag;

// Whether a click can still play on time. Web Audio plays a sound whose time has passed straight away, and sounds
// scheduled on an audio clock that has stopped all wait for it at the same moment, so the clicks of a stall (the
// output stopping, or the page frozen) would sound at once when it ended: they're dropped instead, and the metronome
// carries on in time from the next one. A click more than LATE late is dropped, and so is every click while the audio
// clock is still.
const LATE = 0.1;
function onTime(t) {
    now(); // notes whether the audio clock has moved
    const ok = t >= ctx.currentTime - LATE && performance.now() - movedAt <= STILL_MS;
    if (!ok) dropped++;
    return ok;
}

// The AudioContext, made (and woken) on first use: call it from a user gesture.
export function context() {
    if (!ctx) {
        ctx = new (window.AudioContext || window.webkitAudioContext)({ latencyHint: 'interactive' });
        // sources -> master (the volume slider, 0-1) -> a limiter -> speakers.
        // The click samples are peak-normalised to -1 dBFS (tools/sounds/normalize.mjs), so an accent at 100% is
        // as loud as it can be without clipping, and the slider only turns it down. The limiter catches sounds
        // that overlap (a long sample's tail under the next click, a cue on a beat).
        master = ctx.createGain();
        const limiter = ctx.createDynamicsCompressor();
        limiter.threshold.value = -1;
        limiter.knee.value = 0;
        limiter.ratio.value = 20;
        limiter.attack.value = 0.001;
        limiter.release.value = 0.1;
        master.connect(limiter);
        limiter.connect(ctx.destination);
    }
    now(); // starts comparing the clocks
    // waking, the clock is still until the output starts: give it that long before clicks count as missed
    if (ctx.state === 'suspended') { ctx.resume(); movedAt = performance.now(); }
    master.gain.value = volume;
    return ctx;
}

// Everything's volume, 0-1 (the metronome's slider; 0 while muted).
export function setVolume(v) {
    volume = v;
    if (master) master.gain.value = v;
}

// ------------------------------------------------------------------ the tick
// Browsers slow a hidden tab's timers (to once a second, or once a minute after a while) unless it's making sound, so
// during a silent rest the 3-2-1 cues were handed to the audio clock late, often several at once. A worker's timers
// aren't slowed like that, so the tick comes from one, posting back to this page; the scheduler itself stays here.
// Where there's no Worker (tests, or one can't be made) it's a setInterval.
let ticker; // undefined: not tried yet; null: no worker, use setInterval
let timer = null;
let onTick = null;

export function startTicker(fn, ms) {
    stopTicker();
    onTick = fn;
    if (ticker === undefined) {
        ticker = null;
        try {
            if (typeof Worker !== 'undefined' && typeof Blob !== 'undefined') {
                const src = 'let t=null;onmessage=e=>{clearInterval(t);t=e.data>0?setInterval(()=>postMessage(0),e.data):null;};';
                const url = URL.createObjectURL(new Blob([src], { type: 'text/javascript' }));
                ticker = new Worker(url);
                URL.revokeObjectURL(url);
                ticker.onmessage = () => { if (timer) onTick(); };
                ticker.onerror = () => { ticker.terminate(); ticker = null; if (timer) startTicker(onTick, ms); };
            }
        } catch { ticker = null; }
    }
    if (ticker) { ticker.postMessage(ms); timer = true; }
    else timer = setInterval(() => onTick(), ms);
}

export function stopTicker() {
    if (!timer) return;
    if (ticker) ticker.postMessage(0);
    else clearInterval(timer);
    timer = null;
}

// ------------------------------------------------------------------ sounds
// Click samples, by id: { hi, lo } AudioBuffers once decoded. Each pair is fetched the first time it's needed.
const samples = new Map();
const loading = new Map();
let decoder = null;

// Decoded with an OfflineAudioContext, which (unlike an AudioContext) needs no user gesture first;
// an AudioBuffer can play in any context.
export function loadSound(id) {
    if (!id || samples.has(id)) return;
    if (loading.has(id)) return loading.get(id);
    decoder ??= new OfflineAudioContext(1, 1, 48000);
    const one = (v) => fetch(`sounds/${id}_${v}.wav`)
        .then(r => { if (!r.ok) throw new Error(`${r.status} ${r.url}`); return r.arrayBuffer(); })
        .then(b => decoder.decodeAudioData(b));
    const p = Promise.all([one('hi'), one('lo')])
        .then(([hi, lo]) => samples.set(id, { hi, lo }))
        .catch(e => console.warn('[audio] click sound not loaded:', id, e))
        .finally(() => loading.delete(id));
    loading.set(id, p);
    return p;
}

// A click: the hi sample on the accent, the lo one on other beats (quieter on subdivisions).
// kind: 'accent' | 'beat' | 'sub' | 'count'. `out` is where it goes (the master volume by default).
export function playSample(id, time, kind, out = master) {
    time = at(time);
    if (!onTime(time)) return;
    const g = ctx.createGain();
    g.connect(out);
    const level = kind === 'accent' ? 1 : kind === 'beat' ? 0.8 : kind === 'count' ? 0.8 : 0.4;
    g.gain.value = level;
    const pair = samples.get(id);
    if (!pair) {
        // not loaded yet (the first beats after picking a sound, or offline): a short synthesised tick
        loadSound(id);
        const o = ctx.createOscillator();
        o.type = 'square'; o.frequency.value = kind === 'accent' ? 2000 : 1400;
        g.gain.setValueAtTime(0.0001, time);
        g.gain.exponentialRampToValueAtTime(level * 0.9, time + 0.002); // about -1 dB, like the samples
        g.gain.exponentialRampToValueAtTime(0.0001, time + 0.025);
        o.connect(g); o.start(time); o.stop(time + 0.05);
        return;
    }
    const src = ctx.createBufferSource();
    src.buffer = kind === 'accent' ? pair.hi : pair.lo;
    src.connect(g);
    src.start(time);
}

// A cue tone: 'cue-hi' (go), 'cue-lo' (a 3-2-1 pip) or 'cue-end' (time's up). Go and time's up say something has
// happened, so one that's late still plays, straight away. A pip counts down to a moment: once it can't play on time
// (onTime), it's dropped rather than sounding on top of the next one, or after the moment it counted down to.
export function cue(time, kind) {
    if (kind === 'cue-lo' && !onTime(at(time))) return;
    time = at(Math.max(time, now()));
    const g = ctx.createGain();
    g.connect(master);
    const o = ctx.createOscillator();
    o.type = 'sine';
    o.frequency.value = kind === 'cue-hi' ? 1046 : kind === 'cue-end' ? 523 : 784;
    const dur = kind === 'cue-end' ? 0.6 : 0.18;
    g.gain.setValueAtTime(0.0001, time);
    g.gain.exponentialRampToValueAtTime(0.6, time + 0.01);
    g.gain.exponentialRampToValueAtTime(0.0001, time + dur);
    o.connect(g); o.start(time); o.stop(time + dur + 0.02);
}

// ------------------------------------------------------------------ preview
// A bar of a click sound (hi, lo, lo, lo), to hear it while picking one. A new preview cuts off the last one, so
// stepping through the sounds doesn't pile them up, and a run starting cuts it off too (stopPreview).
const PREVIEW_BAR = ['accent', 'beat', 'beat', 'beat']; // one bar of 4/4, beat 1 accented
const PREVIEW_BEAT_SEC = 0.4; // between its clicks: 150 bpm
// before the first click: one scheduled for right now is already late when the audio thread gets to it, and plays
// cut short or not at all
const PREVIEW_LEAD_SEC = 0.03;
let previewOut = null; // the running preview's output
let previewSeq = 0;
export async function preview(id) {
    context();
    const seq = ++previewSeq;
    await loadSound(id);
    if (seq !== previewSeq) return; // another sound was picked while this one loaded
    stopPreview();
    const out = previewOut = ctx.createGain();
    out.connect(master);
    const start = now() + PREVIEW_LEAD_SEC;
    PREVIEW_BAR.forEach((kind, beat) => playSample(id, start + beat * PREVIEW_BEAT_SEC, kind, out));
}

export function stopPreview() {
    if (previewOut) { previewOut.disconnect(); previewOut = null; }
}
