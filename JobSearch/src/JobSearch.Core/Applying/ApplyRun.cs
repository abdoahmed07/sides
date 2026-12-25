using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobSearch.Core.Fetching;
using JobSearch.Core.Letters;
using JobSearch.Core.People;
using JobSearch.Core.Scoring;
using JobSearch.Core.Storage;

namespace JobSearch.Core.Applying;

/// <summary>A job on its way out, with what's still missing.</summary>
public sealed record Candidate(FormApplication Application, SavedAd Job, List<Question> Missing);

/// <summary>
/// Applies for jobs through the companies' own forms, once a day, after I've pressed Start. It sends my details, my CV and
/// set sentences about me, and only answers a question that I've answered. No AI, so nothing is made up.
/// </summary>
public static class ApplyRun
{
    public const int PerDay = 10, PerCompanyAWeek = 2;

    /// <summary>An ad that asks for more years than this is left for me to decide.</summary>
    public const int MostYears = 3;
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(3);

    /// <summary>I've looked at a job that seemed too much for me, and it may go anyway.</summary>
    public const string SaidYes = "You said yes to this one.";

    // "Senior 5+ utvecklare": most of them say no to a student, so I pick the ones worth it. "Junior/senior" is fine.
    static readonly Regex TooMuch = Question.Words(@"\b(senior|seniora|lead|staff|principal|head of|\w*chef|manager|director|arkitekt|architect|expert)\b|\b[4-9]\s?\+");
    static readonly Regex AlsoNew = Question.Words(@"\b(junior|juniora|graduate|trainee|student|intern|praktik|entry)\b");
    static bool IsTooMuch(string title) => TooMuch.IsMatch(title) && !AlsoNew.IsMatch(title);

    // The list also finds jobs that only mention IT, like "Content Marketing Intern, SEO & AI Search".
    static readonly Regex OtherWork = Question.Words(@"\b(marketing|marknads\w*|content|copywriter|seo|sales|sälj\w*|försäljning\w*|account (manager|executive)|recruit\w*|rekryter\w*|talent|hr|controller|redovisning\w*|ekonom\w*|finance|legal|jurist|customer success|kund(service|support)\w*|lärare|teacher|affärsutveckl\w*|business develop\w*|bygg\w*|projektled\w*)\b");
    static readonly Regex MyWork = Question.Words("(?<!affärs)utveckl|(?<!business )develop|engineer|ingenjör|programmer|software|mjukvar|tekniker|technician|test");
    static bool IsOther(string title) => OtherWork.IsMatch(title) && !MyWork.IsMatch(title);

    // The last project before a degree, and work for people with their own company.
    static readonly Regex NotAJob = Question.Words(@"\b(thesis|exjobb\w*|examensarbete\w*|underkonsult\w*|konsultuppdrag\w*|subcontractors?|frilans\w*|freelance\w*)\b");

    /// <summary>Why a job with this title waits for my own yes. Null when it can go by itself.</summary>
    public static string? WhyMine(string title) => IsTooMuch(title) ? $"It's a job for someone with more years: \"{title}\". You decide."
        : NotAJob.IsMatch(title) ? $"It isn't an ordinary job: \"{title}\". You decide."
        : IsOther(title) ? $"It doesn't look like an IT job: \"{title}\". You decide." : null;

    static string SameJob(SavedAd j) => SendPlan.Company(j.Employer) is { Length: > 0 } company ? $"{company}|{j.Headline.Trim().ToLowerInvariant()}" : j.Id;

