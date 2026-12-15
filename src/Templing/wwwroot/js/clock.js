// Templing's practice clock: one run at a time, of work and rest. It counts the work / rest phases and rounds, plays
// their cues, pauses and resumes, and counts practice time (work only). Whoever starts a run can hand it a track to
// play in the work phases (the metronome hands it its click); it knows nothing about what a track is.
//
// config = {
//   interval: { enabled, workSec, restSec, rounds, cues },
//   restFirstSec,   // a rest before the first work phase
//   restOnly,       // the run is only that rest (a rest countdown between pieces): it finishes when the rest does
//   holdAtEnd,      // a track that reaches its end waits (paused at its top) rather than ending the run: the run lasts
//                   // exactly its intervals (a plan step, say)
// }
//
// A track is { start(t), begin(t), schedule(horizon, end), next(), consume(e, visual), snapshot(now, phase), resumeAt(r, d),
// rewind(), heldAtEnd() }: see metronome.js. The clock tells it when work (re)starts (begin: true if it plays a lead-in
// first, the count-in), asks it to schedule up to the horizon (and not past the end of work), and the track answers
// with what happened: { work: t } (its lead-in is over and work starts at t), { end: t } (it played through to its end)
// or { finish: reason, at: t } (it ended the run, e.g. the speed trainer reaching its goal). The track reads the run
// (phase(), isPaused(), activeNow()) but never changes it, except through the two calls below meant for it:
// restartWork (it goes back to the start of its work) and trackMoved (it jumped somewhere else).
//
// Displays (the Timer's ring, the beat display) watch the run (watch(fn)): fn(state) on every animation frame while it
// runs, and once on pause, stop and finish ({ phase: 'stopped', finished: reason }). The clock draws nothing itself.
//
// Two clocks. The run itself (its phases, countdowns, pauses and practice time) is a stopwatch, timed in real time:
// wall(), performance.now() in seconds, which nothing slows. The track's music and every sound are timed on the audio
// clock (audio.now()), which is what's heard, and is never adjusted, as in a DAW. The audio clock can run slow or stop:
// Chrome hands a page that's making no sound (the Timer, a silent rest) a stand-in output, which in a hidden window
// kept time at about 3/4 speed, and a device another app takes over stops it. Then the music waits with it and carries
// on where it was, while the run keeps real time: a 5:00 countdown is 5:00, and so is the practice time it logs.
// Where a moment of the run becomes a sound (a cue, the end of work, the next round's start), it's turned into audio
// time as it's scheduled, a moment ahead (toSound), and a moment the track reports back into real time (toWall), with
// the two clocks as they stand then. So the track's times (start, begin, schedule, next, its reports, resumeAt,
// snapshot, its queued events) are audio times, and the rest of this file's are real time.

import * as audio from './audio.js';
import { PHASE, EVENT, FINISH } from './contract.js';

const LOOKAHEAD_MS = 25;
const SCHEDULE_AHEAD = 0.12;
const START_LEAD = 0.08; // a run starts this long after it's asked to, so its first sound isn't late
const RESUME_LEAD = 0.05; // the same for carrying on (a pause ending, a rest skipped)
const CUE_GAP = 0.35; // from the start cue to the work it starts
const LATE = 0.1; // a 3-2-1 pip more than this late is dropped, rather than played out of time (see pip)

const wall = () => performance.now() / 1000;
const toSound = w => audio.now() + (w - wall());
const toWall = a => wall() + (a - audio.now());

let dotnet = null;
let cfg = null;
let track = null; // the run's track, or null
let raf = null;
let pendingFinish = null; // a finished run's wind-down, due once its last sound has played (see finish)
const queue = []; // visual events {time, kind, ...}, drawn as they're heard
const watchers = new Set(); // displays: fn(state) on each frame

// runtime state
let st = null;

export function init(ref) { dotnet = ref; }

export function configure(json) { cfg = JSON.parse(json); }

// ------------------------------------------------------------------ reading the run
export function isRunning() { return !!(st && st.running); }
// "work", "rest", "countin" (a track's lead-in), or "stopped" when no run is under way.
export function phase() { return st && st.running ? st.phase : PHASE.stopped; }
export function isPaused() { return !!(st && st.running && st.paused); }
// True while a run is playing track `t`.
export function isPlaying(t) { return isRunning() && track === t; }
// The run's "now", in real time: while paused, the moment it paused, so countdowns read as frozen.
export function now() { return st && st.paused ? st.pausedAt : wall(); }
// The audio clock as the run's track reads it: while paused, where it was when the run paused, so the trainer reads as
// frozen too.
export function soundNow() { return st && st.paused ? st.pausedSound : audio.now(); }

