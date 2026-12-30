using System.Globalization;

namespace MarketProfile.Core.Tests;

/// <summary>Wiersze tabeli pod profilem dziennym.</summary>
public sealed class ProfileNoteTableTests
{
    private static readonly ProfileStats Empty = new()
    {
        Session = SessionNames.Day,
        TradingDate = new(2026, 9, 14),
        SessionStart = new(2026, 9, 14, 9, 30, 0),
        SessionEnd = new(2026, 9, 14, 16, 0, 0),
        IsComplete = true,
    };

    private static IReadOnlyList<ProfileNoteRow> Build(ProfileStats stats) =>
        ProfileNoteTable.Build(stats, p => p.ToString("0.00", CultureInfo.InvariantCulture));

    [Fact]
    public void Rows_have_a_fixed_order()
    {
        var rows = Build(Empty with
        {
            ValueMigration = ValueMigration.Lower,
            OpenVsPreviousValue = ValueLocation.BelowRange,
            Gap = -47.25m,
            Inventory = OpeningInventory.Short,
            InventorySize = -53.25m,
            InventoryCorrected = false,
        });

        Assert.Equal(
            [("Wartość", "↓ niżej"), ("Otwarcie", "pod Low"), ("GAP", "↓ −47.25"), ("Inwentarz", "↓ −53.25 ✗")],
            rows.Select(r => (r.Name, r.Value)));
        Assert.All(rows, r => Assert.Equal(NoteTone.Down, r.Tone));
    }

    [Fact]
    public void No_data_gives_no_rows() => Assert.Empty(Build(Empty));

    [Theory]
    [InlineData(ValueMigration.Higher, "↑ wyżej", NoteTone.Up)]
    [InlineData(ValueMigration.OverlappingHigher, "↗ pokr. wyżej", NoteTone.Up)]
    [InlineData(ValueMigration.OverlappingLower, "↘ pokr. niżej", NoteTone.Down)]
    [InlineData(ValueMigration.Lower, "↓ niżej", NoteTone.Down)]
    [InlineData(ValueMigration.Inside, "↔ węższa", NoteTone.Neutral)]
    [InlineData(ValueMigration.Outside, "⇕ szersza", NoteTone.Neutral)]
    [InlineData(ValueMigration.TrendDay, "pominięta (trend)", NoteTone.Neutral)]
    public void Value_row(ValueMigration migration, string value, NoteTone tone) =>
        Assert.Equal(new ProfileNoteRow("Wartość", "WART.", value, tone), Assert.Single(Build(Empty with { ValueMigration = migration })));

    [Theory]
    [InlineData(ValueLocation.AboveRange, "nad High", NoteTone.Up)]
    [InlineData(ValueLocation.AboveValue, "nad VAH", NoteTone.Up)]
    [InlineData(ValueLocation.InValue, "w VA", NoteTone.Neutral)]
    [InlineData(ValueLocation.BelowValue, "pod VAL", NoteTone.Down)]
    [InlineData(ValueLocation.BelowRange, "pod Low", NoteTone.Down)]
    public void Opening_row(ValueLocation location, string value, NoteTone tone) =>
        Assert.Equal(new ProfileNoteRow("Otwarcie", "OTW.", value, tone), Assert.Single(Build(Empty with { OpenVsPreviousValue = location })));

    [Theory]
    [InlineData(1, "↑ B–K", NoteTone.Up)]
    [InlineData(-1, "↓ B–K", NoteTone.Down)]
    public void Trend_day_replaces_the_value_row(int direction, string value, NoteTone tone)
    {
        var stats = Empty with { IsTrendDay = true, TrendDirection = direction, TrendFrom = 'B', TrendTo = 'K', ValueMigration = ValueMigration.TrendDay };

        Assert.Equal(new ProfileNoteRow("Trend", "TREND", value, tone), Assert.Single(Build(stats)));
    }

    [Fact]
    public void Gap_is_shown_only_outside_the_previous_range()
    {
        var gap = Assert.Single(Build(Empty with { OpenVsPreviousValue = ValueLocation.AboveRange, Gap = 6.25m }), r => r.Name == "GAP");
        Assert.Equal(("↑ +6.25", NoteTone.Up), (gap.Value, gap.Tone));

        Assert.DoesNotContain(Build(Empty with { OpenVsPreviousValue = ValueLocation.InValue, Gap = 6.25m }), r => r.Name == "GAP");
        Assert.DoesNotContain(Build(Empty with { OpenVsPreviousValue = ValueLocation.AboveRange, Gap = 0 }), r => r.Name == "GAP");
        Assert.DoesNotContain(Build(Empty with { OpenVsPreviousValue = ValueLocation.AboveRange }), r => r.Name == "GAP");
    }

    [Theory]
    [InlineData(true, true, "↑ +19.50 ✓C")]
    [InlineData(true, false, "↑ +19.50 ✓C")]
    [InlineData(false, true, "↑ +19.50 ✗")]
    [InlineData(false, false, "↑ +19.50 …")]
    public void Inventory_shows_its_correction_state(bool corrected, bool complete, string value)
    {
        var stats = Empty with
        {
            IsComplete = complete,
            Inventory = OpeningInventory.Long,
            InventorySize = 19.5m,
            InventoryCorrected = corrected,
            InventoryCorrectedLetter = corrected ? 'C' : null,
        };

        Assert.Equal(new ProfileNoteRow("Inwentarz", "INW.", value, NoteTone.Up), Assert.Single(Build(stats)));
        Assert.Empty(Build(stats with { Inventory = OpeningInventory.Neutral, InventorySize = 0 }));
    }
}
