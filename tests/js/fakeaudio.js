// A Web Audio stand-in for audio.js (the clock's cues and the metronome's clicks): a clock the test moves by hand, and a record of every sound started on it.
//
//   const audio = installFakeAudio();   // after vi.useFakeTimers(), before importing clock.js / metronome.js
//   audio.time                          // AudioContext.currentTime, in seconds (setting it moves it there)
//   audio.rate = 0.75                   // how fast it runs against performance.now(): 1, or slower (0: stopped)
//   audio.step = 0.01                   // moves in steps of this, as a real output's does (0: smoothly)
//   audio.sounds                        // [{ time, kind }] in the order they were scheduled
//
// The audio clock follows the (fake) performance.now() as a real one does: moving the fake timers on moves it too.
//
// kind is what audio.js was asked for, read back from what it built: 'accent' (the hi sample), 'beat' (the
// lo sample at 0.8: beats and the count-in), 'sub' (the lo sample at 0.4), or a cue: 'cue-hi', 'cue-lo', 'cue-end' (sine tones).

const param = (value = 0) => ({ value, setValueAtTime() { }, exponentialRampToValueAtTime() { }, linearRampToValueAtTime() { } });
const node = extra => ({ connect(target) { this.out = target; }, disconnect() { }, ...extra });

const CUES = { 1046: 'cue-hi', 784: 'cue-lo', 523: 'cue-end' };

export function installFakeAudio() {
    const audio = { sounds: [], contexts: 0, step: 0 };
    // where it was at the last change of time or rate, and when (performance.now(), ms)
    let from = 0, at = performance.now(), rate = 1;
    const smooth = () => from + (performance.now() - at) / 1000 * rate;
    const round = t => Math.round(t * 1e9) / 1e9;
    Object.defineProperties(audio, {
        time: {
            get: () => round(audio.step > 0 ? Math.floor(smooth() / audio.step + 1e-9) * audio.step : smooth()),
            set: t => { from = t; at = performance.now(); },
        },
        rate: {
            get: () => rate,
            set: r => { from = smooth(); at = performance.now(); rate = r; },
        },
    });

    class FakeAudioContext {
        constructor() { audio.contexts++; this.state = 'running'; this.destination = node(); }
        get currentTime() { return audio.time; }
        resume() { return Promise.resolve(); }
        createGain() { return node({ gain: param(1) }); }
        createDynamicsCompressor() {
            return node({ threshold: param(), knee: param(), ratio: param(), attack: param(), release: param() });
        }
        createOscillator() {
            return node({
                type: 'sine', frequency: param(440),
                start(time) {
                    // sine tones are cues; a square tick stands in for a click sample that hasn't loaded
                    const kind = this.type === 'sine' ? CUES[this.frequency.value] : 'tick';
                    audio.sounds.push({ time, kind });
                },
                stop() { },
            });
        }
        createBufferSource() {
            return node({
                buffer: null,
                start(time) {
                    const level = this.out.gain.value;
                    const kind = this.buffer.sample === 'hi' ? 'accent' : level > 0.5 ? 'beat' : 'sub';
                    audio.sounds.push({ time, kind });
                },
            });
        }
    }

    // click samples: sounds/<id>_hi.wav decodes to { sample: 'hi' }
    class FakeOfflineAudioContext {
        decodeAudioData(buffer) { return Promise.resolve(buffer); }
    }
    globalThis.fetch = url => Promise.resolve({
        ok: true, url,
        arrayBuffer: () => Promise.resolve({ sample: /_hi\.wav$/.test(url) ? 'hi' : 'lo' }),
    });

    window.AudioContext = FakeAudioContext;
    globalThis.OfflineAudioContext = FakeOfflineAudioContext;
    return audio;
}
