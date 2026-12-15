# How Templing fits together

A map for anyone changing the code: the layers, who owns which data, the events that tie the services together, and the
contracts between C# and JavaScript. It describes the design as it stands; the reasons for past changes are in the
commit history. Rules about UI are in [DESIGN.md](../DESIGN.md), and text is covered in [localisation.md](localisation.md).

Templing is a Blazor WebAssembly app with no server of its own. Everything runs in the browser, and all data stays
there, in IndexedDB. The only network service is the relay (`relay/`), which helps two paired devices find each other.

## Layers

```mermaid
flowchart TB
  subgraph UI["Razor UI (Pages, Components, MainLayout)"]
    Pages
    PlanBar
    Prompts["PracticePrompts (answers IPracticePrompts)"]
  end
  subgraph Services["C# services (singletons)"]
    PlanRunner --> SessionSettler
    PlanRunner --> MetronomeService
    PlanRunner --> TimerService
    SessionSettler --> PracticeSession
    MetronomeService --> PracticeSession
    MetronomeService --> PracticeClock
    TimerService --> PracticeClock
    PracticeSession --> PracticeClock
    SettingsService --> DataStore
    PracticeSession --> DataStore
    PlanRunner --> SessionStore
    DataStore --> IndexedDb
    SessionStore --> IndexedDb
    MetronomeService --> TrainerChoice
    Analytics
    Devices
  end
  subgraph JS["JS modules (wwwroot/js)"]
    clock.js
    metronome.js
    audio.js
    views["beatdisplay.js, countdown.js, score.js"]
    db.js
    link.js
  end
  Pages --> Services
  SessionSettler -. asks .-> Prompts
  PracticeClock --> clock.js
  MetronomeService --> metronome.js
  metronome.js --> clock.js
  clock.js --> audio.js
  views -. watch .-> clock.js
  views -. watch .-> metronome.js
  IndexedDb --> db.js
  Devices --> link.js
```

- **The UI** shows things and asks questions. It reads services and calls their methods. It never holds rules that a
  service should hold: a component that decides when a plan step ends, or how a session is logged, is in the wrong place.
- **The services** are singletons, one for each job (below). They never open a dialog. When they need an answer from the
  user, they ask through an interface the UI implements (`IPracticePrompts`), so tests can stand in for it (`FakePrompts`).
- **The JS modules** do what .NET can't do well in the browser: timing (`clock.js`, `metronome.js`, `audio.js`: the run
  and its practice time in real time, its music and sounds on the audio clock, which is never adjusted), drawing on every frame (`beatdisplay.js`, `countdown.js`, `shapes.js`), IndexedDB
  (`db.js`), WebRTC (`link.js`), score rendering (`score.js`, via alphaTab) and charts (`charts.js`, via ECharts).

## Who owns what

