using MatNote.Hosting;

namespace MatNote.Services;

/// <summary>Dates are kept in UTC and shown in a time zone: the formatting, once for MatNote's pages (<see cref="Clock"/>) and a host's own pages.</summary>
public abstract class ZoneClock
{
    public abstract TimeZoneInfo Zone { get; }

    public DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    public DateTime ToUtc(DateTime local) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Zone);

    public string Format(DateTime? utc) => utc is null ? string.Empty : ToLocal(utc.Value).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public string FormatDate(DateTime? utc) => utc is null ? string.Empty : ToLocal(utc.Value).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>The clock of MatNote's pages: the zone the host names (<see cref="INoteHost.TimeZone"/>; the standalone MatNote: its System page).</summary>
public sealed class Clock(INoteHost host) : ZoneClock
{
    public override TimeZoneInfo Zone => host.TimeZone;
}