// Watches the run (a display): fn(state) on each frame, and once on pause, stop and finish. Returns what stops it.
export function watch(fn) { watchers.add(fn); return () => { watchers.delete(fn); }; }
// What a display needs from the run, now.
export function display() { return displayState(); }

// ------------------------------------------------------------------ for the run's track
// Queues a visual event of the track's, handed back to it (consume) once it's heard.
export function queueEvent(e) { queue.push(e); }
// Changes the track's queued events in place (a new tempo: the bars waiting to be drawn show it).
export function retag(fn) { for (const e of queue) fn(e); }
// Sends the state to .NET now (the track changed something it shows).
export function emitState() { emit(EVENT.state); }

// The track jumped somewhere else (another section): what's queued to be drawn is stale, and if it was about to hold
// at its end, it plays on instead.
export function trackMoved() {
    if (!st) return;
    st.pauseAt = null;
    queue.length = 0;
}

// The track goes back to the start of its work (restarting a section), with its lead-in first if `lead` (the
// count-in): practice time stops while that plays, and the work time left is kept for when work carries on. A paused
// run carries on. Nothing is scheduled until the next tick, so the track sets where it starts first. False while
// resting: the rest carries on, and the next round starts from the top anyway.
export function restartWork(lead) {
    if (!st || !st.running) return false;
    st.pauseAt = null;
    queue.length = 0;
    if (st.phase === PHASE.rest) { resume(); return false; }
    resumeRun(false);
    if (lead && st.phase !== PHASE.countin) { // (already counting in: the work time kept is still the one to come)
        accumulateActive();
        st.pausedPhaseRemain = st.phaseEnd === Infinity ? Infinity : st.phaseEnd - wall();
        st.phase = PHASE.countin;
    }
    return true;
}

// ------------------------------------------------------------------ transport
// Starts a run, playing `t` in its work phases (null: nothing, just the clock).
export function start(t) {
    if (!cfg) return;
    audio.context();
    flushFinish(); // a run that just finished reports it before this one starts
    stopInternal(false);
    audio.stopPreview(); // the run takes over from a sound preview
    track = t || null;
    const at = wall() + START_LEAD;
    st = {
        running: true,
        phase: PHASE.work,
        phaseEnd: Infinity,
        round: 1,
        active: 0,             // seconds of active playing (work phase, not count-in)
        lastActiveStamp: null,
        activeFrom: at,        // when practice time starts counting again (work starting, or resuming)
        finished: false,
        cuesDone: {},
    };
    const atSound = toSound(at);
    track?.start(atSound);
    if (cfg.restFirstSec > 0) {
        // a rest before working, or a rest-only countdown
        st.phase = PHASE.rest;
        st.restStart = at;
        st.restEnd = at + cfg.restFirstSec;
        st.cuesDone = {};
    } else beginWork(at, atSound);
    audio.startTicker(scheduler, LOOKAHEAD_MS);
    raf = requestAnimationFrame(drawLoop);
    emit(EVENT.started);
}

// work starts at t (real time), which is `sound` on the audio clock
function beginWork(t, sound = toSound(t)) {
    const lead = track ? track.begin(sound) : false;
    st.phaseEnd = Infinity; // set when the lead-in completes
    st.endSound = Infinity;
    st.phase = lead ? PHASE.countin : PHASE.work;
    if (!lead) startWorkClock(t, sound);
}

// A work block ends at phaseEnd in real time, and its music at endSound on the audio clock: the same length from the
// same start, so the last click before the end is the one the block's length says, not one a conversion a few
// milliseconds out (the audio clock moves in steps) let in or left out.
function startWorkClock(t, sound) {
    st.workStart = t;
    st.activeFrom = t;
    st.worked = true;
    st.phaseEnd = cfg.interval.enabled ? t + cfg.interval.workSec : Infinity;
    st.endSound = cfg.interval.enabled ? sound + cfg.interval.workSec : Infinity;
    st.cuesDone = {};
}

