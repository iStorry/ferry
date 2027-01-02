namespace Ferry.Core.Queue;

/// <summary>Where waiting files go in the line.</summary>
public enum QueueMove
{
    /// <summary>Before every other waiting file: downloaded next.</summary>
    First,

    /// <summary>One place sooner.</summary>
    Up,

    /// <summary>One place later.</summary>
    Down,

    /// <summary>After every other waiting file.</summary>
    Last,
}

/// <summary>Putting a line of files in another order.</summary>
public static class QueueOrder
{
    /// <summary>
    /// <paramref name="line"/> with those <paramref name="moving"/> says moved; they keep their order among themselves, and one
    /// at the end it is moved towards stays there.
    /// </summary>
    public static List<T> Move<T>(IReadOnlyList<T> line, Func<T, bool> moving, QueueMove move)
    {
        List<T> moved = [.. line];
        switch (move)
        {
            case QueueMove.First:
                return [.. line.Where(moving), .. line.Where(item => !moving(item))];
            case QueueMove.Last:
                return [.. line.Where(item => !moving(item)), .. line.Where(moving)];
            case QueueMove.Up:
                for (var i = 1; i < moved.Count; i++)
                {
                    if (moving(moved[i]) && !moving(moved[i - 1]))
                        (moved[i - 1], moved[i]) = (moved[i], moved[i - 1]);
                }
                return moved;
            case QueueMove.Down:
                for (var i = moved.Count - 2; i >= 0; i--)
                {
                    if (moving(moved[i]) && !moving(moved[i + 1]))
                        (moved[i + 1], moved[i]) = (moved[i], moved[i + 1]);
                }
                return moved;
            default:
                throw new ArgumentOutOfRangeException(nameof(move), move, null);
        }
    }

    /// <summary>
    /// Put <paramref name="items"/> in the order of <paramref name="order"/>. Those it doesn't name keep their places, and the
    /// others share out the places they had.
    /// </summary>
    /// <returns>whether anything moved</returns>
    public static bool Arrange<T>(List<T> items, IEnumerable<Guid> order, Func<T, Guid> id)
    {
        var places = new Dictionary<Guid, int>();
        foreach (var named in order)
            places.TryAdd(named, places.Count);
        var slots = Enumerable.Range(0, items.Count).Where(i => places.ContainsKey(id(items[i]))).ToList();
        return Fill(items, slots, [.. slots.Select(slot => items[slot]).OrderBy(item => places[id(item)])]);
    }

    /// <summary>Put <paramref name="wanted"/> in <paramref name="slots"/> of <paramref name="items"/>.</summary>
    /// <returns>whether anything moved</returns>
    internal static bool Fill<T>(List<T> items, IReadOnlyList<int> slots, IReadOnlyList<T> wanted)
    {
        var moved = false;
        for (var i = 0; i < slots.Count; i++)
        {
            moved |= !EqualityComparer<T>.Default.Equals(items[slots[i]], wanted[i]);
            items[slots[i]] = wanted[i];
        }
        return moved;
    }
}
