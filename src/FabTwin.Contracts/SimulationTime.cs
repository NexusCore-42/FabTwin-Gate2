using System.Text.Json.Serialization;

namespace FabTwin.Contracts;

public readonly record struct SimTime : IComparable<SimTime>
{
    [JsonConstructor]
    public SimTime(long microseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(microseconds);
        Microseconds = microseconds;
    }

    public long Microseconds { get; }
    public int CompareTo(SimTime other) => Microseconds.CompareTo(other.Microseconds);
    public static SimTime operator +(SimTime time, SimDuration duration) =>
        new(checked(time.Microseconds + duration.Microseconds));
    public static bool operator <(SimTime left, SimTime right) => left.CompareTo(right) < 0;
    public static bool operator >(SimTime left, SimTime right) => left.CompareTo(right) > 0;
    public static bool operator <=(SimTime left, SimTime right) => left.CompareTo(right) <= 0;
    public static bool operator >=(SimTime left, SimTime right) => left.CompareTo(right) >= 0;
}

public readonly record struct SimDuration
{
    [JsonConstructor]
    public SimDuration(long microseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(microseconds);
        Microseconds = microseconds;
    }

    public long Microseconds { get; }

    public static SimDuration FromTimeSpan(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        long microseconds = Math.DivRem(duration.Ticks, TimeSpan.TicksPerMicrosecond, out long remainder);
        return new(microseconds + (remainder == 0 ? 0 : 1));
    }
}

public enum EventPhase
{
    Completion,
    Availability,
    Domain
}

public readonly record struct EventKey(SimTime Time, int Delta, EventPhase Phase, long Sequence)
    : IComparable<EventKey>
{
    public int CompareTo(EventKey other)
    {
        int comparison = Time.CompareTo(other.Time);
        if (comparison != 0)
            return comparison;

        comparison = Delta.CompareTo(other.Delta);
        if (comparison != 0)
            return comparison;

        comparison = Phase.CompareTo(other.Phase);
        return comparison != 0 ? comparison : Sequence.CompareTo(other.Sequence);
    }
}
