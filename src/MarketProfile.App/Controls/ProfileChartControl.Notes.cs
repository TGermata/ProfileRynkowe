using System.Windows;
using System.Windows.Media;
using MarketProfile.App.Settings;
using MarketProfile.Core;

namespace MarketProfile.App.Controls;

/// <summary>
/// Opisy analizy na profilach dziennych (włączane osobno w menu „Wyświetlanie”):
///  - znaczniki punktów charakterystycznych: HB (halfback), S (SETTLE – Close sesji albo wpis ręczny, przerywany),
///    PBL / PBH (PULLBACK LOW / HIGH dnia trendowego),
///  - ONH / ONL / ONPOC – High, Low i POC poprzedzającej sesji nocnej: na ostatnim dniu, na wszystkich dniach albo wcale,
///  - pod profilem tabela: wartość / dzień trendowy, otwarcie i luka (GAP) względem poprzedniego dnia, inwentarz.
/// Open i Close mają osobne strzałki (menu „Wyświetlanie” → Profil).
/// </summary>
public sealed partial class ProfileChartControl
{
    public static readonly DependencyProperty ProfileNotesProperty = DependencyProperty.Register(
        nameof(ProfileNotes), typeof(IReadOnlyList<ProfileStats>), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((ProfileChartControl)d)._notesByProfile = null));

    public static readonly DependencyProperty NotesStyleProperty = DependencyProperty.Register(
        nameof(NotesStyle), typeof(ChartNotesStyle), typeof(ProfileChartControl),
        new FrameworkPropertyMetadata(new ChartNotesStyle(), FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush HalfbackBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xB8, 0xC0, 0xCC)));
    private static readonly Brush SettleBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xF2, 0xB8, 0x32)));
    private static readonly Brush OvernightBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xB0, 0x8C, 0xF0)));
    private static readonly Brush PullbackBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x45)));
    private static readonly Brush NoteTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xD8, 0xDC, 0xE2)));
    private static readonly Brush NoteBackBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xF8, 0x1A, 0x1E, 0x25)));
    private static readonly Brush NoteNameBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x94, 0x9D, 0xAA)));
    private static readonly Brush NoteUpBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5F, 0xD0, 0x8A)));
    private static readonly Brush NoteDownBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x7D, 0x7D)));
    private static readonly Pen NoteBorderPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x46, 0x4E, 0x5B))), 1));
    private static readonly Pen NoteRowPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x2E, 0x34, 0x3E))), 1));
    private static readonly Pen HalfbackPen = Frozen(new Pen(HalfbackBrush, 1) { DashStyle = DashStyles.Dot });
    private static readonly Pen SettlePen = Frozen(new Pen(SettleBrush, 1.5));
    private static readonly Pen ManualSettlePen = Frozen(new Pen(SettleBrush, 1.5) { DashStyle = DashStyles.Dash });
    private static readonly Pen OvernightPen = Frozen(new Pen(OvernightBrush, 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen PullbackPen = Frozen(new Pen(PullbackBrush, 1.5) { DashStyle = DashStyles.DashDot });

    private Dictionary<(string Session, DateTime Start), ProfileStats>? _notesByProfile;

    /// <summary>Parametry profili (analiza) – źródło opisów.</summary>
    public IReadOnlyList<ProfileStats>? ProfileNotes
    {
        get => (IReadOnlyList<ProfileStats>?)GetValue(ProfileNotesProperty);
        set => SetValue(ProfileNotesProperty, value);
    }

    /// <summary>Które opisy rysować.</summary>
    public ChartNotesStyle NotesStyle
    {
        get => (ChartNotesStyle)GetValue(NotesStyleProperty);
        set => SetValue(NotesStyleProperty, value);
    }

    /// <summary>Menu profilu dziennego: wpis ręczny SETTLE (data handlowa, podpowiedź = Close).</summary>
    public event Action<DateOnly, decimal>? SettleRequested;

    private ProfileStats? NotesFor(ProfileSnapshot profile)
    {
        if (ProfileNotes is not { } notes)
        {
            return null;
        }

        _notesByProfile ??= notes.GroupBy(s => (s.Session, s.SessionStart)).ToDictionary(g => g.Key, g => g.Last());
        return _notesByProfile.GetValueOrDefault((profile.Session.Name, profile.SessionStart));
    }

    /// <summary>Początek najnowszego profilu dziennego na wykresie (dla trybu „poziomy nocy tylko na ostatnim dniu”).</summary>
    private DateTime? LatestDayStart() =>
        Profiles?.Where(p => SessionNames.IsDay(p.Snapshot.Session.Name) && !p.Snapshot.IsEmpty)
            .Select(p => (DateTime?)p.Snapshot.SessionStart)
            .Max();

    /// <summary>Znaczniki i opis na kolumnie profilu dziennego (tylko ostatnia część rozbitego profilu).</summary>
    /// <param name="hasDeltaCaption">Pod profilem jest już podpis „Δ …” profilu różnicowego – tabela zaczyna się pod nim.</param>
    private void DrawProfileNotes(DrawingContext dc, ProfileSnapshot profile, double x, double width, DateTime? latestDayStart,
        bool hasDeltaCaption)
    {
        var style = NotesStyle;
        if (!SessionNames.IsDay(profile.Session.Name) || profile.PartNumber < profile.PartCount ||
            profile.IsEmpty || NotesFor(profile) is not { } stats)
        {
            return;
        }

        var left = x + OpenSpace;
        var right = x + width - Gap;
        if (right - left < 20)
        {
            return; // za wąska kolumna (duże oddalenie)
        }

        var labels = _compact > 0.45;
        void Marker(decimal? price, Pen pen, string label, Brush brush)
        {
            if (price is not { } p)
            {
                return;
            }

            var y = Math.Round(PriceToY(ToRow(p, profile.RowHeight))) + 0.5;
            dc.DrawLine(pen, new Point(left, y), new Point(right, y));
            if (labels)
            {
                var text = CreateText(label, 9, brush, UiTypeface);
                dc.DrawText(text, new Point(right - text.Width - 1, y - text.Height));
            }
        }

        var showOvernight = style.OvernightLevels == OvernightLevelsMode.AllDays ||
                            style.OvernightLevels == OvernightLevelsMode.LastDay && profile.SessionStart == latestDayStart;
        if (showOvernight)
        {
            Marker(stats.OvernightHigh, OvernightPen, "ONH", OvernightBrush);
            Marker(stats.OvernightLow, OvernightPen, "ONL", OvernightBrush);
            Marker(stats.OvernightPoc, OvernightPen, "ONPOC", OvernightBrush);
        }

        if (style.ShowHalfback)
        {
            Marker(stats.Halfback, HalfbackPen, "HB", HalfbackBrush);
        }

        if (style.ShowSettle)
        {
            var manual = stats.SettleSource == Settlement.SourceManual;
            Marker(stats.Settle, manual ? ManualSettlePen : SettlePen, manual ? "S ✎" : "S", SettleBrush);
        }

        if (style.ShowPullback)
        {
            Marker(stats.PullbackLow, PullbackPen, $"PBL {stats.PullbackLetter}", PullbackBrush);
            Marker(stats.PullbackHigh, PullbackPen, $"PBH {stats.PullbackLetter}", PullbackBrush);
        }

        if (style.ShowNoteText && labels)
        {
            DrawNoteTable(dc, profile, stats, left, right, hasDeltaCaption);
        }
    }

    /// <summary>
    /// Tabela pod profilem (<see cref="ProfileNoteTable"/>): nazwa po lewej, wartość w kolorze kierunku po prawej.
    /// W wąskiej kolumnie nazwy są skrócone; gdy i to się nie mieści – bez tabeli (ucięte wartości wprowadzałyby w błąd).
    /// </summary>
    private void DrawNoteTable(DrawingContext dc, ProfileSnapshot profile, ProfileStats stats, double left, double right, bool belowCaption)
    {
        const double padX = 6;
        const double padY = 2;

        var rows = ProfileNoteTable.Build(stats, FormatPrice);
        if (rows.Count == 0)
        {
            return;
        }

        var values = rows.Select(r => CreateText(r.Value, 11, ToneBrush(r.Tone), UiTypeface)).ToList();
        var valueWidth = values.Max(v => v.Width);

        List<FormattedText> Names(bool full) =>
            rows.Select(r => CreateText(full ? r.Name : r.ShortName, full ? 11 : 9, NoteNameBrush, UiTypeface)).ToList();
        double TableWidth(List<FormattedText> texts, double gap) => Math.Ceiling(texts.Max(n => n.Width) + gap + valueWidth + 2 * padX);

        var names = Names(full: true);
        var width = TableWidth(names, 14);
        if (width > right - left)
        {
            names = Names(full: false);
            width = TableWidth(names, 6);
            if (width > right - left)
            {
                return;
            }
        }

        var rowHeight = Math.Ceiling(values.Max(v => v.Height)) + 2 * padY;
        var height = rowHeight * rows.Count;
        var top = PriceToY(ToRow(profile.Low, profile.RowHeight)) + _rowPx / 2 + (belowCaption ? 20 : 6);
        top = Math.Round(Math.Min(top, ActualHeight - height - 4)) + 0.5;
        var x = Math.Round(left) + 0.5;

        var table = new Rect(x, top, width, height);
        _noteBoxes.Add(ToBox(table)); // opisy linii omijają tabelę
        dc.DrawRoundedRectangle(NoteBackBrush, NoteBorderPen, table, 3, 3);
        for (var i = 0; i < rows.Count; i++)
        {
            var rowTop = top + i * rowHeight;
            if (i > 0)
            {
                dc.DrawLine(NoteRowPen, new Point(x + 1, rowTop), new Point(x + width - 1, rowTop));
            }

            dc.DrawText(names[i], new Point(x + padX, rowTop + (rowHeight - names[i].Height) / 2));
            dc.DrawText(values[i], new Point(x + width - padX - values[i].Width, rowTop + (rowHeight - values[i].Height) / 2));
        }
    }

    private static Brush ToneBrush(NoteTone tone) => tone switch
    {
        NoteTone.Up => NoteUpBrush,
        NoteTone.Down => NoteDownBrush,
        _ => NoteTextBrush,
    };
}
