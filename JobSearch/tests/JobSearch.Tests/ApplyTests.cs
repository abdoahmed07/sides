using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using JobSearch.Core;
using JobSearch.Core.Applying;
using JobSearch.Core.Letters;
using JobSearch.Core.People;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JobSearch.Tests;

public class ApplicationFormTests
{
    static SavedAd Job(string link) => new("1", "Utvecklare", null, null, null, null, link, null, null, 0, "", default);
    static Question Q(string title, AskKind kind = AskKind.YesNo, params string[] options) => new("1", title, "", kind, true, false, false, [.. options]);

    [Theory]
    [InlineData("https://karriar.firma.se/jobs/123-utvecklare", "https://karriar.firma.se/jobs/123-utvecklare/applications/new")]
    [InlineData("https://karriar.firma.se/jobs/123-utvecklare/applications/new?utm=a&promotion=9-arbetsformedlingen", "https://karriar.firma.se/jobs/123-utvecklare/applications/new?promotion=9-arbetsformedlingen")]
    [InlineData("https://firma.teamtailor.com/en-GB/jobs/123?promotion=9-x", "https://firma.teamtailor.com/en-GB/jobs/123/applications/new?promotion=9-x")]
    [InlineData("https://firma.varbi.com/what:job/jobID:1/", null)]
    [InlineData("https://firma.se/jobs/utvecklare", null)]
    [InlineData("http://firma.se/jobs/123-utvecklare", null)]
    public void Knows_which_addresses_have_a_form_it_can_read(string link, string? form) => Assert.Equal(form, FormAddress.Of(Job(link)));

    [Theory]
    [InlineData("Är du svensk medborgare?", "citizen")]
    [InlineData("Har du arbetstillstånd i Sverige?", "permit")]
    [InlineData("Do you currently have the right to work in Sweden, without the need for visa sponsorship?", "permit")]
    [InlineData("Do you require visa sponsorship to work in Sweden?", "visa")]
    [InlineData("Bor du i Sverige idag?", "sweden")]
    [InlineData("Har du B-körkort?", "licence")]
    [InlineData("Talar du flytande svenska?", "swedish")]
    [InlineData("Behärskar du svenska och engelska i tal och skrift?", "swedish english")]
    [InlineData("Jobbar du på Firma idag?", "there")]
    // These say something else, so I'm asked.
    [InlineData("Talar du svenska eller engelska flytande?", "")]
    [InlineData("Talar du flytande svenska och finska?", "")]
    [InlineData("Är du svensk medborgare eller har du permanent uppehållstillstånd?", "")]
    [InlineData("Do you have the right to work in Norway?", "")]
    [InlineData("Har du C-körkort?", "")]
    [InlineData("Jobbar du på ett startup idag?", "")]
    [InlineData("Har du erfarenhet av React?", "")]
    public void Knows_a_common_question_in_other_words_and_never_guesses(string title, string topics) =>
        Assert.Equal(topics, string.Join(" ", Topic.Of(Q(title), "Firma AB", "https://karriar.firma.se/jobs/1/applications/new").Select(t => t.Name)));

    // Written the way companies write them.
    [Theory]
    [InlineData("near-stockholm", "Do you live in, or within commuting distance to Stockholm?")]
    [InlineData("near-stockholm", "Are you currently based in Stockholm")]
    [InlineData("near-stockholm", "Are you located in or somewhere close to Stockholm, Sweden?", "This role requires you to partly be on-site at our office and various production sites.")]
    [InlineData("near-goteborg", "Are you based in Gothenburg or within commuting distance of our Gothenburg studio?")]
    [InlineData("office", "Based in Stockholm", "Are you able to be based in Stockholm and work from the office full-time?")]
    [InlineData("office", "Are you able to work from our office in Borås at least 3 days per week?")]
    [InlineData("office", "Är du okej med att arbeta åtminstone tre dagar på kontoret per vecka?")]
    [InlineData("office", "We work from our office on Lidingö most of the week. Does that work for you?")]
    [InlineData("office", "Möjlighet att arbeta på plats på vårt kontor i Linköping?")]
    [InlineData("office", "Rollen innebär arbete på plats på kontoret i Stockholm fem dagar i veckan. Fungerar det för dig?")]
    [InlineData("swedish english", "Most customer communication is in English, but day-to-day life at the office is in Swedish. Do you understand Swedish well enough to follow along?")]
    // These say something else, so I'm asked.
    [InlineData("", "Do you live in Stockholm, or are you willing to move there?")]
    [InlineData("", "Bor du i Malmö?")]
    [InlineData("", "Are you able to work from our office in Copenhagen?")]
    [InlineData("", "Kan du arbeta på plats hos kund i Stockholm?")]
    [InlineData("", "Are you comfortable with being on-call from the office at weekends?")]
    [InlineData("", "Har du erfarenhet av att arbeta på kontor?")]
    public void Knows_where_a_company_wants_me(string topics, string title, string text = "") =>
        Assert.Equal(topics, string.Join(" ", Topic.Of(Q(title) with { Text = text }, "Firma AB", "https://karriar.firma.se/jobs/1/applications/new").Select(t => t.Name)));

