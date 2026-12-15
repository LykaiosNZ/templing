// Templing's metronome: a click track. Starting the metronome starts the practice clock (clock.js) with this track,
// which the clock plays in its work phases (clickTrack() hands it to .NET, which starts the clock with it).
// Web Audio look-ahead scheduling: the clock ticks, and this schedules the clicks due before its horizon.
// Tempo is expressed as a *factor* applied to each step's reference BPM, so a whole tempo map (sections with
// different tempos/meters) speeds up/slows down together.
//
// config = {
//   steps: [{ bpm, beatsPerBar, beatUnit, subdivision, bars }],
//   playThrough: bool, loop: bool,  // play the steps in order (bars>0) and loop at the end
//   step: index,                      // current step
//   factor: number,                   // manual tempo factor (when training disabled)
//   countIn: { enabled, bars },
//   sound: a click's id (sounds/<id>_hi.wav + _lo.wav, see ClickSounds.cs), accentFirst,
//   training: { enabled, startFactor, endFactor, mode: 'time'|'bars', durationSec, everyBars, levels, stopAtEnd },
//     levels: the tempo factors to play in turn, start first and end last (whole bpm / %, worked out in C#);
//     one jump every everyBars bars, or over durationSec, where each level plays for an equal share of it (the end
//     level too, so it's reached before the time is up rather than as it runs out)
// }

import * as audio from './audio.js';
import * as clock from './clock.js';
import { PHASE, FINISH, TRAINING_MODE } from './contract.js';

// How soon after a section jump its first click can play (seconds): see setStep.
const JUMP_LEAD = 0.03;

let cfg = null;
// the click track's state in the run that's playing it
let ts = null;

// True while the clock's run is playing this track.
const playing = () => !!ts && clock.isPlaying(track);

// ------------------------------------------------------------------ watchers
// The views of the click (the beat display and its flash, beatdisplay.js; the score view, score.js) watch it, as the
// clock's displays watch the clock: the metronome draws nothing and knows none of them. A watcher has any of
//   frame(state)  each animation frame while a run plays the click, and once as it stops (clock.js's display state)
//   click(e)      each click as it's heard: { time, dur, beat, sub, subs, beats, counting }
//   beat(b)       each beat (or count-in beat) as it's heard: { scoreBar, beat, beats, unit, counting, step, bar }
//   restart()     a restart or a section jump: nothing sounds until the next click
//   shift(d)      a pause of d seconds ended: what was sounding carries on from where it stopped
//   stop()        the click stopped (once per run that played it)
const watchers = new Set();
let heard = null; // the click sounding now (until a restart, a jump or a stop), for a watcher that starts mid-run

// Tells every watcher, each on its own: one that throws mustn't stop the others, or the clock's frames.
function tell(name, ...args) {
    for (const w of watchers) {
        try { w[name]?.(...args); } catch (err) { console.error(`[metronome] a watcher's ${name} failed`, err); }
    }
}

// Nothing sounds until the next click.
function restartViews() { heard = null; tell('restart'); }

// Watches the click: the watcher is drawn as things stand straight away (a run paused mid-bar included). Returns what
// stops it.
export function watchBeats(w) {
    watchers.add(w);
    const run = playing();
    if (run && heard) w.click?.(heard);
    w.frame?.(run ? clock.display() : { phase: PHASE.stopped });
    return () => { watchers.delete(w); };
}

// The click's views follow the clock while the run is this track's, and see it stop.
let following = false; // a run has played the click since the watchers were last told it stopped
clock.watch(s => {
    if (playing()) { tell('frame', s); return; }
    if (s.phase !== PHASE.stopped) return;
    heard = null;
    tell('frame', s);
    if (following) { following = false; tell('stop'); }
});

export function configure(json) {
    const next = JSON.parse(json);
    const prev = cfg;
    cfg = next;
    audio.loadSound(cfg.sound);
    if (!playing()) return;
    // live updates while running
    const stepBefore = ts.step;
    const tempoBefore = prev && prev.steps[ts.step] ? prev.steps[ts.step].bpm * ts.factor : null;
    if (prev && prev.step !== cfg.step && clock.phase() !== PHASE.rest) jumpToStep(cfg.step);
    if (!cfg.training.enabled) ts.factor = cfg.factor;
    // the trainer counts from now (the practice time so far, the part of this work block already played included)
    else if (!prev || !prev.training.enabled) { ts.trainingStartActive = clock.activeNow(); ts.trainingBars = 0; ts.factor = cfg.training.startFactor; }
    if (ts.step >= cfg.steps.length) jumpToStep(0);
    if (ts.step === stepBefore && tempoBefore) retime(tempoBefore, stepCfg().bpm * ts.factor);
}

