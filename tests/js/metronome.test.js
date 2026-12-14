// The practice clock (clock.js) and the metronome's click track (metronome.js), run on a fake audio clock: what they
// play, when, and what they report to .NET.
import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { installFakeAudio } from './fakeaudio.js';
import { installFakeWorker, throttlePageTimers } from './fakeworker.js';
import contract from '../contracts/engine.json';

let m, audio, events, clock, metro, track;

// What PracticeClock and MetronomeService send (tests/contracts/engine.json, which the C# tests hold them to): 120 bpm
// in 4/4 with everything off, and the test's changes laid over it. `silent: true` runs the clock without the click
// track (the Timer). Only the fields in the contract are sent, so a test can't lean on one .NET doesn't send.
function config(o = {}) {
    const base = structuredClone({ ...contract.clockConfig, ...contract.metronomeConfig });
    return {
        ...base, silent: false,
        ...o,
        countIn: { ...base.countIn, ...o.countIn },
        training: { ...base.training, ...o.training },
        interval: { ...base.interval, ...o.interval },
    };
}

const only = (c, sample) => Object.fromEntries(Object.keys(sample).map(k => [k, c[k]]));

// one config, split between the two modules as .NET sends it
function send(c) {
    clock.configure(JSON.stringify(only(c, contract.clockConfig)));
    metro.configure(JSON.stringify(only(c, contract.metronomeConfig)));
    track = !c.silent;
}

async function configure(o) {
    send(config(o));
    await m.loadSound('test'); // the click samples, so clicks aren't the stand-in tick
}

// moves the audio clock and the page's timers on together, 5 ms at a time (the audio clock at `rate` of real time)
function advance(sec, rate = 1) {
    for (let ms = 0; ms < Math.round(sec * 1000); ms += 5) {
        audio.time = Math.round((audio.time + 0.005 * rate) * 1e6) / 1e6;
        vi.advanceTimersByTime(5);
    }
}

// what audio.js says when the audio clock slips, kept off the test output
function slipLog() {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => { });
    const info = vi.spyOn(console, 'info').mockImplementation(() => { });
    warn.mockClear(); info.mockClear(); // (a spy carries over from an earlier test)
    return { warned: () => warn.mock.calls.map(c => c[0]), told: () => info.mock.calls.map(c => c[0]) };
}

const times = (sounds = audio.sounds) => sounds.map(s => s.time);
const kinds = (sounds = audio.sounds) => sounds.map(s => s.kind);
const gaps = (sounds = audio.sounds) => times(sounds).slice(1).map((t, i) => t - sounds[i].time);
const last = type => events.filter(e => e.event === type).at(-1);

function expectClose(actual, expected, digits = 6) {
    expect(actual).toHaveLength(expected.length);
    actual.forEach((a, i) => expect(a, `#${i}`).toBeCloseTo(expected[i], digits));
}

beforeEach(async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'requestAnimationFrame', 'cancelAnimationFrame', 'performance', 'Date'] });
    vi.resetModules();
    audio = installFakeAudio();
    clock = await import('../../src/Templing/wwwroot/js/clock.js');
    metro = await import('../../src/Templing/wwwroot/js/metronome.js');
    track = true;
    m = {
        start: () => clock.start(track ? metro.clickTrack() : null), stop: clock.stop, pause: clock.pause, resume: clock.resume, skipRest: clock.skipRest,
        isRunning: clock.isRunning, restartSection: () => metro.restartSection(), setStep: metro.setStep, loadSound: metro.loadSound,
        configure: json => send(JSON.parse(json)),
    };
    events = [];
    // the click track's part of each report is read alongside the clock's
    clock.init({ invokeMethodAsync: (name, json) => { const s = JSON.parse(json); events.push({ name, ...s, ...s.track }); return Promise.resolve(); } });
});

afterEach(() => {
    m.stop();
    vi.useRealTimers();
    vi.unstubAllGlobals();
});

