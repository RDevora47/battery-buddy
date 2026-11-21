using BatteryBuddy.Devices;
using BatteryBuddy.Backend;

namespace BatteryBuddy.Tests;

public class ChargeTrackerTests
{
    const string Key = "mx master 3s";
    const string Windows = "windows";

    static DateTimeOffset At(double minutes) => TestReadings.T0.AddMinutes(minutes);

    // The pace tests below space readings freely; continuity has its own tests.
    static ChargeTracker Tracker(IReadOnlyDictionary<string, DeviceChargeStats>? learned = null) =>
        new(learned, maxSilence: TimeSpan.FromDays(1));

    [Theory]
    [InlineData(100, 2.0)]
    [InlineData(95, 2.0)]
    [InlineData(90, 2.0)]
    [InlineData(89, 1.9)]
    [InlineData(55, 1.6)]
    [InlineData(5, 1.1)]
    public void Tolerance_grows_with_charge(int level, double expected) =>
        Assert.Equal(expected, ChargeTracker.Tolerance(level), 3);

    [Fact]
    public void First_rise_without_history_waits_five_minutes_times_tolerance()
    {
        var tracker = Tracker();
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 55, At(3));
        // 5 min × 1.6 (55 %) = 8 min after the rise.
        Assert.Equal(At(11), tracker.ChargingUntil(Key));
        Assert.True(tracker.IsCharging(Key, At(10.9)));
        Assert.False(tracker.IsCharging(Key, At(11.1)));
    }

    [Fact]
    public void First_rise_uses_the_learned_report_interval()
    {
        var tracker = Tracker(new Dictionary<string, DeviceChargeStats>
        {
            [Key] = new(MinutesPerPercent: null, LastStep: null, ReportIntervalMinutes: 2),
        });
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 55, At(3));
        Assert.Equal(At(3 + 2 * 1.6), tracker.ChargingUntil(Key));
    }

    [Fact]
    public void Consecutive_rises_learn_minutes_per_percent_and_step()
    {
        var tracker = Tracker();
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 55, At(10));
        tracker.Observe(Key, Windows, 60, At(20));   // 10 min for 5 % → 2 min per 1 %
        var stats = tracker.Stats[Key];
        Assert.Equal(2, stats.MinutesPerPercent!.Value, 3);
        Assert.Equal(5, stats.LastStep);
        // 2 min/% × 5 % × 1.7 (60 %) = 17 min.
        Assert.Equal(At(37), tracker.ChargingUntil(Key));
    }

    [Fact]
    public void Minutes_per_percent_is_an_exponential_average()
    {
        var tracker = Tracker();
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 55, At(10));
        tracker.Observe(Key, Windows, 60, At(20));   // sample 2
        tracker.Observe(Key, Windows, 65, At(40));   // sample 4 → 0.3·4 + 0.7·2 = 2.6
        Assert.Equal(2.6, tracker.Stats[Key].MinutesPerPercent!.Value, 3);
    }

    [Fact]
    public void Report_interval_is_learned_from_any_windows_change()
    {
        var tracker = Tracker();
        tracker.Observe(Key, Windows, 60, At(0));
        tracker.Observe(Key, Windows, 59, At(4));
        tracker.Observe(Key, Windows, 58, At(8));
        Assert.Equal(4, tracker.Stats[Key].ReportIntervalMinutes!.Value, 3);
    }

    [Fact]
    public void Unchanged_reports_do_not_count_as_report_intervals()
    {
        var tracker = Tracker();
        tracker.Observe(Key, Windows, 60, At(0));
        tracker.Observe(Key, Windows, 60, At(5));   // poll, same value
        tracker.Observe(Key, Windows, 59, At(12));
        Assert.Equal(12, tracker.Stats[Key].ReportIntervalMinutes!.Value, 3);
    }

    [Fact]
    public void A_drop_stops_charging()
    {
        var tracker = Tracker();
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 55, At(3));
        tracker.Observe(Key, Windows, 54, At(4));
        Assert.False(tracker.IsCharging(Key, At(4)));
        Assert.Null(tracker.ChargingUntil(Key));
    }

    [Fact]
    public void Switching_sources_is_not_a_rise()
    {
        var tracker = Tracker();
        tracker.Observe(Key, Windows, 80, At(0));
        tracker.Observe(Key, "galaxy-buds", 82, At(1));
        Assert.False(tracker.IsCharging(Key, At(1)));
    }

    [Fact]
    public void Forget_clears_the_session_but_keeps_learned_stats()
    {
        var tracker = Tracker();
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 55, At(10));
        tracker.Observe(Key, Windows, 60, At(20));
        tracker.Forget(Key);
        Assert.False(tracker.IsCharging(Key, At(21)));
        Assert.NotNull(tracker.Stats[Key].MinutesPerPercent);
        tracker.Observe(Key, Windows, 70, At(60));   // no previous level after Forget → not a rise
        Assert.False(tracker.IsCharging(Key, At(60)));
    }

    [Fact]
    public void Max_silence_is_one_poll_interval_plus_a_minute() =>
        Assert.Equal(TimeSpan.FromMinutes(6), ChargeTracker.MaxSilenceFor(TimeSpan.FromMinutes(5)));

    [Fact]
    public void A_rise_after_a_gap_in_sightings_is_not_charging()
    {
        // Seen at 10:00, unseen at 10:05 (asleep, app closed, out of range), back higher at 10:10.
        var tracker = new ChargeTracker();
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 60, At(10));
        Assert.False(tracker.IsCharging(Key, At(10)));
        Assert.Null(tracker.ChargingUntil(Key));
    }

    [Fact]
    public void A_gap_restarts_from_the_new_level()
    {
        var tracker = new ChargeTracker();
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 60, At(10));   // after the gap: just the new baseline
        tracker.Observe(Key, Windows, 61, At(15));
        Assert.True(tracker.IsCharging(Key, At(15)));
    }

    [Fact]
    public void A_gap_teaches_nothing()
    {
        var tracker = new ChargeTracker();
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 55, At(5));
        tracker.Observe(Key, Windows, 70, At(30));   // a rise across a gap is no pace sample
        var stats = tracker.Stats[Key];
        Assert.Null(stats.MinutesPerPercent);
        Assert.Equal(5, stats.ReportIntervalMinutes!.Value, 3);
    }

    [Fact]
    public void Unchanged_polls_keep_the_connection_continuous()
    {
        var tracker = new ChargeTracker();
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 50, At(5));
        tracker.Observe(Key, Windows, 50, At(10));
        tracker.Observe(Key, Windows, 52, At(15));
        Assert.True(tracker.IsCharging(Key, At(15)));
    }

    [Fact]
    public void Charging_lapses_once_the_device_goes_unseen()
    {
        var tracker = new ChargeTracker(new Dictionary<string, DeviceChargeStats>
        {
            [Key] = new(MinutesPerPercent: null, LastStep: null, ReportIntervalMinutes: 20),
        });
        tracker.Observe(Key, Windows, 50, At(0));
        tracker.Observe(Key, Windows, 51, At(5));    // expects the next rise ~32 min later…
        Assert.Equal(At(11), tracker.ChargingUntil(Key));   // …but only while it keeps being seen
        tracker.Observe(Key, Windows, 51, At(10));
        Assert.Equal(At(16), tracker.ChargingUntil(Key));
    }

    [Fact]
    public void Push_sources_are_not_held_to_the_poll_pace()
    {
        var tracker = new ChargeTracker();
        tracker.Observe(Key, "galaxy-buds", 50, At(0), periodic: false);
        tracker.Observe(Key, "galaxy-buds", 55, At(30), periodic: false);
        Assert.True(tracker.IsCharging(Key, At(30)));
    }
}