export const loadSound = audio.loadSound;

// A new tempo while playing takes effect now, not from the next beat: the beat that's due is moved to where it falls
// at the new tempo, keeping how far through the beat we are. Waiting for that beat, timed at the old tempo, would lag
// and snap the change to the beat, which at slow tempos you can hear.
function retime(before, after) {
    if (!(before > 0) || !(after > 0) || Math.abs(before - after) < 1e-9) return;
    if (clock.isPaused() || (clock.phase() !== PHASE.work && clock.phase() !== PHASE.countin)) return;
    if (ts.lastPulse == null || ts.lastPulse >= ts.nextTime) return;
    const now = audio.now();
    const from = Math.max(now, ts.lastPulse); // the last scheduled click may still be ahead: it can't move
    const gone = (from - ts.lastPulse) / (ts.nextTime - ts.lastPulse); // how far through the gap we are
    const gap = (ts.nextTime - ts.lastPulse) * before / after;
    ts.nextTime = Math.max(now + 0.005, from + (1 - Math.min(1, gone)) * gap);
    // the display shows the tempo sounding now, which is this one from here on (not the bar's, until its next bar line)
    if (ts.heardBar) ts.heardBar.factor = ts.factor;
    clock.retag(e => { if (e.kind === 'bar') e.factor = ts.factor; });
    clock.emitState();
}

// Per-bar meter. Sections imported from a score carry scoreBars: [[masterBarIndex, numerator, denominator], ...].
function meterAt(s, bar) {
    const sb = s.scoreBars;
    if (sb && sb.length) { const b = sb[bar % sb.length]; return { n: b[1], d: b[2], i: b[0] }; }
    return { n: s.beatsPerBar, d: s.beatUnit || 4, i: -1 };
}

// Tempo is quarter-note based (as in Guitar Pro): an x/8 bar clicks eighths, x/2 clicks halves.
function beatSeconds(bpm, d) { return 60 / Math.max(10, bpm) * 4 / Math.max(1, d); }

function stepCfg() { return cfg.steps[Math.min(ts.step, cfg.steps.length - 1)]; }

function jumpToStep(i) {
    ts.step = Math.max(0, Math.min(i, cfg.steps.length - 1));
    ts.bar = 0; ts.beat = 0; ts.sub = 0; ts.meter = null;
    ts.heardBeat = null; // show the new section straight away, not the old one's bar until its next beat
}

const countingIn = () => cfg.countIn.enabled && cfg.countIn.bars > 0;

function click(time, kind) { audio.playSample(cfg.sound, time, kind); }