describe('clicks', () => {
    it('plays quarter notes at the tempo, accenting beat 1', async () => {
        await configure();
        m.start();
        advance(2.1);
        expectClose(times(), [0.08, 0.58, 1.08, 1.58, 2.08]); // the first click is a moment after start
        expect(kinds()).toEqual(['accent', 'beat', 'beat', 'beat', 'accent']);
    });

    it('plays subdivisions between the beats, quieter', async () => {
        await configure({ steps: [{ bpm: 60, beatsPerBar: 2, beatUnit: 4, subdivision: 3, bars: 0 }] });
        m.start();
        advance(2);
        expect(kinds()).toEqual(['accent', 'sub', 'sub', 'beat', 'sub', 'sub', 'accent']);
        gaps().forEach(g => expect(g).toBeCloseTo(1 / 3));
    });

    it('counts tempo in quarter notes: 6/8 clicks eighths', async () => {
        await configure({ steps: [{ bpm: 120, beatsPerBar: 6, beatUnit: 8, subdivision: 1, bars: 0 }] });
        m.start();
        advance(1.6);
        expect(kinds()).toEqual(['accent', 'beat', 'beat', 'beat', 'beat', 'beat', 'accent']);
        gaps().forEach(g => expect(g).toBeCloseTo(0.25));
    });

    it('plays at the tempo factor', async () => {
        await configure({ factor: 0.5 });
        m.start();
        advance(2.1);
        expectClose(times(), [0.08, 1.08, 2.08]);
    });

    it('without accentFirst, beat 1 is a plain beat', async () => {
        await configure({ accentFirst: false });
        m.start();
        advance(2.1);
        expect(kinds()).not.toContain('accent');
    });

    it('follows a score part bar by bar', async () => {
        // [masterBar, numerator, denominator]: a 2/4 bar, then 3/8
        await configure({ steps: [{ bpm: 120, beatsPerBar: 4, beatUnit: 4, subdivision: 1, bars: 2, scoreBars: [[0, 2, 4], [1, 3, 8]] }] });
        m.start();
        advance(1.9);
        expect(kinds()).toEqual(['accent', 'beat', 'accent', 'beat', 'beat', 'accent']);
        expectClose(gaps(), [0.5, 0.5, 0.25, 0.25, 0.25]);
    });

    it('plays a stand-in tick until the click sound has loaded', async () => {
        globalThis.fetch = () => Promise.resolve({ ok: false, status: 404, url: 'x' });
        const warn = vi.spyOn(console, 'warn').mockImplementation(() => { });
        m.configure(JSON.stringify(config({ sound: 'missing' })));
        await m.loadSound('missing');
        m.start();
        advance(0.6);
        expect(kinds()).toEqual(['tick', 'tick']);
        expect(warn).toHaveBeenCalled();
    });

    it('the clock on its own (the Timer) makes no sound and has no count-in, but still counts practice time', async () => {
        await configure({ silent: true, countIn: { enabled: true, bars: 1 } });
        m.start();
        expect(last('started').phase).toBe('work');
        advance(2);
        expect(audio.sounds).toEqual([]);
        m.stop();
        expect(last('stopped').active).toBeCloseTo(1.92);
    });
});

describe('count-in', () => {
    it('counts a bar in before the work starts, and doesn\'t count it as practice', async () => {
        await configure({ countIn: { enabled: true, bars: 1 } });
        m.start();
        expect(last('started').phase).toBe('countin');
        advance(12.1);
        expectClose(times().slice(0, 6), [0.08, 0.58, 1.08, 1.58, 2.08, 2.58]);
        expect(kinds().slice(0, 5)).toEqual(['accent', 'beat', 'beat', 'beat', 'accent']);
        m.stop();
        const stopped = last('stopped');
        expect(stopped.running).toBe(false);
        expect(stopped.active).toBeCloseTo(12.1 - 2.08); // from the first work beat
    });

    it('restarting a section counts in again and keeps the time already practised', async () => {
        await configure({ countIn: { enabled: true, bars: 1 } });
        m.start();
        advance(5);
        m.restartSection();
        expect(last('state').phase).toBe('countin');
        advance(2);
        m.stop();
        expect(last('stopped').active).toBeCloseTo(5 - 2.08);
    });

    it('restarting a paused section plays its count-in from the top, with no stray click where it paused', async () => {
        await configure({ countIn: { enabled: true, bars: 1 } });
        m.start();
        advance(5);
        m.pause();
        advance(1);
        const at = audio.time;
        m.restartSection();
        expect(last('state').phase).toBe('countin');
        advance(2.1);
        const after = audio.sounds.filter(s => s.time >= at);
        expect(kinds(after).slice(0, 5)).toEqual(['accent', 'beat', 'beat', 'beat', 'accent']); // a bar's count-in, then bar 1
        expect(after[0].time).toBeCloseTo(at + 0.05);
        m.stop(); // the time before the pause, and the work after the count-in: nothing lost to the restart
        expect(last('stopped').active).toBeCloseTo(5 - 2.08 + (audio.time - (at + 2.05)), 3);
        gaps(after).forEach(g => expect(g).toBeCloseTo(0.5));
    });

    it('restarting during the first count-in keeps the work block its full length', async () => {
        await configure({ countIn: { enabled: true, bars: 1 }, interval: { enabled: true, workSec: 4, rounds: 1 } });
        m.start();
        advance(1);
        m.restartSection(); // a new count-in from about 1.05: work from about 3.05 to 7.05
        advance(7);
        expect(last('finished').reason).toBe('interval');
        expect(last('finished').active).toBeCloseTo(4, 1);
    });
});

