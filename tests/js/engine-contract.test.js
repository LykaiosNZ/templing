// The JS half of the contract with .NET (tests/contracts/engine.json; the C# half is EngineContractTests): the words
// in the clock's reports (js/contract.js), and the fields a report has, which must be exactly those .NET reads
// (ClockState, ClickState, TrainingNext). metronome.test.js plays the contract's sample configs.
import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { installFakeAudio } from './fakeaudio.js';
import contract from '../contracts/engine.json';
import { PHASE, EVENT, FINISH, TRAINING_MODE } from '../../src/Templing/wwwroot/js/contract.js';

const sorted = o => [...(Array.isArray(o) ? o : Object.values(o))].sort();

describe('the words', () => {
    it('are the ones .NET knows', () => {
        expect(sorted(PHASE)).toEqual(sorted(contract.phases));
        expect(sorted(EVENT)).toEqual(sorted(contract.events));
        expect(sorted(FINISH)).toEqual(sorted(contract.finishReasons));
        expect(sorted(TRAINING_MODE)).toEqual(sorted(contract.trainingModes));
    });
});

describe('a report', () => {
    let audio, clock, metro, reports;

    beforeEach(async () => {
        vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'requestAnimationFrame', 'cancelAnimationFrame', 'performance', 'Date'] });
        vi.resetModules();
        audio = installFakeAudio();
        clock = await import('../../src/Templing/wwwroot/js/clock.js');
        metro = await import('../../src/Templing/wwwroot/js/metronome.js');
        reports = [];
        clock.init({ invokeMethodAsync: (name, json) => { reports.push(JSON.parse(json)); return Promise.resolve(); } });
    });

    afterEach(() => {
        clock.stop();
        vi.useRealTimers();
    });

    function advance(sec) {
        for (let ms = 0; ms < Math.round(sec * 1000); ms += 5) {
            audio.time = Math.round((audio.time + 0.005) * 1000) / 1000;
            vi.advanceTimersByTime(5);
        }
    }

    // a run that has everything to report: a count-in, the speed trainer stepping (by bars, or over time), and
    // intervals that finish it
    async function playARun(mode = TRAINING_MODE.bars) {
        clock.configure(JSON.stringify({ ...contract.clockConfig, interval: { ...contract.clockConfig.interval, enabled: true, workSec: 4 } }));
        metro.configure(JSON.stringify({
            ...contract.metronomeConfig,
            countIn: { enabled: true, bars: 1 },
            training: { ...contract.metronomeConfig.training, enabled: true, mode, everyBars: 1, durationSec: 3, startFactor: 1, endFactor: 1.5, levels: [1, 1.25, 1.5] },
        }));
        await metro.loadSound('test');
        clock.start(metro.clickTrack());
        advance(8);
    }

    const keys = objects => [...new Set(objects.flatMap(o => Object.keys(o)))].sort();

    it('has exactly the fields .NET reads', async () => {
        await playARun();
        expect(reports.at(-1)).toMatchObject({ event: EVENT.finished, reason: FINISH.interval });
        expect(keys(reports)).toEqual(sorted(contract.clockState));
    });

    it("carries the click track's state in the fields .NET reads", async () => {
        await playARun();
        const tracks = reports.map(r => r.track).filter(Boolean);
        expect(keys(tracks)).toEqual(sorted(contract.clickState));
    });

    // each trainer mode reports some of the next step's fields (bars by bars, seconds over time): between them, all
    it("says when the trainer's next step comes in the fields .NET reads", async () => {
        const nextSteps = () => reports.map(r => r.track?.trainingNext).filter(Boolean);
        await playARun(TRAINING_MODE.bars);
        const byBars = nextSteps();
        clock.stop();
        reports = [];
        await playARun(TRAINING_MODE.time);
        const overTime = nextSteps();
        expect(byBars.length).toBeGreaterThan(0);
        expect(overTime.length).toBeGreaterThan(0);
        expect(keys([...byBars, ...overTime])).toEqual(sorted(contract.trainingNext));
    });

    it('reports only the phases and events .NET knows', async () => {
        await playARun();
        for (const r of reports) {
            expect(contract.phases).toContain(r.phase);
            expect(contract.events).toContain(r.event);
        }
        expect(new Set(reports.map(r => r.phase))).toEqual(new Set([PHASE.countin, PHASE.work, PHASE.stopped]));
    });
});
