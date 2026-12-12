using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Api.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using GearPet = Coflnet.Sky.PlayerState.Models.GearPet;
using GearSnapshot = Coflnet.Sky.PlayerState.Models.GearSnapshot;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class PetCompanionProviderTests
{
    private static TaskResult Result(string name, string category, int perHour = 1_000_000, long? missingItemsCost = null) => new()
    {
        Name = name, ProfitPerHour = perHour, Type = TaskType.Active, IsAccessible = true,
        Breakdown = new MethodBreakdown { Category = category, MissingItemsCost = missingItemsCost }
    };

    private static PetLevelingFlip Flip(string tag, long buy = 1_000_000, long profit = 5_000_000) => new()
    {
        Tag = tag, Tier = Tier.LEGENDARY, ExpType = "MINING", TargetLevel = 100, AuctionUuid = "00112233445566778899aabbccddeeff", BuyPrice = buy, SellPrice = buy + profit, Profit = profit
    };

    private static (PetCompanionProvider Provider, FakePetSource Pets) Create()
    {
        var pets = new FakePetSource();
        return (new PetCompanionProvider(pets), pets);
    }

    [Test]
    public async Task AttachesToTheActiveTasksExactId_WithTheFlipAsLowConfidenceValue()
    {
        var (provider, pets) = Create();
        pets.Flips["MINING"] = Flip("PET_ROCK");
        var ctx = Context(State(), new FakeTaskSource { All = [Result("DwarvenMinesMining", "Mining")] });

        var items = await provider.Evaluate(ctx, default);

        var companion = items.Single();
        companion.Type.Should().Be(RecommendationTypes.Companion);
        companion.AttachTo.Should().Be("active_task:DwarvenMinesMining");
        var active = (await new ActiveTaskProvider().Evaluate(ctx, default)).Single();
        companion.AttachTo.Should().Be(active.Id);
        companion.Value.OneOffProfit.Should().BeApproximately(6_000_000 * 0.965 - 1_000_000, 0.5, "the profit of the flip is before the auction fee");
        companion.Value.UpfrontCost.Should().Be(1_000_000);
        companion.OnClick.Should().Be("/cofl op buy PET_ROCK LEGENDARY 00112233445566778899aabbccddeeff");
        companion.Value.CoinsPerHour.Should().BeNull();
        companion.Value.Confidence.Should().Be("low");
        companion.Summary.Should().Contain("Mining exp").And.Contain("a Legendary Rock");
    }

    [Test]
    public async Task OnlyTheChosenActiveTasksCompanionSurvivesInThePlan()
    {
        var (provider, pets) = Create();
        pets.Flips["MINING"] = Flip("PET_ROCK");
        pets.Flips["FARMING"] = Flip("PET_ELEPHANT");
        var tasks = new FakeTaskSource { All = [Result("Mithril", "Mining", 2_000_000), Result("Carrot", "Farming", 1_000_000)] };
        var items = (await new ActiveTaskProvider().Evaluate(Context(State(), tasks), default))
            .Concat(await provider.Evaluate(Context(State(), tasks), default));

        var plan = RecommendationPlanBuilder.Build(items, new System.Collections.Generic.Dictionary<string, RecommendationKindInfo>(),
            new RecommendationPreferences(), [], [], Now);

        plan.ActiveTask.Id.Should().Be("active_task:Mithril");
        plan.Companions.Select(c => c.Title).Should().Equal("Level a Legendary Rock");
    }

    [Test]
    public async Task CompanionSelection_IncludesTheAffordableTaskBelowTheRawProfitCutoff()
    {
        var (provider, pets) = Create();
        pets.Flips["FARMING"] = Flip("PET_ELEPHANT");
        var state = State();
        state.ExtractedInfo.Purse = 1_000_000;
        var expensive = Enumerable.Range(1, 6).Select(i => Result($"Expensive {i}", "Mining", 2_000_000, missingItemsCost: 2_000_000));
        var tasks = new FakeTaskSource { All = [.. expensive, Result("Carrot", "Farming", missingItemsCost: 0)] };
        var ctx = Context(state, tasks);
        var items = (await new ActiveTaskProvider().Evaluate(ctx, default)).Concat(await provider.Evaluate(ctx, default));

        var plan = RecommendationPlanBuilder.Build(items, new System.Collections.Generic.Dictionary<string, RecommendationKindInfo>(),
            ctx.Preferences, [], [], Now);

        plan.ActiveTask.Id.Should().Be("active_task:Carrot");
        plan.Companions.Should().ContainSingle(c => c.AttachTo == plan.ActiveTask.Id);
    }

    [Test]
    public async Task TaskWithoutExpType_NoCompanion()
    {
        var (provider, pets) = Create();
        pets.Flips["MINING"] = Flip("PET_ROCK");
        var ctx = Context(State(), new FakeTaskSource { All = [Result("Shards", "Hunting"), Result("Odd", null)] });

        (await provider.Evaluate(ctx, default)).Should().BeEmpty();
    }

    [Test]
    public async Task MissingSource_NoCompanion_NeverGuesses()
    {
        var (provider, _) = Create();
        var ctx = Context(State(), new FakeTaskSource { All = [Result("Mithril", "Mining")] });

        (await provider.Evaluate(ctx, default)).Should().BeEmpty();
    }

    [Test]
    public async Task NoTaskList_NoCompanion()
    {
        var (provider, pets) = Create();
        pets.Flips["MINING"] = Flip("PET_ROCK");

        (await provider.Evaluate(Context(State()), default)).Should().BeEmpty();
    }

    [Test]
    public async Task OwnedPet_SaysHoldIt_AndDoesNotSuggestBuying()
    {
        var (provider, pets) = Create();
        pets.Flips["MINING"] = Flip("PET_ROCK");
        var state = State();
        state.ExtractedInfo.Pets = [Owned("PET_ROCK", "LEGENDARY", 40)];
        var ctx = Context(state, new FakeTaskSource { All = [Result("Mithril", "Mining")] });

        var item = (await provider.Evaluate(ctx, default)).Single();

        item.Title.Should().Be("Hold your Legendary Rock");
        item.Summary.Should().NotContain("buy");
        item.Value.Should().BeNull("the gain left for a pet already owned is unknown");
        item.OnClick.Should().BeNull();
        item.Steps.Single().Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public async Task ActiveBestPet_StepIsDone_AndAtTargetLevelNothingIsSuggested()
    {
        var (provider, pets) = Create();
        pets.Flips["MINING"] = Flip("PET_ROCK");
        var state = State();
        Wear(state, new GearPet { Type = "ROCK", Tier = "LEGENDARY", Level = 60 });
        var ctx = Context(state, new FakeTaskSource { All = [Result("Mithril", "Mining")] });

        var item = (await provider.Evaluate(ctx, default)).Single();
        item.Steps.Single().Status.Should().Be(GuideStepStatus.Done);

        state.ExtractedInfo.LivePet.Level = 100;
        (await provider.Evaluate(ctx, default)).Should().BeEmpty();
    }

    private static Models.ExtractedInfo.PetState Owned(string tag, string tier, int level, bool active = false) => new()
    {
        Tag = tag, Tier = tier, Level = level, IsActive = active, LastUpdated = Now.AddHours(-1)
    };

    private static void Wear(StateObject state, GearPet pet, DateTime? at = null)
    {
        state.ExtractedInfo.LivePet = pet;
        state.ExtractedInfo.CurrentGear = new GearSnapshot { PetAt = at ?? Now.AddMinutes(-5) };
    }

    private static async Task<Recommendation> Single(StateObject state)
    {
        var (provider, pets) = Create();
        pets.Flips["MINING"] = Flip("PET_ROCK");
        var ctx = Context(state, new FakeTaskSource { All = [Result("Mithril", "Mining")] });
        return (await provider.Evaluate(ctx, default)).SingleOrDefault();
    }

    [Test]
    public async Task OnlyMaxedCopiesOwned_SaysBuy_NotHold()
    {
        var state = State();
        state.ExtractedInfo.Pets = [Owned("PET_ROCK", "LEGENDARY", 100)];

        var item = await Single(state);

        item.Title.Should().Be("Level a Legendary Rock");
        item.Value.OneOffProfit.Should().NotBeNull();
    }

    [Test]
    public async Task OwnedOfAnotherRarity_DoesNotCount()
    {
        var state = State();
        state.ExtractedInfo.Pets = [Owned("PET_ROCK", "EPIC", 30)];

        (await Single(state)).Title.Should().Be("Level a Legendary Rock");
    }

    [Test]
    public async Task OwnedOfUnknownRarity_IsUnknown_AndSaysIfYouDontHaveOne()
    {
        var state = State();
        state.ExtractedInfo.Pets = [Owned("PET_ROCK", null, 30)];

        var item = await Single(state);

        item.Summary.Should().Contain("If you don't have one, buy a Legendary Rock");
        item.Value.Confidence.Should().Be("low");
    }

    [Test]
    public async Task TabOnlyPetWithoutRarity_IsNotHeld()
    {
        var state = State();
        Wear(state, new GearPet { Type = "ROCK", Tier = null, Level = 60 });

        (await Single(state)).Steps.Single().Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public async Task StaleTabPet_IsIgnored()
    {
        var state = State();
        state.AuthenticatedSince = Now.AddMinutes(-1);
        Wear(state, new GearPet { Type = "ROCK", Tier = "LEGENDARY", Level = 100 }, Now.AddHours(-2));

        (await Single(state)).Should().NotBeNull("a maxed pet seen before the login does not hide the companion");
    }

    [Test]
    public async Task PetsMenuSeenBeforeLogin_IsOwnershipUnknown_AndMarkedStale()
    {
        var state = State();
        state.AuthenticatedSince = Now.AddMinutes(-1);
        state.ExtractedInfo.Pets = [Owned("PET_ROCK", "LEGENDARY", 30)];

        var item = await Single(state);

        item.Summary.Should().Contain("If you don't have one");
        item.DataState.Should().Be(DataStates.Fresh, "no usable pet data was involved");
    }

    [Test]
    public async Task ArticleFollowsTheName()
    {
        var (provider, pets) = Create();
        var flip = Flip("PET_ROCK");
        flip.Tier = Tier.EPIC;
        pets.Flips["MINING"] = flip;
        var ctx = Context(State(), new FakeTaskSource { All = [Result("Mithril", "Mining")] });

        (await provider.Evaluate(ctx, default)).Single().Title.Should().Be("Level an Epic Rock");
    }

    [Test]
    public async Task HiddenActiveTaskKind_BuildsNoTaskList()
    {
        var (provider, pets) = Create();
        pets.Flips["MINING"] = Flip("PET_ROCK");
        var prefs = new RecommendationPreferences();
        prefs.Entries.Add(new RecommendationPreference { Kind = ActiveTaskProvider.Kind, ItemId = "", Disabled = true });
        var tasks = new FakeTaskSource { All = [Result("Mithril", "Mining")] };

        (await provider.Evaluate(Context(State(), tasks, prefs), default)).Should().BeEmpty();
    }

    [Test]
    public void ExpTypes_MovedTasks()
    {
        PetExpTypes.For("Mycelium", "Farming").Should().Be("MINING");
        PetExpTypes.For("Pest (Hunting)", "Garden").Should().BeNull();
        PetExpTypes.For("Lunar Moth Trapping", "Garden").Should().BeNull();
        PetExpTypes.For("Empty Chum Buckets", "Fishing").Should().BeNull();
        PetExpTypes.For("Crop Analyzer", "Garden").Should().BeNull();
    }

    [Test]
    public void ExpTypes_TableMapsKnownCategories()
    {
        PetExpTypes.For("Mithril", "Mining").Should().Be("MINING");
        PetExpTypes.For("Garden", null).Should().Be("FARMING");
        PetExpTypes.For("Kat", null).Should().BeNull();
        PetExpTypes.For("X", "Hunting").Should().BeNull();
        PetExpTypes.For("X", "Unheard").Should().BeNull();
    }

    /// <summary>A new task must be added to <see cref="PetExpTypes"/> (or to its explicit "none" entries) on purpose.</summary>
    [Test]
    public void EveryRegisteredTask_IsMappedOrExplicitlyNone()
    {
        var undecided = TaskCatalog.Create().Values.Distinct()
            .Where(t => !PetExpTypes.IsDecided(t.RegistryName, CategoryOf(t)))
            .Select(t => $"{t.RegistryName} ({CategoryOf(t)})").ToList();

        undecided.Should().BeEmpty("every task needs a pet exp type or an explicit none in PetExpTypes");
    }

    /// <summary>
    /// The category tasks put into <c>Breakdown.Category</c> at runtime: a MethodTask passes its <c>Category</c> property on
    /// (MethodTask.cs, <c>Category = Category</c>), so reading it needs no price data. The tasks without it (islands and the
    /// core tasks) are decided by registry name, which wins over the category in <see cref="PetExpTypes.For"/>.
    /// </summary>
    private static string CategoryOf(ProfitTask task)
        => task.GetType().GetProperty("Category", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            ?.GetValue(task) as string;
}