// the track's lead-in is over: work starts at `sound` (audio time)
function workBegins(sound) {
    const t = toWall(sound);
    st.phase = PHASE.work;
    st.activeFrom = t;
    if (st.pausedPhaseRemain !== undefined) {
        // carrying on after a restart: keep the remaining work time
        st.phaseEnd = st.pausedPhaseRemain === Infinity ? Infinity : t + st.pausedPhaseRemain;
        st.endSound = st.pausedPhaseRemain === Infinity ? Infinity : sound + st.pausedPhaseRemain;
        st.pausedPhaseRemain = undefined;
    } else startWorkClock(t, sound);
    queue.push({ time: sound, kind: 'workstart' });
}

function stopInternal(notify) {
    audio.stopTicker();
    if (raf) cancelAnimationFrame(raf);
    raf = null;
    queue.length = 0;
    if (st) { accumulateActive(); st.running = false; }
    frameDisplays({ phase: PHASE.stopped });
    if (notify) emit(EVENT.stopped);
}

// Stops the run (a run that has just finished reports its finish instead: it's over already). Nothing if neither.
export function stop() { if (!flushFinish() && st && st.running) stopInternal(true); }

// Ends a rest now: the next round starts as if the rest had run out (a rest-only countdown finishes).
// Its 3-2-1 pips are skipped (they'd fall before the new start), the start cue still plays.
export function skipRest() {
    if (!st || !st.running || st.phase !== PHASE.rest) return;
    resume();
    const t = wall();
    st.restStart = t;
    st.restEnd = t + RESUME_LEAD;
    scheduler();
    emit(EVENT.state);
}

// Pausing freezes the run where it is: the clock stops, so the work or rest countdown, the speed trainer and the
// practice time all wait, and resume() carries on from there (unlike stop, which ends the run). Clicks the scheduler
// has already handed to the audio clock (up to SCHEDULE_AHEAD) still sound, as they do on a stop.
export function pause(at) {
    if (!st || !st.running || st.paused) return;
    st.pauseAt = null;
    const p = Math.min(at ?? wall(), wall());
    if (st.lastActiveStamp != null) {
        st.active = Math.round((st.active + Math.max(0, p - st.lastActiveStamp)) * 1e6) / 1e6;
        st.activeUntil = p;
        st.lastActiveStamp = null;
    }
    st.paused = true;
    st.pausedAt = p;
    st.pausedSound = toSound(p);
    audio.stopTicker();
    if (raf) cancelAnimationFrame(raf);
    raf = null;
    while (queue.length) consume(queue.shift(), false); // what's queued is as good as heard
    frameDisplays(displayState());
    emit(EVENT.state);
}

// Carries on from a pause: every time still ahead moves on by the length of the pause, and the next click plays
// straight away (not after the rest of the beat that was cut off, which could be most of a beat at slow tempos).
export function resume() { resumeRun(true); }

function resumeRun(schedule) {
    if (!st || !st.running || !st.paused) return;
    audio.context();
    const r = wall() + RESUME_LEAD;
    const d = r - st.pausedAt;
    for (const k of ['phaseEnd', 'workStart', 'restStart', 'restEnd'])
        if (st[k] != null && Number.isFinite(st[k])) st[k] += d;
    // an end of work banked ahead of the pause moves on with it; banked up to the pause itself, it stays (moved on, a
    // stop before work carried on, in a restarted count-in, say, would take back time that was played)
    if (st.activeUntil > st.pausedAt) st.activeUntil += d;
    st.activeFrom = r;
    const rs = audio.now() + RESUME_LEAD, ds = rs - st.pausedSound;
    if (Number.isFinite(st.endSound)) st.endSound += ds;
    track?.resumeAt(rs, ds);
    st.paused = false;
    st.pausedAt = null;
    audio.startTicker(scheduler, LOOKAHEAD_MS);
    raf = requestAnimationFrame(drawLoop);
    if (!schedule) return;
    scheduler();
    emit(EVENT.state);
}

