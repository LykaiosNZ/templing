using System.Text.Json;
using System.Text.Json.Nodes;

namespace Templing.Tests;

/// <summary>
/// The C# half of the contract with the practice engine (tests/contracts/engine.json; the JS half is
/// tests/js/engine-contract.test.js): the words in the clock's reports, the fields .NET reads from them, and the
/// configs it sends. A change here that the fixture doesn't have fails; change the fixture, and the JS tests hold
/// clock.js and metronome.js to it.
/// </summary>
public class EngineContractTests
{
    static readonly JsonObject Contract = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "engine.json")))!.AsObject();

    static string[] List(string name) => Contract[name]!.AsArray().Select(n => n!.GetValue<string>()).Order().ToArray();

    static string[] Words<T>() where T : struct, Enum => Enum.GetValues<T>().Select(EngineContract.Word).Order().ToArray();

    // the report classes' properties are named as the JSON fields are (lowercase, read without a naming policy)
    static string[] Fields(Type t) => t.GetProperties().Select(p => p.Name).Order().ToArray();

    [Fact]
    public void The_clock_words_are_the_engines()
    {
        Assert.Equal(List("phases"), Words<ClockPhase>());
        Assert.Equal(List("events"), Words<ClockEvent>());
        Assert.Equal(List("finishReasons"), Words<FinishReason>());
        Assert.Equal(List("trainingModes"), Words<TrainingMode>());
    }

    [Fact]
    public void Dotnet_reads_the_fields_the_engine_reports()
    {
        Assert.Equal(List("clockState"), Fields(typeof(ClockState)));
        Assert.Equal(List("clickState"), Fields(typeof(ClickState)));
        Assert.Equal(List("trainingNext"), Fields(typeof(TrainingNext)));
    }

    [Fact]
    public void A_report_reads_into_the_state()
    {
        var s = JsonSerializer.Deserialize<ClockState>("""{"running":false,"phase":"countin","event":"finished","reason":"interval","finished":"interval","active":12.5,"track":{"step":2}}""")!;
        Assert.Equal(ClockPhase.CountIn, s.phase);
        Assert.Equal(ClockEvent.Finished, s.@event);
        Assert.Equal(FinishReason.Interval, s.finished);
        Assert.Equal(FinishReason.Interval, s.reason);
        Assert.Equal(12.5, s.active);
        Assert.Equal(2, s.track!.Value.Deserialize<ClickState>()!.step);
    }

    [Fact]
    public void A_report_with_a_word_dotnet_doesnt_know_fails_as_its_read()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ClockState>("""{"phase":"warmup"}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ClockState>("""{"phase":"stopped","reason":"bored"}"""));
    }

    [Fact]
    public void A_rest_run_plays_its_rest_and_no_intervals_even_pinned()
    {
        Assert.True(ClockRun.Rest(90, cues: true).IsRest);
        Assert.False(ClockRun.Work(new Intervals(true, 60, 0, 1), cues: false).IsRest);
        Assert.True(ClockRun.Rest(0, cues: true) is RestRun { Seconds: 1, Cues: true }); // at least a second
    }

    [Fact]
    public void The_clock_config_is_the_one_the_engine_plays()
    {
        var config = new ClockConfig(0, false, false, new IntervalConfig(false, 60, 0, 1, false));
        AssertSame(Contract["clockConfig"]!, config);
    }

    [Fact]
    public void The_metronome_config_is_the_one_the_engine_plays()
    {
        var config = new MetronomeConfig(
            Steps: [new StepConfig(120, 4, 4, 1, 0, null)], PlayThrough: false, Loop: false, Step: 0, Factor: 1,
            CountIn: new CountInConfig(false, 1), Sound: "test", AccentFirst: true,
            Training: new TrainingConfig(false, 1, 1, TrainingMode.Time, 60, 4, [1, 1], false));
        AssertSame(Contract["metronomeConfig"]!, config);
    }

    [Fact]
    public void Trainer_modes_map_to_the_engines()
    {
        Assert.Equal(TrainingMode.Bars, RampMode.EveryNBars.ToEngine());
        Assert.Equal(TrainingMode.Time, RampMode.OverTime.ToEngine());
        Assert.Equal("countin", EngineContract.Word(ClockPhase.CountIn)); // as the Metronome page's CSS class has it
    }

    static void AssertSame<T>(JsonNode expected, T config)
    {
        var actual = JsonNode.Parse(EngineContract.Serialize(config))!;
        Assert.True(JsonNode.DeepEquals(expected, actual), $"Expected {expected.ToJsonString()}\nbut sent {actual.ToJsonString()}");
    }
}
