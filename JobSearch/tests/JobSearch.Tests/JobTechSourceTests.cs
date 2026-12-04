using System.Net;
using System.Text.Json;
using System.Web;
using JobSearch.Core.Fetching;

namespace JobSearch.Tests;

public class JobTechSourceTests
{
    sealed class FakeApi(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls.Add(r.RequestUri!);
            return Task.FromResult(answer(r));
        }
    }

    static readonly DateTime From = new(2026, 1, 1);
    static readonly DateTime To = new(2026, 12, 1);

    static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };

    static object Hit(string id) => new { id, headline = "Ad " + id, webpage_url = "https://example.com/" + id };

    static JobTechSource Source(FakeApi api) => new(new HttpClient(api), retryDelay: TimeSpan.Zero);

    [Fact]
    public async Task Tries_again_when_the_server_has_a_bad_moment()
    {
        int calls = 0;
        var api = new FakeApi(_ => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Json(new { total = new { value = 1 }, hits = new[] { Hit("1") } }));

        var result = await Source(api).FetchAsync(["field"], From, To);

        Assert.Equal(["1"], result.Ads.Select(a => a.Id));
        Assert.Equal(2, api.Calls.Count);
    }

    [Fact]
    public async Task Gives_up_after_three_tries()
    {
        var api = new FakeApi(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));

        var e = await Assert.ThrowsAsync<AdSourceException>(() => Source(api).FetchAsync(["field"], From, To));

        Assert.Contains("after 3 tries", e.Message);
        Assert.Equal(3, api.Calls.Count);
    }

    [Fact]
    public async Task Does_not_retry_a_bad_request()
    {
        var api = new FakeApi(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));

        await Assert.ThrowsAsync<AdSourceException>(() => Source(api).FetchAsync(["field"], From, To));
        Assert.Single(api.Calls);
    }

    [Fact]
    public async Task Pages_through_results()
    {
        var all = Enumerable.Range(0, 250).Select(i => i.ToString()).ToList();
        var api = new FakeApi(r =>
        {
            int offset = int.Parse(HttpUtility.ParseQueryString(r.RequestUri!.Query)["offset"]!);
            return Json(new { total = new { value = all.Count }, hits = all.Skip(offset).Take(100).Select(Hit) });
        });

        var result = await Source(api).FetchAsync(["field"], From, To);

        Assert.Equal(250, result.Ads.Count);
        Assert.Equal(3, api.Calls.Count);
    }

    [Fact]
    public async Task Splits_the_time_window_when_there_are_too_many_to_page_through()
    {
        // One ad per day for a year: more than the API can page through at once.
        var ads = Enumerable.Range(0, 334).Select(d => (Id: d.ToString(), Day: From.AddDays(d))).ToList();
        var api = new FakeApi(r =>
        {
            var q = HttpUtility.ParseQueryString(r.RequestUri!.Query);
            var after = DateTime.Parse(q["published-after"]!);
            var before = DateTime.Parse(q["published-before"]!);
            int offset = int.Parse(q["offset"]!);
            var inWindow = ads.Where(a => a.Day >= after && a.Day < before).ToList();
            // Pretend every ad counts as 10, so the whole year is over the limit.
            return Json(new { total = new { value = inWindow.Count * 10 }, hits = inWindow.Skip(offset).Take(100).Select(a => Hit(a.Id)) });
        });

        var result = await Source(api).FetchAsync(["field"], From, To);

        Assert.Equal(334, result.Ads.Count);
        Assert.True(api.Calls.Count > 2);
    }
}
