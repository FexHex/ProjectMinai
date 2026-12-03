using System.Numerics;
using MinaiAgent.Vision;

namespace MinaiAgent.Tracking;

/// <summary>
/// Frame-to-frame motion of everyone in view: each person is linked to the similar-sized person
/// of the previous frame whose position, moved on by their own velocity, lands closest.
/// Gives every detection a velocity (torso centre, px/s) without full multi-person tracking.
/// </summary>
public sealed class Motion
{
    List<(Vector2 A, float S, Vector2 V)> _prev = new();
    double _prevT = double.NaN;
    /// <summary>Time of the frame before the current one.</summary>
    public double PrevFrameT { get; private set; } = double.NaN;
    readonly Dictionary<Person, (Vector2 From, Vector2 V)> _now = new(ReferenceEqualityComparer.Instance);
    readonly List<Vector2> _vanished = new();   // last frame's people with no successor now

    /// <summary>Call once per frame with all detections, before querying.</summary>
    public void Update(IReadOnlyList<Person> dets, double now)
    {
        _now.Clear();
        PrevFrameT = _prevT;
        double dt = now - _prevT;
        var cur = dets.Select(d => (D: d, A: TargetTrack.Anchor(d), S: TargetTrack.Scale(d))).ToList();

        // one-to-one links, closest pairs first, so two people never share a past
        if (dt > 1e-3 && dt < 0.3)
        {
            var pairs = new List<(float Dist, int C, int P)>();
            for (int c = 0; c < cur.Count; c++)
                for (int p = 0; p < _prev.Count; p++)
                {
                    float r = _prev[p].S / Math.Max(cur[c].S, 1);
                    if (r > 1.35f || r < 0.74f) continue;
                    float d = Vector2.Distance(_prev[p].A + _prev[p].V * (float)dt, cur[c].A);
                    if (d <= 0.8f * cur[c].S) pairs.Add((d, c, p));
                }
            pairs.Sort((x, y) => x.Dist.CompareTo(y.Dist));
            var usedC = new bool[cur.Count];
            var usedP = new bool[_prev.Count];
            foreach (var (_, c, p) in pairs)
            {
                if (usedC[c] || usedP[p]) continue;
                usedC[c] = usedP[p] = true;
                var from = _prev[p].A;
                _now[cur[c].D] = (from, (cur[c].A - from) / (float)dt);
            }
            _vanished.Clear();
            for (int p = 0; p < _prev.Count; p++) if (!usedP[p]) _vanished.Add(_prev[p].A);
        }
        else _vanished.Clear();

        _prev = cur.Select(x => (x.A, x.S, _now.TryGetValue(x.D, out var m) ? m.V : Vector2.Zero)).ToList();
        _prevT = now;
    }

    /// <summary>Where this person was last frame, or null if they just appeared.</summary>
    public Vector2? From(Person d) => _now.TryGetValue(d, out var m) ? m.From : null;

    /// <summary>Speed in torso lengths per second, or null if unknown.</summary>
    public float? Speed(Person d) =>
        _now.TryGetValue(d, out var m) ? m.V.Length() / Math.Max(TargetTrack.Scale(d), 1) : null;

    /// <summary>
    /// True if someone who was within <paramref name="radius"/> of <paramref name="near"/> last frame
    /// has no successor now — two people may have merged into one detection, so who is who is unknown.
    /// </summary>
    public bool SomeoneVanishedNear(Vector2 near, float radius) =>
        _vanished.Any(v => Vector2.Distance(v, near) < radius);

    public Vector2? Velocity(Person d) => _now.TryGetValue(d, out var m) ? m.V : null;
}
