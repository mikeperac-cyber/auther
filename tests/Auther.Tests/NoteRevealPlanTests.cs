using Auther.Core.OneBrain;
using Xunit;

namespace Auther.Tests;

public sealed class NoteRevealPlanTests
{
    [Fact] public void Steps_EndsAtTotal() => Assert.Equal(50, NoteRevealPlan.Steps(50)[^1]);
    [Fact] public void Steps_LongTextCapped() => Assert.True(NoteRevealPlan.Steps(4000).Count <= 60);
    [Fact] public void Steps_Zero_Empty() => Assert.Empty(NoteRevealPlan.Steps(0));

    [Fact]
    public void Steps_Increasing()
    {
        var steps = NoteRevealPlan.Steps(137);
        Assert.All(steps.Zip(steps.Skip(1)), p => Assert.True(p.Second > p.First));
    }
}
