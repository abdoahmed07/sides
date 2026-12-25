using System.Text;

namespace Jarvis.Core;

/// <summary>One line of an answer, sent to the page as soon as it's there.</summary>
public sealed record Line
{
    /// <summary>What it's busy with, like "Reading kia.com".</summary>
    public string? Doing { get; init; }
    /// <summary>The next piece of the answer.</summary>
    public string? Text { get; init; }
    /// <summary>Forget the text so far, the real answer is coming.</summary>
    public bool? Clear { get; init; }
    public Card? Card { get; init; }
    public string? Problem { get; init; }
    /// <summary>What I say next can take a while, so the microphone waits when I stop to think.</summary>
    public bool? Patient { get; init; }
}

/// <summary>
/// Something it did or found: event, moved, removed, reminder, thought, note, site or mark. Agenda is a
/// list of times, sources the pages an answer came from, choices the answers I can tap, and sorted a
/// list of cards: everything I had on my mind.
/// </summary>
public sealed record Card(string Kind)
{
    public string? Title { get; init; }
    public string? Sub { get; init; }
    public string? Url { get; init; }
    public long? Undo { get; init; }
    public IReadOnlyList<object>? Items { get; init; }
    /// <summary>True when the first choice does something, so it stands out.</summary>
    public bool? Confirm { get; init; }

    public static Card Choices(IEnumerable<string> items, bool confirm = false) => new("choices") { Items = [.. items], Confirm = confirm ? true : null };
    public static Card Agenda(IEnumerable<AgendaLine> items) => new("agenda") { Items = [.. items] };
    public static Card Sorted(IEnumerable<Card> items) => new("sorted") { Items = [.. items] };
    public static Card Sources(IEnumerable<Source> items) => new("sources") { Items = [.. items] };
}

/// <summary>One line in a list of times. With Day set it's a heading.</summary>
public sealed record AgendaLine(string? When, string? Title, string? Sub = null, bool Past = false, string? Day = null);

/// <summary>The answer to one message, piece by piece.</summary>
public sealed class Reply(Func<Line, Task> send)
{
    readonly StringBuilder _said = new();
    string _between = "";

    /// <summary>Everything said, cards included, to remember for the next message.</summary>
    public string Said => _said.ToString().Trim();

    /// <summary>What it warned me about, like something else at the same time.</summary>
    public string? Warned { get; private set; }

    /// <summary>The next thing I asked for starts on a new line.</summary>
    public void Next() => _between = _said.Length > 0 ? "\n\n" : "";

    public Task DoingAsync(string what) => send(new() { Doing = what });

    public Task SayAsync(string text)
    {
        var line = new Line { Text = _between + text };
        _said.Append(line.Text);
        _between = " ";
        return send(line);
    }

    public Task WarnAsync(string text)
    {
        Warned = text;
        return SayAsync(text);
    }

    /// <summary>I'll need some time for what comes next.</summary>
    public Task PatientAsync() => send(new() { Patient = true });

    public Task ShowAsync(Card card)
    {
        foreach (var c in card.Items?.OfType<Card>().Prepend(card) ?? [card])
            if (c.Title is not null) _said.Append($"\n[{c.Kind}: {c.Title}{(c.Sub is null ? "" : $", {c.Sub}")}]");
        return send(new() { Card = card });
    }

    public Task ProblemAsync(string text)
    {
        _said.Append(' ').Append(text);
        return send(new() { Problem = text });
    }

    /// <summary>A line from a job that runs by itself.</summary>
    public Task PassAsync(Line line)
    {
        if (line.Clear == true) (_between, _) = ("", _said.Clear());
        if (line.Text is not null)
        {
            line = line with { Text = _between + line.Text };
            _between = "";
            _said.Append(line.Text);
        }
        return send(line);
    }
}
