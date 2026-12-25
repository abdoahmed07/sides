using Jarvis.Core;

namespace Jarvis.Tests;

public class DaysTests
{
    [Theory]
    [InlineData("today", "2026-12-24")]
    [InlineData("tomorrow", "2026-12-25")]
    [InlineData("the day after tomorrow", "2026-12-26")]
    [InlineData("i övermorgon", "2026-12-26")]
    [InlineData("friday", "2026-12-25")]
    [InlineData("thursday", "2026-12-31")] // today is one, so the next
    [InlineData("next thursday", "2026-12-31")]
    [InlineData("next friday", "2027-01-01")]
    [InlineData("nästa måndag", "2026-12-28")]
    [InlineData("in 3 days", "2026-12-27")]
    [InlineData("om två veckor", null)] // words for numbers are read before this
    [InlineData("7 january", "2027-01-07")]
    [InlineData("january 7th", "2027-01-07")]
    [InlineData("den 7:e januari", "2027-01-07")]
    [InlineData("24 december", "2026-12-24")]
    [InlineData("23 december", "2027-12-23")]
    [InlineData("7/1", "2027-01-07")]
    [InlineData("the 28th", "2026-12-28")]
    [InlineData("31", "2026-12-31")]
    [InlineData("29 february", "2028-02-29")]
    [InlineData("2027-03-18", "2027-03-18")]
    [InlineData("new year's eve", "2026-12-31")]
    [InlineData("nyårsdagen", "2027-01-01")]
    [InlineData("31 february", null)]
    [InlineData("whenever", null)]
    [InlineData(null, null)]
    public void Finds_the_day(string? words, string? expected) =>
        Assert.Equal(expected, Days.Read(words, new(2026, 12, 24)) is { } d ? $"{d.From:yyyy-MM-dd}" : null);

    [Theory]
    [InlineData("this week", "24/12-27/12")]
    [InlineData("next week", "28/12-3/1")]
    [InlineData("the weekend", "26/12-27/12")]
    [InlineData("next month", "1/1-31/1")]
    [InlineData("january", "1/1-31/1")]
    [InlineData("11 january to 16 january", "11/1-16/1")]
    public void Finds_a_stretch_of_days(string words, string expected)
    {
        var (from, to) = Days.Read(words, new(2026, 12, 24))!.Value;
        Assert.Equal(expected, $"{from:d'/'M}-{to:d'/'M}");
    }

    [Theory]
    [InlineData("14:30", "at 14:30", "14:30")]
    [InlineData("02:00", "dentist at 2", "14:00")] // what the AI makes of "at 2"
    [InlineData("05:00", "at 5 in the morning", "05:00")]
    [InlineData("08:00", "at 8 tonight", "20:00")]
    [InlineData("8 pm", "at 8 pm", "20:00")]
    [InlineData("12 am", "at 12 am", "00:00")]
    [InlineData("evening", "in the evening", "19:00")]
    [InlineData("25:00", "", null)]
    public void Reads_the_clock(string words, string said, string? expected) => Assert.Equal(expected, Times.Read(words, said)?.ToString("HH:mm"));
}
