using Jarvis.Core;
using Xunit;

namespace Jarvis.Tests;

public class SoundsTests : IDisposable
{
    readonly Bench _b = new(); // Thursday 24 December 2026, 19:00
    public void Dispose() => _b.Dispose();

    [Theory]
    [InlineData("Jim at 6.", "Gym at 6.")]
    [InlineData("Jäm klockan sex.", "Gym klockan sex.")]
    [InlineData("Move Jim to 7.", "Move Gym to 7.")]
    [InlineData("Cancel Jim.", "Cancel Gym.")]
    [InlineData("Push Jim by an hour.", "Push Gym by an hour.")]
    [InlineData("Dentist on Tuesday at 3 and Jim at 6.", "Dentist on Tuesday at 3 and Gym at 6.")]
    [InlineData("Hifs at 8 tonight.", "Hifz at 8 tonight.")]
    [InlineData("Move Sabak to 9.", "Move Sabaq to 9.")] // only my calendar knows that one
    // Jim can be a person too.
    [InlineData("Call Jim at 6.", "Call Jim at 6.")]
    [InlineData("Lunch with Jim tomorrow at 12.", "Lunch with Jim tomorrow at 12.")]
    [InlineData("Remind me to text Jim at 6.", "Remind me to text Jim at 6.")]
    // And nothing else changes.
    [InlineData("Fast tomorrow.", "Fast tomorrow.")] // not a "fest"
    [InlineData("Meeting at 3.", "Meeting at 3.")]
    [InlineData("What do I have on Monday?", "What do I have on Monday?")]
    [InlineData("I learned today that magma is melted rock.", "I learned today that magma is melted rock.")]
    [InlineData("", "")]
    public async Task Puts_right_what_sounds_the_same(string heard, string said)
    {
        _b.Cal.Put("Sabaq", new(2026, 12, 20, 20, 0, 0));
        Assert.Equal(said, await _b.Jarvis.HeardAsync(heard));
        Assert.Empty(_b.Ai.Asked);
    }

    [Fact]
    public async Task Leaves_Jim_alone_when_Jim_is_in_my_calendar()
    {
        _b.Cal.Put("Lunch with Jim", new(2026, 12, 28, 12, 0, 0));
        Assert.Equal("Cancel Jim.", await _b.Jarvis.HeardAsync("Cancel Jim."));
    }

    [Fact]
    public async Task Knows_the_usual_words_without_a_calendar()
    {
        _b.Cal.Down = true;
        Assert.Equal("Gym at 6.", await _b.Jarvis.HeardAsync("Jim at 6."));
    }

    [Theory]
    [InlineData("Vad har jag på måndag? Vad har jag på måndag?", "Vad har jag på måndag?")]
    [InlineData("Add milk to my list. Add milk to my list. Thanks.", "Add milk to my list. Thanks.")]
    [InlineData("Call mum. Call dad.", "Call mum. Call dad.")]
    [InlineData("Yes. Yes.", "Yes. Yes.")]
    public void Drops_a_sentence_that_is_there_twice(string heard, string said) => Assert.Equal(said, Ear.Clean(heard));
}