    [Fact]
    public void Says_what_I_have_said_in_lists_and_text_boxes_too()
    {
        var me = new Profile { Address = "Storgatan 1", PostalCode = "111 22", City = "Stockholm", SalaryWish = "35 000 kr" };
        var saved = new Dictionary<string, string> { ["topic:swedish"] = "yes", ["topic:english"] = "yes", ["topic:citizen"] = "yes", ["topic:office"] = "yes", ["topic:start"] = "2027-01-18" };
        var today = new DateTime(2026, 12, 28);
        string? To(Question q, string adId = "1") => new MyAnswers(saved, me, today).To(q, adId, "Firma AB", "https://firma.se/jobs/1/applications/new");

        // Papers and languages.
        Assert.Equal("Swedish", To(Q("What is your citizenship?", AskKind.Choice, "Swedish", "Other European Union country", "The rest of the world")));
        Assert.Equal("I am a Swedish Citizen", To(Q("Do you have a valid Swedish VISA?", AskKind.Choice, "I am a Swedish Citizen", "I have a valid VISA", "No, I don't have a valid work VISA")));
        Assert.Equal("Yes, through citizenship (Swedish and/or EU citizen)", To(Q("Do you have the right to work in Sweden?", AskKind.Choice, "Yes, through citizenship (Swedish and/or EU citizen)", "Yes, through active work permit", "No, I would need support")));
        Assert.Null(To(Q("What is your citizenship?", AskKind.Choice, "EU citizen", "Not a Swedish citizen")));
        Assert.Null(To(Q("Vilket/vilka medborgarskap har du?", AskKind.Choice, "Endast svenskt medborgarskap", "Svenskt medborgarskap samt ett annat", "Annat"))); // I haven't said if I have two
        Assert.Equal("Fluent", To(Q("Hur behärskar du svenska språket?/How well do you speak the Swedish language?", AskKind.Choice, "Modersmål/Mother tongue", "Fluent", "Advanced", "Doesn't speak Swedish")));
        Assert.Null(To(Q("Hur behärskar du svenska?", AskKind.Choice, "Bra", "Mycket bra", "Modersmål")));
        Assert.Equal("Svenska\nEngelska", To(Q("Jag har professionella kunskaper i", AskKind.Choices, "Svenska", "Engelska")));
        Assert.Null(To(Q("Jag har professionella kunskaper i", AskKind.Choices, "Svenska", "Engelska", "Tyska")));
        Assert.Equal("Ja", To(Q("Är du flytande i svenska i tal och skrift?", AskKind.Text)));
        Assert.Null(To(Q("Hur bra talar du svenska?", AskKind.Text)));

        // The day I can start, as a day or in words.
        Assert.Equal("18 januari 2027", To(Q("När är du tillgänglig för start?", AskKind.Text)));
        Assert.Equal("18 January 2027", To(Q("When could you potentially start working at Firma?", AskKind.Text)));
        Assert.Equal("2027-01-18", To(Q("What's your earliest possible start date?", AskKind.Date)));
        Assert.Null(To(Q("Från och med när är du tillgänglig? (Ange även eventuell uppsägningstid.)", AskKind.Text)));
        today = new(2027, 2, 1);
        Assert.Equal(("Omgående", "2027-02-02"), (To(Q("När kan du börja?", AskKind.Text)), To(Q("When can you start?", AskKind.Date))));

        // My details, but where I live only when the form can't be sent without it.
        Assert.Equal("35000", To(Q("What is your gross expected monthly salary (SEK)?", AskKind.Number)));
        Assert.Equal("Storgatan 1, 111 22 Stockholm", To(Q("What's your address?", AskKind.Text) with { Id = "address" }));
        Assert.Equal("Storgatan 1, 111 22 Stockholm", To(Q("Ange din bostadsadress (gata, postnummer och ort).", AskKind.Text)));
        Assert.Null(To(Q("Where are you located?", AskKind.Text))); // where my post goes isn't always where I am
        Assert.Null(To(Q("Ange din bostadsadress", AskKind.Text) with { Required = false }));
        Assert.Null(To(Q("Vad är din e-postadress?", AskKind.Text)));
        Assert.Null(To(Q("Var är du geografiskt flexibel att arbeta?", AskKind.Text)));

        // Where the app found the ad.
        string[] places = ["LinkedIn", "Firma.se", "Arbetsförmedlingen", "Annat"];
        Assert.Equal("Arbetsförmedlingen", To(Q("Var såg du vår annons?", AskKind.Choices, places), "31771020"));
        Assert.Equal("Firma.se", To(Q("Hur fick du syn på jobbannonsen?", AskKind.Choice, places), "teamtailor:firma.se:1"));
        Assert.Equal("Firma Website", To(Q("How did you hear about Firma?", AskKind.Choice, "Job Board (Finn.IO, Indeed etc)", "Firma Website", "Firma Newsletter"), "teamtailor:firma.se:1"));
        Assert.Null(To(Q("Var såg du vår annons?", AskKind.Choice, "LinkedIn", "Annat"), "31771020"));

        // My yes to the office counts everywhere, a no is asked for each job.
        var office = Q("Är du okej med att arbeta tre dagar på kontoret per vecka?");
        Assert.Equal("yes", To(office));
        saved["topic:office"] = "no";
        Assert.Null(To(office));
    }

    [Fact]
    public void The_same_question_is_asked_once_but_why_us_every_time()
    {
        Assert.Equal(Q("Har du erfarenhet av React?").Key("1"), Q("Har du  erfarenhet av React ?").Key("2"));
        Assert.NotEqual(Q("Har du erfarenhet av React?").Key("1"), Q("Har du erfarenhet av Vue?").Key("1"));
        Assert.NotEqual(Q("Varför söker du till oss?", AskKind.Text).Key("1"), Q("Varför söker du till oss?", AskKind.Text).Key("2"));
    }