describe('intervals', () => {
    it('plays rounds of work with rests between, then finishes', async () => {
        await configure({ interval: { enabled: true, workSec: 2, restSec: 1, rounds: 2 } });
        m.start();
        advance(6);
        // round 1: 0.08–2.08, rest to 3.08, round 2: 3.08–5.08, then the end tone (it plays even with cues off)
        expectClose(times(), [0.08, 0.58, 1.08, 1.58, 3.08, 3.58, 4.08, 4.58, 5.08]);
        expect(kinds().at(-1)).toBe('cue-end');
        const finished = last('finished');
        expect(finished.reason).toBe('interval');
        expect(finished.running).toBe(false); // the engine reports running=false with (and before) finished
        expect(finished.round).toBe(2);
        expect(finished.active).toBeCloseTo(4);
        expect(m.isRunning()).toBe(false);
    });

    it('cues 3-2-1 before each change, a low tone at the end of work and a high one to start', async () => {
        await configure({ interval: { enabled: true, workSec: 5, restSec: 4, rounds: 2, cues: true } });
        m.start();
        advance(15);
        const cues = audio.sounds.filter(s => s.kind.startsWith('cue'));
        expect(kinds(cues)).toEqual([
            'cue-lo', 'cue-lo', 'cue-lo', 'cue-end',   // work ends at 5.08
            'cue-lo', 'cue-lo', 'cue-lo', 'cue-hi',    // rest ends at 9.08
            'cue-lo', 'cue-lo', 'cue-lo', 'cue-end',   // work ends at 9.43 + 5
        ]);
        expectClose(times(cues), [2.08, 3.08, 4.08, 5.08, 6.08, 7.08, 8.08, 9.08, 11.43, 12.43, 13.43, 14.43]);
        // work starts a moment after the start cue
        expect(audio.sounds.find(s => s.time > 9.08 && !s.kind.startsWith('cue')).time).toBeCloseTo(9.43);
    });

    it('reports each second of the countdown as it turns over', async () => {
        // at 100 bpm, so beats (which also report) don't fall on the seconds
        await configure({ steps: [{ bpm: 100, beatsPerBar: 4, beatUnit: 4, subdivision: 1, bars: 0 }], interval: { enabled: true, workSec: 5, restSec: 3, rounds: 2 } });
        m.start();
        advance(9);
        const shown = (e, rem) => ({ phase: e.phase, sec: Math.ceil(rem), rem });
        const seen = events.filter(e => e.running && e.remaining != null).map(e => shown(e, e.remaining));
        // the first report showing each second comes within a frame of it turning over
        for (const [phase, secs] of [['work', [4, 3, 2, 1]], ['rest', [2, 1]]]) {
            for (const n of secs) {
                const first = seen.find(s => s.phase === phase && s.sec === n);
                expect(first, `${phase} ${n}`).toBeDefined();
                expect(n - first.rem, `${phase} ${n}`).toBeLessThan(0.02);
            }
        }
    });

    it('a rest can be skipped', async () => {
        await configure({ interval: { enabled: true, workSec: 2, restSec: 60, rounds: 2 } });
        m.start();
        advance(3);
        expect(last('state').phase).toBe('rest');
        m.skipRest();
        advance(0.1);
        expect(audio.sounds.at(-1)).toEqual({ time: 3.05, kind: 'accent' });
    });

    it('a rest-only countdown pips and finishes', async () => {
        await configure({ restFirstSec: 3, restOnly: true, interval: { cues: true } });
        m.start();
        expect(last('started').phase).toBe('rest');
        advance(4);
        expect(kinds()).toEqual(['cue-lo', 'cue-lo', 'cue-lo', 'cue-hi']);
        expectClose(times(), [0.08, 1.08, 2.08, 3.08]);
        expect(last('finished').reason).toBe('rest');
        expect(last('finished').active).toBe(0);
    });
});

