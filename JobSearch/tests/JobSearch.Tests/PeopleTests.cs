using JobSearch.Core;
using JobSearch.Core.Fetching;
using JobSearch.Core.Letters;
using JobSearch.Core.Mail;
using JobSearch.Core.People;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;
using MimeKit;

namespace JobSearch.Tests;

public class AdPeopleTests
{
    static Ad Ad(string text = "", string? employer = "Firma AB", string? apply = null, params AdContact[] contacts) =>
        new() { Id = "1", Headline = "Utvecklare", Link = "https://example.com", Employer = employer, Text = text, ApplyEmail = apply, Contacts = contacts };

    [Fact]
    public void Picks_the_person_who_hires_and_not_the_union()
    {
        var people = AdPeople.Find(Ad(contacts:
        [
            new("Sara Fack", "sara@firma.se", "Facklig företrädare, Unionen"),
            new("Lars Ek", "lars@sverigesingenjorer.se", null),
            new("Anna Berg", "anna.berg@firma.se", "Rekryterande chef"),
        ]));
        Assert.Equal([new Person("anna.berg@firma.se", "Anna")], people);
    }

    [Fact]
    public void Falls_back_to_an_address_for_questions_in_the_text()
    {
        var people = AdPeople.Find(Ad("Har du frågor? Kontakta Anna Berg, anna.berg@firma.se.Vi ser fram emot din ansökan!" + new string(' ', 200)
            + "Om dataskydd: gdpr@firma.se"));
        Assert.Equal([new Person("anna.berg@firma.se", "Anna")], people); // without the next sentence glued on, and not the privacy one
    }

    [Fact]
    public void Finds_the_name_in_the_text_when_the_address_comes_without_one()
    {
        var ad = Ad("Vill du jobba med oss? Skriv till Anna Berg.", contacts: [new(null, "info@firma.se", null), new(null, "anna@firma.se", null)]);
        Assert.Equal([new Person("info@firma.se", null), new Person("anna@firma.se", "Anna")], AdPeople.Find(ad));
    }

    [Theory]
    [InlineData("Frågor besvaras av Anna Berg, anna@firma.se.", "Anna")]
    [InlineData("Frågor? Kontakta oss på jobb@firma.se. Jobb Hos Oss", null)]
    [InlineData("Frågor besvaras av Bo Ek, anna@firma.se.", null)]
    public void Finds_the_name_next_to_the_address(string text, string? first)
    {
        Assert.Equal(first, AdPeople.Find(Ad(text)).Single().FirstName);
    }

    [Theory]
    [InlineData("Anna Berg", "anna.berg@firma.se", "Anna")]
    [InlineData("Karl-Magnus Ek", "km@firma.se", "Karl-Magnus")]
    [InlineData("Berg, Anna", "a@firma.se", "Anna")]
    [InlineData("Anna", "anna@firma.se", "Anna")]
    [InlineData("Anna", "jobb@firma.se", null)]          // could be anything
    [InlineData("Rekryterande chef", "x@firma.se", null)]
    [InlineData("Firma Rekrytering", "x@firma.se", null)] // the company's name
    [InlineData("HR", "hr@firma.se", null)]
    [InlineData("anna berg", "anna@firma.se", null)]
    [InlineData(null, "anna@firma.se", null)]
    public void Greets_by_name_only_when_it_is_clearly_one(string? name, string email, string? first)
    {
        Assert.Equal(first, AdPeople.FirstName(name, email, "Firma AB"));
    }

    [Fact]
    public void Applying_goes_to_the_address_the_ad_gives_for_it()
    {
        var ad = Ad(apply: "ole@firma.se", contacts: [new("Eva Lind", "eva@firma.se", null), new("Ole Holm", "Ole@firma.se", null)]);
        Assert.Equal("Ole", AdPeople.ForApplying(ad)!.FirstName);
        Assert.Null(AdPeople.ForApplying(Ad("Frågor? Mejla eva@firma.se")));
    }

    [Fact]
    public void Finds_the_same_person_again_only_if_the_ad_still_names_them()
    {
        var eva = AdPeople.Find(Ad(contacts: [new("Eva Lind", "eva@firma.se", null)])).Single().Fingerprint;
        Assert.DoesNotContain("eva", eva);
        Assert.Equal("Eva@firma.se", AdPeople.Known(Ad(contacts: [new("Bo Ek", "bo@firma.se", null), new("Eva Lind", "Eva@firma.se", null)]), eva)!.Email);
        Assert.Null(AdPeople.Known(Ad(contacts: [new("Bo Ek", "bo@firma.se", null)]), eva));
    }

    [Fact]
    public void Reads_contacts_however_the_ad_gives_them()
    {
        List<AdContact> Read(string contacts) => AdParser.Parse(
            $$"""{"total": 1, "hits": [{"id": "1", "headline": "h", "webpage_url": "https://x", "application_contacts": {{contacts}}}]}""").Ads.Single().Contacts.ToList();
        Assert.Equal([new AdContact("Anna", "anna@firma.se", "Chef")], Read("""["Kontakt", {"name": "Anna", "email": " anna@firma.se ", "description": "Chef"}, {"name": "Bo"}]"""));
        Assert.Equal([new AdContact("Anna", "anna@firma.se", "")], Read("""{"name": "Anna", "email": "anna@firma.se"}"""));
        Assert.Empty(Read("null"));
    }
}

public class SendPlanTests
{
    static readonly DateTime Tuesday = new(2027, 1, 12, 10, 0, 0);
    static SavedAd Job(string id, string employer, DateTime? deadline = null) =>
        new(id, "Developer", employer, null, null, deadline, "https://example.com", null, null, 12, "", Tuesday);

    [Theory]
    [InlineData("2027-01-12T10:00", "2027-01-12T10:00")]
    [InlineData("2027-01-12T07:00", "2027-01-12T08:30")]
    [InlineData("2027-01-12T18:00", "2027-01-13T08:30")]
    [InlineData("2027-01-15T18:00", "2027-01-18T08:30")] // Friday evening
    [InlineData("2026-12-23T13:00", "2027-01-07T08:30")] // Christmas
    public void Emails_go_in_working_hours(string now, string open)
    {
        Assert.Equal(DateTime.Parse(open), SendPlan.NextOpen(DateTime.Parse(now)));
    }

