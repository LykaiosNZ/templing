// Templing's practice clock: one run at a time, of work and rest. It counts the work / rest phases and rounds, plays
// their cues, pauses and resumes, and counts practice time (work only). The Timer is this clock on its own; the
// Metronome plays a click track in its work phases (metronome.js registers itself as the 'metronome' track).
//
// config = {
//   interval: { enabled, workSec, restSec, rounds, cues },
//   restFirstSec,   // a rest before the first work phase
//   restOnly,       // the run is only that rest (a rest countdown between pieces): it finishes when the rest does
//   holdAtEnd,      // a track that reaches its end waits (paused at its top) rather than ending the run: the run lasts
//                   // exactly its intervals (a plan step, say)
// }
//
// A track is { start(t), begin(t, first), schedule(horizon, end), next(), consume(e, visual), snapshot(now), frame(s),
// resumeAt(r, d), rewind(), heldAtEnd() }: see metronome.js. The clock tells it when work (re)starts (begin: true if it
// plays a lead-in first, the count-in), asks it to schedule up to the horizon (and not past the end of work), and the
// track answers with what happened: { work: t } (its lead-in is over and work starts at t), { end: t } (it played
// through to its end) or { finish: reason, at: t } (it ended the run, e.g. the speed trainer reaching its goal).

import * as audio from './audio.js';
import * as countdown from './countdown.js';

const LOOKAHEAD_MS = 25;
const SCHEDULE_AHEAD = 0.12;

let dotnet = null;
let cfg = null;
const tracks = new Map();
let track = null; // the run's track, or null (the Timer)
let raf = null;
const queue = []; // visual events {time, kind, ...}, drawn as they're heard

// runtime state
let st = null;

export function init(ref) { dotnet = ref; }

export function configure(json) { cfg = JSON.parse(json); }

// Makes a track available to start(name).
export function register(name, t) { tracks.set(name, t); }

// ------------------------------------------------------------------ for tracks
// The run as it stands (read only), or null before the first one.
export function run() { return st; }
export function isRunning() { return !!(st && st.running); }
// True while a run is playing track `t`.
export function isPlaying(t) { return isRunning() && track === t; }
// The run's "now": while paused, the moment it paused, so countdowns and the trainer read as frozen.
export function now() { return st && st.paused ? st.pausedAt : audio.now(); }
// Queues a visual event, handed back to the track (consume) once it's heard.
export function queueEvent(e) { queue.push(e); }
export function clearQueue() { queue.length = 0; }
// Changes the queued events in place (a new tempo: the bars waiting to be drawn show it).
export function retag(fn) { for (const e of queue) fn(e); }
// The track has moved somewhere else just as it reached its end: it plays on rather than pausing there.
export function cancelHold() { if (st) st.pauseAt = null; }
// Sends the state to .NET now (the track changed something it shows).
export function emitState() { emit('state'); }

// The track starts its lead-in again mid-work (restarting a section with a count-in): the practice time stops while
// it plays, and the work time left is kept for when work carries on.
export function leadIn() {
    if (!st || !st.running) return;
    accumulateActive();
    st.phase = 'countin';
    st.pausedPhaseRemain = st.phaseEnd === Infinity ? Infinity : st.phaseEnd - audio.now();
}

// Work carries on from a restart (`at`, the track's next click): restarts the tick if the clock was paused.
export function restart() {
    if (!st || !st.running) return false;
    resume();
    st.pauseAt = null;
    queue.length = 0;
    return true;
}

// ------------------------------------------------------------------ transport
// Starts a run, with the track registered as `name` (null: just the clock).
export function start(name) {
    if (!cfg) return;
    const ctx = audio.context();
    stopInternal(false);
    audio.stopPreview(); // the run takes over from a sound preview
    track = (name && tracks.get(name)) || null;
    const t = ctx.currentTime + 0.08;
    st = {
        running: true,
        phase: 'work',
        phaseEnd: Infinity,
        round: 1,
        active: 0,             // seconds of active playing (work phase, not count-in)
        lastActiveStamp: null,
        activeFrom: t,         // when practice time starts counting again (work starting, or resuming)
        finished: false,
        cuesDone: {},
    };
    track?.start(t);
    if (cfg.restFirstSec > 0) {
        // a rest before working, or a rest-only countdown
        st.phase = 'rest';
        st.restStart = t;
        st.restEnd = t + cfg.restFirstSec;
        st.cuesDone = {};
    } else beginWork(t, true);
    audio.startTicker(scheduler, LOOKAHEAD_MS);
    raf = requestAnimationFrame(drawLoop);
    emit('started');
}

