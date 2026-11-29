using De6.Contracts;

namespace De6.Cluster.Replication;

/// <summary>Recent authenticated backup positions; telemetry never grants serving authority.</summary>
public sealed class FollowerProgressTracker
{
    private sealed record Sample(AcceptedAuthority Authority, long Index, long Timestamp);
    private readonly object _sync = new();
    private readonly int[] _peers;
    private readonly Dictionary<int, Sample> _samples = [];
    private readonly TimeProvider _clock;
    private readonly TimeSpan _maximumAge;

    public FollowerProgressTracker(IEnumerable<int> peerIds, TimeProvider? clock = null, TimeSpan? maximumAge = null)
    {
        _peers = peerIds.ToArray();
        if (_peers.Length != 2 || _peers.Distinct().Count() != 2 || _peers.Any(id => id is < 1 or > 3))
            throw new ArgumentException("Two distinct backup IDs are required.", nameof(peerIds));
        _clock = clock ?? TimeProvider.System;
        _maximumAge = maximumAge ?? TimeSpan.FromSeconds(5);
        if (_maximumAge <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maximumAge));
    }

    public void Observe(int nodeId, AcceptedAuthority authority, long appliedIndex)
    {
        if (!_peers.Contains(nodeId) || authority.Epoch <= 0 || authority.LeaderId is < 1 or > 3 || appliedIndex < 0)
            throw new ArgumentException("Invalid authenticated backup progress.");
        lock (_sync)
        {
            if (_samples.TryGetValue(nodeId, out var previous) &&
                (previous.Authority.Epoch > authority.Epoch || previous.Authority == authority && previous.Index > appliedIndex))
                return;
            _samples[nodeId] = new(authority, appliedIndex, _clock.GetTimestamp());
        }
    }

    public void Forget(int nodeId, AcceptedAuthority authority)
    {
        lock (_sync)
            if (_samples.TryGetValue(nodeId, out var sample) && sample.Authority == authority)
                _samples.Remove(nodeId);
    }

    /// <summary>Maximum lag over both backups; null means some progress is unknown/stale.</summary>
    public long? GetMaximumLag(AcceptedAuthority authority, long primaryIndex)
    {
        lock (_sync)
        {
            long lag = 0;
            foreach (int peer in _peers)
            {
                if (!_samples.TryGetValue(peer, out var sample) || sample.Authority != authority ||
                    _clock.GetElapsedTime(sample.Timestamp) >= _maximumAge || sample.Index > primaryIndex)
                    return null;
                lag = Math.Max(lag, primaryIndex - sample.Index);
            }
            return lag;
        }
    }
}