// The other tests run on the setInterval fallback (jsdom has no Worker); these give it the real tick script.
describe('the tick worker', () => {
    let workers;
    beforeEach(() => { workers = installFakeWorker(); });

    it('drives the scheduler', async () => {
        await configure();
        m.start();
        advance(2.1);
        expect(workers).toHaveLength(1);
        expect(workers[0].messages).toEqual([25]);
        expectClose(times(), [0.08, 0.58, 1.08, 1.58, 2.08]);
    });

    it('stops ticking on pause and stop, and the next run uses the same worker', async () => {
        await configure();
        m.start();
        advance(1);
        m.pause();
        advance(0.1);
        expect(workers[0].timers.size).toBe(0);
        m.resume();
        advance(1);
        m.stop();
        advance(0.1);
        expect(workers[0].timers.size).toBe(0);
        expect(workers[0].messages).toEqual([25, 0, 25, 0]);
        m.start();
        advance(0.1);
        expect(workers).toHaveLength(1);
        expect(workers[0].timers.size).toBe(1);
    });

    it("keeps the rest cues on time when the page's timers are slowed, as in a hidden tab", async () => {
        throttlePageTimers(60_000);
        await configure({ interval: { enabled: true, workSec: 5, restSec: 4, rounds: 2, cues: true } });
        m.start();
        advance(15);
        const cues = audio.sounds.filter(s => s.kind.startsWith('cue'));
        expectClose(times(cues), [2.08, 3.08, 4.08, 5.08, 6.08, 7.08, 8.08, 9.08, 11.43, 12.43, 13.43, 14.43]);
        expect(audio.sounds.find(s => s.time > 9.08 && !s.kind.startsWith('cue')).time).toBeCloseTo(9.43);
    });

    it('a rest-only countdown pips on time in a hidden tab', async () => {
        throttlePageTimers(1000);
        await configure({ restFirstSec: 3, restOnly: true, interval: { cues: true } });
        m.start();
        advance(4);
        expectClose(times(), [0.08, 1.08, 2.08, 3.08]);
    });

    // Chrome's stand-in output for a silent page kept time at about 3/4 speed in a hidden window: a 5:00 Timer took 6:40
    it('keeps real time when the audio clock runs slow, as a silent page\'s can in a hidden window', async () => {
        throttlePageTimers(1000);
        const log = slipLog();
        await configure({ silent: true, interval: { enabled: true, workSec: 300, rounds: 1, cues: true } });
        m.start();
        advance(240, 0.75);
        const shown = clock.display();
        expect(shown.phaseEnd - shown.now).toBeCloseTo(60, 0); // within the second it's compared over
        advance(59.5, 0.75);
        expect(m.isRunning()).toBe(true);
        advance(1.5, 0.75);
        expect(m.isRunning()).toBe(false); // over at 5:00.08, real time
        advance(1, 0.75); // reported once the page's slowed timer fires
        const finished = last('finished');
        expect(finished.reason).toBe('interval');
        expect(finished.active).toBeCloseTo(300, 0);
        // the pips and the end tone are a second apart in real time, which on the slow audio clock is 3/4 of a second
        const cues = audio.sounds.filter(s => s.kind.startsWith('cue'));
        expect(kinds(cues)).toEqual(['cue-lo', 'cue-lo', 'cue-lo', 'cue-end']);
        gaps(cues).forEach(g => expect(g).toBeCloseTo(0.75, 1));
        // said once as it started, not every second
        expect(log.warned()).toEqual(['[audio] the audio clock ran at 75% of real time: keeping real time']);
    });

    it('carries on from real time after the audio clock stops, at the tempo, skipping the clicks it missed', async () => {
        const log = slipLog();
        await configure();
        m.start();
        advance(1);
        const stalled = audio.time, before = audio.sounds.length;
        advance(3, 0); // the output stops (another app takes the device): no clicks are heard
        advance(1.2);
        expect(m.isRunning()).toBe(true);
        expect(last('state').active).toBeCloseTo(5.12, 0);
        // nothing was scheduled in the past, where it would all play at once as the output came back, and what came
        // after is still half a second apart
        const after = audio.sounds.slice(before);
        expect(after.length).toBeGreaterThan(1);
        after.forEach(s => expect(s.time).toBeGreaterThanOrEqual(stalled));
        gaps(after).forEach(g => expect(g).toBeCloseTo(0.5, 6));
        expect(log.warned()).toEqual(['[audio] the audio clock ran at 0% of real time: keeping real time']);
        expect(log.told()).toEqual(['[audio] the audio clock is keeping time again: it fell 3.0 s behind over 3 s, and 5 sounds were dropped']);
    });

    it('starts a run on time after the audio clock has stalled', async () => {
        slipLog();
        await configure();
        m.start();
        advance(1);
        m.stop();
        advance(3, 0);
        const from = audio.sounds.length;
        m.start();
        advance(1.1);
        expectClose(times(audio.sounds.slice(from)), [audio.time - 1.1 + 0.08, audio.time - 1.1 + 0.58, audio.time - 1.1 + 1.08], 3);
        m.stop();
        expect(last('stopped').active).toBeCloseTo(1.02, 2);
    });

    it('without one, a hidden tab drops the pip it sees too late, rather than playing it on top of the next', async () => {
        vi.unstubAllGlobals(); // no Worker: the setInterval fallback, as before the worker
        throttlePageTimers(1000);
        await configure({ restFirstSec: 3, restOnly: true, interval: { cues: true } });
        m.start();
        advance(4);
        expect(kinds()).toEqual(['cue-lo', 'cue-lo', 'cue-hi']);
        expectClose(times(), [1.08, 2.08, 3.08]);
    });

    it('drops the pips while the audio clock is stopped, but still plays the end tone', async () => {
        slipLog();
        await configure({ silent: true, interval: { enabled: true, workSec: 5, rounds: 1, cues: true } });
        m.start();
        advance(1.5);
        advance(4, 0); // the output stops through the countdown
        advance(1);
        expect(kinds()).toEqual(['cue-end']);
        expect(last('finished').reason).toBe('interval');
    });
});

