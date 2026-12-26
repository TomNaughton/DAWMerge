using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class SequenceMergerTests
{
    private static readonly EntityId Parent = new(EntityKind.Track, "track:1");

    [Fact]
    public void OneSidedReorder_TakesThatSideOrder()
    {
        var a = Id("A");
        var b = Id("B");
        var c = Id("C");
        var result = SequenceMerger.Merge(Parent, [a, b, c], [b, a, c], [a, b, c], [], []);

        Assert.Null(result.Conflict);
        Assert.Equal([b, a, c], result.Order);
    }

    [Fact]
    public void BothReorderDifferently_ReportsConflictWithOptions()
    {
        var a = Id("A");
        var b = Id("B");
        var c = Id("C");
        var result = SequenceMerger.Merge(Parent, [a, b, c], [b, a, c], [a, c, b], [], []);

        Assert.NotNull(result.Conflict);
        Assert.Equal(ConflictKind.Reorder, result.Conflict!.Kind);
        Assert.Equal(["ours", "theirs", "base"], result.Conflict.Options.Select(option => option.Id).ToArray());
        Assert.Equal([b, a, c], result.Order);
        Assert.Equal([a, c, b], result.TheirsOrder);
        Assert.Equal([a, b, c], result.BaseOrder);
        Assert.Equal([b, a, c], result.OursOrder);
    }

    [Fact]
    public void Additions_AreAnchoredAfterNearestSurvivingBaseChild()
    {
        var a = Id("A");
        var b = Id("B");
        var x = Id("X");
        var y = Id("Y");
        var result = SequenceMerger.Merge(Parent, [a, b], [a, x, b], [a, b, y], [x], [y]);

        Assert.Null(result.Conflict);
        Assert.Equal([a, x, b, y], result.Order);
    }

    [Fact]
    public void SameAnchor_OrdersOursAdditionsBeforeTheirs()
    {
        var a = Id("A");
        var oursAdd = Id("O");
        var theirsAdd = Id("T");
        var result = SequenceMerger.Merge(Parent, [a], [a, oursAdd], [a, theirsAdd], [oursAdd], [theirsAdd]);

        Assert.Equal([a, oursAdd, theirsAdd], result.Order);
    }

    [Fact]
    public void RemovedChildren_AreExcludedBeforeOrdering()
    {
        var a = Id("A");
        var b = Id("B");
        var c = Id("C");
        var result = SequenceMerger.Merge(Parent, [a, b, c], [a, c], [a, b, c], [], []);

        Assert.Equal([a, c], result.Order);
    }

    [Fact]
    public void RandomPermutations_ProduceNoDuplicatesNoLossAndDeterministicResult()
    {
        var baseList = Enumerable.Range(0, 6).Select(index => Id("T" + index)).ToList();
        var random = new Random(20261226);
        for (var iteration = 0; iteration < 20; iteration++)
        {
            var ours = Shuffle(baseList, random);
            var theirs = Shuffle(baseList, random);
            var first = SequenceMerger.Merge(Parent, baseList, ours, theirs, [], []);
            var second = SequenceMerger.Merge(Parent, baseList, ours, theirs, [], []);

            Assert.Equal(first.Order, second.Order);
            Assert.Equal(baseList.Count, first.Order.Count);
            Assert.Equal(baseList.Count, first.Order.Distinct().Count());
            Assert.True(baseList.ToHashSet().SetEquals(first.Order));
        }
    }

    private static EntityId Id(string localId) => new(EntityKind.Clip, "clip:" + localId);

    private static List<EntityId> Shuffle(List<EntityId> source, Random random)
    {
        var copy = new List<EntityId>(source);
        for (var index = copy.Count - 1; index > 0; index--)
        {
            var swap = random.Next(index + 1);
            (copy[index], copy[swap]) = (copy[swap], copy[index]);
        }

        return copy;
    }
}