    [Fact]
    public void Answers_from_what_I_said_and_from_my_details()
    {
        var me = new Profile { SalaryWish = "35 000", LinkedIn = "https://linkedin.com/in/test", GitHub = "https://github.com/test" };
        var saved = new Dictionary<string, string> { ["topic:swedish"] = "yes", ["topic:english"] = "no", ["topic:visa"] = "no", [Q("Hur länge?", AskKind.Number).Key("1")] = "2" };
        string? To(Question q) => new MyAnswers(saved, me, new(2026, 12, 28)).To(q, "1", "Firma AB", "https://firma.se/jobs/1/applications/new");

        Assert.Equal("yes", To(Q("Talar du flytande svenska?")));
        Assert.Equal("no", To(Q("Talar du flytande svenska och engelska?"))); // only one of them
        Assert.Equal("Nej", To(Q("Do you need a visa to work here?", AskKind.Choice, "Ja", "Nej")));
        Assert.Equal("2", To(Q("Hur länge?", AskKind.Number)));
        Assert.Equal("35 000", To(Q("Vad har du för löneanspråk?", AskKind.Text)));
        Assert.Equal("35000", To(Q("Vad har du för löneanspråk?", AskKind.Number)));
        Assert.Equal("https://linkedin.com/in/test", To(Q("Länk till din LinkedIn", AskKind.Text)));
        Assert.Null(To(Q("Har du körkort?"))); // I haven't said
        Assert.Equal("https://github.com/test", To(Q("Please insert link to GitHub:", AskKind.Text)));
        Assert.Equal("https://github.com/test", To(Q("GitHub", AskKind.Text)));
        Assert.Null(To(Q("Har du använt GitHub Actions?", AskKind.Text)));
        Assert.Null(To(Q("Git och GitHub", AskKind.Text))); // asks what I know
        Assert.Null(To(Q("Vilket språk är du bäst på?", AskKind.Text)));
    }
}

public sealed class ApplyRunTests : IDisposable
{
    [Theory]
    [InlineData("Content Marketing Intern, SEO & AI Search", false)]
    [InlineData("Säljare till IT-bolag", false)]
    [InlineData("HR-assistent", false)]
    [InlineData("Senior backendutvecklare", false)]
    [InlineData("Utvecklare, 5+ års erfarenhet", false)]
    [InlineData("Master's thesis: models for robots", false)]
    [InlineData("Exjobb inom mjukvaruutveckling", false)]
    [InlineData("Spontanansökan för underkonsulter, utveckling", false)]
    [InlineData("Konsultuppdrag | Data Engineer", false)]
    [InlineData("Testchef till teknikbolag", false)]
    [InlineData("Digital affärsutvecklare Webb", false)]
    [InlineData("Byggprojektledare med fokus på teknik och AI", false)]
    [InlineData("Junior Testingenjör", true)]
    [InlineData("Software Engineer, Marketing Automation", true)]
    [InlineData("Trainee till lead developer", true)]
    [InlineData("M3 Integration Consultant", true)]
    [InlineData("IT-support och drift", true)]
    public void Only_it_jobs_for_someone_new_go_by_themselves(string title, bool goes) => Assert.Equal(goes, ApplyRun.WhyMine(title) is null);

    [Fact]
    public void The_same_job_listed_twice_goes_once()
    {
        foreach (var (id, company, title) in new[] { ("a", "Firma AB", "Utvecklare"), ("b", "Firma AB", "utvecklare "), ("c", "Firma AB", "Testare"), ("d", "Annan AB", "Utvecklare") })
        {
            _ads.AddNew([new ScoredAd(new Ad { Id = id, Headline = title, Employer = company, Link = "https://" + id }, 20, [])], Now);
            _apply.Save(new(id, $"https://f.se/jobs/{id}/applications/new", ApplyStatus.Waiting, new(true, false, false, [], []), Now));
        }
        List<string> Goes() => ApplyRun.Waiting(_ads, _apply, _settings, _me, Now).Select(c => c.Job.Id).Order().ToList();
        Assert.Equal(3, Goes().Count);
        Assert.Single(Goes(), id => id is "a" or "b");
        _ads.SetMark("a", Mark.Applied, Now); // I applied for one of them myself
        Assert.Equal(["c", "d"], Goes());
    }

    [Fact]
    public void A_few_points_less_is_fine_when_nothing_in_the_ad_counts_against_me()
    {
        void Ad(string id, string title, int points, string? against = null) => _ads.AddNew([new ScoredAd(
            new Ad { Id = id, Headline = title, Employer = id, Link = $"https://f.se/jobs/{id}" }, points, against is null ? [new(points, "Python")] : [new(points + 4, "Python"), new(-4, against)])], Now);
        Ad("10001", "Utvecklare", 12, "senior"); // on my list, so I see it there too
        Ad("10002", "Nätverkstekniker", 9);
        Ad("10003", "Utvecklare", 11, "senior");
        Ad("10004", "Pricing Analyst", 11);
        Ad("10005", "Utvecklare", 8);
        Assert.Equal(["10001", "10002"], ApplyRun.Jobs(_ads, new Settings { MinPoints = 12 }, Now).Select(j => j.Id).Order());
        Assert.Equal(["10001"], ApplyRun.Jobs(_ads, new Settings { MinPoints = 12, ApplyPoints = 12 }, Now).Select(j => j.Id));
    }