describe('pause', () => {
    it('freezes the run and its practice time, and carries on from the same beat', async () => {
        await configure();
        m.start();
        advance(1);
        m.pause();
        expect(last('state').paused).toBe(true);
        const before = audio.sounds.length;
        advance(5);
        expect(audio.sounds.length).toBe(before);
        m.resume();
        advance(1);
        // 0.08, 0.58, 1.08 (beats 1-3) before; beat 4 plays straight away on resume
        expect(audio.sounds.slice(before)).toEqual([{ time: 6.05, kind: 'beat' }, { time: 6.55, kind: 'accent' }, { time: 7.05, kind: 'beat' }]);
        m.stop();
        expect(last('stopped').active).toBeCloseTo((1 - 0.08) + (7 - 6.05));
    });

    it('holds an interval countdown while paused', async () => {
        await configure({ interval: { enabled: true, workSec: 10, restSec: 0, rounds: 1 } });
        m.start();
        advance(4);
        m.pause();
        const remaining = last('state').remaining;
        expect(remaining).toBeCloseTo(10 - (4 - 0.08));
        advance(30);
        m.resume();
        // the same, give or take the short lead before the first click after a resume
        expect(last('state').remaining - remaining).toBeGreaterThanOrEqual(0);
        expect(last('state').remaining - remaining).toBeLessThanOrEqual(0.05 + 1e-9);
        advance(remaining + 0.2);
        expect(last('finished').reason).toBe('interval');
        expect(last('finished').active).toBeCloseTo(10);
    });
});

describe('sections', () => {
    const two = [{ bpm: 120, beatsPerBar: 2, beatUnit: 4, subdivision: 1, bars: 1 }, { bpm: 60, beatsPerBar: 2, beatUnit: 4, subdivision: 1, bars: 1 }];

    it('plays through the sections in order and finishes at the end', async () => {
        await configure({ steps: two, playThrough: true });
        m.start();
        advance(4);
        expectClose(times(), [0.08, 0.58, 1.08, 2.08]);
        expect(kinds()).toEqual(['accent', 'beat', 'accent', 'beat']);
        expect(last('finished').reason).toBe('end');
    });

    it('holds at the end when the run lasts its intervals (a plan step), keeping its countdown, and carries on from the top', async () => {
        await configure({ steps: two, playThrough: true, holdAtEnd: true, interval: { enabled: true, workSec: 60, restSec: 0, rounds: 1 } });
        m.start();
        advance(4);
        expectClose(times(), [0.08, 0.58, 1.08, 2.08]);
        expect(last('finished')).toBeUndefined();
        const state = last('state');
        expect(state.paused).toBe(true);
        expect(state.step).toBe(0);
        expect(state.heardStep).toBe(0);
        expect(state.bar).toBe(0);
        expect(state.remaining).toBeCloseTo(60 - (3.08 - 0.08), 1);
        advance(10);
        expect(audio.sounds).toHaveLength(4);
        m.resume();
        advance(0.7);
        // the first section again, at its tempo
        expectClose(times(audio.sounds.slice(4)), [14.05, 14.55]);
        expect(kinds(audio.sounds.slice(4))).toEqual(['accent', 'beat']);
        m.stop();
        // 0.08 to 3.08 before the pause, 14.05 (the first click after resuming) to 14.7 after
        expect(last('stopped').active).toBeCloseTo(3 + 0.65);
    });

    it('loops back to the first section', async () => {
        await configure({ steps: two, playThrough: true, loop: true });
        m.start();
        advance(3.7);
        expectClose(times(), [0.08, 0.58, 1.08, 2.08, 3.08, 3.58]);
        expect(m.isRunning()).toBe(true);
    });

    it('jumps to another section from the next click', async () => {
        await configure({ steps: two });
        m.start();
        advance(0.7);
        m.setStep(1);
        advance(2);
        // the next click was due at 1.08: it's the new section's first, at its tempo from there
        const after = audio.sounds.filter(s => s.time > 0.7);
        expectClose(times(after), [1.08, 2.08]);
        expect(after[0].kind).toBe('accent');
        expect(last('state').step).toBe(1);
    });
});

