using Auther.Core.OneBrain;
using Xunit;

namespace Auther.Tests;

public sealed class ReplyChunkerTests
{
    [Fact] public void Split_Sentences() => Assert.Equal(["The answer is 56.", "Start with 7."], ReplyChunker.Split("The answer is 56. Start with 7."));
    [Fact] public void Split_KeepsDecimal() => Assert.Single(ReplyChunker.Split("Pi is about 3.14 here."));
    [Fact] public void Split_KeepsEg() => Assert.Single(ReplyChunker.Split("Use a tool, e.g. Calculator, for this."));
    [Fact] public void Split_KeepsUrl() => Assert.Single(ReplyChunker.Split("See https://example.com/a.b for more."));
    [Fact] public void Split_ListItems() => Assert.Equal(3, ReplyChunker.Split("Steps:\n1. Press 7\n2. Press ×").Count);
    [Fact] public void Split_CodeFenceWhole() => Assert.Contains(ReplyChunker.Split("Run:\n```\na. b. c.\n```"), c => c.Contains("a. b. c."));
    [Fact] public void Split_CapsChunks() => Assert.Equal(8, ReplyChunker.Split(string.Join(" ", Enumerable.Repeat("Go.", 20))).Count);
    [Fact] public void Split_BlankLineParagraphs() => Assert.Equal(2, ReplyChunker.Split("First idea here\n\nsecond idea here").Count);
}