// ------------------------------------------------------------------ the track (see clock.js)
const track = {
    // a run starts at t
    start(t) {
        following = true;
        ts = {
            step: Math.min(cfg.step, cfg.steps.length - 1),
            bar: 0, beat: 0, sub: 0,
            nextTime: t,
            factor: cfg.training.enabled ? cfg.training.startFactor : cfg.factor,
            countInLeft: 0,
            trainingStartActive: 0,
            trainingBars: 0,
        };
    },

    // work (re)starts at t: true if a count-in plays first
    begin(t) {
        ts.bar = 0; ts.beat = 0; ts.sub = 0; ts.meter = null;
        const lead = countingIn();
        ts.countInLeft = lead ? cfg.countIn.bars * stepCfg().beatsPerBar : 0;
        ts.nextTime = t;
        ts.lastPulse = null; // nothing to retime from until the first click
        return lead;
    },

    next: () => ts.nextTime,

    // schedules the clicks due before `horizon` (and, in work, before `end`)
    schedule(horizon, end) {
        while (ts.nextTime < horizon) {
            const s = stepCfg();
            const bpm = Math.max(10, s.bpm * ts.factor);
            const subs = Math.max(1, s.subdivision);
            const t = ts.nextTime;

            if (clock.phase() === PHASE.countin) {
                // count-in uses the meter of the bar we're about to play
                const m0 = meterAt(s, ts.bar);
                const beatIdx = (cfg.countIn.bars * m0.n - ts.countInLeft) % m0.n;
                click(t, beatIdx === 0 ? 'accent' : 'count');
                clock.queueEvent({ time: t, kind: 'count', beat: beatIdx, beats: m0.n, unit: m0.d, scoreBar: m0.i, left: Math.ceil(ts.countInLeft / m0.n), num: ts.countInLeft });
                clock.queueEvent({ time: t, kind: 'click', counting: true, beat: beatIdx, sub: 0, subs, beats: m0.n, dur: beatSeconds(bpm, m0.d) });
                ts.countInLeft--;
                ts.lastPulse = t;
                ts.nextTime += beatSeconds(bpm, m0.d);
                if (ts.countInLeft <= 0) {
                    ts.bar = 0; ts.beat = 0; ts.sub = 0; ts.meter = null;
                    return { work: ts.nextTime };
                }
                continue;
            }

            // --- work phase ---
            if (t >= end) return; // the clock ends work

            // bar boundary: training tempo updates are quantized to the bar
            if (ts.beat === 0 && ts.sub === 0) {
                ts.factor = cfg.training.enabled ? trainingFactorAtBar() : cfg.factor;
                ts.meter = meterAt(s, ts.bar);
                ts.lastBarTime = t;
                clock.queueEvent({ time: t, kind: 'bar', step: ts.step, bar: ts.bar, factor: ts.factor, trainingBars: ts.trainingBars });
            }
            const meter = ts.meter || meterAt(s, ts.bar);

            const accent = ts.beat === 0 && ts.sub === 0 && cfg.accentFirst;
            const kind = ts.sub > 0 ? 'sub' : accent ? 'accent' : 'beat';
            click(t, kind);
            if (ts.sub === 0) clock.queueEvent({ time: t, kind: 'beat', beat: ts.beat, beats: meter.n, unit: meter.d, scoreBar: meter.i, step: ts.step, bar: ts.bar });
            clock.queueEvent({ time: t, kind: 'click', beat: ts.beat, sub: ts.sub, subs, beats: meter.n, dur: beatSeconds(s.bpm * ts.factor, meter.d) / subs });

            // advance
            ts.lastPulse = t;
            ts.nextTime += beatSeconds(s.bpm * ts.factor, meter.d) / subs;
            ts.sub++;
            if (ts.sub >= subs) {
                ts.sub = 0; ts.beat++;
                if (ts.beat >= meter.n) {
                    ts.beat = 0; ts.bar++;
                    if (cfg.training.enabled) {
                        ts.trainingBars++;
                        if (cfg.training.stopAtEnd && trainingDone()) return { finish: FINISH.training, at: ts.nextTime };
                    }
                    const len = s.scoreBars && s.scoreBars.length ? s.scoreBars.length : s.bars;
                    if (cfg.playThrough && len > 0 && ts.bar >= len) {
                        ts.bar = 0;
                        if (ts.step + 1 < cfg.steps.length) ts.step++;
                        else if (cfg.loop) ts.step = 0;
                        else return { end: ts.nextTime };
                        cfg.step = ts.step;
                    }
                }
            }
        }
    },

    // the clock holds at the end (it pauses once the last bar has sounded): resuming starts from the top
    rewind() { ts.step = 0; cfg.step = 0; },
    heldAtEnd() { ts.heardBeat = null; restartViews(); },

    // resuming from a pause: the next click plays at r, d after it would have
    resumeAt(r, d) {
        if (ts.lastBarTime != null) ts.lastBarTime += d;
        if (heard) heard = { ...heard, time: heard.time + d };
        tell('shift', d);
        ts.nextTime = r;
        ts.lastPulse = null; // nothing to retime from until the next click
    },

    // one queued event, now heard: updates what's sounding and, with `visual`, flashes the beat. True if the display changed.
    consume(e, visual) {
        let changed = false;
        if (visual && (e.kind === 'beat' || e.kind === 'count')) {
            tell('beat', { scoreBar: e.scoreBar, beat: e.beat, beats: e.beats, unit: e.unit, counting: e.kind === 'count', step: e.step, bar: e.bar });
            changed = true;
        }
        // what's sounding now (the scheduler runs ahead of it): the trainer countdown counts from here
        if (e.kind === 'beat') ts.heardBeat = { beat: e.beat, beats: e.beats, unit: e.unit, step: e.step, bar: e.bar };
        if (e.kind === 'count') ts.heardBeat = null; // a count-in (or a restart's) starts again from bar 1
        if (e.kind === 'bar') ts.heardBar = { factor: e.factor, trainingBars: e.trainingBars };
        if (visual && e.kind === 'click') { heard = e; tell('click', e); }
        if (e.kind === 'bar' || e.kind === 'count') changed = true;
        if (e.kind === 'count') ts.countDisplay = e.num; else if (e.kind !== 'beat') ts.countDisplay = null;
        return changed;
    },

    // what the Metronome page shows of the run (its phase: as it stands, or as it ended)
    snapshot(now, phase) {
        // the tempo sounding now: the scheduler sets the next bar's tempo up to a beat before it plays
        const factor = ts.lastBarTime != null && ts.lastBarTime > now && ts.heardBar ? ts.heardBar.factor : ts.factor;
        let trainingProgress = null, trainingNext = null;
        if (cfg.training.enabled) {
            const tr = cfg.training;
            trainingProgress = tr.endFactor === tr.startFactor ? 1 : Math.max(0, Math.min(1, (factor - tr.startFactor) / (tr.endFactor - tr.startFactor)));
            if (clock.isRunning() && phase === PHASE.work && Math.abs(factor - tr.endFactor) > 1e-6) trainingNext = trainingNextStep();
        }
        // where the bar and section shown come from: the beat sounding now, not the scheduler, which moves on to the next
        // bar as soon as it has queued the last beat of this one (so the bar number changed a beat early)
        const hb = phase === PHASE.work ? ts.heardBeat : null;
        const step = hb ? Math.min(hb.step, cfg.steps.length - 1) : ts.step;
        const bar = hb ? hb.bar : ts.bar;
        const meter = hb ? { n: hb.beats, d: hb.unit } : (ts.meter || meterAt(stepCfg(), ts.bar));
        const sb = cfg.steps[Math.min(step, cfg.steps.length - 1)].scoreBars;
        return {
            step: ts.step, // where the scheduler is: what the app keeps as the current section (and sends back)
            heardStep: step, // the section sounding now, for display
            bar,
            factor,
            count: phase === PHASE.countin ? ts.countDisplay : null,
            beats: meter.n,
            unit: meter.d,
            barInPart: sb && sb.length ? bar % sb.length : bar,
            trainingProgress,
            trainingNext,
        };
    },
};