    [Theory]
    [InlineData("2026-12-23T13:00", "2026-12-23T23:59", "2026-12-23T13:01")]
    [InlineData("2026-12-23T13:00", "2026-12-27", "2026-12-23T13:01")] // nobody works before it closes
    [InlineData("2026-12-23T13:00", "2026-12-28", "2026-12-28T08:30")]
    [InlineData("2026-12-23T13:00", "2027-01-03", "2026-12-28T08:30")]
    [InlineData("2026-12-23T13:00", "2027-01-04", "2027-01-04T08:30")]
    [InlineData("2026-12-23T13:00", "2027-01-06", "2027-01-04T08:30")]
    [InlineData("2026-12-23T13:00", "2027-01-07", "2027-01-07T08:30")] // open on the day everyone is back
    [InlineData("2026-12-23T13:00", null, "2027-01-07T08:30")]
    [InlineData("2026-12-27T17:00", "2026-12-30", "2026-12-28T08:30")] // a Sunday
    [InlineData("2026-12-29T17:00", "2027-01-02", "2026-12-29T17:01")] // the last days anyone works
    [InlineData("2027-01-12T18:00", "2027-01-13", "2027-01-12T18:01")] // an ordinary evening
    [InlineData("2027-01-15T18:00", "2027-01-18", "2027-01-18T08:30")] // over a weekend
    public void A_job_that_closes_before_people_are_back_gets_its_email_when_someone_is_at_work(string now, string? closes, string goes)
    {
        var plan = SendPlan.Make([Job("1", "A", closes is null ? null : DateTime.Parse(closes))], [], DateTime.Parse(now));
        Assert.Equal(DateTime.Parse(goes), plan["1"]);
    }

    [Theory]
    [InlineData("2026-12-23T13:00", "2027-01-06", "2026-12-23T13:01")]
    [InlineData("2026-12-23T18:00", "2027-01-06", "2026-12-28T08:30")]
    [InlineData("2026-12-24T08:00", "2027-01-07", "2026-12-28T08:30")]
    [InlineData("2026-12-24T08:00", "2026-12-28", "2026-12-24T08:01")] // not left to the last day
    public void An_email_that_needs_an_answer_before_the_job_closes_goes_early(string now, string closes, string goes)
    {
        var plan = SendPlan.Make([Job("1", "A", DateTime.Parse(closes))], [], DateTime.Parse(now), new HashSet<string> { "1" });
        Assert.Equal(DateTime.Parse(goes), plan["1"]);
    }

    [Fact]
    public void No_company_gets_more_than_two_a_week()
    {
        var plan = SendPlan.Make([Job("1", "Friday Väst AB"), Job("2", "Friday Öst AB"), Job("3", "Friday AB"), Job("4", "Friday AB", Tuesday.AddDays(3)), Job("5", "Annat AB")], [], Tuesday);
        Assert.Equal([12, 19, 19, 12, 12], new[] { "1", "2", "3", "4", "5" }.Select(i => plan[i].Day)); // 4 closes this week, so it goes first
    }

    [Fact]
    public void Too_many_for_one_day_go_on_the_next_weekday_if_the_job_is_still_open()
    {
        var now = new DateTime(2026, 12, 23, 13, 0, 0);
        var plan = SendPlan.Make(Enumerable.Range(0, 60).Select(i => Job($"{i}", $"Bolag{i}", new(2026, 12, 30))).Append(Job("closes first", "A", new(2026, 12, 27))), [], now);
        Assert.Equal(now.AddMinutes(1), plan["closes first"]);
        Assert.Equal([(new DateTime(2026, 12, 23), 1), (new DateTime(2026, 12, 28), SendPlan.PerDay), (new DateTime(2026, 12, 29), 60 - SendPlan.PerDay)], plan.Values.GroupBy(t => t.Date).Select(g => (g.Key, g.Count())).Order());

        // Closing on the 27th: there's no weekday before that, so all of them go today.
        Assert.Single(SendPlan.Make(Enumerable.Range(0, 60).Select(i => Job($"{i}", $"Bolag{i}", new(2026, 12, 27))), [], now).Values.Select(t => t.Date).Distinct());
    }

    [Fact]
    public void What_closes_soon_goes_first_and_the_rest_in_the_order_given()
    {
        var plan = SendPlan.Make([Job("a", "A"), Job("b", "B", Tuesday.AddDays(20)), Job("c", "C", Tuesday.AddDays(2))], [], Tuesday);
        Assert.Equal(["c", "a", "b"], plan.OrderBy(p => p.Value).Select(p => p.Key));
    }

    [Fact]
    public void Never_two_at_once_or_too_many_in_a_day()
    {
        var plan = SendPlan.Make(Enumerable.Range(0, 100).Select(i => Job($"{i}", $"Bolag{i}")), [("Upptaget", Tuesday.AddMinutes(2))], Tuesday);
        var times = plan.Values.Append(Tuesday.AddMinutes(2)).Order().ToList();
        Assert.All(times.Zip(times.Skip(1)), p => Assert.True(p.Second - p.First >= SendPlan.Gap));
        Assert.All(times.GroupBy(t => t.Date), d => Assert.True(d.Count() <= SendPlan.PerDay));
        Assert.All(times, t => Assert.Equal(t, SendPlan.NextOpen(t)));
    }
}

public class OutreachTextTests
{
    public static readonly OutreachFacts Facts = new()
    {
        Swedish = "Jag heter Test och vill jobba {hours}.", English = "I'm Test and I want to work {hours}.",
        Proof = [new() { Words = ["React"], Swedish = "Jag har byggt en webbapp.", English = "I built a web app." },
            new() { Words = ["C++", "Linux", "inbyggda system"], Swedish = "Jag har skrivit en drivrutin.", English = "I wrote a driver." }],
    };
    static readonly Person Anna = new("anna@firma.se", "Anna");