function beginWork(t, first) {
    const lead = track ? track.begin(t, first) : false;
    st.phaseEnd = Infinity; // set when the lead-in completes
    st.phase = lead ? 'countin' : 'work';
    if (!lead) startWorkClock(t);
}

function startWorkClock(t) {
    st.workStart = t;
    st.activeFrom = t;
    st.worked = true;
    st.phaseEnd = cfg.interval.enabled ? t + cfg.interval.workSec : Infinity;
    st.cuesDone = {};
}

// the track's lead-in is over: work starts at t
function workBegins(t) {
    st.phase = 'work';
    st.activeFrom = t;
    if (st.pausedPhaseRemain !== undefined) {
        // carrying on after a restart: keep the remaining work time
        st.phaseEnd = st.pausedPhaseRemain === Infinity ? Infinity : t + st.pausedPhaseRemain;
        st.pausedPhaseRemain = undefined;
    } else startWorkClock(t);
    queue.push({ time: t, kind: 'workstart' });
}

function stopInternal(notify) {
    audio.stopTicker();
    if (raf) cancelAnimationFrame(raf);
    raf = null;
    queue.length = 0;
    if (st) { accumulateActive(); st.running = false; }
    countdown.frame({ phase: 'stopped' });
    for (const t of tracks.values()) t.frame({ phase: 'stopped' });
    window.dispatchEvent(new CustomEvent('templing-stop'));
    if (notify) emit('stopped');
}

export function stop() { stopInternal(true); }

// Ends a rest now: the next round starts as if the rest had run out (a rest-only countdown finishes).
// Its 3-2-1 pips are skipped (they'd fall before the new start), the start cue still plays.
export function skipRest() {
    if (!st || !st.running || st.phase !== 'rest') return;
    resume();
    const t = audio.now();
    st.restStart = t;
    st.restEnd = t + 0.05;
    scheduler();
    emit('state');
}

// Pausing freezes the run where it is: the clock stops, so the work or rest countdown, the speed trainer and the
// practice time all wait, and resume() carries on from there (unlike stop, which ends the run). Clicks the scheduler
// has already handed to the audio clock (up to SCHEDULE_AHEAD) still sound, as they do on a stop.
export function pause(at) {
    if (!st || !st.running || st.paused) return;
    st.pauseAt = null;
    const p = Math.min(at ?? audio.now(), audio.now());
    if (st.lastActiveStamp != null) {
        st.active = Math.round((st.active + Math.max(0, p - st.lastActiveStamp)) * 1e6) / 1e6;
        st.activeUntil = p;
        st.lastActiveStamp = null;
    }
    st.paused = true;
    st.pausedAt = p;
    audio.stopTicker();
    if (raf) cancelAnimationFrame(raf);
    raf = null;
    while (queue.length) consume(queue.shift(), false); // what's queued is as good as heard
    frameDisplays(displayState());
    emit('state');
}

// Carries on from a pause: every time still ahead moves on by the length of the pause, and the next click plays
// straight away (not after the rest of the beat that was cut off, which could be most of a beat at slow tempos).
export function resume() {
    if (!st || !st.running || !st.paused) return;
    audio.context();
    const r = audio.now() + 0.05;
    const d = r - st.pausedAt;
    for (const k of ['phaseEnd', 'workStart', 'restStart', 'restEnd', 'activeUntil'])
        if (st[k] != null && Number.isFinite(st[k])) st[k] += d;
    st.activeFrom = r;
    track?.resumeAt(r, d);
    st.paused = false;
    st.pausedAt = null;
    audio.startTicker(scheduler, LOOKAHEAD_MS);
    raf = requestAnimationFrame(drawLoop);
    scheduler();
    emit('state');
}

