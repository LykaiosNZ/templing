// Templing's sound output, shared by the practice clock (clock.js: its cues) and the metronome (metronome.js: its
// clicks): one AudioContext, the volume, the scheduler's tick, the click samples and the cue tones.

let ctx = null;
let master = null;
let volume = 1;

// The audio clock (seconds), or 0 before anything has played: what's heard. It's never adjusted. It can run slow or
// stop (a silent page's stand-in output, a device another app takes), and then everything scheduled on it waits with
// it, as in a DAW: the practice clock keeps real time itself (clock.js).
export function now() { return ctx ? ctx.currentTime : 0; }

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
    if (ctx.state === 'suspended') ctx.resume();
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

// A cue tone: 'cue-hi' (go), 'cue-lo' (a 3-2-1 pip) or 'cue-end' (time's up). One whose time has passed plays at once.
export function cue(time, kind) {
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