// The click track, for starting the clock with (MetronomeService passes it to PracticeClock).
export function clickTrack() { return track; }

// ------------------------------------------------------------------ speed trainer
function trainingFactorAtBar() {
    const tr = cfg.training;
    if (!tr.enabled) return cfg.factor;
    const levels = tr.levels || [tr.startFactor, tr.endFactor];
    const n = Math.max(1, levels.length - 1);
    let done; // jumps taken so far
    if (tr.mode === TRAINING_MODE.bars) {
        done = Math.floor(ts.trainingBars / Math.max(1, tr.everyBars));
    } else {
        const elapsed = clock.activeNow() - ts.trainingStartActive;
        done = Math.floor(Math.min(1, elapsed / Math.max(1, tr.durationSec)) * (n + 1) + 1e-9);
    }
    return levels[Math.min(done, n)];
}

// The next training tempo change: when ({ bars, beats } or { sec }) and the level it lands on ({ level }, an index
// into cfg.training.levels). Tempo only changes on a bar line, so in 'time' mode this is the first bar line at which
// the clock has passed the next level's time. When levels are shorter than a bar, that skips some (+1 due mid-bar
// becomes +3 at the bar line), so the level is worked out here rather than assumed to be the next one.
// Counted from what's sounding (ts.heardBeat / ts.heardBar), not from the scheduler, which runs up to a beat ahead:
// counted from the scheduler, beat 3 of 4 already read "1 beat", and so did beat 4.
function trainingNextStep() {
    const tr = cfg.training;
    const levels = tr.levels || [tr.startFactor, tr.endFactor];
    const n = Math.max(1, levels.length - 1);
    const levelOf = f => { let i = 0; levels.forEach((l, j) => { if (Math.abs(l - f) < Math.abs(levels[i] - f)) i = j; }); return i; };
    const now = clock.soundNow(); // the clicks' times are audio times
    const ahead = ts.lastBarTime != null && ts.lastBarTime > now; // the scheduler has decided the next bar line already
    const heardFactor = ahead && ts.heardBar ? ts.heardBar.factor : ts.factor;
    const cur = levelOf(heardFactor); // the level sounding now
    const s = stepCfg();
    const meter = ts.meter || meterAt(s, ts.bar);
    const hb = ts.heardBeat;
    const beatsLeft = hb ? Math.max(1, hb.beats - hb.beat) : meter.n; // to the end of the bar that's sounding
    if (tr.mode === TRAINING_MODE.bars) {
        const every = Math.max(1, tr.everyBars);
        const done = ahead && ts.heardBar ? ts.heardBar.trainingBars : ts.trainingBars;
        return { bars: every - (done % every), beats: beatsLeft, level: Math.min(n, cur + 1) };
    }
    if (ahead && levelOf(ts.factor) !== cur) return { beats: beatsLeft, sec: ts.lastBarTime - now, level: levelOf(ts.factor) };
    // walk the bar lines the scheduler hasn't reached, at the current tempo, until one lands on a new level
    const dur = Math.max(1, tr.durationSec);
    const levelAt = e => Math.min(n, Math.floor(Math.min(1, e / dur) * (n + 1) + 1e-9));
    const elapsed = clock.activeNow() - ts.trainingStartActive;
    const subs = Math.max(1, s.subdivision);
    const beatSec = beatSeconds(s.bpm * ts.factor, meter.d);
    const atBarLine = ts.beat === 0 && ts.sub === 0; // waiting on a bar line it hasn't decided yet
    let t = atBarLine ? ts.nextTime : ts.nextTime + (meter.n - ts.beat) * beatSec - ts.sub * beatSec / subs;
    let bar = atBarLine ? ts.bar : ts.bar + 1;
    for (let k = 0; k < 10000; k++) {
        const level = levelAt(elapsed + Math.max(0, t - now));
        if (level !== levelOf(ts.factor)) {
            const sec = Math.max(0, t - now);
            // the first of these is the end of the sounding bar unless the scheduler is a bar line ahead
            return k === 0 && !ahead ? { beats: beatsLeft, sec, level } : { sec, level };
        }
        const m = meterAt(s, bar++);
        t += m.n * beatSeconds(s.bpm * ts.factor, m.d);
    }
    return null;
}

