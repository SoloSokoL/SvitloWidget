using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SvitloWidget.Core.Models;

namespace SvitloWidget.App.Views;

public sealed class ProfileItem(ScheduleProfile model, Action save) : INotifyPropertyChanged
{
    public ScheduleProfile Model => model;
    public string Name { get => model.Name; set { if (string.IsNullOrWhiteSpace(value)) return; model.Name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); save(); } }
    public string Icon { get => model.Icon; set { model.Icon = value; PropertyChanged?.Invoke(this, new(nameof(Icon))); save(); } }
    public IReadOnlyList<OutageSlot>? Outages { get; private set; }
    public string Summary { get; private set; } = "Завантаження…";
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Today => Hours(0);
    public string Tomorrow => Hours(1);
    public bool HasTomorrow => Outages?.Any(o => o.End.LocalDateTime > DateTime.Today.AddDays(1)) == true;
    public string Next => Outages?.Where(o => o.Start > DateTimeOffset.Now).OrderBy(o => o.Start).FirstOrDefault() is { } o
        ? o.Start.LocalDateTime.ToString(o.Start.LocalDateTime.Date == DateTime.Today ? "HH:mm" : "dd.MM HH:mm") : "—";

    private string Hours(int offset)
    {
        var day = DateTime.Today.AddDays(offset);
        var hours = Outages?.Sum(o => Math.Max(0, (Min(o.End.LocalDateTime, day.AddDays(1)) - Max(o.Start.LocalDateTime, day)).TotalHours)) ?? 0;
        return hours > 0 ? $"{hours:0.#} год" : "—";
    }

    public void Show(ScheduleSnapshot s)
    {
        var day = DateTime.Today;
        Outages = s.Outages;
        var hours = s.Outages.Sum(o => Math.Max(0, (Min(o.End.LocalDateTime, day.AddDays(1)) - Max(o.Start.LocalDateTime, day)).TotalHours));
        Summary = $"Черга {model.Group}: " + (s.IsEmergencyActive ? "аварійні відключення" : $"без світла сьогодні {hours:0.#} год");
        PropertyChanged?.Invoke(this, new(null));
    }

    public void Fail() { Summary = "Не вдалося завантажити"; PropertyChanged?.Invoke(this, new(null)); }
    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
}

/// <summary>Today's table: a row per schedule, a column per hour, half-hour precision.</summary>
public sealed class OutageTable : FrameworkElement
{
    private const double Header = 18, Row = 34;
    private static readonly Brush Off = new SolidColorBrush(Color.FromArgb(0x55, 0x80, 0x80, 0x80));
    private static readonly Brush On = new SolidColorBrush(Color.FromArgb(0x2E, 0x22, 0xC5, 0x5E));
    public int Day { get; set; } // 0 = today, 1 = tomorrow
    private static readonly Geometry Bolt = Geometry.Parse("M7,0 L2,8 L5.5,8 L4,14 L10,5 L6.5,5 L9,0 Z");

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(IReadOnlyList<ProfileItem>), typeof(OutageTable),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));
    public IReadOnlyList<ProfileItem>? Rows { get => (IReadOnlyList<ProfileItem>?)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 680 : available.Width, Header + Row * (Rows?.Count ?? 0));

    protected override void OnRender(DrawingContext dc)
    {
        var rows = Rows ?? [];
        var fg = (Brush)GetValue(System.Windows.Documents.TextElement.ForegroundProperty);
        var cell = ActualWidth / 24;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (var r = 0; r < rows.Count; r++)
        {
            var y = Header + r * Row;
            for (var h = 0; h < 24; h++)
            {
                var x = h * cell;
                if (r == 0)
                {
                    var label = new FormattedText($"{h:00}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 10, fg, dpi);
                    dc.DrawText(label, new Point(x + (cell - label.Width) / 2, 1));
                }

                var first = IsOff(rows[r], Day * 1440 + h * 60 + 15);
                var second = IsOff(rows[r], Day * 1440 + h * 60 + 45);
                var box = new Rect(x + 1, y, Math.Max(0, cell - 2), Row - 4);
                dc.DrawRoundedRectangle(On, null, box, 5, 5);
                if (first || second)
                {
                    var half = first && second ? box : new Rect(first ? box.X : box.X + box.Width / 2, y, box.Width / 2, box.Height);
                    dc.DrawRoundedRectangle(Off, null, half, 4, 4);
                    dc.PushTransform(new TranslateTransform(x + cell / 2 - 6, y + 8));
                    dc.DrawGeometry(first && second ? fg : Brushes.Goldenrod, null, Bolt);
                    dc.DrawLine(new Pen(fg, 1.5), new Point(1, 1), new Point(11, 13));
                    dc.Pop();
                }

                if (Day == 0 && h == DateTime.Now.Hour)
                    dc.DrawRoundedRectangle(null, new Pen(Brushes.Goldenrod, 2), box, 5, 5);
            }
        }
    }

    private static bool IsOff(ProfileItem item, int minute)
    {
        var at = DateTime.Today.AddMinutes(minute);
        return item.Outages?.Any(o => o.Start.LocalDateTime <= at && at < o.End.LocalDateTime) == true;
    }
}
