using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.HarnessTests;

[Trait("Category", "Unit")]
public sealed class LoadProfileTests
{
    [Fact]
    public void The_weekly_and_release_profiles__run_the_plan_at_full_scale()
    {
        foreach (var profile in new[] { LoadProfile.Weekly, LoadProfile.Release })
        {
            profile.Corpus.Should().Be(ReferenceCorpusSpec.Reference);
            profile.Tenants.Should().Be(ReferenceCorpusSpec.MultiTenant);
            profile.Streams.Should().Be(1_000);
            profile.ApiReplicas.Should().Equal(1, 2, 4, 8);
            profile.WorkerReplicas.Should().Equal(1, 2, 4, 8, 16);
            profile.BurstFactor.Should().Be(10);
            profile.ModelFirstToken.Should().Be(TimeSpan.FromMilliseconds(800));
            profile.Enforces(Gates.ApiScaleEfficiency).Should().BeTrue();
            profile.Enforces(Gates.StreamsPerHost).Should().BeTrue();
        }

        LoadProfile.Weekly.SoakDuration.Should().Be(TimeSpan.FromHours(1));
        LoadProfile.Release.SoakDuration.Should().Be(TimeSpan.FromHours(72));
    }

    [Fact]
    public void The_smoke_profile__is_small_enough_for_one_machine__and_reports_the_gates_one_machine_cannot_show()
    {
        var smoke = LoadProfile.Smoke;

        smoke.Corpus.Documents.Should().BeLessThanOrEqualTo(300);
        smoke.Tenants.Workspaces.Should().BeGreaterThan(1);
        smoke.SoakDuration.Should().BeLessThanOrEqualTo(TimeSpan.FromMinutes(10));
        smoke.MeasureFor.Should().BeLessThanOrEqualTo(TimeSpan.FromMinutes(1));
        smoke.Enforces(Gates.RetrievalP95).Should().BeTrue();
        smoke.Enforces(Gates.ChatOverheadP95).Should().BeTrue();
        smoke.Enforces(Gates.ApiScaleEfficiency).Should().BeFalse();
        smoke.Enforces(Gates.WorkerScaleEfficiency).Should().BeFalse();
        smoke.Enforces(Gates.StreamsPerHost).Should().BeFalse();
        smoke.Enforces(Gates.StreamsHeld).Should().BeTrue();
    }

    [Theory]
    [InlineData(null, "smoke")]
    [InlineData("", "smoke")]
    [InlineData("weekly", "weekly")]
    [InlineData("RELEASE", "release")]
    public void The_profile__is_the_one_the_environment_names(string? name, string expected)
    {
        LoadProfile.Named(name).Name.Should().Be(expected);
    }

    [Fact]
    public void A_shared_runner__reports_the_speed_targets__and_enforces_every_other_gate_it_did_before()
    {
        foreach (var profile in new[] { LoadProfile.Smoke, LoadProfile.Weekly })
        {
            var shared = profile.OnRunner("github-hosted");

            foreach (var gate in Gates.All)
            {
                var speed = gate.Requirement.StartsWith("NFR-PERF-", StringComparison.Ordinal) || gate.Requirement.StartsWith("RAG-PERF-", StringComparison.Ordinal);
                shared.Enforces(gate).Should().Be(!speed && profile.Enforces(gate), "{0} {1}", gate.Requirement, gate.Name);
            }

            shared.Enforces(Gates.RetrievalP50).Should().BeFalse();
            shared.Enforces(Gates.AnswerFirstTokenP95).Should().BeFalse("RAG-PERF-6 is a speed target as well");
            shared.Enforces(Gates.BurstServerErrors).Should().BeTrue();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("self-hosted")]
    public void Any_other_machine__enforces_the_speed_targets(string? environment)
    {
        LoadProfile.Smoke.OnRunner(environment).Enforces(Gates.RetrievalP50).Should().BeTrue();
    }

    [Fact]
    public void An_unknown_profile__is_refused()
    {
        var named = () => LoadProfile.Named("nightly");

        named.Should().Throw<ArgumentException>().WithMessage("*smoke, weekly or release*");
    }

    [Theory]
    [InlineData("r1", 100_000L)]
    [InlineData("postgres-scale", 5_000_000L)]
    [InlineData("reference", 2_000_000L)]
    public void Another_corpus__can_be_named_for_a_run(string corpus, long chunks)
    {
        var profile = LoadProfile.Weekly.WithCorpus(ReferenceCorpusSpec.Named(corpus));

        profile.Corpus.Chunks.Should().Be(chunks);
        profile.Corpus.Dimensions.Should().Be(1_024);
    }

    [Fact]
    public void An_unknown_corpus__is_refused()
    {
        var named = () => ReferenceCorpusSpec.Named("huge");

        named.Should().Throw<ArgumentException>().WithMessage("*reference, r1 or postgres-scale*");
    }

    [Fact]
    public void The_soak_duration__can_be_shortened_for_a_trial_run()
    {
        LoadProfile.Release.WithSoak(TimeSpan.FromHours(2)).SoakDuration.Should().Be(TimeSpan.FromHours(2));
    }
}
