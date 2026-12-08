namespace BatteryBuddy.Backend;

/// <summary>What was learned about a device's charging and reporting pace; persisted per device.</summary>
public sealed record DeviceChargeStats(double? MinutesPerPercent, int? LastStep, double? ReportIntervalMinutes);

/// <summary>
/// Infers charging from rising battery levels (Windows doesn't report charging state).
/// After a rise, the device counts as charging until the next rise is overdue:
/// expected wait = learned minutes-per-1 % × last step (or, before two consecutive rises,
/// the learned report interval of periodic sources such as Windows, default 5 min), stretched by a
/// charge-aware tolerance.
/// A rise only counts if the device was seen the whole time: a periodic source that goes unseen for longer than
/// <see cref="MaxSilence"/> (PC asleep, app closed, device away) may have charged anywhere, so its next reading
/// restarts from scratch, and a charging flag lapses once that much time passes without a sighting.
/// </summary>
public sealed class ChargeTracker
{
    public const double Alpha = 0.3;
    public static readonly TimeSpan DefaultReportInterval = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The longest silence that still counts as continuously connected for a source polled every
    /// <paramref name="pollInterval"/>: one poll plus a minute of slack for a slow scan. Disconnections in between
    /// are reported by the watchers right away, so a longer silence means nobody was looking.
    /// </summary>
    public static TimeSpan MaxSilenceFor(TimeSpan pollInterval) => pollInterval + TimeSpan.FromMinutes(1);

    sealed class Session
    {
        public int Level;
        public DateTimeOffset ChangedAt;
        public DateTimeOffset SeenAt;
        public bool Periodic;
        public DateTimeOffset? LastRiseAt;
        public DateTimeOffset? Until;
    }

    // Sessions are per device *and* source, so interleaved Windows/Buds readings never look like rises.
    readonly Dictionary<(string Key, string Source), Session> _sessions = new();
    readonly Dictionary<string, DeviceChargeStats> _stats;

    /// <param name="maxSilence">See <see cref="MaxSilence"/>; defaults to <see cref="MaxSilenceFor"/> a 5-minute poll.</param>
    public ChargeTracker(IReadOnlyDictionary<string, DeviceChargeStats>? learned = null, TimeSpan? maxSilence = null)
    {
        _stats = learned?.ToDictionary(kv => kv.Key, kv => kv.Value) ?? new();
        MaxSilence = maxSilence ?? MaxSilenceFor(TimeSpan.FromMinutes(5));
    }

    /// <summary>How long a periodic source may go without seeing a device before its connection counts as broken.</summary>
    public TimeSpan MaxSilence { get; }

    public IReadOnlyDictionary<string, DeviceChargeStats> Stats => _stats;

    /// <summary>Raised when learned stats change, so they can be saved.</summary>
    public event Action? StatsChanged;

    /// <summary>2× at 90–100 %, 0.1 less per 10 % band below (1.1× at 0–9 %): charging slows as it fills.</summary>
    public static double Tolerance(int level) =>
        level >= 90 ? 2.0 : (11 + Math.Max(0, level) / 10) / 10.0;

    /// <param name="periodic">
    /// The source reports levels on its own schedule, so the gap between changes teaches its report interval, and
    /// a gap between sightings longer than <see cref="MaxSilence"/> breaks the connection. Push sources stay quiet
    /// while nothing changes, so only a disconnection (<see cref="Forget"/>) breaks theirs.
    /// </param>
    public void Observe(string key, string source, int level, DateTimeOffset at, bool periodic = true)
    {
        if (!_sessions.TryGetValue((key, source), out var session) || periodic && at - session.SeenAt > MaxSilence)
        {
            _sessions[(key, source)] = new Session { Level = level, ChangedAt = at, SeenAt = at, Periodic = periodic };
            return;
        }
        session.SeenAt = at;
        session.Periodic = periodic;
        if (level == session.Level) return;

        var before = _stats.GetValueOrDefault(key) ?? new DeviceChargeStats(null, null, null);
        var stats = before;
        if (periodic)
            stats = stats with { ReportIntervalMinutes = Ema(stats.ReportIntervalMinutes, (at - session.ChangedAt).TotalMinutes) };

        if (level > session.Level)
        {
            int step = level - session.Level;
            if (session.LastRiseAt is DateTimeOffset previousRise)
                stats = stats with
                {
                    MinutesPerPercent = Ema(stats.MinutesPerPercent, (at - previousRise).TotalMinutes / step),
                    LastStep = step,
                };
            double expectedMinutes = stats.MinutesPerPercent is double perPercent
                ? perPercent * step
                : before.ReportIntervalMinutes ?? DefaultReportInterval.TotalMinutes;
            session.LastRiseAt = at;
            session.Until = at + TimeSpan.FromMinutes(expectedMinutes * Tolerance(level));
        }
        else
        {
            session.LastRiseAt = null;
            session.Until = null;
        }

        session.Level = level;
        session.ChangedAt = at;
        if (stats != before)
        {
            _stats[key] = stats;
            StatsChanged?.Invoke();
        }
    }

    public bool IsCharging(string key, DateTimeOffset now) => ChargingUntil(key) is DateTimeOffset until && now < until;

    public DateTimeOffset? ChargingUntil(string key) =>
        _sessions.Where(s => s.Key.Key == key && s.Value.Until is not null)
                 .Select(s => s.Value.Periodic && s.Value.SeenAt + MaxSilence < s.Value.Until
                     ? s.Value.SeenAt + MaxSilence
                     : s.Value.Until)
                 .Max();

    /// <summary>Device disconnected: drop the in-progress session, keep what was learned.</summary>
    public void Forget(string key)
    {
        foreach (var id in _sessions.Keys.Where(k => k.Key == key).ToList())
            _sessions.Remove(id);
    }

    static double Ema(double? previous, double sample) =>
        previous is double p ? Alpha * sample + (1 - Alpha) * p : sample;
}
