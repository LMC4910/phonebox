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

    private string? _source, _track;
    private long _base, _refPos, _refDur;
    private bool _stream;

    /// <summary>What to add to a position on the track to get the player's own position (0 for a normal timeline).</summary>
    public long Base => _stream ? _base : 0;

    public (long PosMs, long DurMs) Apply(string source, string track, long posMs, long durMs, bool playing)
    {
        if (source != _source) { _source = source; _track = null; _stream = false; }
        if (track != _track)
        {
            _track = track;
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