    static readonly DateTime Now = new(2026, 12, 28, 8, 30, 0);
    readonly AdStore _ads = new("Data Source=:memory:");
    readonly ApplyStore _apply = new("Data Source=:memory:");
    readonly Settings _settings = new() { MinPoints = 0 };
    readonly Profile _me = new();
    public void Dispose() { _ads.Dispose(); _apply.Dispose(); }

    static readonly Question Licence = new("7", "Har du körkort?", "", AskKind.YesNo, true, false, false, []);

    void Add(string id, string employer, int points = 10, int days = 30, params Question[] questions)
    {
        _ads.AddNew([new ScoredAd(new Ad { Id = id, Headline = "Jobb " + id, Employer = employer, Link = $"https://f.se/jobs/{id}", Deadline = Now.Date.AddDays(days) }, points, [])], Now.AddDays(-1));
        _apply.Save(new(id, $"https://f.se/jobs/{id}/applications/new", ApplyStatus.Waiting, new(true, false, true, [.. questions], []), Now.AddDays(-1)));
    }

    List<Candidate> Waiting() => ApplyRun.Waiting(_ads, _apply, _settings, _me, Now);
    string Next() => string.Join(" ", ApplyRun.Next(Waiting(), _ads, _apply, Now).Select(c => c.Job.Id));

    [Fact]
    public void The_ones_that_close_soon_go_first_and_the_ones_with_questions_wait()
    {
        Add("1", "A", points: 10);
        Add("2", "B", points: 30);
        Add("3", "C", points: 5, days: 3);
        Add("4", "D", points: 50, questions: Licence);
        Assert.Equal("3 2 1", Next());
        Assert.Equal("Har du körkort?", Assert.Single(Waiting()[^1].Missing).Title);

        _apply.Answer("topic:licence", "Do you have a driving licence?", "no", Now);
        Assert.Equal("3 4 2 1", Next());
    }

    [Fact]
    public void One_a_day_and_two_a_week_to_the_same_company()
    {
        Add("1", "Firma AB", points: 30);
        Add("2", "Firma", points: 20);
        Assert.Equal("1", Next());
        _ads.SetMark("1", Mark.Applied, Now.AddDays(-2));
        Assert.Equal("2", Next());
        Add("3", "Firma AB");
        _ads.SetMark("3", Mark.Applied, Now.AddDays(-3));
        Assert.Equal("", Next());
    }

    [Fact]
    public void Ten_a_day_at_most_with_the_ones_already_sent()
    {
        for (int i = 1; i <= 14; i++) Add(i.ToString(), "Company " + i);
        Assert.Equal(10, ApplyRun.Next(Waiting(), _ads, _apply, Now).Count);
        for (int i = 1; i <= 3; i++) { Assert.True(_apply.Start(i.ToString(), new("", "cv.pdf", []), Now)); _apply.Finish(i.ToString(), ApplyStatus.Sent); }
        Assert.Equal(3, ApplyRun.SentToday(_apply, Now));
        Assert.Equal(7, ApplyRun.Next(Waiting(), _ads, _apply, Now).Count);
    }

    [Fact]
    public void Nothing_is_sent_twice()
    {
        Add("1", "A");
        Assert.True(_apply.Start("1", new("Hej", "cv.pdf", [new("Körkort?", "yes")]), Now));
        Assert.False(_apply.Start("1", new("", "", []), Now));
        Assert.False(_apply.Set("1", ApplyStatus.Waiting)); // on its way

        // The Mac stopped in the middle: nobody knows, so it isn't sent again by itself.
        Assert.Equal(1, _apply.CloseUnfinished());
        Assert.Equal(ApplyStatus.Unsure, _apply.Find("1")!.Status);
        Assert.Equal("yes", Assert.Single(_apply.Find("1")!.Sent!.Answers).Answer);
        Assert.False(_apply.Save(_apply.Find("1")! with { Status = ApplyStatus.Waiting })); // looking at the form again changes nothing
        Assert.Equal("", Next());

        Assert.True(_apply.Set("1", ApplyStatus.Waiting)); // I say so myself
        Assert.Equal("1", Next());
        Assert.False(_apply.Save(new("2", "https://f.se/jobs/1/applications/new", ApplyStatus.Waiting))); // the same form from another ad
    }

    [Fact]
    public void It_is_off_until_I_press_start_and_keeps_the_time()
    {
        Assert.False(_apply.On);
        Assert.False(_apply.Started);
        Assert.Equal(new TimeSpan(8, 30, 0), _apply.Time);
        (_apply.On, _apply.Time, _apply.Problem, _apply.DoneOn) = (true, new TimeSpan(17, 5, 0), "Stopped.", Now);
        Assert.True(_apply.On);
        Assert.Equal(new TimeSpan(17, 5, 0), _apply.Time);
        Assert.Equal("Stopped.", _apply.Problem);
        Assert.Equal(Now, _apply.DoneOn);
        (_apply.On, _apply.Problem) = (false, null);
        Assert.False(_apply.On);
        Assert.True(_apply.Started);
        Assert.Null(_apply.Problem);
    }

    [Fact]
    public void An_empty_answer_is_asked_again()
    {
        _apply.Answer("k", "Körkort?", " yes ", Now);
        _apply.Answer("k", "Körkort?", "no", Now);
        Assert.Equal("no", _apply.Answers()["k"]);
        _apply.Answer("k", "Körkort?", "", Now);
        Assert.Empty(_apply.Answers());
    }
}

/// <summary>Runs only where there's a browser to fill in forms with.</summary>
public sealed class BrowserFactAttribute : FactAttribute
{
    public BrowserFactAttribute() { if (Browser.Find() is null) Skip = "There's no browser on this computer."; }
}