// Banks the active time up to `at`: now, or when work ends. The end of work is scheduled up to SCHEDULE_AHEAD early,
// and banking it then, counted to "now", lost that much every round (2 x 5:00 logged as 9:59).
// st.activeUntil is how far ahead that banked: activeNow() doesn't count it until it's reached, nor does a stop before it.
function accumulateActive(at) {
    if (!st) return;
    const t = wall();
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
    const t = wall();
    // the track played through to its end with holdAtEnd: nothing more is scheduled, and it pauses once the last bar has sounded
    if (st.pauseAt != null) {
        if (st.pauseAt <= t) {
            pause(st.pauseAt);
            track?.heldAtEnd(); // show where resuming carries on (the top), not the last beat heard
            emit(EVENT.state);
        }
        return;
    }
    const horizon = t + SCHEDULE_AHEAD;
    const iv = cfg.interval;

    // rest phase: wait, play cues, then start the next round
    if (st.phase === PHASE.rest) {
        if (iv.cues) {
            for (const n of [3, 2, 1]) {
                const c = st.restEnd - n;
                if (!st.cuesDone['r' + n] && c <= horizon && c >= st.restStart) { pip(c); st.cuesDone['r' + n] = true; }
            }
        }
        if (st.restEnd <= horizon) {
            if (cfg.restOnly) { finish(st.restEnd, FINISH.rest); return; }
            if (st.worked) st.round++;
            if (iv.cues) audio.cue(toSound(st.restEnd), 'cue-hi');
            beginWork(st.restEnd + (iv.cues ? CUE_GAP : 0));
            queue.push({ time: toSound(st.restEnd), kind: 'phase' });
        }
        return;
    }

    // lead-in and work: the track schedules its clicks (a lead-in ending moves on to work in the same tick)
    for (let k = 0; k < 4 && st.running && st.phase !== PHASE.rest; k++) {
        if (st.phase === PHASE.work && st.lastActiveStamp == null) st.lastActiveStamp = Math.max(t, st.activeFrom);
        if (!track) break;
        const r = track.schedule(audio.now() + SCHEDULE_AHEAD, st.phase === PHASE.work ? st.endSound : Infinity);
        if (!r) break;
        if (r.work != null) { workBegins(r.work); continue; }
        if (r.end != null) {
            if (cfg.holdAtEnd) { track.rewind(); st.pauseAt = toWall(r.end); emit(EVENT.state); }
            else finish(toWall(r.end), FINISH.end);
            return;
        }
        if (r.finish) { finish(toWall(r.at), r.finish); return; }
    }

    // The 3-2-1 pips and the end of work are timed in seconds, not beats, so check them on every tick.
    // (Checked only when a beat was scheduled, a pip between beats came due after its time and played
    // late by a different amount each, so the pips sounded uneven at slow tempos.)
    if (st.running && st.phase === PHASE.work && iv.enabled && st.phaseEnd !== Infinity) {
        if (iv.cues) {
            for (const n of [3, 2, 1]) {
                const c = st.phaseEnd - n;
                if (!st.cuesDone['w' + n] && c <= horizon && c >= st.workStart) { pip(c); st.cuesDone['w' + n] = true; }
            }
        }
        // every click before the end is scheduled: end work on time rather than when the next click comes due. If
        // the audio clock has fallen behind, the music hasn't got there, and work ends on time anyway.
        if (st.phaseEnd <= horizon && (!track || track.next() >= st.endSound || st.phaseEnd <= t)) enterRestOrFinish(st.phaseEnd);
    }
}

// A 3-2-1 pip at c, which counts down to a moment, so one that can't play on time is dropped rather than sounding on
// top of the next one, or after the moment it counted down to: one found more than LATE after its time (the page's
// timers slowed, without the tick worker), or one while the audio clock is stopped, where every sound would wait for
// it and the pips would all play at once when it moved again. It's stopped if it hasn't moved since the last pip was
// scheduled, half the time between pips or more ago (an output moves its clock many times over in that). The first
// pip of a stall can't know yet, and plays as the clock moves again. The start and end tones aren't pips: they say
// something has happened, so they always play.
const PIP_STILL = 0.5;
function pip(c) {
    const a = audio.now(), w = wall();
    const still = st.lastPip != null && a === st.lastPip.sound && w - st.lastPip.wall >= PIP_STILL;
    st.lastPip = { sound: a, wall: w };
    if (still || c < w - LATE) return;
    audio.cue(toSound(Math.max(c, w)), 'cue-lo');
}

function enterRestOrFinish(t) {
    accumulateActive(t);
    const iv = cfg.interval;
    if (iv.rounds > 0 && st.round >= iv.rounds) { finish(t, FINISH.interval); return; }
    if (iv.restSec <= 0) { st.round++; beginWork(t); return; }
    st.phase = PHASE.rest;
    st.restStart = t;
    st.restEnd = t + iv.restSec;
    st.cuesDone = {};
    if (iv.cues) audio.cue(toSound(t), 'cue-end');
    queue.push({ time: toSound(t), kind: 'phase' });
}