// Banks the active time up to `at`: now, or when work ends. The end of work is scheduled up to SCHEDULE_AHEAD early,
// and banking it then, counted to "now", lost that much every round (2 x 5:00 logged as 9:59).
// st.activeUntil is how far ahead that banked: activeNow() doesn't count it until it's reached, nor does a stop before it.
function accumulateActive(at) {
    if (!st) return;
    const t = audio.now();
    if (st.lastActiveStamp != null) {
        const end = at ?? t;
        st.active += Math.max(0, end - st.lastActiveStamp);
        // round off float error, so a 15 s block adds 15, not 14.999999999998 (the clock shows whole seconds, rounded down)
        st.active = Math.round(st.active * 1e6) / 1e6;
        st.activeUntil = end;
        st.lastActiveStamp = null;
    } else if (at === undefined && st.activeUntil > t) {
        // stopped before an end that was already banked: take back the part that never played
        st.active = Math.max(0, st.active - (st.activeUntil - t));
        st.activeUntil = t;
    }
}

// Practice time so far (seconds), counting the work that's playing.
export function activeNow() {
    if (!st) return 0;
    const t = now();
    if (st.lastActiveStamp != null) return st.active + Math.max(0, t - st.lastActiveStamp);
    return st.active - Math.max(0, (st.activeUntil ?? t) - t); // banked up to an end that's still ahead
}

// ------------------------------------------------------------------ scheduler
function scheduler() {
    if (!st || !st.running || st.paused) return;
    const t = audio.now();
    // the track played through to its end with holdAtEnd: nothing more is scheduled, and it pauses once the last bar has sounded
    if (st.pauseAt != null) {
        if (st.pauseAt <= t) {
            pause(st.pauseAt);
            track?.heldAtEnd(); // show where resuming carries on (the top), not the last beat heard
            emit('state');
        }
        return;
    }
    const horizon = t + SCHEDULE_AHEAD;
    const iv = cfg.interval;

    // rest phase: wait, play cues, then start the next round
    if (st.phase === 'rest') {
        if (iv.cues) {
            for (const n of [3, 2, 1]) {
                const c = st.restEnd - n;
                if (!st.cuesDone['r' + n] && c <= horizon && c >= st.restStart) { audio.cue(Math.max(c, t), 'cue-lo'); st.cuesDone['r' + n] = true; }
            }
        }
        if (st.restEnd <= horizon) {
            if (cfg.restOnly) { finish(st.restEnd, 'rest'); return; }
            if (st.worked) st.round++;
            if (iv.cues) audio.cue(st.restEnd, 'cue-hi');
            beginWork(st.restEnd + (iv.cues ? 0.35 : 0), false);
            queue.push({ time: st.restEnd, kind: 'phase' });
        }
        return;
    }

    // lead-in and work: the track schedules its clicks (a lead-in ending moves on to work in the same tick)
    for (let k = 0; k < 4 && st.running && st.phase !== 'rest'; k++) {
        if (st.phase === 'work' && st.lastActiveStamp == null) st.lastActiveStamp = Math.max(t, st.activeFrom);
        if (!track) break;
        const r = track.schedule(horizon, st.phase === 'work' ? st.phaseEnd : Infinity);
        if (!r) break;
        if (r.work != null) { workBegins(r.work); continue; }
        if (r.end != null) {
            if (cfg.holdAtEnd) { track.rewind(); st.pauseAt = r.end; emit('state'); }
            else finish(r.end, 'end');
            return;
        }
        if (r.finish) { finish(r.at, r.finish); return; }
    }

    // The 3-2-1 pips and the end of work are timed in seconds, not beats, so check them on every tick.
    // (Checked only when a beat was scheduled, a pip between beats came due after its time and played
    // late by a different amount each, so the pips sounded uneven at slow tempos.)
    if (st.running && st.phase === 'work' && iv.enabled && st.phaseEnd !== Infinity) {
        if (iv.cues) {
            for (const n of [3, 2, 1]) {
                const c = st.phaseEnd - n;
                if (!st.cuesDone['w' + n] && c <= horizon && c >= st.workStart) { audio.cue(Math.max(c, t), 'cue-lo'); st.cuesDone['w' + n] = true; }
            }
        }
        // every click before the end is scheduled: end work on time rather than when the next click comes due
        if (st.phaseEnd <= horizon && (!track || track.next() >= st.phaseEnd)) enterRestOrFinish(st.phaseEnd);
    }
}

