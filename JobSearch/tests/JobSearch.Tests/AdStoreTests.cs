using JobSearch.Core;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;

namespace JobSearch.Tests;

public class AdStoreTests
{
    static readonly DateTime Now = new(2026, 12, 3, 8, 0, 0);

    static ScoredAd Scored(string id, int points, DateTime? deadline = null) => new(
        new Ad { Id = id, Headline = "Ad " + id, Link = "https://example.com/" + id, Deadline = deadline, Text = "secret text" },
        points, [new Reason(points, "test")]);

    [Fact]
    public void Only_new_ads_are_added()
    {
        using var store = new AdStore("Data Source=:memory:");

        var first = store.AddNew([Scored("1", 5), Scored("2", 5)], Now);
        var second = store.AddNew([Scored("2", 5), Scored("3", 5)], Now.AddDays(1));

        Assert.Equal(["1", "2"], first.Select(s => s.Ad.Id));
        Assert.Equal(["3"], second.Select(s => s.Ad.Id));
        Assert.Equal(3, store.Count());
    }

    [Fact]
    public void Open_hides_low_points_and_passed_deadlines_and_sorts_best_first()
    {
        using var store = new AdStore("Data Source=:memory:");
        store.AddNew([
            Scored("low", 2, Now.AddDays(5)),
            Scored("good", 7, Now.AddDays(5)),
            Scored("best", 9, Now.AddDays(5)),
            Scored("passed", 9, Now.AddDays(-1)),
            Scored("today", 6, Now.Date.AddHours(23)),
            Scored("none", 6),
        ], Now);

        var open = store.Open(Now, minPoints: 6);

        Assert.Equal(["best", "good", "today", "none"], open.Select(a => a.Id));
        Assert.Equal("+9 test", open[0].Reasons);
    }

    [Fact]
    public void Remembers_the_last_fetch()
    {
        using var store = new AdStore("Data Source=:memory:");

        Assert.Null(store.LastFetch);
        store.LastFetch = Now;
        store.LastFetch = Now.AddHours(1);
        Assert.Equal(Now.AddHours(1), store.LastFetch);
    }

    [Fact]
    public void Applied_and_not_interested_ads_leave_the_list_but_saved_ones_stay()
    {
        using var store = new AdStore("Data Source=:memory:");
        store.AddNew([Scored("a", 9), Scored("b", 8), Scored("c", 7), Scored("d", 6)], Now);

        Assert.True(store.SetMark("a", Mark.Applied, Now));
        Assert.True(store.SetMark("b", Mark.NotInterested, Now));
        Assert.True(store.SetMark("c", Mark.Saved, Now));
        Assert.False(store.SetMark("nope", Mark.Saved, Now));

        var open = store.Open(Now, minPoints: 0);
        Assert.Equal(["c", "d"], open.Select(a => a.Id));
        Assert.Equal(Mark.Saved, open[0].Mark);
        Assert.Equal(["a"], store.Marked(Mark.Applied).Select(a => a.Id));
        Assert.Equal(Now, store.Marked(Mark.Applied)[0].MarkedAt);
    }

    [Fact]
    public void Unmark_puts_an_ad_back()
    {
        using var store = new AdStore("Data Source=:memory:");
        store.AddNew([Scored("a", 9)], Now);
        store.SetMark("a", Mark.NotInterested, Now);

        store.SetMark("a", Mark.None, Now);

        Assert.Equal(Mark.None, store.Find("a")!.Mark);
        Assert.Single(store.Open(Now, minPoints: 0));
    }

    [Fact]
    public void Marked_ads_are_listed_newest_mark_first()
    {
        using var store = new AdStore("Data Source=:memory:");
        store.AddNew([Scored("a", 9), Scored("b", 9), Scored("c", 6)], Now);
        store.SetMark("b", Mark.Rejected, Now.AddDays(1));
        store.SetMark("a", Mark.Rejected, Now.AddDays(3));
        store.SetMark("c", Mark.Rejected, Now.AddDays(2));

        Assert.Equal(["a", "c", "b"], store.Marked(Mark.Rejected).Select(a => a.Id));
    }

    [Fact]
    public void Only_ads_seen_after_I_last_looked_are_new()
    {
        using var store = new AdStore("Data Source=:memory:");
        store.AddNew([Scored("old", 9)], Now);
        store.LastShown = Now;
        store.AddNew([Scored("new", 7)], Now.AddDays(1));

        Assert.Equal(["new"], store.Open(Now.AddDays(1), 0, seenAfter: store.LastShown).Select(a => a.Id));
    }

    [Fact]
    public void Rescoring_changes_points_but_keeps_marks()
    {
        using var store = new AdStore("Data Source=:memory:");
        store.AddNew([Scored("a", 3), Scored("b", 5)], Now);
        store.SetMark("a", Mark.Saved, Now);

        int changed = store.UpdatePoints([Scored("a", 10), Scored("b", 5), Scored("unknown", 1)]);

        Assert.Equal(1, changed);
        var a = store.Find("a")!;
        Assert.Equal(10, a.Points);
        Assert.Equal(Mark.Saved, a.Mark);
        Assert.Null(store.Find("unknown"));
    }

    [Fact]
    public void Opens_a_file_made_before_marks_existed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"jobsearch-{Guid.NewGuid():N}.db");
        try
        {
            using (var old = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                old.Open();
                using var cmd = old.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE ads (id TEXT PRIMARY KEY, headline TEXT NOT NULL, employer TEXT, municipality TEXT,
                        region TEXT, deadline TEXT, link TEXT NOT NULL, apply_link TEXT, working_hours TEXT,
                        points INTEGER NOT NULL, reasons TEXT NOT NULL, first_seen TEXT NOT NULL);
                    INSERT INTO ads VALUES ('1', 'Old ad', NULL, NULL, NULL, NULL, 'https://example.com', NULL, NULL, 7, '+7 test', '2026-12-01T08:00:00');
                    """;
                cmd.ExecuteNonQuery();
            }

            using var store = new AdStore($"Data Source={path};Pooling=False");
            Assert.True(store.SetMark("1", Mark.Saved, Now));
            Assert.Equal("Old ad", store.Marked(Mark.Saved).Single().Headline);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