/// <summary>A pretend company with a form that works like the real ones. It keeps what it's sent.</summary>
public sealed class PretendCompany : IAsyncLifetime
{
    WebApplication _app = null!;
    public string Url { get; private set; } = "";
    public ConcurrentDictionary<string, Dictionary<string, string[]>> Got { get; } = [];
    public ConcurrentDictionary<string, int> Files { get; } = [];
    /// <summary>What the company adds to its form later.</summary>
    public ConcurrentDictionary<string, string> Extra { get; } = [];

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        _app = b.Build();
        _app.Urls.Add("http://127.0.0.1:0");
        _app.MapGet("/jobs/{id}/applications/new", (string id) => id.EndsWith("closed")
            ? Results.Content("<html><body><h1>The position is filled</h1></body></html>", "text/html; charset=utf-8")
            : Results.Content(Page(id, Extra.GetValueOrDefault(id, "")), "text/html; charset=utf-8"));
        _app.MapPost("/jobs/{id}/upload", async (string id, HttpRequest req) =>
        {
            var m = new MemoryStream();
            await req.Body.CopyToAsync(m);
            Files[id] = (int)m.Length;
            return Results.Text($"{Url}/files/cv.pdf");
        });
        _app.MapPost("/jobs/{id}/applications", async (string id, HttpRequest req) =>
        {
            Got[id] = (await req.ReadFormAsync()).ToDictionary(f => f.Key, f => f.Value.Select(v => v ?? "").ToArray());
            return id switch
            {
                _ when id.EndsWith("refuses") => Results.Text("<p class='form-error'>Phone is invalid</p>", "text/html", statusCode: 422),
                _ when id.EndsWith("quiet") => Results.NoContent(),
                _ when id.EndsWith("odd") => Results.Text("<h1>Bad gateway</h1>", "text/html"),
                _ => Results.Text("<h1>Tack för din ansökan!</h1>", "text/html; charset=utf-8"),
            };
        });
        await _app.StartAsync();
        Url = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    public Task DisposeAsync() => _app.DisposeAsync().AsTask();

    static string Page(string id, string extra) => $$"""
        <html><body><h1>{{(id.StartsWith("senior") ? "Senior 5+ utvecklare" : "Utvecklare")}}</h1>
        <turbo-frame id="application_form"><form id="job-application-form" action="/jobs/{{id}}/applications">
        {{(id.StartsWith("robot") ? "<input type='hidden' name='signals' data-careersite--form-target='deviceSignals'>" : "")}}
        <div data-careersite--form-target="qualifyingAnswers"><fieldset><legend>Har du körkort? <sup data-asterisk>*</sup><span class="sr-only">Required</span></legend>
          <input type="hidden" name="candidate[answers_attributes][0][question_id]" value="71">
          <label for="a1"><input type="radio" id="a1" name="candidate[answers_attributes][0][boolean]" value="true" onclick="rest.disabled = false"> Yes</label>
          <label for="a2"><input type="radio" id="a2" name="candidate[answers_attributes][0][boolean]" value="false" onclick="rest.disabled = false"> No</label></fieldset></div>
        <fieldset id="rest" disabled>
          <label for="f">First name <sup data-asterisk>*</sup></label><input id="f" name="candidate[first_name]" required>
          <label for="l">Last name <sup data-asterisk>*</sup></label><input id="l" name="candidate[last_name]" required>
          <label for="e">Email</label><input id="e" name="candidate[email]" required>
          <label for="p">Phone</label><input id="p" name="candidate[phone]">
          <label for="candidate_resume_remote_url">CV</label><input type="file" id="candidate_resume_remote_url">
          <input type="hidden" name="candidate[resume_remote_url]">
          <label for="c">Cover letter</label><textarea id="c" name="candidate[job_applications_attributes][0][cover_letter]"></textarea>
          {{extra}}
          <input type="hidden" name="candidate[consent_given]" value="0"><div class="[&>.field-with-errors]:w-auto"><label><input type="checkbox" name="candidate[consent_given]" value="1" required> I've read the privacy policy</label></div>
          <input type="hidden" name="candidate[consent_given_future_jobs]" value="0"><label><input type="checkbox" name="candidate[consent_given_future_jobs]" value="1" checked> Contact me about other jobs</label>
          <button type="submit" name="commit">Send</button>
        </fieldset></form></turbo-frame>
        <script>
          const f = document.getElementById("job-application-form"), frame = document.querySelector("turbo-frame");
          document.getElementById("candidate_resume_remote_url").addEventListener("change", async (e) => {
            const r = await fetch("/jobs/{{id}}/upload", { method: "POST", body: e.target.files[0] });
            f.elements["candidate[resume_remote_url]"].value = await r.text();
          });
          f.addEventListener("submit", async (e) => {
            e.preventDefault();
            const r = await fetch(f.action, { method: "POST", body: new FormData(f) }), text = await r.text();
            document.dispatchEvent(new CustomEvent("turbo:submit-end", { detail: { success: r.ok, fetchResponse: { response: r } } }));
            if (r.status === 204) return;
            if (r.ok) frame.innerHTML = text; else f.insertAdjacentHTML("afterbegin", text);
          });
        </script></body></html>
        """;
}