| Data | Owner | Everyone else |
| --- | --- | --- |
| Pieces, logs, custom metronomes, plans, groups | `DataStore` (in memory, written through to IndexedDB); its lookups and per-piece stats are `StoreLookups`, started afresh after each change | read `IReadOnlyList`s, and change them only with its save, update and delete methods. A row is never changed in place: an edit changes a copy (`Update…Async`, or a dialog's `DataStore.Copy`), written first and only then swapped in |
| Settings | `SettingsService` (stored by `DataStore`) | read views (`IAppSettings`, `IMetronomeSettings`…); change them with `ChangeAsync` / `ChangeSoon`, or through the Metronome's and the Timer's own `Change…Async` |
| The date and time ("today") | `AppTime` (over `TimeProvider`; `Store.Time` for services) | `Format`, `Stats`, `Dashboard.Build` and `PracticeLog.For` take today; screens listen to `DayChanged` |
| The Dashboard's rows | `Dashboard.Build` | `Home.razor` draws them |
| What's loaded, and its practice time | `PracticeSession` (`Current` is an `IPracticeSource`; saved through `SessionStore` as the time grows, and taken back at start, so a refresh or a dropped tab keeps unlogged time) | load through it; each source keeps its own tempo map (`SaveAsync`) |
| The run: work, rest, pause, practice time | `PracticeClock` + `clock.js` | start it with a `ClockRun` and, optionally, a track to play |
| Tempo, the click track | `MetronomeService` + `metronome.js` | — |
| Which speed trainer is in use (pinned, a piece's, the user's) | `TrainerChoice`, inside `MetronomeService` | change it with `Metro.ChangeTrainingAsync`, pin it with `PinTrainingAsync` |
| The running plan | `PlanRunner` (saved through `SessionStore`, the `session` store, so a refresh resumes it) | — |
| Reading and writing IndexedDB rows | `IndexedDb` (`db.js`; in the demo build, in memory) | `DataStore` and `SessionStore` go through it |
| Logging or discarding the session | `SessionSettler` (Log practice too: `LogPracticeAsync`) | everything that logs goes through it |
| This device and its pairings | `link.js` (the `devices` store) | `Devices` speaks for it in C# |
| Score files | `ScoreImport` (the `files` store) | pieces keep a `ScoreFileId` |

The IndexedDB stores are the `DbStore` enum in C# and `STORES` in `db.js`, and a test holds the two lists to each other.
Adding persisted data has a checklist in [CLAUDE.md](../CLAUDE.md) (Persisted data), which covers backup, restore and
"Delete all data". Backups are `Backup.cs`: a format number, migrations on the raw JSON, and a sample file for each
format that must still restore.

## Practice: the clock, its tracks, and plans

The practice core is built so that each part knows as little as possible about the others.

- **`PracticeClock`** runs work and rest phases, rounds, cues and pauses, and counts practice time (only work-phase time
  while running). It never calls anyone: it raises events, and displays watch `clock.js` themselves.
- **A track** plugs into the clock. The metronome hands over its click track (`metronome.js` `clickTrack()`), and the
  Timer hands over none. The track reads the run (`phase()`, `isPaused()`) and only changes it through `restartWork` and
  `trackMoved`.
- **Views** (the beat display, the flash, the Timer's ring, the score cursor) are components that inherit `JsView`. Each
  mounts its own module on its own element, and watches the clock or the metronome (`watch`, `watchBeats`). No service
  tells a view to draw.
- **Plans steer from outside.** `PlanRunner` pins intervals on the clock (`PinAsync`), the tempo or trainer on the
  metronome (`PinTrainingAsync`) and what Log practice logs on the settler (`PinLogs`), and tags the session's logs as
  they're built (`PracticeSession.Building`). Neither the clock, the metronome nor the settler knows plans exist. A new
  rule from outside is a new pin or event, never a plan check inside them.
- **Shared components take delegates.** `PlayButton`, `PracticeKeys`, `IntervalsEditor` and `PracticeGuard` are handed a
  `Start`, a `Changed` or their text. They never ask which page they're on.

## Events

Services tell each other about changes with C# events. A service subscribes, in its constructor, to the services it
depends on. Dependency injection builds a service's dependencies before the service itself, so **a dependency's own
handlers always run before its dependents' handlers**. For example, `PracticeSession` banks a run's time before
`PlanRunner` counts it.

Services that only listen (`Analytics`) are started in `Program.cs`, so they hear every event whatever the UI happens to inject.

| Event | Raised by | Heard by |
| --- | --- | --- |
| `PracticeClock.Updated` (a report from `clock.js`) | `OnClockEvent` | `MetronomeService` (the click track's state) |
| `PracticeClock.Banked` (a run's practice time) | a stop or finish | `PracticeSession`, `PlanRunner` (free steps) |
| `PracticeClock.Finished` (with a `FinishReason`) | the run's end | `PlanRunner` |
| `PracticeClock.Changed` | every report | `MetronomeService`, `PlanRunner`, the practice components |
| `PracticeSession.Loaded`, `PieceEdited` (awaited) | loading a source; an edit to the loaded piece | `MetronomeService` |
| `PracticeSession.Building` (a log being built) | `BuildLog` | `MetronomeService` (tempo), `PlanRunner` (plan tag) |
| `PracticeSession.Saving`, `Restored` (the saved session) | saving it to the session store; taking it back at start | `MetronomeService` (the tempo range heard) |
| `PracticeSession.Cleared`, `Changed` | logging, discarding, loading | `MetronomeService`; the practice components |
| `DataStore.Changed` | any data write (not settings) | `PracticeSession` (loads the saved copy of what's loaded), pages that show data (read their rows again) |
| `DataStore.LogAdded` (awaited) | a new log (not an edit, import or restore) | `PlanRunner` (counts it, tags free-step logs), `Analytics` |
| `DataStore.PieceAdded` | a new piece | `Analytics` |
| `SettingsService.Changed` | any settings change | `Analytics`, pages and charts that show settings |
| `PlanRunner.Changed`, `RunStarted`, `RunFinished` | the run | the plan bar, pages; `Analytics` |
| `PlanRunner.EditRequested` (awaited) | "Edit plan" from anywhere | `PlanBar` (opens the editor) |
| `Devices.*` | `link.js` | `DevicesSection`, `PairDialog`; `Analytics` (paired, sent) |

**Async handlers** (`Services/FireAndForget.cs`). An event whose handlers the raiser should wait for is a
`Func<…, Task>` event, raised with `RaiseAsync`, which awaits every handler in turn. Invoking one directly would only
await the last handler's task. A handler that must not hold up its raiser (the clock's report can't wait for a question a
plan step's end asks) starts its work with the injected `FireAndForget.Run`. Never write `async void`, or
`_ = SomethingAsync()`, in their place: both lose the exception. `FireAndForget` hands a failure to the handler it was
built with: in the app, a Critical log entry, which shows the error bar and reaches `ErrorReporter`; in tests, a throw
(`TestFire.Throw`), which reaches the test because `Run` reports work that has already finished before it returns.
Components start such work (a dialog once a menu has closed, a reaction to navigation) with
`FireAndForget.InComponent(InvokeAsync, DispatchExceptionAsync, …)`, which hands a failure to Blazor as one from a
lifecycle method would be.

## Contracts between C# and JavaScript

What crosses between .NET and JS is typed on the C# side and checked by tests on both sides, so a rename on one side
fails a test instead of breaking quietly.

| Contract | C# | JS | Held by |
| --- | --- | --- | --- |
| The engine's words and configs | `EngineContract.cs` (`ClockPhase`, `ClockEvent`, `FinishReason`, `TrainingMode`, `ClockConfig`, `MetronomeConfig`) | `contract.js` | `tests/contracts/engine.json`: `EngineContractTests`, `engine-contract.test.js`, `metronome.test.js` |
| Addresses | `Routes.cs` (templates, link builders, `ParsePractice`) | the analytics fold in `index.html` | `tests/contracts/routes.json`: `RoutesTests`, `analytics.test.js` |
| IndexedDB stores | `DbStore` | `STORES` in `db.js` | `DataStoreTests` |
| Relay messages | — | `relay/src/schema.js` (fixed shapes, re-serialised) | the relay's tests |
| Keyboard shortcuts | `Hotkeys.cs` (the only catalog; a combo claimed twice throws) | `keys.js` | start-up |
| UI text | `Strings.resx` | — | `LanguageTests` (a key nothing reads fails) |

Closed sets are types, not strings: enums for plain choices, and C# unions when the cases carry different data
(`ClockRun`). The compiler then rejects anything outside the set and warns about a `switch` that misses a case.

## Tests

- **C#** (`tests/Templing.Tests`, xUnit): `FakeJs` stands in for the browser, with an in-memory IndexedDB, so
  `DataStore`, `Backup` and the practice services run as they are. `Practice.cs` wires them as `Program.cs` does.
- **JS** (`tests/js`, Vitest + jsdom): `clock.js` and `metronome.js` run on a fake audio clock (`fakeaudio.js`) that follows the fake timers, at a rate a test sets (slow, or stopped).
- **Accessibility** (`tools/a11y`): axe-core over the demo build's pages and dialogs.

How to run each is in [CLAUDE.md](../CLAUDE.md) (Run / build).