    static readonly string Script = ReadScript();
    static string ReadScript()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("teamtailor.js")!;
        return new StreamReader(s).ReadToEnd();
    }

    static readonly Regex Minus = new(@"(^|, )-\d");
    static readonly Regex Runs = Question.Words(@"\b(it|\w*tekniker|technician|\w*support|linux\w*|system(förvaltare|administratör|administrator)\w*|nätverk\w*|network\w*|\w*security)\b");

    /// <summary>
    /// The jobs it may apply for: the ones on my list, and the ones with a few points less when it's an IT job and nothing
    /// in the ad counts against me. Those ads just don't say much about what they work with.
    /// </summary>
    public static IEnumerable<SavedAd> Jobs(AdStore ads, Settings settings, DateTime now) =>
        ads.Open(now, Math.Min(settings.MinPoints, settings.ApplyPoints))
            .Where(j => j.Points >= settings.MinPoints || !Minus.IsMatch(j.Reasons) && (TechJobs.Is(j.Headline) || Runs.IsMatch(j.Headline)) && WhyMine(j.Headline) is null);

    /// <summary>Jobs that fit and have a form nobody has looked at. The ones I apply to by email aren't here.</summary>
    public static List<(SavedAd Job, string Url)> Unread(AdStore ads, ApplyStore apply, OutreachStore outreach, Settings settings, DateTime now)
    {
        var known = apply.All();
        var seen = known.Select(a => a.AdId).Concat(outreach.All().Where(o => o.IsApplication && o.Status != OutreachStatus.Skipped).Select(o => o.AdId)).ToHashSet();
        var urls = known.Select(a => a.Url).ToHashSet();
        return Jobs(ads, settings, now).Where(j => !seen.Contains(j.Id)).Select(j => (Job: j, Url: FormAddress.Of(j)))
            .Where(j => j.Url is not null && urls.Add(j.Url)).Select(j => (j.Job, j.Url!)).ToList();
    }

    /// <summary>Opens a form and saves what it asks. Nothing is filled in or sent.</summary>
    public static async Task<FormApplication> LookAsync(Browser browser, ApplyStore apply, SavedAd job, string url, DateTime now, CancellationToken ct = default)
    {
        var a = Sorted(new FormApplication(job.Id, url, ApplyStatus.Waiting, await ShapeAsync(browser, url, ct), now), job);
        apply.Save(a);
        return a;
    }

    static async Task<FormShape> ShapeAsync(Browser browser, string url, CancellationToken ct)
    {
        await browser.OpenAsync(url, ct);
        // The form is in the page from the start, the page's own code comes a moment later.
        await browser.UntilAsync("!!document.querySelector('#job-application-form input[type=file]')", TimeSpan.FromSeconds(6), ct);
        await browser.RunAsync<object>(Script, ct);
        return await browser.RunAsync<FormShape>("jobForm.read()", ct) ?? throw new BrowserException("The form couldn't be read.");
    }

    static FormApplication Sorted(FormApplication a, SavedAd job) => a.Form switch
    {
        null or { Open: false } => a with { Status = ApplyStatus.NoForm, Form = null },
        { RobotCheck: true } => a with { Status = ApplyStatus.Yours, Problem = "The form checks if a program fills it in, so this one is yours to send." },
        { Unknown: { Count: > 0 } u } => a with { Status = ApplyStatus.Yours, Problem = $"The form asks for something only you can fill in: {string.Join(", ", u)}." },
        { Questions: var q } when q.FirstOrDefault(q => q.Required && q.Kind == AskKind.Other) is { } odd =>
            a with { Status = ApplyStatus.Yours, Problem = $"The form asks for a video or a file{(odd.Title.Length > 0 ? $": {odd.Title}" : "")}." },
        { Title: var title } when a.Problem != SaidYes && (WhyMine(title) ?? WhyMine(job.Headline)) is { } why => a with { Status = ApplyStatus.Yours, Problem = why },
        _ => a with { Status = ApplyStatus.Waiting },
    };

    /// <summary>
    /// Everything that's waiting, in the order it goes: jobs that close within a week first, then the best fit.
    /// The ones where I haven't answered everything are last, with the fewest questions left first.
    /// </summary>
    public static List<Candidate> Waiting(AdStore ads, ApplyStore apply, Settings settings, Profile me, DateTime now)
    {
        var mine = new MyAnswers(apply.Answers(), me, now);
        var open = Jobs(ads, settings, now).ToDictionary(j => j.Id);
        // The same job is sometimes listed twice. It goes once, and not at all if I've dealt with the other one.
        var had = new[] { Mark.Applied, Mark.Rejected, Mark.NotInterested }.SelectMany(m => ads.Marked(m)).Select(SameJob).ToHashSet();
        return apply.All().Where(a => a is { Status: ApplyStatus.Waiting, Form: not null } && open.ContainsKey(a.AdId))
            .Select(a => new Candidate(a, open[a.AdId], a.Form!.Questions.Where(q => q.Required && mine.To(q, a.AdId, open[a.AdId].Employer, a.Url) is null).ToList()))
            .OrderBy(c => c.Missing.Count).ThenBy(c => c.Job.Deadline <= now.Date.AddDays(7) ? c.Job.Deadline!.Value : DateTime.MaxValue).ThenByDescending(c => c.Job.Points)
            .ToList().Where(c => had.Add(SameJob(c.Job))).ToList();
    }

    /// <summary>How many went today.</summary>
    public static int SentToday(ApplyStore apply, DateTime now) =>
        apply.All().Count(a => a.Status is ApplyStatus.Sending or ApplyStatus.Sent or ApplyStatus.Unsure && a.At?.Date == now.Date);

    /// <summary>The next ones to go: one a day and two a week to one company, and no more than the day has room for.</summary>
    public static List<Candidate> Next(List<Candidate> waiting, AdStore ads, ApplyStore apply, DateTime now)
    {
        var applied = ads.Marked(Mark.Applied).Where(j => j.MarkedAt > now.AddDays(-7)).Select(j => (Company: SendPlan.Company(j.Employer), At: j.MarkedAt!.Value)).ToList();
        var next = new List<Candidate>();
        foreach (var c in waiting.Where(c => c.Missing.Count == 0).Take(500))
        {
            if (next.Count + SentToday(apply, now) >= PerDay) break;
            var company = SendPlan.Company(c.Job.Employer);
            var same = applied.Where(a => a.Company == company).ToList();
            if (company.Length > 0 && (same.Count >= PerCompanyAWeek || same.Any(a => a.At.Date == now.Date))) continue;
            applied.Add((company, now));
            next.Add(c);
        }
        return next;
    }

    /// <summary>The letter for a form that has room for one: the same true sentences as in the emails.</summary>
    public static (string Text, Language Language) Letter(Ad ad, SavedAd job, OutreachFacts facts, Profile me)
    {
        var o = OutreachText.Write(ad, job, OutreachKind.Apply, new Person("", null), facts);
        return ($"{MailSender.Greeting(o.Language, null)}\n\n{o.Body.Trim()}\n\n{MailSender.SignOff(o.Language, me)}", o.Language);
    }

    /// <summary>What happened to one: Sent is what it says, and Picture shows the form and the page after it.</summary>
    public sealed record Outcome(ApplyStatus Status, string? Problem, byte[]? Form, byte[]? After);

    sealed record Sending(bool Gone, int Status, bool Thanks, bool Refused, List<string> Errors);

    /// <summary>
    /// Fills in one form and sends it. With <paramref name="onlyShow"/> it stops before anything leaves the Mac: the CV isn't
    /// added and the button isn't pressed. A form that has changed, or that says no, is never pushed.
    /// </summary>
    public static async Task<Outcome> SendAsync(Browser browser, Candidate c, AdStore ads, ApplyStore apply, OutreachFacts facts, Profile me,
        OutreachRun.ReadAd read, DateTime now, bool onlyShow = false, CancellationToken ct = default)
    {
        var id = c.Job.Id;
        Outcome Put(ApplyStatus status, string problem) { if (!onlyShow) apply.Set(id, status, problem); return new(status, problem, null, null); }

        if (await read(c.Job, ct) is not { } ad) return Put(ApplyStatus.NoForm, "The ad has been taken down.");
        if (ad.Deadline != c.Job.Deadline) ads.SetDeadline(id, ad.Deadline);
        if (c.Application.Problem != SaidYes && Scorer.YearsAsked($"{ad.Headline}\n{ad.Text}") is { } years and > MostYears) return Put(ApplyStatus.Yours, $"The ad asks for {years} years of experience, so you decide.");

        var a = Sorted(c.Application with { Form = await ShapeAsync(browser, c.Application.Url, ct) }, c.Job);
        if (a.Status != ApplyStatus.Waiting) return Put(a.Status, a.Problem ?? "The form is closed.");
        var mine = new MyAnswers(apply.Answers(), me, now);
        var said = a.Form!.Questions.Select(q => (Question: q, Answer: mine.To(q, id, c.Job.Employer, a.Url))).ToList();
        if (said.Any(s => s.Question.Required && s.Answer is null))
        {
            // The company has added a question since I looked. It's asked like the others.
            if (!onlyShow) apply.Save(a);
            return new(ApplyStatus.Waiting, "The form has a new question for you.", null, null);
        }

        var (letter, language) = Letter(ad, c.Job, facts, me);
        var cv = MailSender.Cv(me, language);
        if (!File.Exists(cv)) throw new BrowserException($"Can't find your {language} CV. Check the path under Your details.");
        var names = me.Name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var fill = JsonSerializer.Serialize(new
        {
            first = string.Join(' ', names.SkipLast(names.Length > 1 ? 1 : 0)), last = names.Length > 1 ? names[^1] : "", email = me.Email, phone = me.Phone, letter, show = onlyShow,
            answers = said.Where(s => s.Answer is not null).ToDictionary(s => s.Question.Id, s => s.Answer),
        });
        var empty = await browser.RunAsync<List<string>>($"jobForm.fill({fill})", ct) ?? [];
        if (empty.Count > 0) return Put(ApplyStatus.Yours, $"The form didn't take this by itself: {string.Join(", ", empty)}.");
        if (onlyShow) return new(ApplyStatus.Waiting, null, await browser.PictureAsync("jobForm.box()", ct), null);

        if (!await browser.ChooseFileAsync("jobForm.cvField()", cv, ct) || !await browser.UntilAsync("jobForm.cvUp()", TimeSpan.FromSeconds(40), ct))
            return Put(ApplyStatus.Yours, "The form didn't take your CV by itself.");
        var before = await browser.PictureAsync("jobForm.box()", ct);
        var sent = new SentForm(a.Form.Letter ? letter : "", Path.GetFileName(cv),
            said.Where(s => s.Answer is not null).Select(s => new Said(s.Question.Title, s.Answer!)).ToList());
        if (!apply.Start(id, sent, now)) return new(ApplyStatus.Waiting, "This one has been changed since.", null, null);

        // Not stopped halfway when the app closes, or nobody would know if it went.
        Sending? r = null;
        string? problem = null;
        try { r = await browser.RunAsync<Sending>("jobForm.send()", CancellationToken.None); }
        catch (BrowserException e) { problem = e.Message; }
        byte[]? after = null;
        try { after = await browser.PictureAsync(ct: CancellationToken.None); } catch (BrowserException) { }

        var status = r switch
        {
            { Thanks: true } => ApplyStatus.Sent,
            { Refused: true } => ApplyStatus.Failed, // only a clear no: anything else may have arrived
            _ => ApplyStatus.Unsure,
        };
        problem = status switch
        {
            ApplyStatus.Sent => null,
            ApplyStatus.Failed => $"The form said no{(r!.Errors.Count > 0 ? ": " + string.Join(" ", r.Errors) : ", without saying why.")}",
            _ => problem ?? "It was sent, but no thank-you page showed up. Look at the picture.",
        };
        apply.Finish(id, status, problem);
        if (status == ApplyStatus.Sent) ads.SetMark(id, Mark.Applied, now);
        return new(status, problem, before, after);
    }
}