describe('a tempo change while playing', () => {
    it('moves the next click to where it falls at the new tempo', async () => {
        audio.time = 0.02;
        await configure();
        m.start();          // clicks at 0.1, 0.6…
        advance(0.33);      // halfway to the second
        m.configure(JSON.stringify(config({ factor: 2 })));
        advance(1);
        // half a beat left at 240 bpm is 0.125 s
        expectClose(times().slice(0, 4), [0.1, 0.475, 0.725, 0.975]);
    });
});

describe('speed trainer', () => {
    const twoFour = [{ bpm: 120, beatsPerBar: 2, beatUnit: 4, subdivision: 1, bars: 0 }];

    it('steps through its levels every N bars, on the bar line', async () => {
        await configure({ steps: twoFour, training: { enabled: true, mode: 'bars', everyBars: 1, startFactor: 1, endFactor: 1.5, levels: [1, 1.25, 1.5] } });
        m.start();
        advance(3);
        // 120, then 150, then 180 bpm
        expectClose(gaps().slice(0, 7), [0.5, 0.5, 0.4, 0.4, 1 / 3, 1 / 3, 1 / 3]);
    });

    it('can stop when it reaches the end', async () => {
        await configure({ steps: twoFour, training: { enabled: true, mode: 'bars', everyBars: 1, startFactor: 1, endFactor: 1.5, levels: [1, 1.25, 1.5], stopAtEnd: true } });
        m.start();
        advance(5);
        expect(audio.sounds.filter(s => !s.kind.startsWith('cue'))).toHaveLength(6); // a bar at each level
        expect(last('finished').reason).toBe('training');
    });

    it('turned on mid-run, counts its time from then', async () => {
        await configure();
        m.start();
        advance(10);
        const on = audio.time;
        m.configure(JSON.stringify(config({ training: { enabled: true, mode: 'time', durationSec: 8, startFactor: 1, endFactor: 2, levels: [1, 2] } })));
        advance(3); // the start level's half of its 8 s isn't up: the bar at 12.08 is still at the start tempo
        gaps(audio.sounds.filter(s => s.time >= on)).forEach(g => expect(g).toBeCloseTo(0.5));
        advance(4.5); // by the bar at 16.08 it has moved on
        expect(gaps().at(-1)).toBeCloseTo(0.25);
    });

    it('over time, changes tempo on a bar line once the time has passed', async () => {
        await configure({ training: { enabled: true, mode: 'time', durationSec: 4, startFactor: 1, endFactor: 2, levels: [1, 2] } });
        m.start();
        advance(10);
        const g = gaps();
        const change = g.findIndex(x => x < 0.4);
        expect(change).toBeGreaterThan(0);
        expect(g.slice(0, change).every(x => Math.abs(x - 0.5) < 1e-6)).toBe(true);
        expect(g.slice(change).every(x => Math.abs(x - 0.25) < 1e-6)).toBe(true);
        // the click that starts the faster spacing is a bar's first, once the start level's half of the time is up
        expect(audio.sounds[change].kind).toBe('accent');
        expect(audio.sounds[change].time).toBeGreaterThanOrEqual(2.1);
        expect(audio.sounds[change].time).toBeLessThan(4.1);
        expect(last('state').trainingProgress).toBe(1);
    });

    it('over time, plays the end level for its share of the time, not just as the time runs out', async () => {
        // a plan step's trainer runs over the step's work time, which is when intervals end the run (#43)
        const levels = [1, 1.1, 1.2, 1.3, 1.4, 1.5];
        await configure({
            training: { enabled: true, mode: 'time', durationSec: 60, startFactor: 1, endFactor: 1.5, levels },
            interval: { enabled: true, workSec: 60, restSec: 0, rounds: 1, cues: false },
        });
        m.start();
        advance(70);
        expect(last('finished').reason).toBe('interval');
        // 6 levels, 10 s each: the end level (180 bpm) starts at the first bar line after 50 s and plays to the end
        const fastest = audio.sounds.findIndex((s, i) => i > 0 && Math.abs(s.time - audio.sounds[i - 1].time - 0.5 / 1.5) < 1e-6);
        expect(fastest).toBeGreaterThan(0);
        expect(audio.sounds[fastest].time).toBeGreaterThanOrEqual(50);
        expect(audio.sounds[fastest].time).toBeLessThan(53);
    });

    it('reports how far it is to the next level', async () => {
        await configure({ steps: twoFour, training: { enabled: true, mode: 'bars', everyBars: 4, startFactor: 1, endFactor: 1.5, levels: [1, 1.25, 1.5] } });
        m.start();
        advance(0.3);
        m.pause(); // reports the state
        expect(last('state').trainingNext).toMatchObject({ bars: 4, level: 1 });
        expect(last('state').trainingProgress).toBe(0);
    });
});