public sealed class SendFormTests(PretendCompany company) : IClassFixture<PretendCompany>, IDisposable
{
    static readonly DateTime Now = new(2026, 12, 28, 8, 30, 0);
    readonly string _dir = Directory.CreateTempSubdirectory("apply-").FullName;
    readonly AdStore _ads = new("Data Source=:memory:");
    readonly ApplyStore _apply = new("Data Source=:memory:");
    readonly OutreachFacts _facts = new() { Swedish = "Jag söker {hours}.", English = "I'm looking for {hours}.", Proof = [new Proof { Words = ["C#"], Swedish = "Jag har byggt en app i C#.", English = "I built an app in C#." }] };
    string _text = "Vi söker en utvecklare som kan C#.";

    public void Dispose() { _ads.Dispose(); _apply.Dispose(); Directory.Delete(_dir, recursive: true); }

    async Task<(FormApplication Looked, ApplyRun.Outcome? Sent)> Run(string id, bool onlyShow = false, Action? between = null)
    {
        var cv = Path.Combine(_dir, "cv.pdf");
        File.WriteAllText(cv, "%PDF-1.4 a pretend CV");
        var me = new Profile { Name = "Test Persson", Email = "test@example.com", Phone = "070 123 45 67", CvSwedish = cv, CvEnglish = cv };
        var ad = new Ad { Id = id, Headline = "Utvecklare", Employer = "Firma AB", Link = "https://firma.se", Text = _text, Deadline = Now.Date.AddDays(9) };
        _ads.AddNew([new ScoredAd(ad, 20, [])], Now);
        _apply.Answer("topic:licence", "Do you have a driving licence?", "yes", Now);
        await using var browser = await Browser.StartAsync(Browser.Find()!);
        var looked = await ApplyRun.LookAsync(browser, _apply, _ads.Find(id)!, $"{company.Url}/jobs/{id}/applications/new", Now);
        between?.Invoke();
        if (ApplyRun.Waiting(_ads, _apply, new Settings { MinPoints = 0 }, me, Now) is not [{ Missing.Count: 0 } c]) return (looked, null);
        return (looked, await ApplyRun.SendAsync(browser, c, _ads, _apply, _facts, me, (_, _) => Task.FromResult<Ad?>(ad), Now, onlyShow));
    }

    [BrowserFact]
    public async Task Fills_in_the_form_sends_it_and_marks_the_job()
    {
        var (looked, sent) = await Run("fine");
        Assert.Equal("Har du körkort?", Assert.Single(looked.Form!.Questions).Title);
        Assert.True(looked.Form.Questions[0].First);
        Assert.Equal((ApplyStatus.Sent, null), (sent!.Status, sent.Problem));
        Assert.True(sent.Form!.Length > 5000 && sent.After!.Length > 1000);

        var got = company.Got["fine"];
        Assert.Equal(["Test", "Persson", "test@example.com", "070 123 45 67", "true", $"{company.Url}/files/cv.pdf"],
            new[] { "first_name", "last_name", "email", "phone", "answers_attributes][0][boolean", "resume_remote_url" }.Select(n => got[$"candidate[{n}]"][^1]));
        Assert.Equal(21, company.Files["fine"]);
        Assert.Contains("Jag har byggt en app i C#.", got["candidate[job_applications_attributes][0][cover_letter]"][0]);
        Assert.Equal("1", got["candidate[consent_given]"][^1]); // the form can't be sent without it
        Assert.Equal(["0"], got["candidate[consent_given_future_jobs]"]); // it was ticked, and I haven't said yes to that

        Assert.Equal(Mark.Applied, _ads.Find("fine")!.Mark);
        var kept = _apply.Find("fine")!;
        Assert.Equal((ApplyStatus.Sent, "cv.pdf", "yes"), (kept.Status, kept.Sent!.Cv, kept.Sent.Answers.Single().Answer));
    }

    [BrowserFact]
    public async Task Shows_one_without_sending_anything()
    {
        var (_, shown) = await Run("show", onlyShow: true);
        Assert.Null(shown!.Problem);
        Assert.NotNull(shown.Form);
        Assert.False(company.Got.ContainsKey("show") || company.Files.ContainsKey("show"));
        Assert.Equal((Mark.None, ApplyStatus.Waiting), (_ads.Find("show")!.Mark, _apply.Find("show")!.Status));
    }

    [BrowserFact]
    public async Task Picks_from_a_menu_so_the_form_shows_what_I_answered()
    {
        company.Extra["menu"] = """
            <fieldset><legend>Var såg du annonsen? <sup data-asterisk>*</sup></legend><input type="hidden" name="candidate[answers_attributes][1][question_id]" value="72">
              <div data-controller="forms--inputs--choice"><button type="button" role="menuitemradio" data-value="2" onclick="m2.checked = true; shown.value = 'Platsbanken'">Platsbanken</button><input type="hidden" id="shown" name="shown">
                <label for="m1"><input type="radio" id="m1" name="candidate[answers_attributes][1][choice]" value="1"> LinkedIn</label>
                <label for="m2"><input type="radio" id="m2" name="candidate[answers_attributes][1][choice]" value="2"> Platsbanken</label></div></fieldset>
            """;
        var (_, sent) = await Run("menu", between: () => _apply.Answer(_apply.Find("menu")!.Form!.Questions.Single(q => q.Id == "72").Key("menu"), "Var såg du annonsen?", "Platsbanken", Now));
        Assert.Equal(ApplyStatus.Sent, sent!.Status);
        Assert.Equal(("2", "Platsbanken"), (company.Got["menu"]["candidate[answers_attributes][1][choice]"][0], company.Got["menu"]["shown"][0]));
    }

