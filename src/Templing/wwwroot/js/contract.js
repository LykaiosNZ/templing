// What the practice engine (clock.js and its tracks) and .NET say to each other: the words in the clock's reports. The
// C# side has the same words in Services/EngineContract.cs (ClockPhase, ClockEvent, FinishReason, TrainingMode), and
// tests/contracts/engine.json holds the contract both test suites check: change a word here and it has to change there.

// The run's phase (a report's `phase`, and what displays are handed).
export const PHASE = Object.freeze({
    work: 'work',
    rest: 'rest',
    countin: 'countin', // a track's lead-in (the metronome's count-in): not practice time
    stopped: 'stopped',
});

// Why the clock reported (a report's `event`).
export const EVENT = Object.freeze({
    started: 'started',
    state: 'state',
    stopped: 'stopped', // stopped by hand: the only event that means that
    finished: 'finished', // ended on its own, with a FINISH reason
});

// Why a run finished on its own (a report's `reason`).
export const FINISH = Object.freeze({
    interval: 'interval', // its intervals ran out
    training: 'training', // the speed trainer reached its goal with Stop at end on (metronome.js)
    end: 'end', // the track played through to its end
    rest: 'rest', // a rest-only run's rest was up
});

// How the speed trainer steps (the metronome config's training.mode).
export const TRAINING_MODE = Object.freeze({
    time: 'time',
    bars: 'bars',
});