describe('events to .NET', () => {
    it("reports start and stop, and tells the click's watchers", async () => {
        await configure();
        const stop = vi.fn();
        const unwatch = metro.watchBeats({ stop });
        m.start();
        expect(last('started')).toMatchObject({ name: 'OnClockEvent', running: true, phase: 'work', step: 0 });
        m.stop();
        expect(last('stopped')).toMatchObject({ running: false, phase: 'stopped' });
        expect(stop).toHaveBeenCalledTimes(1);
        unwatch();
    });

    it("doesn't tell the watchers the click stopped when the run had none (the Timer's)", async () => {
        await configure({ silent: true, interval: { enabled: true, workSec: 60 } });
        const stop = vi.fn();
        const unwatch = metro.watchBeats({ stop });
        m.start();
        advance(1);
        m.stop();
        expect(stop).not.toHaveBeenCalled();
        unwatch();
    });

    it('a run that has just finished reports it before the next starts, which carries on', async () => {
        await configure({ interval: { enabled: true, workSec: 1, rounds: 1 } });
        m.start();
        advance(0.98); // work ends at 1.08: decided, but not yet wound down
        expect(m.isRunning()).toBe(false);
        expect(events.filter(e => e.event === 'finished')).toHaveLength(0);
        m.start();
        const order = events.map(e => e.event).filter(e => e === 'finished' || e === 'started');
        expect(order.slice(-2)).toEqual(['finished', 'started']);
        advance(0.5); // past when the old run's wind-down was due, before this one's 1 s is up
        expect(m.isRunning()).toBe(true); // that didn't stop this one
        expect(events.filter(e => e.event === 'finished')).toHaveLength(1);
    });

    it('a stop just as a run finishes reports the finish once, not a stop as well', async () => {
        await configure({ interval: { enabled: true, workSec: 1, rounds: 1 } });
        m.start();
        advance(0.98);
        m.stop();
        advance(0.5);
        expect(events.filter(e => e.event === 'finished')).toHaveLength(1);
        expect(events.filter(e => e.event === 'stopped')).toHaveLength(0);
    });

    it('does nothing before it has a config', () => {
        m.start();
        expect(events).toEqual([]);
        expect(audio.contexts).toBe(0);
    });
});

