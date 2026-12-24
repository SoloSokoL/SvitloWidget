using System.Windows.Media;
using SvitloWidget.Core.Models;

namespace SvitloWidget.App.Tray;

/// <summary>
/// Single source of truth for status colours.
/// While power is on: green when 2+ hours remain before the outage, then smoothly
/// green -> amber (1h) -> red (0) as the outage gets closer.
/// </summary>
internal static class StatusPalette
{
    private static readonly Color Green = Color.FromRgb(0x16, 0xA3, 0x4A);
    private static readonly Color Amber = Color.FromRgb(0xEA, 0xB3, 0x08);
    private static readonly Color Red = Color.FromRgb(0xDC, 0x26, 0x26);
    private static readonly Color Orange = Color.FromRgb(0xEA, 0x58, 0x0C);
    private static readonly Color Gray = Color.FromRgb(0x6B, 0x72, 0x80);

    public static Color For(PowerStatusSnapshot status)
    {
        switch (status.Kind)
        {
            case PowerStatusKind.NoData:
                return Gray;
            case PowerStatusKind.EmergencyOutage:
                return Orange;
            case PowerStatusKind.PowerOff:
                return Red;
        }

        if (status.TimeUntilNextChange is not { } left)
        {
            return Green;
        }

        var hours = left.TotalHours;
        if (hours >= 2)
        {
            return Green;
        }

        if (hours <= 0)
        {
            return Red;
        }

        return hours >= 1
            ? Lerp(Amber, Green, hours - 1)
            : Lerp(Red, Amber, hours);
    }

    private static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + ((b.R - a.R) * t)),
        (byte)Math.Round(a.G + ((b.G - a.G) * t)),
        (byte)Math.Round(a.B + ((b.B - a.B) * t)));
}