    static Outreach Write(OutreachKind kind, string text, string headline = "Utvecklare till Firma!", string? hours = "Heltid", string? reference = null, string employer = "Firma", string? region = null, DateTime? now = null) => OutreachText.Write(
        new Ad { Id = "1", Headline = headline, Link = "", Text = text, ApplyReference = reference, Employer = employer },
        new SavedAd("1", headline, employer, null, region, null, "", null, hours, 12, "", DateTime.Today, Mark.Applied, new DateTime(2026, 12, 3)), kind, Anna, Facts, now ?? new DateTime(2026, 12, 11));

    [Fact]
    public void Tells_what_the_ad_asks_for()
    {
        var o = Write(OutreachKind.Ask, "Vi söker dig som kan C++, Linux och inbyggda system, och gärna lite React.");
        Assert.Equal("Fråga om tjänsten: Utvecklare till Firma", o.Subject);
        Assert.Equal("""
            Jag såg er annons "Utvecklare till Firma" och tror att jag kan passa. Ni nämner C++ och Linux. Jag har skrivit en drivrutin.

            Jag heter Test och vill jobba heltid.

            Kan min profil passa? Då söker jag via annonsen. Om inte, känner du någon annan som kan hjälpa mig att hitta ett jobb? Mitt CV är bifogat.
            """, o.Body);
        Assert.Equal((Language.Swedish, true, Anna.Fingerprint), (o.Language, o.Cv, o.Person));
    }

    [Fact]
    public void The_title_says_most_and_goes_without_emoji()
    {
        var o = Write(OutreachKind.Apply, "Du kan C++ och Linux.", "Reactutvecklare till nytt team 🚀 ⚙️!");
        Assert.StartsWith("Här är min ansökan till tjänsten \"Reactutvecklare till nytt team\". Jag har byggt en webbapp.", o.Body);
        Assert.Contains("\"C#-utvecklare, 50 % & C++\"", Write(OutreachKind.Apply, "Vi är ett team", "C#-utvecklare, 50 % & C++").Body);
    }

    [Fact]
    public void Follows_the_language_the_hours_and_what_the_ad_says_about_email()
    {
        var o = Write(OutreachKind.Ask, "We are looking for you who like the web. Please do not send your application by email.", hours: "Deltid");
        Assert.Contains("I built a web app.\n\nI'm Test and I want to work part time.", o.Body);
        Assert.DoesNotContain("You mention", o.Body);
        Assert.DoesNotContain("CV", o.Body);
        Assert.False(o.Cv);
    }

    [Fact]
    public void Each_kind_says_why_I_write()
    {
        Assert.Contains("Jag sökte tjänsten \"Utvecklare till Firma\" hos er den 3 december", Write(OutreachKind.FollowUp, "Vi är ett team som söker dig").Body);
        Assert.Contains("Jag har precis sökt tjänsten \"Utvecklare till Firma\" hos er", Write(OutreachKind.FollowUp, "Vi är ett team som söker dig", now: new DateTime(2026, 12, 4)).Body);
        Assert.Equal("Ansökan: Utvecklare till Firma (ref. 2026-7)", Write(OutreachKind.Apply, "Vi är ett team", reference: "2026-7").Subject);
        var other = Write(OutreachKind.Other, "Vi är ett team som söker dig som kan Linux").Body;
        Assert.Contains("Jag har byggt en webbapp.", other); // one word isn't enough to pick another
        Assert.Contains("Jag har skrivit en drivrutin.", Write(OutreachKind.Other, "Vi söker dig som kan Linux och C++").Body);
    }

    [Fact]
    public void Asks_for_help_first_and_then_says_who_I_am()
    {
        var sv = Write(OutreachKind.Other, "Vi är ett team som söker dig");
        Assert.Equal("""
            Jag letar efter mitt första heltidsjobb som utvecklare. Kan du hjälpa mig, eller känner du någon som kan det? Jag hittade mejladressen i er annons "Utvecklare till Firma".

            Jag heter Test och vill jobba heltid.

            Jag har byggt en webbapp.

            All hjälp är välkommen: ett jobb hos er, någon jag borde prata med eller ett företag som tar in juniorer. Skicka gärna mejlet vidare. Mitt CV är bifogat. Tack på förhand!
            """, sv.Body);
        var en = Write(OutreachKind.Other, "We are looking for you", "Developer");
        Assert.Equal(("I'm looking for a job as a developer, can you help?", """
            I'm looking for my first full-time job as a developer. Can you help me, or do you know someone who can? I found this address in your ad "Developer".

            I'm Test and I want to work full time.

            I built a web app.

            Any help is welcome: a job at your company, someone I should talk to or a company that takes juniors. Feel free to forward this. My CV is attached. Thanks in advance!
            """), (en.Subject, en.Body));
    }

    [Theory]
    [InlineData("Fullstackutvecklare till Firma", "Jag söker jobb som utvecklare, kan du hjälpa mig?", "heltidsjobb som utvecklare")]
    [InlineData("Testutvecklare", "Jag söker jobb inom test, kan du hjälpa mig?", "heltidsjobb inom programmering eller test")]
    [InlineData("IT-drifttekniker", "Jag söker jobb inom IT, kan du hjälpa mig?", "heltidsjobb inom programmering, drift eller support")]
    [InlineData("DevOps Engineer", "Jag söker jobb inom IT, kan du hjälpa mig?", "heltidsjobb inom programmering, drift eller support")]
    [InlineData("Embedded Software Engineer", "Jag söker jobb inom inbyggda system, kan du hjälpa mig?", "heltidsjobb inom programmering, gärna inbyggda system")]
    [InlineData("Data Engineer", "Jag söker jobb inom data, kan du hjälpa mig?", "heltidsjobb inom programmering eller data")]
    [InlineData("Data Center Engineer", "Jag söker jobb inom IT, kan du hjälpa mig?", "heltidsjobb inom programmering, drift eller support")]
    [InlineData("Data Engineer – Microsoft Fabric", "Jag söker jobb inom data, kan du hjälpa mig?", "heltidsjobb inom programmering eller data")]
    [InlineData("AI Engineer", "Jag söker jobb som utvecklare, kan du hjälpa mig?", "heltidsjobb som utvecklare")]
    [InlineData("Utvecklare till Firma", "Jag söker jobb som utvecklare, kan du hjälpa mig?", "heltidsjobb som utvecklare")]
    [InlineData("Cybersäkerhetsspecialist", "Jag söker jobb inom IT-säkerhet, kan du hjälpa mig?", "heltidsjobb inom programmering eller IT-säkerhet")]
    [InlineData("Säkerhetsspecialist inom produktutveckling", "Jag söker jobb inom IT, kan du hjälpa mig?", "heltidsjobb inom programmering eller något närliggande")]
    [InlineData("Integrationsutvecklare", "Jag söker jobb som utvecklare, kan du hjälpa mig?", "heltidsjobb som utvecklare")]
    [InlineData("Senior Automation Consultant | UiPath & Power Automate", "Jag söker jobb som utvecklare, kan du hjälpa mig?", "heltidsjobb som utvecklare")]
    [InlineData("Automationstekniker", "Jag söker jobb inom inbyggda system, kan du hjälpa mig?", "heltidsjobb inom programmering, gärna inbyggda system")]
    [InlineData("Affärsutvecklare", "Jag söker jobb inom IT, kan du hjälpa mig?", "heltidsjobb inom programmering eller något närliggande")]
    public void Asks_for_the_kind_of_job_they_have(string headline, string subject, string wish)
    {
        var o = Write(OutreachKind.Other, "Vi är ett team som söker dig", headline);
        Assert.Equal(subject, o.Subject);
        Assert.StartsWith($"Jag letar efter mitt första {wish}. Kan du hjälpa mig,", o.Body);
    }