    // Works like Teamtailor's own: the list comes while typing, and the hidden fields a moment after a click.
    const string Places = """
        <fieldset><legend>Platser <sup data-asterisk>*</sup><span class="sr-only">Obligatoriskt</span></legend>
          <label for="o1"><input type="checkbox" id="o1" name="candidate[location_ids][]" value="1"> Luleå</label>
          <label for="o2"><input type="checkbox" id="o2" name="candidate[location_ids][]" value="2"> Göteborg</label></fieldset>
        <div data-controller="forms--inputs--location"><label for="adr">Adress <sup data-asterisk>*</sup></label><input id="adr" name="candidate[location][query]">
          <input type="hidden" name="candidate[location][place_id]"><input type="hidden" name="candidate[location][city]"><div id="found"></div></div>
        <script>
          adr.addEventListener("input", () => setTimeout(() => {
            found.innerHTML = ["Storgatan 1, Stockholm, Sverige", "Storgatan 1, Luleå, Sverige"].map((d, i) => `<button type="button" role="option" data-place-id="p${i}" data-description="${d}">${d}</button>`).join("");
            for (const b of found.children) b.onclick = () => {
              adr.form.elements["candidate[location][place_id]"].value = b.dataset.placeId;
              setTimeout(() => adr.form.elements["candidate[location][city]"].value = b.dataset.description.split(", ")[1], 50);
            };
          }, 50));
        </script>
        """;

    void AnswerPlaces(string id, string address)
    {
        foreach (var q in _apply.Find(id)!.Form!.Questions.Where(q => q.Id is "offices" or "address"))
            _apply.Answer(q.Key(id), q.Title, q.Id == "offices" ? "Göteborg" : address, Now);
    }

    [BrowserFact]
    public async Task Asks_for_the_office_and_my_address_and_picks_the_right_ones()
    {
        company.Extra["place"] = Places;
        var (looked, sent) = await Run("place");
        Assert.Null(sent); // it waits for my answers
        Assert.Equal(["Which of these places would you work in?", "What's your address?"], looked.Form!.Questions.Where(q => q.Required).Select(q => q.Title).Skip(1));
        Assert.Equal(["Luleå", "Göteborg"], looked.Form.Questions.Single(q => q.Id == "offices").Options);

        (_, sent) = await Run("place", between: () => AnswerPlaces("place", "Storgatan 1 lgh 1102, 972 38 Luleå"));
        Assert.Equal(ApplyStatus.Sent, sent!.Status);
        var got = company.Got["place"];
        Assert.Equal(["2"], got["candidate[location_ids][]"]);
        Assert.Equal(("p1", "Luleå"), (got["candidate[location][place_id]"][0], got["candidate[location][city]"][0]));
    }

    [BrowserFact]
    public async Task Leaves_the_form_to_me_when_my_address_is_not_in_its_list()
    {
        company.Extra["elsewhere"] = Places;
        var (_, sent) = await Run("elsewhere", between: () => AnswerPlaces("elsewhere", "Storgatan 2, Luleå"));
        Assert.Equal((ApplyStatus.Yours, "The form didn't take this by itself: What's your address?."), (sent!.Status, sent.Problem));
        Assert.DoesNotContain("elsewhere", company.Got.Keys);
    }

    [BrowserFact]
    public async Task Never_calls_it_a_no_when_the_page_only_stays_the_same()
    {
        var (_, sent) = await Run("quiet");
        Assert.Equal((ApplyStatus.Unsure, "It was sent, but no thank-you page showed up. Look at the picture."), (sent!.Status, sent.Problem));
        Assert.Equal(Mark.None, _ads.Find("quiet")!.Mark);
    }

    [BrowserFact]
    public async Task Sends_nothing_when_the_browser_says_a_field_is_wrong()
    {
        company.Extra["wrong"] = "<label for='z'>Postcode</label><input id='z' name='candidate[answers_attributes][9][note]' pattern='[0-9]+' value='abc'>";
        var (_, sent) = await Run("wrong");
        Assert.Equal((ApplyStatus.Failed, "The form said no: Postcode"), (sent!.Status, sent.Problem));
        Assert.DoesNotContain("wrong", company.Got.Keys);
    }

    [BrowserFact]
    public async Task Says_what_the_form_said_when_it_refuses()
    {
        var (_, sent) = await Run("refuses");
        Assert.Equal((ApplyStatus.Failed, "The form said no: Phone is invalid"), (sent!.Status, sent.Problem));
        Assert.Equal(Mark.None, _ads.Find("refuses")!.Mark);
    }

    [BrowserFact]
    public async Task Is_unsure_without_a_thank_you_page()
    {
        var (_, sent) = await Run("odd");
        Assert.Equal(ApplyStatus.Unsure, sent!.Status);
        Assert.Equal((ApplyStatus.Unsure, Mark.None), (_apply.Find("odd")!.Status, _ads.Find("odd")!.Mark));
    }

    [BrowserFact]
    public async Task A_form_that_checks_for_programs_is_mine_to_send()
    {
        var (looked, sent) = await Run("robot");
        Assert.Equal(ApplyStatus.Yours, looked.Status);
        Assert.False(looked.Form!.CanGo);
        Assert.Null(sent);
    }

    [BrowserFact]
    public async Task A_senior_job_waits_for_my_yes()
    {
        var (looked, _) = await Run("senior");
        Assert.Equal(ApplyStatus.Yours, looked.Status);
        Assert.Contains("Senior 5+ utvecklare", looked.Problem);
        _apply.Set("senior", ApplyStatus.Waiting, ApplyRun.SaidYes);
        Assert.Equal(ApplyStatus.Sent, (await Run("senior", between: () => _apply.Set("senior", ApplyStatus.Waiting, ApplyRun.SaidYes))).Sent!.Status);
    }

