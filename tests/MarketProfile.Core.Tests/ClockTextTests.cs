using MarketProfile.Core;
using Xunit;

namespace MarketProfile.Core.Tests;

public class ClockTextTests
{
    [Theory]
    [InlineData("09:30", "09:30")]
    [InlineData("9:30", "09:30")]
    [InlineData(" 9.30 ", "09:30")]
    [InlineData("9,30", "09:30")]
    [InlineData("9 30", "09:30")]
    [InlineData("930", "09:30")]
    [InlineData("0930", "09:30")]
    [InlineData("1530", "15:30")]
    [InlineData("9", "09:00")]
    [InlineData("15", "15:00")]
    [InlineData("0:00", "00:00")]
    [InlineData("23:59", "23:59")]
    public void Zwykłe_zapisy_godziny_są_przyjmowane(string text, string expected)
    {
        Assert.True(ClockText.TryParse(text, out var time));
        Assert.Equal(expected, ClockText.Format(time));
        Assert.Equal(expected, ClockText.Normalize(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("24:00")]
    [InlineData("25")]
    [InlineData("9:75")]
    [InlineData("975")]
    [InlineData("9:3")]
    [InlineData("9:")]
    [InlineData(":30")]
    [InlineData("-9:30")]
    [InlineData("9:30:15")]
    [InlineData("09300")]
    [InlineData("rano")]
    public void Błędna_godzina_jest_odrzucana(string? text)
    {
        Assert.False(ClockText.TryParse(text, out _));
        Assert.Equal(text ?? string.Empty, ClockText.Normalize(text));
    }
}