    [Fact]
    public void Consultants_are_asked_about_their_customers_too()
    {
        Assert.Contains("ett jobb hos er eller hos en kund,", Write(OutreachKind.Other, "Vi är ett team som söker dig", employer: "Firma Consulting AB").Body);
        Assert.Contains("ett jobb hos er, någon", Write(OutreachKind.Other, "Vi är ett team som söker dig", employer: "Firma AB").Body);
        Assert.Contains("ett jobb hos er, någon", Write(OutreachKind.Other, "Vi är ett team som söker dig", employer: "Firma Research AB").Body);
    }

    [Fact]
    public void Says_where_I_would_move_by_where_the_job_is()
    {
        var facts = new OutreachFacts
        {
            Swedish = "Jag vill jobba {hours}. {place}", English = "I want to work {hours}. {place}", Proof = Facts.Proof,
            Places = [new() { Regions = ["Norrbottens län"], Swedish = "Jag bor här." }, new() { Swedish = "Jag kan flytta." }],
        };
        string In(string? region) => OutreachText.Write(new Ad { Id = "1", Headline = "Utvecklare", Link = "", Text = "Vi är ett team som söker dig" },
            new SavedAd("1", "Utvecklare", "Firma", null, region, null, "", null, "Heltid", 12, "", DateTime.Today, Mark.None, null), OutreachKind.Ask, Anna, facts).Body;
        Assert.Contains("Jag vill jobba heltid. Jag bor här.", In("Norrbottens län"));
        Assert.Contains("Jag vill jobba heltid. Jag kan flytta.", In("Skåne län"));
        Assert.Contains("Jag kan flytta.", In(null));
    }

    [Fact]
    public void No_file_means_no_emails_and_half_a_file_says_so()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        Assert.Null(OutreachFacts.Load(dir));
        File.WriteAllText(Path.Combine(dir, "outreach.json"), """{ "swedish": "Hej" }""");
        Assert.Contains("english", Assert.Throws<InvalidDataException>(() => OutreachFacts.Load(dir)).Message);
        Directory.Delete(dir, true);
    }
}

public class OutreachRunTests : IDisposable
{
    static readonly DateTime Now = new(2027, 1, 12, 10, 0, 0);
    static readonly Settings Settings = new() { MinPoints = 12, Places = new() { ["Stockholms län"] = 7, ["Norrbottens län"] = 5 } };
    readonly string _db = $"Data Source=file:people{Guid.NewGuid():N}?mode=memory&cache=shared";
    readonly AdStore _ads;
    readonly MailStore _mails;
    readonly OutreachStore _outreach;
    readonly Dictionary<string, Ad> _site = [];
    readonly HashSet<string> _siteDown = [];
    readonly FakeSender _sender = new();
    readonly Profile _me = new() { Name = "Test Person", Phone = "070-000 00 00", Portfolio = "https://example.com", CvSwedish = Path.GetTempFileName(), CvEnglish = "gone.pdf" };

    public OutreachRunTests() { _ads = new AdStore(_db); _mails = new MailStore(_db); _outreach = new OutreachStore(_db); }
    public void Dispose() { File.Delete(_me.CvSwedish); _outreach.Dispose(); _mails.Dispose(); _ads.Dispose(); }

    sealed class FakeSender : IMailSender
    {
        public List<MimeMessage> Sent { get; } = [];
        public string? Refuse { get; set; }
        public bool Down { get; set; }
        public Task CheckAsync(CancellationToken ct = default) => Down ? throw new MailException("No internet.") : Task.CompletedTask;
        public Task<string?> SendAsync(MimeMessage m, CancellationToken ct = default)
        {
            if (Down) throw new MailException("No internet.");
            if (Refuse is null) Sent.Add(m);
            return Task.FromResult(Refuse);
        }
    }

    /// <summary>A job in the list, with someone to write to.</summary>
    void Job(string id, string? person = "Anna Berg", int points = 15, string employer = "Firma AB", string? region = "Stockholms län", string? apply = null, DateTime? deadline = null, string title = "Utvecklare")
    {
        var ad = new Ad
        {
            Id = id, Headline = $"{title} {id}", Employer = employer, Region = region, Link = "https://example.com", Deadline = deadline ?? Now.AddDays(20),
            Text = "Vi söker dig som är bra på det vi gör och vill jobba med oss.", ApplyEmail = apply,
            Contacts = person is null ? [] : [new(person, $"{person.Split(' ')[0].ToLowerInvariant()}{id}@firma.se", null)],
        };
        _site[id] = ad;
        _ads.AddNew([new ScoredAd(ad, points, [])], Now.AddHours(-1));
    }

    /// <summary>A company whose website takes open applications, with an email ready for it.</summary>
    void OpenApplication(string id, string employer = "Firma AB")
    {
        Job(id, points: 0, employer: employer);
        _ads.SetDeadline(id, null);
        _site[id] = _site[id] with { Deadline = null };
        Assert.True(_outreach.Add(new(id, OutreachKind.Open, Language.Swedish, "Spontanansökan", "Hej hej", AdPeople.Find(_site[id]).Single().Fingerprint), Now));
    }