describe('watching the click', () => {
    it("hands each watcher every beat and click as it's heard, and stops when it unwatches", async () => {
        await configure();
        const a = { beat: vi.fn(), click: vi.fn() }, b = { beat: vi.fn() };
        const unwatchA = metro.watchBeats(a);
        metro.watchBeats(b);
        m.start();
        advance(1.1); // 120 bpm: beats at 0, 0.5 and 1
        expect(a.beat.mock.calls.map(c => c[0].beat)).toEqual([0, 1, 2]);
        expect(b.beat).toHaveBeenCalledTimes(3);
        expect(a.click.mock.calls[0][0]).toMatchObject({ beat: 0, sub: 0, beats: 4 });
        unwatchA();
        advance(0.5);
        expect(a.beat).toHaveBeenCalledTimes(3);
        expect(b.beat).toHaveBeenCalledTimes(4);
    });

    it('draws a new watcher as things stand straight away', async () => {
        await configure();
        const before = vi.fn();
        metro.watchBeats({ frame: before });
        expect(before).toHaveBeenCalledWith({ phase: 'stopped' });
        m.start();
        advance(0.2);
        const during = vi.fn();
        metro.watchBeats({ frame: during });
        expect(during.mock.calls[0][0]).toMatchObject({ phase: 'work' });
    });

    it('carries on telling the others, and drawing, when one watcher throws', async () => {
        await configure();
        const errors = vi.spyOn(console, 'error').mockImplementation(() => { });
        metro.watchBeats({ beat() { throw new Error('broken view'); } });
        const ok = { beat: vi.fn() };
        metro.watchBeats(ok);
        m.start();
        advance(1.1);
        expect(ok.beat).toHaveBeenCalledTimes(3);
        expect(errors).toHaveBeenCalled();
        errors.mockRestore();
    });

    it('hands a watcher that starts mid-run the click sounding now, paused or not', async () => {
        await configure();
        m.start();
        advance(0.6); // beat 2 is sounding
        m.pause();
        const w = { click: vi.fn(), frame: vi.fn() };
        metro.watchBeats(w);
        expect(w.click).toHaveBeenCalledTimes(1);
        expect(w.click.mock.calls[0][0]).toMatchObject({ beat: 1, sub: 0 });
        expect(w.click.mock.invocationCallOrder[0]).toBeLessThan(w.frame.mock.invocationCallOrder[0]);
        m.stop();
        const later = { click: vi.fn() };
        metro.watchBeats(later);
        expect(later.click).not.toHaveBeenCalled();
    });

    it('tells its watchers when it restarts a section', async () => {
        await configure();
        const restart = vi.fn();
        metro.watchBeats({ restart });
        m.start();
        advance(0.6);
        m.restartSection();
        expect(restart).toHaveBeenCalled();
    });
});

describe('the beat display and the flash', () => {
    const host = (data = '') => { const el = document.createElement('div'); el.innerHTML = `<div data-style="strip" data-fill="click" data-beats="3" data-subs="1" ${data}></div>`; return el.firstChild; };
    const filled = el => [...el.querySelectorAll('.bd-fill')].filter(p => (p.getAttribute('d') ?? '') !== '').length;

    it('draws any number of displays at once, each on its own element, until it is disposed', async () => {
        const bd = await import('../../src/Templing/wwwroot/js/beatdisplay.js');
        await configure();
        const a = host(), b = host();
        const va = bd.mount(a), vb = bd.mount(b);
        expect(a.querySelectorAll('.bd-track')).toHaveLength(3); // the meter it was handed, while stopped
        m.start();
        advance(0.6); // two beats heard
        vi.advanceTimersByTime(20); // a frame
        expect(a.querySelectorAll('.bd-track')).toHaveLength(4); // the clicks' meter (4/4)
        expect(filled(a)).toBeGreaterThan(0);
        expect(filled(b)).toBe(filled(a));
        va.dispose();
        expect(a.childElementCount).toBe(0);
        advance(0.5);
        expect(a.childElementCount).toBe(0); // stopped following
        expect(filled(b)).toBeGreaterThan(0);
        vb.dispose();
    });

    it('numbers the beats with the pulse on each new bar off', async () => {
        const bd = await import('../../src/Templing/wwwroot/js/beatdisplay.js');
        await configure();
        const el = host('data-pulse="0"');
        const v = bd.mount(el);
        m.start();
        advance(0.6);
        vi.advanceTimersByTime(20);
        expect([...el.querySelectorAll('.bd-labels > *')].map(e => e.className)).toEqual(['past', 'on', '', '']);
        v.dispose();
    });

    it('flashes on each beat while Flash is on, and stronger on beat 1 with Mark the first beat', async () => {
        const bd = await import('../../src/Templing/wwwroot/js/beatdisplay.js');
        await configure();
        const el = document.createElement('div');
        el.dataset.flash = '1'; el.dataset.mark = '1';
        const v = bd.mountFlash(el);
        m.start();
        advance(0.1);
        expect(el.classList.contains('flash-accent')).toBe(true);
        advance(0.5);
        expect(el.classList.contains('flash')).toBe(true);
        el.dataset.flash = '0';
        el.classList.remove('flash');
        advance(0.5);
        expect(el.className).toBe('');
        v.dispose();
    });
});
