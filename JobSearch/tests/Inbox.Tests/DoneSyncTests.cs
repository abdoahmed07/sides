using Inbox.Core;

namespace Inbox.Tests;

public class DoneSyncTests
{
    [Fact]
    public void Done_in_either_app_is_done_in_both()
    {
        var here = new Dictionary<string, bool> { ["a"] = false, ["b"] = true, ["c"] = true, ["d"] = false };
        var jobs = new[] { ("a", true), ("b", false), ("c", true), ("d", false), ("missing", true) };

        var (tickHere, tickJobs) = DoneSync.Compare(jobs, id => here.TryGetValue(id, out var d) ? d : null);

        Assert.Equal(["a"], tickHere);       // ticked in Jobs before this app had the email
        Assert.Equal(["b"], tickJobs);       // ticked here before Jobs had it
    }
}
