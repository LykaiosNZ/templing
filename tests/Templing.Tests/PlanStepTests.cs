using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Templing.Tests;

/// <summary>A plan step's three kinds, as stored (<see cref="PlanStepConverter"/>) and as older builds stored them.</summary>
public class PlanStepTests
{
    static readonly JsonSerializerOptions Strict = new(DataStore.Json) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    [Fact]
    public void Each_kind_is_stored_with_its_kind_and_only_its_own_fields()
    {
        var plan = new PracticePlan
        {
            Steps =
            [
                new PieceStep { Id = "p", PieceId = "a", Mode = StepMode.Timer, Trainer = new() { Enabled = true, Start = 90 } },
                new FreeStep { Id = "f", WorkSec = 300, Rounds = 2, RestSec = 30 },
                new RestStep { Id = "r", DurationSec = 90 },
            ],
        };
        var json = JsonSerializer.SerializeToNode(plan, DataStore.Json)!["Steps"]!.AsArray();

        Assert.Equal(["Kind", "Id", "PieceId", "SectionId", "Mode", "StartTempo", "Trainer", "WorkSec", "Rounds", "RestSec"], json[0]!.AsObject().Select(f => f.Key));
        Assert.Equal(["Kind", "Id", "WorkSec", "Rounds", "RestSec"], json[1]!.AsObject().Select(f => f.Key));
        Assert.Equal(["Kind", "Id", "DurationSec"], json[2]!.AsObject().Select(f => f.Key));
        Assert.Equal(["Piece", "Free", "Rest"], json.Select(s => s!["Kind"]!.GetValue<string>()));

        var back = JsonSerializer.Deserialize<PracticePlan>(JsonSerializer.Serialize(plan, DataStore.Json), Strict)!;
        Assert.Equal(JsonSerializer.Serialize(plan, DataStore.Json), JsonSerializer.Serialize(back, DataStore.Json));
        Assert.Equal((StepMode.Timer, 90.0), (back.Steps[0].Piece().Mode, back.Steps[0].Piece().Trainer.Start));
        Assert.True(back.Steps[1] is FreeStep { Rounds: 2 });
        Assert.True(back.Steps[2] is RestStep { DurationSec: 90 });
    }

    [Fact]
    public void A_step_of_an_unknown_kind_is_damaged_data()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PlanStep>("""{"Kind":"Nap","Id":"x"}""", DataStore.Json));
    }

    // a plan as a format 7 build wrote it: every step with every kind's fields, a rest's length in WorkSec
    const string OldSteps = """
        [
          {"Id":"p","Kind":"Piece","PieceId":"a","SectionId":null,"Mode":"Metronome","WorkSec":300,"Rounds":1,"RestSec":0,"StartTempo":90,
           "Trainer":{"Enabled":true,"Start":80,"End":120,"Mode":"OverTime","DurationSec":300,"EveryBars":4,"Increment":2,"Steps":null,"StopAtEnd":false}},
          {"Id":"f","Kind":"Free","PieceId":null,"SectionId":null,"Mode":"Metronome","WorkSec":600,"Rounds":3,"RestSec":60,"StartTempo":null,
           "Trainer":{"Enabled":false,"Start":80,"End":120,"Mode":"OverTime","DurationSec":300,"EveryBars":4,"Increment":2,"Steps":null,"StopAtEnd":false}},
          {"Id":"r","Kind":"Rest","PieceId":null,"SectionId":null,"Mode":"Metronome","WorkSec":120,"Rounds":1,"RestSec":0,"StartTempo":null,
           "Trainer":{"Enabled":false,"Start":80,"End":120,"Mode":"OverTime","DurationSec":300,"EveryBars":4,"Increment":2,"Steps":null,"StopAtEnd":false}}
        ]
        """;

    static void AssertUpgraded(IReadOnlyList<PlanStep> steps)
    {
        Assert.Equal(["p", "f", "r"], steps.Select(s => s.Id));
        Assert.Equal(("a", 90.0, true), (steps[0].Piece().PieceId, steps[0].Piece().StartTempo, steps[0].Piece().Trainer.Enabled));
        Assert.True(steps[1] is FreeStep { WorkSec: 600, Rounds: 3, RestSec: 60 });
        Assert.True(steps[2] is RestStep { DurationSec: 120 });
    }

    [Fact]
    public void A_format_7_backup_migrates_each_step_to_its_kind()
    {
        var json = $$"""{"Format":7,"Pieces":[],"Logs":[],"Presets":[],"Plans":[{"Id":"plan","Name":"Old","Steps":{{OldSteps}}}]}""";
        var b = Backup.Migrate(json).Deserialize<Backup.BackupFile>(Strict)!; // nothing left over that a step doesn't read
        AssertUpgraded(Assert.Single(b.Plans!).Steps);
    }

    [Fact]
    public async Task Plans_an_older_build_saved_load_as_their_kinds_and_are_saved_upgraded()
    {
        var row = JsonNode.Parse($$"""{"Id":"plan","Name":"Old","Steps":{{OldSteps}}}""")!;
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("plans", row));
        AssertUpgraded(Assert.Single(store.Plans).Steps);

        var saved = js.Db.Stores["plans"]["plan"]["Steps"]!.AsArray();
        Assert.Equal(["Id", "Kind", "DurationSec"], saved[2]!.AsObject().Select(f => f.Key));
        Assert.False(saved[1]!.AsObject().ContainsKey("Trainer"));
        Assert.False(saved[0]!["Trainer"]!.AsObject().ContainsKey("DurationSec"));
    }

    [Fact]
    public void A_kind_written_as_the_old_enum_number_is_read_by_name()
    {
        var row = JsonNode.Parse("""{"Id":"plan","Steps":[{"Id":"r","Kind":1,"WorkSec":90},{"Id":"f","Kind":2,"WorkSec":60}]}""")!.AsObject();
        Assert.True(RowUpgrades.Plan(row));
        var plan = row.Deserialize<PracticePlan>(Strict)!;
        Assert.True(plan.Steps[0] is RestStep { DurationSec: 90 });
        Assert.True(plan.Steps[1] is FreeStep { WorkSec: 60 });
    }

    [Fact]
    public void A_current_plan_row_is_left_as_it_is()
    {
        var plan = new PracticePlan { Steps = [new PieceStep { PieceId = "a" }, new FreeStep(), new RestStep()] };
        var row = JsonSerializer.SerializeToNode(plan, DataStore.Json)!.AsObject();
        Assert.False(RowUpgrades.Plan(row));
        Assert.False(RowUpgrades.PlanRun(new JsonObject { ["Edited"] = row }));
    }
}