public class RegistryChargingTests
{
    readonly DeviceRegistry _registry = new(new ChargeTracker(maxSilence: TimeSpan.FromDays(1)));
    readonly List<DeviceChange> _changes = new();

    public RegistryChargingTests() => _registry.Changed += (_, c) => _changes.Add(c);

    static DeviceReading Mouse(int battery, double minutes) =>
        TestReadings.Make("MX Master 3S", DeviceKind.Mouse, battery: battery, at: TestReadings.T0.AddMinutes(minutes));

    [Fact]
    public void Rising_battery_marks_the_device_charging()
    {
        _registry.Apply("windows", new[] { Mouse(50, 0) });
        _registry.Apply("windows", new[] { Mouse(55, 3) });
        Assert.True(Assert.Single(_changes[1].Updated).IsCharging);
        Assert.Equal(TestReadings.T0.AddMinutes(11), _registry.NextChargeExpiry(TestReadings.T0.AddMinutes(3)));
    }

    [Fact]
    public void Refresh_after_expiry_clears_charging_and_reports_it()
    {
        _registry.Apply("windows", new[] { Mouse(50, 0) });
        _registry.Apply("windows", new[] { Mouse(55, 3) });
        _registry.Refresh(TestReadings.T0.AddMinutes(12));
        Assert.False(Assert.Single(_changes[2].Updated).IsCharging);
        Assert.Null(_registry.NextChargeExpiry(TestReadings.T0.AddMinutes(12)));
    }