function finish(t, reason) {
    const at = Math.max(t, wall());
    if (cfg.interval.cues || reason !== FINISH.end) audio.cue(toSound(at), reason === FINISH.rest ? 'cue-hi' : 'cue-end');
    accumulateActive(at);
    st.finished = reason;
    st.running = false;
    audio.stopTicker();
    // wound down once the last sound has played; a start or stop before then does it at once (flushFinish), so it
    // can't stop the next run or report twice
    const done = () => { pendingFinish = null; stopInternal(false); frameDisplays({ phase: PHASE.stopped, finished: reason }); emit(EVENT.finished, reason); };
    pendingFinish = { done, timer: setTimeout(done, Math.max(0, (at - wall()) * 1000) + 50) };
}

// Winds down a run that has finished but not yet reported it. True if there was one.
function flushFinish() {
    if (!pendingFinish) return false;
    clearTimeout(pendingFinish.timer);
    pendingFinish.done();
    return true;
}

// ------------------------------------------------------------------ visuals + .NET events
let lastEmit = 0, lastSecond = null;
function drawLoop() {
    const t = audio.now(); // the queue's times are when its events are heard
    let changed = false;
    while (queue.length && queue[0].time <= t) if (consume(queue.shift(), true)) changed = true;
    frameDisplays(displayState());
    const ms = performance.now(), sec = shownSecond();
    // as the clock the pages show turns over, so it counts in even seconds (every 500 ms alone made the gaps uneven)
    if (changed || sec !== lastSecond || ms - lastEmit > 500) { emit(EVENT.state); lastEmit = ms; lastSecond = sec; }
    if (st && ((st.running && !st.paused) || queue.length)) raf = requestAnimationFrame(drawLoop);
}

// One queued event, now heard. True if what the pages show changed.
function consume(e, visual) {
    if (e.kind === 'phase' || e.kind === 'workstart') { track?.consume(e, visual); return true; }
    return track ? track.consume(e, visual) : false;
}

// What the displays (the beat display, the Timer's ring) need from the run, on each frame
function displayState() {
    if (!st || !st.running) return { phase: PHASE.stopped };
    // now: the run's time, for its countdowns; sound: the audio clock, for what's heard (the track's clicks)
    return { phase: st.phase, now: now(), sound: soundNow(), restStart: st.restStart, restEnd: st.restEnd,
        workStart: st.workStart, phaseEnd: st.phaseEnd === Infinity ? null : st.phaseEnd };
}

function frameDisplays(s) {
    for (const fn of watchers) fn(s);
}

function snapshot() {
    if (!st) return { running: false, phase: PHASE.stopped };
    const t = now();
    let remaining = null;
    // measured from the block's start if that's still ahead: starts are scheduled a moment into the future
    // (a short lead so the first click isn't late), and counting that lead showed a 2:00 rest as 2:01
    if (st.phase === PHASE.rest) remaining = st.restEnd - Math.max(t, st.restStart ?? t);
    else if (st.phase === PHASE.work && st.phaseEnd !== Infinity) remaining = st.phaseEnd - Math.max(t, st.workStart ?? t);
    return {
        running: st.running,
        paused: !!(st.running && st.paused),
        phase: st.running ? st.phase : PHASE.stopped,
        active: activeNow(),
        remaining,
        round: st.round,
        workElapsed: st.phase === PHASE.work && st.workStart != null ? Math.max(0, t - st.workStart) : null,
        finished: st.finished || null,
        track: track ? track.snapshot(soundNow(), st.phase) : null,
    };
}

// The whole second the pages show: time left rounded up, or time worked rounded down when counting up
function shownSecond() {
    if (!st || !st.running) return null;
    const t = now();
    if (st.phase === PHASE.rest) return Math.ceil(st.restEnd - Math.max(t, st.restStart ?? t));
    if (st.phase !== PHASE.work || st.workStart == null) return null;
    return st.phaseEnd !== Infinity ? Math.ceil(st.phaseEnd - Math.max(t, st.workStart)) : Math.floor(Math.max(0, t - st.workStart));
}

function emit(type, reason) {
    if (!dotnet) return;
    const s = snapshot();
    s.event = type;
    if (reason) s.reason = reason;
    dotnet.invokeMethodAsync('OnClockEvent', JSON.stringify(s)).catch(() => { });
}
