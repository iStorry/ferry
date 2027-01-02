using Ferry.Core.Queue;

namespace Ferry.Core.Tests;

/// <summary>Moving things in a line, and putting a list in another's order.</summary>
public sealed class QueueOrderTests
{
    [Theory]
    [InlineData("abcd", "c", QueueMove.First, "cabd")]
    [InlineData("abcd", "bd", QueueMove.First, "bdac")]
    [InlineData("abcd", "a", QueueMove.Last, "bcda")]
    [InlineData("abcd", "ac", QueueMove.Last, "bdac")]
    [InlineData("abcd", "c", QueueMove.Up, "acbd")]
    [InlineData("abcd", "cd", QueueMove.Up, "acdb")]
    [InlineData("abcd", "ac", QueueMove.Up, "acbd")] // the first stays: it has nowhere to go
    [InlineData("abcd", "ab", QueueMove.Up, "abcd")]
    [InlineData("abcd", "b", QueueMove.Down, "acbd")]
    [InlineData("abcd", "ab", QueueMove.Down, "cabd")]
    [InlineData("abcd", "d", QueueMove.Down, "abcd")]
    [InlineData("abcd", "x", QueueMove.First, "abcd")]
    [InlineData("", "a", QueueMove.Up, "")]
    public void TheOnesMovedKeepTheirOrder(string line, string moving, QueueMove move, string expected) =>
        Assert.Equal(expected, string.Concat(QueueOrder.Move([.. line], moving.Contains, move)));

    [Fact]
    public void WhatTheOrderDoesntNameKeepsItsPlace()
    {
        var (a, b, c, unknown) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        List<Guid> items = [a, unknown, b, c];

        Assert.True(QueueOrder.Arrange(items, [c, Guid.NewGuid(), a, b], id => id));
        Assert.Equal([c, unknown, a, b], items);

        Assert.False(QueueOrder.Arrange(items, [c, a, b], id => id)); // in that order already
    }
}