    [Theory]
    [InlineData(true)]    // reported as disconnected
    [InlineData(false)]   // dropped from the snapshot
    public void A_disconnect_restarts_from_the_level_it_comes_back_with(bool reported)
    {
        // Gaps well under MaxSilence: only the disconnect (the one that plays the ploof) can break the connection.
        var registry = new DeviceRegistry();
        registry.Apply("windows", new[] { Mouse(50, 0) });
        registry.Apply("windows", reported
            ? new[] { TestReadings.Make("MX Master 3S", DeviceKind.Mouse, connected: false, battery: 50, at: TestReadings.T0.AddMinutes(1)) }
            : Array.Empty<DeviceReading>());
        registry.Apply("windows", new[] { Mouse(60, 2) });
        Assert.False(Assert.Single(registry.Connected).IsCharging);
        registry.Apply("windows", new[] { Mouse(61, 4) });
        Assert.True(Assert.Single(registry.Connected).IsCharging);
    }

    [Fact]
    public void Buds_out_of_their_case_never_charge_even_when_the_level_rises()
    {
        DeviceReading Buds(int level, double minutes) =>
            TestReadings.Make("Buds", DeviceKind.Earbuds, at: TestReadings.T0.AddMinutes(minutes), source: "galaxy-buds",
                detail: new BudsDetail(level, level, 90, LeftWorn: true, RightWorn: true));
        _registry.Apply("galaxy-buds", new[] { Buds(50, 0) });
        _registry.Apply("galaxy-buds", new[] { Buds(55, 1) });
        Assert.False(Assert.Single(_registry.Connected).IsCharging);
        Assert.Null(_registry.NextChargeExpiry(TestReadings.T0.AddMinutes(1)));
    }

    [Fact]
    public void Buds_taken_out_of_their_case_stop_charging_at_once()
    {
        DeviceReading Buds(int level, double minutes, bool inCase) =>
            TestReadings.Make("Buds", DeviceKind.Earbuds, at: TestReadings.T0.AddMinutes(minutes), source: "galaxy-buds",
                detail: new BudsDetail(level, level, 90, false, false, LeftInCase: inCase, RightInCase: inCase));
        _registry.Apply("galaxy-buds", new[] { Buds(50, 0, inCase: true) });
        _registry.Apply("galaxy-buds", new[] { Buds(60, 5, inCase: true) });   // a real rise: inference would hold it ~10 min
        _registry.Apply("galaxy-buds", new[] { Buds(60, 6, inCase: false) });
        Assert.False(Assert.Single(_registry.Connected).IsCharging);
    }

    [Fact]
    public void Buds_in_case_are_charging()
    {
        var buds = TestReadings.Make("Buds", DeviceKind.Earbuds,
            detail: new BudsDetail(40, 60, 90, false, false, LeftInCase: true), source: "galaxy-buds");
        _registry.Apply("galaxy-buds", new[] { buds });
        Assert.True(Assert.Single(_registry.Connected).IsCharging);
    }
}

public class ChargeExpiryTests
{
    [Fact]
    public void A_source_reported_charge_never_waits_on_a_past_expiry()
    {
        var registry = new DeviceRegistry();
        DeviceReading Mouse(int battery, double minutes) =>
            TestReadings.Make("MX Master 3S", DeviceKind.Mouse, battery: battery, at: TestReadings.T0.AddMinutes(minutes), source: "logitech")
                with { ChargingKnown = true, IsCharging = true };
        registry.Apply("logitech", new[] { Mouse(50, 0) });
        registry.Apply("logitech", new[] { Mouse(51, 1) });
        Assert.Null(registry.NextChargeExpiry(TestReadings.T0.AddHours(1)));
    }

    [Fact]
    public void Buds_charging_in_their_case_never_wait_on_a_past_expiry()
    {
        var registry = new DeviceRegistry();
        DeviceReading Buds(int left, double minutes) =>
            TestReadings.Make("Buds", DeviceKind.Earbuds, at: TestReadings.T0.AddMinutes(minutes), source: "galaxy-buds",
                detail: new BudsDetail(left, 60, 90, false, false, LeftInCase: true, RightInCase: true));
        registry.Apply("galaxy-buds", new[] { Buds(50, 0) });
        registry.Apply("galaxy-buds", new[] { Buds(55, 1) });
        var later = TestReadings.T0.AddHours(1);
        registry.Refresh(later);
        Assert.True(registry.Connected.Single().IsCharging);
        Assert.Null(registry.NextChargeExpiry(later));
    }
}
