namespace PhoneBox.Agent;

/// <summary>
/// Some players (Apple Music in a browser) put the whole listening session on one timeline instead of one per track:
/// the position is a clock that keeps counting across tracks, and the length is that position plus a roughly constant
/// amount, so it only ever grows and says nothing about the track. This notices such a timeline (the length rises
/// together with the position while playing) and then reports the position counted from where the current track began
/// (the position when its title changed) and no length at all. A player with a normal timeline is passed through untouched.
/// </summary>
internal sealed class StreamTimeline
{
    // a window is judged once the position has moved this far; the player updates its timeline only every ten seconds or so
    private const long WindowMs = 30_000;
    // a timeline that has not grown for this long while the position moved is a normal one after all
    private const long GiveUpMs = 180_000;
    // a session's clock never goes back at a track change; this much leaves room for a position estimated a little too far
    private const long BackMs = 15_000;

    private string? _source, _track;
    private long _base, _refPos, _refDur;
    private bool _stream, _sawStart;

    /// <summary>What to add to a position on the track to get the player's own position (0 for a normal timeline).</summary>
    public long Base => _stream ? _base : 0;

    /// <summary>The player's timeline spans the whole session.</summary>
    public bool IsSession => _stream;

    /// <summary>The track's start was seen, so its position is right although the player gives no length. Not so for the
    /// track that was already playing when the agent first looked.</summary>
    public bool PositionKnown => _stream && _sawStart;

    public (long PosMs, long DurMs) Apply(string source, string track, long posMs, long durMs, bool playing)
    {
        if (source != _source) { _source = source; _track = null; _stream = false; }
        if (track != _track)
        {
            _sawStart = _track is not null;
            _track = track;
            // another page of the same browser took over, with a timeline of its own
            if (_stream && posMs < _refPos - BackMs) _stream = false;
            _base = posMs;
            if (!_stream) { _refPos = posMs; _refDur = durMs; }
        }
        else if (playing)
        {
            var dPos = posMs - _refPos;
            if (dPos < 0) { _refPos = posMs; _refDur = durMs; } // a seek back: measure again from here
            else if (dPos >= WindowMs)
            {
                var dDur = durMs - _refDur;
                if (dDur >= dPos * 0.6)
                {
                    _stream = true;
                    _refPos = posMs;
                    _refDur = durMs;
                }
                else if (!_stream)
                {
                    _refPos = posMs;
                    _refDur = durMs;
                }
                else if (dPos >= GiveUpMs && dDur <= dPos * 0.05)
                {
                    _stream = false;
                    _refPos = posMs;
                    _refDur = durMs;
                }
            }
        }
        return _stream ? (Math.Max(0, posMs - _base), 0) : (posMs, durMs);
    }
}

/// <summary>
/// One <see cref="StreamTimeline"/> per player, shared by everything that reads the timelines (Now playing and the
/// Control Deck), so both show the same position and a seek is counted from the start of the track it goes to.
/// </summary>
internal sealed class StreamTimelines
{
    private const int MaxPlayers = 32;

    public static readonly StreamTimelines Shared = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, (StreamTimeline Timeline, long Seen)> _players = [];

    /// <param name="PosMs">The position on the track, 0 when it is not known.</param>
    /// <param name="DurMs">The track's length, 0 when the player gives none.</param>
    /// <param name="PositionKnown">There is no length, but the position is right.</param>
    public readonly record struct Reading(long PosMs, long DurMs, bool PositionKnown);

    public Reading Read(string source, string? title, string? artist, long posMs, long durMs, bool playing)
    {
        lock (_gate)
        {
            if (!_players.TryGetValue(source, out var p))
            {
                if (_players.Count >= MaxPlayers) _players.Remove(_players.MinBy(x => x.Value.Seen).Key);
                p.Timeline = new StreamTimeline();
            }
            _players[source] = (p.Timeline, Environment.TickCount64);
            // not the album: one that arrives a moment after the title would move the start of the track
            var (pos, dur) = p.Timeline.Apply(source, $"{title}|{artist}", posMs, durMs, playing);
            // a track whose start nobody saw has no position to show, like one from a player without a timeline
            if (p.Timeline.IsSession && !p.Timeline.PositionKnown) pos = 0;
            return new(pos, dur, p.Timeline.PositionKnown);
        }
    }

    /// <summary>Where the player's current track starts on its own timeline.</summary>
    public long StartOf(string source)
    {
        lock (_gate) return _players.TryGetValue(source, out var p) ? p.Timeline.Base : 0;
    }
}