function enterRestOrFinish(t) {
    accumulateActive(t);
    const iv = cfg.interval;
    if (iv.rounds > 0 && st.round >= iv.rounds) { finish(t, 'interval'); return; }
    if (iv.restSec <= 0) { st.round++; beginWork(t, false); return; }
    st.phase = 'rest';
    st.restStart = t;
    st.restEnd = t + iv.restSec;
    st.cuesDone = {};
    if (iv.cues) audio.cue(t, 'cue-end');
    queue.push({ time: t, kind: 'phase' });
}

function finish(t, reason) {
    const at = Math.max(t, audio.now());
    if (cfg.interval.cues || reason !== 'end') audio.cue(at, reason === 'rest' ? 'cue-hi' : 'cue-end');
    accumulateActive(at);
    st.finished = reason;
    st.running = false;
    audio.stopTicker();
    setTimeout(() => { stopInternal(false); countdown.pulse(); emit('finished', reason); }, Math.max(0, (t - audio.now()) * 1000) + 50);
}

// ------------------------------------------------------------------ visuals + .NET events
let lastEmit = 0, lastSecond = null;
function drawLoop() {
    const t = audio.now();
    let changed = false;
    while (queue.length && queue[0].time <= t) if (consume(queue.shift(), true)) changed = true;
    frameDisplays(displayState());
    const ms = performance.now(), sec = shownSecond();
    // as the clock the pages show turns over, so it counts in even seconds (every 500 ms alone made the gaps uneven)
    if (changed || sec !== lastSecond || ms - lastEmit > 500) { emit('state'); lastEmit = ms; lastSecond = sec; }
    if (st && ((st.running && !st.paused) || queue.length)) raf = requestAnimationFrame(drawLoop);
}

// One queued event, now heard. True if what the pages show changed.
function consume(e, visual) {
    if (e.kind === 'phase' || e.kind === 'workstart') { track?.consume(e, visual); return true; }
    return track ? track.consume(e, visual) : false;
}

// What the displays (the beat display, the Timer's ring) need from the run, on each frame
function displayState() {
    if (!st || !st.running) return { phase: 'stopped' };
    return { phase: st.phase, now: now(), restStart: st.restStart, restEnd: st.restEnd,
        workStart: st.workStart, phaseEnd: st.phaseEnd === Infinity ? null : st.phaseEnd };
}

function frameDisplays(s) {
    countdown.frame(s);
    track?.frame(s);
}

// Draws the displays as they stand (the Metronome and Timer pages call this once they have rendered).
export function refreshDisplay() {
    const s = displayState();
    countdown.frame(s);
    for (const t of tracks.values()) t.frame(t === track ? s : { phase: 'stopped' });
}

function snapshot() {
    if (!st) return { running: false, phase: 'stopped' };
    const t = now();
    let remaining = null;
    // measured from the block's start if that's still ahead: starts are scheduled a moment into the future
    // (a short lead so the first click isn't late), and counting that lead showed a 2:00 rest as 2:01
    if (st.phase === 'rest') remaining = st.restEnd - Math.max(t, st.restStart ?? t);
    else if (st.phase === 'work' && st.phaseEnd !== Infinity) remaining = st.phaseEnd - Math.max(t, st.workStart ?? t);
    return {
        running: st.running,
        paused: !!(st.running && st.paused),
        phase: st.running ? st.phase : 'stopped',
        active: activeNow(),
        remaining,
        round: st.round,
        workElapsed: st.phase === 'work' && st.workStart != null ? Math.max(0, t - st.workStart) : null,
        finished: st.finished || null,
        track: track ? track.snapshot(t) : null,
    };
}

// The whole second the pages show: time left rounded up, or time worked rounded down when counting up
function shownSecond() {
    if (!st || !st.running) return null;
    const t = now();
    if (st.phase === 'rest') return Math.ceil(st.restEnd - Math.max(t, st.restStart ?? t));
    if (st.phase !== 'work' || st.workStart == null) return null;
    return st.phaseEnd !== Infinity ? Math.ceil(st.phaseEnd - Math.max(t, st.workStart)) : Math.floor(Math.max(0, t - st.workStart));
}

function emit(type, reason) {
    if (!dotnet) return;
    const s = snapshot();
    s.event = type;
    if (reason) s.reason = reason;
    dotnet.invokeMethodAsync('OnClockEvent', JSON.stringify(s)).catch(() => { });
}