function trainingDone() {
    const tr = cfg.training;
    if (!tr.enabled) return false;
    if (tr.mode === TRAINING_MODE.bars) return Math.abs(ts.factor - tr.endFactor) < 1e-6;
    return clock.activeNow() - ts.trainingStartActive >= tr.durationSec;
}

// ------------------------------------------------------------------ section controls
// Starts the section again from its first bar (with the count-in, if it's on), keeping the work time left.
export function restartSection() {
    if (!playing()) return; // nothing to restart: MetronomeService starts it instead
    const lead = countingIn();
    const working = clock.restartWork(lead); // false while resting
    restartViews();
    ts.bar = 0; ts.beat = 0; ts.sub = 0; ts.meter = null; ts.heardBeat = null;
    if (working) {
        ts.nextTime = audio.now() + 0.05; ts.lastPulse = null;
        if (lead) ts.countInLeft = cfg.countIn.bars * stepCfg().beatsPerBar;
    }
    clock.emitState();
}

export function setStep(i) {
    if (!cfg) return;
    cfg.step = i;
    if (playing() && clock.phase() !== PHASE.rest) {
        clock.trackMoved(); // the beats waiting to be drawn are the old section's, and a hold at its end no longer applies
        jumpToStep(i);
        // The new section starts on the next click, when it was due anyway, so the beat doesn't stumble. That time can
        // already have passed (the scheduler only runs every LOOKAHEAD_MS, later in a hidden tab), and a sound started in
        // the past plays whenever the audio thread gets to it: give it JUMP_LEAD to play on time.
        // While paused there's nothing to move: resume() sets the next click's time.
        if (!clock.isPaused()) ts.nextTime = Math.max(ts.nextTime, audio.now() + JUMP_LEAD);
        ts.lastPulse = null;
        restartViews();
    }
    clock.emitState();
}

// A bar of a click sound, to hear it while picking one; nothing while a run is playing.
export function previewSound(id) {
    if (clock.isRunning()) return;
    return audio.preview(id);
}