    Task<Ad?> Read(SavedAd job, CancellationToken ct) =>
        _siteDown.Contains(job.Id) ? throw new AdSourceException("The site is down.") : Task.FromResult(_site.GetValueOrDefault(job.Id));
    Task<List<string>> WriteAsync(DateTime? now = null) => OutreachRun.WriteNewAsync(Settings, _ads, _mails, _outreach, OutreachTextTests.Facts, Read, now ?? Now);
    Task<string?> SendAsync(DateTime now) => OutreachRun.SendNextAsync(_ads, _outreach, OutreachTextTests.Facts, _me, "me@icloud.com", _sender, Read, now);
    async Task Queued(string id) { await WriteAsync(); Assert.Equal(1, OutreachRun.Queue(_ads, _outreach, new HashSet<string> { id }, Now)); }

    [Fact]
    public async Task Writes_to_the_people_behind_new_jobs_once()
    {
        Job("1");
        Job("2", apply: "jobb@firma.se");
        Job("3", points: 2);                                // too senior for me, but they may take juniors
        Job("4", points: 2, employer: "Solna kommun");      // has to advertise every job
        Job("5", points: 2, employer: "Annat AB", region: "Skåne län"); // anywhere in Sweden
        Job("6", person: null);
        Job("7", points: 2, employer: "Affären AB", title: "Säljare");  // not a tech job
        Job("ashby:abroad:8", points: 2, employer: "Abroad Inc", region: null); // a company's own site, and not in Sweden
        Assert.Equal(["1", "2", "3", "5"], (await WriteAsync()).Order());
        Assert.Equal([OutreachKind.Ask, OutreachKind.Apply, OutreachKind.Other], new[] { "1", "2", "3" }.Select(i => _outreach.Find(i)!.Kind));
        Assert.Empty(await WriteAsync(Now.AddHours(4)));
    }

    [Theory]
    [InlineData("Backendutvecklare", true)]
    [InlineData("Utvecklare", true)]
    [InlineData("QA Engineer", true)]
    [InlineData("PLC-programmerare", true)]
    [InlineData("Förpackningsutvecklare", false)]
    [InlineData("Product Developer - Dietary Supplements", false)]
    [InlineData("QA-konsult med erfarenhet av aseptisk fyllning", false)]
    [InlineData("QA/QC Engineer", false)]
    [InlineData("CNC-fräsare med erfarenhet av CAM-programmering", false)]
    public async Task Asks_only_companies_with_tech_jobs(string title, bool asks)
    {
        Job("1", points: 2, title: title);
        Assert.Equal(asks, (await WriteAsync()).Count == 1);
    }

    [Fact]
    public async Task Asks_a_company_about_juniors_once()
    {
        Job("1", points: 2, employer: "Friday Väst AB");
        Job("2", points: 2, employer: "Friday Öst AB", person: "Bo Ek");
        Job("3", employer: "Friday Öst AB", person: "Eva Lind");       // a job that fits is something else
        Assert.Equal(["1", "3"], (await WriteAsync()).Order());
    }

    [Fact]
    public async Task Nobody_gets_two_emails()
    {
        Job("1"); Job("2");
        _site["2"] = _site["2"] with { Contacts = _site["1"].Contacts };
        Assert.Single(await WriteAsync());
    }

    [Fact]
    public async Task Asks_how_it_is_going_a_week_after_I_applied_unless_they_have_answered()
    {
        Job("1"); Job("2");
        _outreach.LastLook = Now; // the jobs came before that, so there's no question about them
        foreach (var id in new[] { "1", "2" }) _ads.SetMark(id, Mark.Applied, Now);
        _mails.Add(new MailHeader("INBOX", 1, "m", null, "a@b.se", null, "Intervju", Now, false), "", new MailMatch(_ads.Find("2")!, ""), new MailSort(MailKind.Interview, ""), Now);
        Assert.Empty(await WriteAsync(Now.AddDays(6)));
        Assert.Equal(["1"], await WriteAsync(Now.AddDays(7)));
        Assert.Equal(OutreachKind.FollowUp, _outreach.Find("1")!.Kind);
    }

    [Fact]
    public async Task Sends_nothing_until_I_say_so_and_then_one_at_a_time()
    {
        Job("1"); Job("2", apply: "jobb@firma.se");
        await WriteAsync();
        Assert.Null(await SendAsync(Now.AddDays(1)));

        OutreachRun.Queue(_ads, _outreach, new HashSet<string> { "1", "2" }, Now);
        Assert.Null(await SendAsync(Now));                              // a minute to change my mind
        Assert.Equal("2", await SendAsync(Now.AddMinutes(5)));          // applications before questions
        Assert.Null(await SendAsync(Now.AddMinutes(6)));                // the other one is due, but not in the same minute
        Assert.Equal("1", await SendAsync(Now.AddMinutes(8)));
        Assert.Null(await SendAsync(Now.AddDays(1)));

        var mail = _sender.Sent[1];
        Assert.Equal(("anna1@firma.se", "me@icloud.com"), (mail.To.Mailboxes.Single().Address, mail.From.Mailboxes.Single().Address));
        Assert.StartsWith("Hej Anna,\n\nJag såg er annons \"Utvecklare 1\"", mail.TextBody);
        Assert.EndsWith("Med vänliga hälsningar,\nTest Person\n070-000 00 00\nhttps://example.com\n", mail.TextBody);
        Assert.Equal(Path.GetFileName(_me.CvSwedish), mail.Attachments.Single().ContentDisposition!.FileName);
        Assert.EndsWith("@icloud.com", mail.MessageId);                 // and not my Mac's name
        Assert.Equal((Mark.Saved, Mark.Applied), (_ads.Find("1")!.Mark, _ads.Find("2")!.Mark));
        Assert.False(_outreach.Set("1", OutreachStatus.Ready));         // gone is gone
    }