    [BrowserFact]
    public async Task An_ad_that_asks_for_many_years_is_left_to_me()
    {
        _text = "Vi söker dig med minst 6 års erfarenhet av C#.";
        var (_, sent) = await Run("years");
        Assert.Equal(ApplyStatus.Yours, sent!.Status);
        Assert.False(company.Got.ContainsKey("years"));
    }

    [BrowserFact]
    public async Task Asks_me_when_the_company_has_added_a_question()
    {
        var (_, sent) = await Run("changes", between: () => company.Extra["changes"] = """
            <div id="id_9"><input type="hidden" name="candidate[answers_attributes][1][question_id]" value="72">
            <label for="q9">Hur många år har du jobbat? <sup data-asterisk>*</sup></label><input type="number" id="q9" name="candidate[answers_attributes][1][number]"></div>
            """);
        Assert.Equal("The form has a new question for you.", sent!.Problem);
        Assert.False(company.Got.ContainsKey("changes"));
        Assert.Equal(["Har du körkort?", "Hur många år har du jobbat?"], _apply.Find("changes")!.Form!.Questions.Select(q => q.Title));
    }

    [BrowserFact]
    public async Task A_filled_job_has_no_form()
    {
        var (looked, sent) = await Run("closed");
        Assert.Equal((ApplyStatus.NoForm, null), (looked.Status, sent));
    }
}

[Collection("web")]
public class AutopilotWebTests(WebFixture web)
{
    HttpClient Client()
    {
        var c = web.Factory.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        c.DefaultRequestHeaders.Add("X-Jobs", "1");
        return c;
    }

    [Fact]
    public async Task Start_answers_stop_and_the_rest_from_the_page()
    {
        using var http = Client();
        async Task<JsonElement> Get(string path = "") => await http.GetFromJsonAsync<JsonElement>("/api/autopilot" + path);
        async Task<int> Post(string what, object body) => (int)(await http.PostAsJsonAsync("/api/autopilot/" + what, body)).StatusCode;
        using (var ads = new AdStore($"Data Source={Path.Combine(web.Home, "jobs.db")};Pooling=False"))
        {
            // The other tests mark these too.
            foreach (var id in new[] { "1", "2" }) ads.SetMark(id, Mark.None, DateTime.Now);
            ads.SetMark("3", Mark.Applied, DateTime.Now);
        }
        using (var apply = ApplyStore.OpenFile(Path.Combine(web.Home, "jobs.db")))
        {
            var licence = new Question("7", "Har du B-körkort?", "", AskKind.YesNo, true, false, false, []);
            apply.Save(new("1", "https://f.se/jobs/1/applications/new", ApplyStatus.Waiting, new(true, false, true, [licence], []), DateTime.Now));
            apply.Save(new("2", "https://f.se/jobs/2/applications/new", ApplyStatus.Yours, new(true, true, true, [], []), DateTime.Now, "A robot check."));
        }

        var s = await Get();
        Assert.False(s.GetProperty("on").GetBoolean());
        var ask = Assert.Single(s.GetProperty("questions").EnumerateArray());
        Assert.Equal(("topic:licence", "Do you have a driving licence?", 1), (ask.GetProperty("key").GetString(), ask.GetProperty("title").GetString(), ask.GetProperty("last").GetInt32()));
        Assert.Equal(1, (await Get("/short")).GetProperty("held").GetInt32());
        Assert.Equal(0, (await http.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("counts").GetProperty("auto").GetInt32()); // nothing went wrong

        Assert.Equal(400, await Post("answer", new { key = "topic:licence", question = "Licence?", answer = "maybe" }));
        Assert.Equal(200, await Post("answer", new { key = "topic:licence", question = "Licence?", answer = "yes" }));
        Assert.Equal(1, (await Get("/short")).GetProperty("ready").GetInt32());

        Assert.Equal(400, await Post("start", new { time = "25:00" }));
        Assert.False((await Get()).GetProperty("on").GetBoolean());
        Assert.Equal(200, await Post("start", new { time = "09:15" }));
        s = await Get("/short");
        Assert.Equal((true, true, "09:15"), (s.GetProperty("on").GetBoolean(), s.GetProperty("started").GetBoolean(), s.GetProperty("time").GetString()));
        Assert.Contains(s.GetProperty("applied").EnumerateArray(), a => a.GetProperty("headline").GetString() == "Ad 3"); // the one I applied for by hand

        Assert.Equal(409, await Post("set", new { id = "2", status = "Waiting" })); // never past a robot check
        Assert.Equal(409, await Post("set", new { id = "1", status = "Sent" })); // it hasn't been
        Assert.Equal(400, await Post("set", new { id = "1", status = "Failed" }));
        Assert.Equal(200, await Post("set", new { id = "1", status = "Skipped" }));
        Assert.Equal(0, (await Get("/short")).GetProperty("ready").GetInt32());
        Assert.Equal(200, await Post("stop", new { }));
        Assert.False((await Get()).GetProperty("on").GetBoolean());

        http.DefaultRequestHeaders.Remove("X-Jobs");
        Assert.Equal(403, await Post("start", new { }));
        Assert.Equal(404, (int)(await http.GetAsync("/api/autopilot/picture/1/other")).StatusCode);
    }
}
