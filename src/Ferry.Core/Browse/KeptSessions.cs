using Ferry.Core.Files;

namespace Ferry.Core.Browse;

/// <summary>A tab of a kept session: its page's link and name, and what its list of albums is searched for.</summary>
/// <param name="Link">null for the list of albums</param>
public sealed record KeptTab(string? Link, string? Name, string Search);

/// <summary>A session someone named, so it is there the next time: its tabs in order, and which of them shows.</summary>
public sealed record KeptSession(string Name, IReadOnlyList<KeptTab> Tabs, int Showing);

/// <summary>
/// The kept sessions' file in the config folder, sessions.json: where each tab was, never what was on its page. There is
/// none until a session is kept.
/// </summary>
/// <param name="problem">told what went wrong reading or writing it</param>
public sealed class KeptSessions(string path, Action<string, Exception> problem)
{
    private readonly JsonListFile<KeptSession> _file = new(path, Json.FerryFileJson.Default.ListKeptSession);
    private List<KeptSession> _written = [];
    private bool _unopened;

    /// <summary>The sessions kept before. With the file there but not to be opened (another program has it) there are none, and it is left as it is.</summary>
    public IReadOnlyList<KeptSession> Load()
    {
        try
        {
            _written = [.. _file.Load().Where(IsWhole)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _unopened = true;
            problem("reading the kept sessions", e);
        }
        return _written;
    }

    /// <summary>Write them down, when they aren't as they were last written.</summary>
    /// <returns>why they couldn't be written, or null when they are</returns>
    public string? Save(List<KeptSession> sessions)
    {
        if (_unopened) // writing would lose the sessions in it
            return "Ferry couldn't open the file with the sessions kept before, so it leaves that as it is. Start Ferry again to keep this one.";
        if (Same(sessions, _written))
            return null;
        try
        {
            _file.Save(sessions);
            _written = sessions;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem("writing the kept sessions", e);
            return e.Message;
        }
    }

    // the file is there to be read and edited by hand: what it leaves out isn't taken for a session
    private static bool IsWhole(KeptSession? session) =>
        session is { Name: not null, Tabs: not null } && session.Tabs.All(tab => tab is { Search: not null });

    private static bool Same(List<KeptSession> one, List<KeptSession> other) =>
        one.Count == other.Count && one.Zip(other).All(pair => pair.First.Name == pair.Second.Name && pair.First.Showing == pair.Second.Showing
                                                               && pair.First.Tabs.SequenceEqual(pair.Second.Tabs));
}