    [Fact]
    public async Task Never_guesses_when_the_ad_has_changed()
    {
        Job("1"); Job("2");
        await WriteAsync();
        OutreachRun.Queue(_ads, _outreach, new HashSet<string> { "1", "2" }, Now);
        _site["1"] = _site["1"] with { Contacts = [new("Bo Ek", "bo@firma.se", null)] };
        _site.Remove("2");
        await SendAsync(Now.AddHours(1));
        await SendAsync(Now.AddHours(1));
        Assert.Empty(_sender.Sent);
        Assert.All(_outreach.All(), o => Assert.Equal(OutreachStatus.Failed, o.Status));
    }

    [Fact]
    public async Task An_open_application_goes_last_and_counts_as_applied_unless_it_comes_back()
    {
        OpenApplication("open-firma.se");
        Job("1", points: 2, employer: "Annat AB");
        Job("2", points: 2);                        // the same company as the open one, so it isn't asked about juniors too
        Assert.Equal(["1"], await WriteAsync());
        Assert.Equal(2, OutreachRun.Queue(_ads, _outreach, new HashSet<string> { "open-firma.se", "1" }, Now));
        Assert.Equal("1", await SendAsync(Now.AddHours(1)));
        Assert.Equal("open-firma.se", await SendAsync(Now.AddHours(2)));
        Assert.Equal(Mark.Applied, _ads.Find("open-firma.se")!.Mark);

        var source = new Mailbox([new("INBOX", 1, "b", null, "postmaster@firma.se", null, "Undelivered", Now.AddHours(3), false)], $"No such user: {_sender.Sent[1].To.Mailboxes.Single().Address}");
        await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new SaysNo(), Now.AddHours(4), outreach: _outreach);
        Assert.Equal((Mark.Saved, OutreachStatus.Failed), (_ads.Find("open-firma.se")!.Mark, _outreach.Find("open-firma.se")!.Status));
    }

    [Fact]
    public async Task A_website_that_is_down_gets_one_more_try_while_the_others_go()
    {
        OpenApplication("open-a.se", "Aa AB");
        OpenApplication("open-b.se", "Bb AB");
        OutreachRun.Queue(_ads, _outreach, new HashSet<string> { "open-a.se", "open-b.se" }, Now);
        _siteDown.Add("open-a.se");
        Assert.Equal("open-a.se", await SendAsync(Now.AddMinutes(30)));
        Assert.Equal((OutreachStatus.Queued, "The site is down.", Now.AddMinutes(90)), (_outreach.Find("open-a.se")!.Status, _outreach.Find("open-a.se")!.Problem, _outreach.Find("open-a.se")!.SendAt));
        Assert.Equal("open-b.se", await SendAsync(Now.AddMinutes(31)));
        Assert.Single(_sender.Sent);
        await SendAsync(Now.AddMinutes(95));
        Assert.Equal((OutreachStatus.Failed, "The site is down."), (_outreach.Find("open-a.se")!.Status, _outreach.Find("open-a.se")!.Problem));

        // It works again and I press Try again.
        _siteDown.Clear();
        _outreach.Set("open-a.se", OutreachStatus.Ready);
        OutreachRun.Queue(_ads, _outreach, new HashSet<string> { "open-a.se" }, Now.AddHours(2));
        await SendAsync(Now.AddHours(3));
        Assert.Equal((OutreachStatus.Sent, null), (_outreach.Find("open-a.se")!.Status, _outreach.Find("open-a.se")!.Problem));
    }

    [Theory]
    [InlineData("open-a.se", true)]   // my own internet is gone, so it isn't about their website
    [InlineData("1", false)]          // Platsbanken has all the others too
    public async Task Everything_waits_when_it_is_not_about_one_website(string id, bool offline)
    {
        if (id == "1") Job("1"); else OpenApplication(id);
        await WriteAsync();
        OutreachRun.Queue(_ads, _outreach, new HashSet<string> { id }, Now);
        _siteDown.Add(id);
        _sender.Down = offline;
        await Assert.ThrowsAnyAsync<Exception>(() => SendAsync(Now.AddHours(1)));
        Assert.Equal((OutreachStatus.Queued, null), (_outreach.Find(id)!.Status, _outreach.Find(id)!.Problem));
    }

    [Fact]
    public async Task Leaves_a_job_I_have_put_away_alone()
    {
        Job("1");
        await Queued("1");
        _ads.SetMark("1", Mark.NotInterested, Now);
        await SendAsync(Now.AddHours(1));
        Assert.Empty(_sender.Sent);
        Assert.Equal(OutreachStatus.Skipped, _outreach.Find("1")!.Status);
    }

    [Fact]
    public async Task Keeps_the_email_when_there_is_no_internet_but_not_when_it_may_have_gone()
    {
        Job("1");
        await Queued("1");
        _sender.Down = true;
        await Assert.ThrowsAsync<MailException>(() => SendAsync(Now.AddHours(1)));
        Assert.Equal(OutreachStatus.Queued, _outreach.Find("1")!.Status);

        (_sender.Down, _sender.Refuse) = (false, "It may have gone.");
        await SendAsync(Now.AddHours(1));
        Assert.Equal((OutreachStatus.Failed, "It may have gone."), (_outreach.Find("1")!.Status, _outreach.Find("1")!.Problem));
        Assert.Null(await SendAsync(Now.AddHours(2))); // not tried again by itself
    }

    [Fact]
    public async Task Waits_for_morning_if_the_Mac_slept_through_the_right_time()
    {
        Job("1"); Job("2", deadline: Now.Date);
        await WriteAsync();
        OutreachRun.Queue(_ads, _outreach, new HashSet<string> { "1", "2" }, Now);
        Assert.Equal("2", await SendAsync(Now.Date.AddHours(21)));   // closes today, so it can't wait
        await SendAsync(Now.Date.AddHours(22));
        Assert.Single(_sender.Sent);
        Assert.Equal(Now.Date.AddDays(1).AddHours(8.5), _outreach.Find("1")!.SendAt);
    }

    [Fact]
    public async Task In_the_holidays_a_question_about_the_job_goes_before_one_for_help()
    {
        var christmas = new DateTime(2026, 12, 24, 8, 0, 0);
        Job("1", deadline: new(2027, 1, 6)); // fits
        Job("2", "Bo Ek", points: 0, employer: "Annat AB", deadline: new(2027, 1, 6));
        var plan = OutreachRun.Plan(_ads, _outreach, (await WriteAsync(christmas)).ToHashSet(), christmas);
        Assert.Equal((new DateTime(2026, 12, 28, 8, 30, 0), new DateTime(2027, 1, 4, 8, 30, 0)), (plan["1"], plan["2"]));
    }

    [Fact]
    public async Task No_hurry_any_more_when_the_ad_has_got_more_time()
    {
        Job("1", deadline: Now.Date);
        await Queued("1");
        _site["1"] = _site["1"] with { Deadline = Now.Date.AddDays(20) };
        await SendAsync(Now.Date.AddHours(21));
        Assert.Empty(_sender.Sent);
        Assert.Equal(Now.Date.AddDays(1).AddHours(8.5), _outreach.Find("1")!.SendAt);
        Assert.Equal(Now.Date.AddDays(20), _ads.Find("1")!.Deadline);
    }

    [Fact]
    public async Task An_email_is_put_away_when_its_ad_closes_first()
    {
        Job("1", deadline: Now.Date); Job("2");
        await WriteAsync();
        Assert.Equal(1, OutreachRun.Queue(_ads, _outreach, new HashSet<string> { "1", "2" }, Now.AddDays(1)));
        Assert.Equal([OutreachStatus.Skipped, OutreachStatus.Queued], new[] { "1", "2" }.Select(i => _outreach.Find(i)!.Status));
    }

    [Fact]
    public async Task Says_that_I_applied_if_I_have_since()
    {
        Job("1");
        await Queued("1");
        _ads.SetMark("1", Mark.Applied, Now);
        await SendAsync(Now.AddHours(1));
        Assert.Contains("Jag har precis sökt tjänsten \"Utvecklare 1\" hos er och vill gärna", _sender.Sent.Single().TextBody);
    }

    [Fact]
    public async Task An_email_stopped_halfway_is_not_sent_again()
    {
        Job("1");
        await Queued("1");
        Assert.True(_outreach.Start("1"));
        Assert.False(_outreach.Start("1"));
        Assert.Equal(1, _outreach.CloseUnfinished());
        Assert.Equal(OutreachStatus.Failed, _outreach.Find("1")!.Status);
    }

    [Fact]
    public async Task A_skipped_email_makes_room_for_another_to_the_same_person()
    {
        Job("1"); Job("2");
        _site["2"] = _site["2"] with { Contacts = _site["1"].Contacts };
        var first = (await WriteAsync()).Single();
        Assert.True(_outreach.Set(first, OutreachStatus.Skipped));
        var other = _outreach.Find(first)! with { AdId = "x", Status = OutreachStatus.Ready };
        Assert.True(_outreach.Add(other, Now));
        Assert.False(_outreach.Set(first, OutreachStatus.Ready)); // now they have that one
    }

    [Fact]
    public async Task Knows_the_answer_to_an_email_of_mine()
    {
        Job("1"); Job("2", points: 2, person: "Bo Ek");
        await WriteAsync();
        OutreachRun.Queue(_ads, _outreach, new HashSet<string> { "1", "2" }, Now);
        await SendAsync(Now.AddHours(1));
        await SendAsync(Now.AddHours(2));
        var id = _outreach.Find("1")!.MessageId!;

        MailHeader H(string m, string from, string subject, string? answers = null, bool auto = false) => new("INBOX", 1, m, null, from, null, subject, Now.AddHours(3), false, answers, auto);
        var source = new Mailbox([
            H("a", "kollega@annat.se", "Sv: hej", $"<{id}>"),                  // someone else answers for Anna
            H("b", "bo2@firma.se", "Sv: Jag söker jobb som utvecklare, kan du hjälpa mig?"),       // no, and I never applied for that one
            H("c", "anna1@firma.se", "Autosvar", $"<{id}>", auto: true),
        ]);
        var r = await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new SaysNo(), Now.AddHours(3), outreach: _outreach);

        Assert.Equal([("a", "1", true), ("b", "2", false)], r.New.Select(m => (m.MessageId, m.AdId!, m.Sure)));
        Assert.Equal((Mark.Rejected, Mark.None), (_ads.Find("1")!.Mark, _ads.Find("2")!.Mark));
    }

    [Theory]
    [InlineData(MailKind.Apply, Mark.Saved)]       // "please apply through the ad": I haven't yet
    [InlineData(MailKind.Question, Mark.Saved)]
    [InlineData(MailKind.Contact, Mark.Saved)]     // "talk to my colleague"
    [InlineData(MailKind.Received, Mark.Saved)]    // "thanks, I've passed it on"
    [InlineData(MailKind.Interview, Mark.Applied)]
    [InlineData(MailKind.Rejection, Mark.Rejected)]
    public async Task An_answer_to_a_question_only_moves_the_job_when_it_should(MailKind kind, Mark mark)
    {
        Job("1");
        await Queued("1");
        await SendAsync(Now.AddHours(1));
        var source = new Mailbox([new("INBOX", 1, "a", null, "anna1@firma.se", null, "Sv: hej", Now.AddHours(2), false)]);
        var r = await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new Says(kind), Now.AddHours(3), outreach: _outreach);
        Assert.Equal((kind, "1", kind is MailKind.Interview or MailKind.Apply or MailKind.Question or MailKind.Contact), (r.New.Single().Kind, r.New.Single().AdId, r.New.Single().Important));
        Assert.Equal(mark, _ads.Find("1")!.Mark);
    }

    sealed class Says(MailKind kind) : IMailSorter
    {
        public Task<MailSort> SortAsync(MailHeader m, string body, string? job, CancellationToken ct = default) => throw new InvalidOperationException("This is an answer to me.");
        public Task<MailSort> SortAnswerAsync(MailHeader m, string body, Outreach mine, CancellationToken ct = default) => Task.FromResult(new MailSort(kind, "What they say."));
    }

    [Theory] // when the AI is off
    [InlineData(MailKind.Interview, "Kul att du hör av dig! Kan jag ringa dig i eftermiddag?")]
    [InlineData(MailKind.Interview, "Vi har inget ute just nu, men har du tid för ett kort samtal på tisdag?")]
    [InlineData(MailKind.Rejection, "Vi söker tyvärr bara personer med några års erfarenhet just nu.")]
    [InlineData(MailKind.Apply, "Vi tar bara emot ansökningar via annonsen, så skicka gärna in din ansökan där.")]
    [InlineData(MailKind.Apply, "Inget just nu, men registrera gärna ditt CV i vår databas.")]
    [InlineData(MailKind.Apply, "Yes, please apply through the link in the ad and we will get back to you.")]
    [InlineData(MailKind.Question, "Vad roligt! När skulle du kunna börja?")]
    [InlineData(MailKind.Question, "Skicka gärna dina betyg så tar jag en titt.")]
    [InlineData(MailKind.Contact, "Vi har tyvärr inget själva, men hör av dig till Carl på Bolaget, carl@bolaget.se.")]
    [InlineData(MailKind.Contact, "Kontakta gärna min kollega Eva som ansvarar för våra juniorer.")]
    [InlineData(MailKind.Contact, "We have nothing right now, but you should talk to Eva at Company, eva@company.com.")]
    [InlineData(MailKind.Contact, "Rollen är för senior, men du ska kontakta Firman, de har ofta juniora tjänster.")]
    [InlineData(MailKind.Contact, "I don't handle recruitment, but my colleague Eva does. You can reach her at eva@firma.se.")]
    [InlineData(MailKind.Interview, "Jag hjälper gärna till! Ring mig i morgon.")]
    [InlineData(MailKind.Received, "Vad kul! Jag skickar ditt CV vidare till min chef så hör vi av oss.")]
    [InlineData(MailKind.Rejection, "Unfortunately not. Feel free to reach out to us again in a year.")]
    [InlineData(MailKind.Received, "Tack! Jag har skickat det vidare till chefen som återkommer.")]
    [InlineData(MailKind.Received, "Tack! Jag ska prata med chefen och återkommer.")]
    [InlineData(MailKind.Test, "Som nästa steg vill vi att du gör ett kodtest.")]
    public async Task Sorts_an_answer_by_what_they_wrote_and_not_by_my_own_email(MailKind kind, string answer)
    {
        var mine = new Outreach("1", OutreachKind.Ask, Language.Swedish, "Fråga om tjänsten: Utvecklare", "", "");
        foreach (var quote in new[]
        {
            "\n\nDen tis 12 jan. 2027 kl. 10:00 skrev Test Person <me@icloud.com>:\n\n> Kan min profil passa? Tyvärr missade jag er intervju.",
            "\r\n\r\nOn Tue, 12 Jan 2027 at 10:00, Test Person <me@icloud.com> wrote:\r\n> Could we have an interview?",
            "\n\n________________________________\nFrån: Test Person <me@icloud.com>\nSkickat: den 12 januari 2027\n\nKan min profil passa? Då söker jag via annonsen.",
        })
        {
            var sort = await new RuleMailSorter().SortAnswerAsync(new("INBOX", 1, "a", null, "a@b.se", null, "Sv: Intervju", Now, false), "Hej,\n\n" + answer + "\n\nMvh Anna" + quote, mine);
            Assert.Equal(kind, sort.Kind);
            Assert.StartsWith("Hej,", sort.Summary);
            Assert.DoesNotContain("Test Person", sort.Summary);
        }
    }

    [Fact]
    public async Task One_refused_email_doesnt_stop_the_others_but_three_in_a_row_do()
    {
        string[] all = ["1", "2", "3", "4", "5", "6", "7"];
        foreach (var id in all) Job(id, employer: "Bolag" + id);
        await WriteAsync();
        Assert.Equal(all.Length, OutreachRun.Queue(_ads, _outreach, all.ToHashSet(), Now));
        var refusals = new Refusals();
        var at = Now;
        async Task Next(string id, string? refuse, bool gone = false)
        {
            if (gone) _site.Remove(id);
            _sender.Refuse = refuse;
            Assert.Equal(id, await SendAsync(at += SendPlan.Gap));
            Assert.Equal(refuse is null && !gone ? OutreachStatus.Sent : OutreachStatus.Failed, _outreach.Find(id)!.Status);
            refusals.Add(_outreach.Find(id));
        }
        await Next("1", "iCloud refused this email.");
        await Next("2", null);                            // this one went, so it was about the first one
        await Next("3", "iCloud refused this email.");
        await Next("4", "iCloud refused this email.");
        await Next("5", null, gone: true);                // never tried, since the ad is gone
        Assert.False(refusals.TooMany);
        await Next("6", "iCloud refused this email.");
        Assert.True(refusals.TooMany);
        await Next("7", null);
        Assert.False(refusals.TooMany);
    }

    [Fact]
    public async Task An_application_that_comes_back_is_no_application()
    {
        Job("1", apply: "jobb@firma.se");
        await Queued("1");
        await SendAsync(Now.AddHours(1));
        Assert.Equal(Mark.Applied, _ads.Find("1")!.Mark);

        var source = new Mailbox([new("INBOX", 1, "b", null, "MAILER-DAEMON@mail.example.com", null, "Undelivered", Now.AddHours(2), false)], "Could not be delivered to <Jobb@firma.se>: no such user");
        var r = await MailWatcher.CheckAsync(Settings, "me@icloud.com", _ads, _mails, source, new SaysNo(), Now.AddHours(3), outreach: _outreach);
        Assert.Empty(r.New);
        Assert.Equal((Mark.Saved, OutreachStatus.Failed), (_ads.Find("1")!.Mark, _outreach.Find("1")!.Status));
    }

    sealed class Mailbox(List<MailHeader> list, string body = "Tyvärr inte just nu.") : IMailSource
    {
        public Task<List<MailHeader>> ListAsync(DateTime since, CancellationToken ct = default) => Task.FromResult(list);
        public Task<string> BodyAsync(MailHeader m, CancellationToken ct = default) => Task.FromResult(body);
        public Task<string> WithLinksAsync(MailHeader m, CancellationToken ct = default) => BodyAsync(m, ct);
    }

    sealed class SaysNo : IMailSorter
    {
        public Task<MailSort> SortAsync(MailHeader m, string body, string? job, CancellationToken ct = default) => Task.FromResult(new MailSort(MailKind.Rejection, "No."));
    }
}
