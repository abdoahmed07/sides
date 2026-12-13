# JobSearch

A website on my Mac that shows me the new job ads that fit me, helps me apply, and watches my email for the answers. It fetches ads from Arbetsförmedlingen, and remote jobs from anywhere that I can apply for, every morning, gives each one points from my settings, shows why, and keeps track of what I've applied to and where I was turned down.

```
 15  Junior Cloud RAN Layer 1 SW Developer · Ericsson AB
     Stockholm, heltid · 7 days left
     +3 Stockholms län, +6 Python, C++, Git, Linux, +3 junior, +3 graduate
     https://ericsson-ab.contactrh.com/jobs/9669/44600481
```

It has three parts: finding jobs, applying (cover letters and a form filler), and an email watcher that spots interview invites. Everything that goes out, an application or a reply, I read and send myself.

## Running it

Needs the .NET 10 SDK.

```bash
scripts/install.sh
```

This builds everything into `~/.jobsearch` and sets up three things on the Mac:
- **The website** at http://localhost:5317, always running. It only listens on this Mac.
- **The morning check** at 08:00 (or when the Mac wakes up). It fetches new ads and sends a notification like "4 new jobs fit you".
- **The email check** every 30 minutes, once the mail password is in the Keychain. It sends a notification like "Interview: Anna Lind".

`scripts/uninstall.sh` turns them off. Settings (`settings.json`) and saved ads (`jobs.db`) stay in `~/.jobsearch`. Run `install.sh` again after changing the code.

### The website

- **To look at:** every ad that fits and that I haven't decided on, best first. New ones are marked New.
- **Apply** opens a panel with:
  - a button that opens the employer's application page in a new tab
  - my details (name, email, phone, city, postal code, links), each with a Copy button
  - buttons that show my English or Swedish CV in Finder, ready to drag onto the form
  - a cover letter for that job, written by a local AI from the ad and my details, which I read, change and copy, or save as a PDF for forms that want a file
  - for ads that want the application by email, an "Apply by email" part: the address (from Platsbanken's apply field, or from the ad text when it's next to words like "ansökan" or "CV"), their reference in the subject, and a short email in the ad's language. "Make the email in Mail" makes a new message in Mail through AppleScript, with my CV and the cover letter as a PDF attached. (An .eml file marked `X-Unsent` opens read-only in Apple Mail, so that doesn't work.) The Mac asks once if the tool may control Mail. I check it and press send. The apply address is only read when I apply, never stored
  - "Yes, I sent it", which moves the job to Applied
- Each job is either applied for or not interested. There's no Saved list, so nothing piles up.
- **Rejected:** a job moves there by itself when a rejection email is surely about it. Sure means the email names the role, or I applied to only one job at that company. If the email names another role at the company, it isn't linked to my job at all. If it's a guess, it's linked but nothing moves until I pick the job. Deleting the email or sorting it as something else moves the job back to Applied.
- **Not interested** hides an ad for good. Every change can be undone.
- Tick several ads to save, hide or apply to them together.
- **Your details** (top right) holds what the panel shows, plus "About me for cover letters": the only facts the AI may use. Saved in `~/.jobsearch/profile.json`, never in the repo.

### The Fill form button

Safari only allows real extensions through Xcode, so the form filler is a bookmark instead (`src/JobSearch.Web/wwwroot/filler.js`). The site's "Fill-form button" page gives it with my details put inside, ready to drag to the Favorites bar. On an application page it:

- finds fields by their autocomplete, name, id, label and placeholder, in English and Swedish, and skips ones about a company, a reference or salary
- puts the LinkedIn and GitHub links in fields that name them, and my portfolio in any other link field ("Link", "URL", "Länk", "Other links", or a web address field with no label). Fields about a referral, the company or where I found the job stay empty
- fills street address fields (not "address line 2" or a company address)
- fills "why are you interested in this job?" with the short answer, and löneanspråk or salary fields with the salary wish from Your details. Both are checked before the skip words, since those questions often say "company" or "lön"
- sets values the way React, Vue and Ember forms notice, and outlines each filled field in green
- pastes the cover letter from the clipboard, if it looks like a letter (press "Copy letter" first)
- never ticks a box, never uploads anything and never sends the form

Teamtailor forms (about a third of all ads) are the same on every company site and fill completely. Varbi asks for a Varbi account, which keeps my details after the first time. Tested in Chromium on two live Teamtailor forms and a test form. Not tested in Safari itself yet.

### Cover letters

They're written by [Ollama](https://ollama.com) running on the Mac, free and offline, with the model in `settings.json` (`gemma4:12b` by default):

```bash
brew install ollama && brew services start ollama
ollama pull gemma4:12b
```

The letter writer sits behind one interface (`ILetterWriter`), so a paid model can replace it later. The prompt tells it to use only facts from "About me", never to claim skills I don't have, and to write plainly. It still makes mistakes, so I read every letter before I send it. Letters are saved per job, with my edits.

"Save as PDF" writes the letter as an A4 PDF with my name and contact line on top, into `~/.jobsearch/letters/`, and shows it in Finder to drag onto the form. The PDF is written by hand in `LetterPdf.cs` (Helvetica, so å, ä and ö work), with no PDF library.

After the letter it also writes a short answer (two to four sentences) for forms that ask why I want the job. Copy letter copies both: the letter as plain text for pasting by hand, and an HTML copy that carries the short answer for the Fill form button.

### Remote jobs from abroad

Besides Platsbanken it fetches remote jobs from [Himalayas](https://himalayas.app/api), a free API with about 120,000 remote jobs. Its terms allow a personal tool like this within the rate limits, and it pauses between pages and waits when asked to. Only jobs I can actually apply for are kept:

- open to Sweden: the job lists no countries, or lists Sweden (EU-wide jobs list every EU country)
- working hours that include Swedish time (UTC+1 or +2)
- employed, not contractor, since invoicing would need my own company (`remoteContractors` in settings turns this on)
- not asking for US or UK citizenship or work rights, living there, or a security clearance

On 3 December that kept 203 of 444 jobs, and 18 had 6 points or more. Remote cards say where the job is open, like "Remote, 52 countries". Himalayas can't give one job back later, so the text of remote jobs that fit is kept for the cover letter.

### Email

The Email tab shows the answers to my applications. Every 30 minutes (or with "Check email") it reads my iCloud inbox and junk folder over IMAP. It only reads. It never sends, moves, deletes or marks anything as read.

1. It lists new emails by sender and subject only. One is worth opening if it's from a company I applied to, from a recruiting site (Teamtailor, Varbi, Workday and about 30 more), or a personal email with job words in the subject. Newsletters are left alone.
2. It links the email to the job, checking the role the email names, by the sender's domain (`goteborgsstad.se` is Göteborgs Stad), the sender's name, or the company name in the subject or text.
3. The local AI sorts it: interview, test, offer, rejection, "got your application", other, or not about a job at all. If the AI is off, phrases like "tyvärr" and "boka en tid" sort it instead.
4. Interviews, tests and offers go first and send a notification. A rejection moves its job to Rejected, as above. The Applied tab shows the newest answer on each job.
5. "Write a reply" drafts an answer with the AI. When they offer times it writes them as `[välj: ...]` for me to pick, and it never makes up dates. "Open in Mail" puts it in a new Mail draft, and I press send.

The first check reads the last 60 days. Emails that aren't about jobs are never saved, only a fingerprint of their id so they aren't read again. Job emails stay in `~/.jobsearch/jobs.db`.

Setup, once:
1. Make an app-specific password at [account.apple.com](https://account.apple.com) (Sign-In and Security, App-Specific Passwords).
2. Put it in the Keychain: `security add-generic-password -s jobsearch-mail -a me@icloud.com -w`. It asks for the password, so it never lands in the shell history.

### The command

The same things work from the terminal too:

```bash
dotnet run --project src/JobSearch.Cli -- help
dotnet test
```

| Command | What it does |
|---|---|
| `jobs` | Fetch, then show the ads that fit and that I haven't looked at yet |
| `jobs --all` | Every open ad that fits |
| `jobs applied ID` / `no ID` / `unmark ID` | Mark an ad |
| `jobs applied` | What I've applied to, and where I was turned down |
| `jobs rescore` | Fetch every open ad again and give new points, after changing the settings |
| `jobs mail` | Read new mail and show the emails about my jobs |

## Inbox: only the important email, and search

A second app in the same repo, at http://localhost:5318. It reads all my email, lets the local AI pick out the emails that matter, and makes everything searchable. It only reads. Nothing in the mailbox is moved, deleted or marked as read, and nothing leaves the Mac.

```bash
scripts/install-inbox.sh
```

A job email is in both apps. Ticking it off in one ticks it off in the other too, matched by its Message-ID.

This builds it into `~/.inbox` and keeps the website running. The website checks for new mail by itself every 15 minutes. Settings are in `~/.inbox/settings.json`: the mailbox, the Keychain name of the password (it can use the same one as the job tool), how far back to read, and a line about me for the AI.

- **Important:** newsletters, ads, receipts, social media and "we got your application" emails stay out. People writing to me, school, answers about jobs, money, bookings and unexpected security alerts get in. Each one gets a category and a one-line summary like "Ericsson rejected your application for Verification Developer."
- **Done:** the ✓ on an email moves it out of Important once I've dealt with it. It stays in Everything and in search, and Undo puts it back. Replying marks it done too.
- **Replies:** in an open email, I can say what to answer ("yes, Tuesday at 10 works") and the local AI writes the reply in the email's language, signed with my name. Anything only I can decide goes in [brackets]. Open in Mail makes a new message to their Reply-To address, with their email quoted under it. I press send in Mail. The first time, the Mac asks if inbox-web may control Mail.
- **It learns from me:** the star marks one email important or not. "Always important from…" and "Never important from…" count for every email from that sender, old and new. Anyone I've written to counts as important.
- **Search:** every folder, sent mail too, back a year (or all of it). Words match from the start ("interv" finds "interview"), "quoted words" match together, and å, ä and ö don't matter. Attachment names are searchable too. "Open in Mail" opens the email in Apple Mail.
- **The first run** reads the last month of the inbox first and sorts it, so the important list is ready in about an hour. Then it reads the rest for search. After that it's only new mail, a few seconds an email.

```
src/Inbox.Core/   IMAP (text only, not attachments), SQLite with an FTS5 search index, the rules and the AI
src/Inbox.Web/    the website, with the check that runs every 15 minutes
tests/Inbox.Tests/ a fake mailbox and a fake AI, so no real mail is read
```

Undo with `scripts/uninstall-inbox.sh`. The saved email stays in `~/.inbox` until I delete it.

## Calendar: add things from a screenshot

A third app, at http://localhost:5319. It shows my iCloud calendars, so whatever I add here is on my phone too, and the other way round. It uses the same app-specific password as the mail.

```bash
scripts/install-agenda.sh
```

Settings are in `~/.agenda/settings.json`: my iCloud email, the Keychain name of the password, and the calendar new events go to until I pick another one.

- **Views:** month, week and list. Arrow keys move, T jumps to today, M, W and L switch view, N makes a new event. Clicking a day or an hour starts a new event there. Clicking an event opens it to change or delete it. Repeating events are changed in the Calendar app, so the other days stay right.
- **From a screenshot:** paste a screenshot with Cmd-V, drop a photo, or type something like "Dentist Friday 14:30". The local AI reads it on the Mac and shows what it found as cards I can fix. Nothing goes in until I press Add. Up to 8 pictures at once: each is read on its own (the model mixes them up when it gets several together), about half a minute each, and an event found in two pictures shows once.
- **From the phone:** share a screenshot or photo to Mail and send it to myself with "cal" in the subject. Within a couple of minutes it's in the calendar, with a notification on the Mac. A shortcut with "Send Email" makes it one tap from the share menu. It only reads emails from my own address with that word in the subject.
- **ID cards and passports:** a picture of anything with an expiry date (ID card, passport, driving licence, bank card) becomes one all-day event on that date, like "Passport expires", with reminders 3 months, 1 month and 1 week before at 9:00. The reminders are in the event, so the phone reminds me too. Only what runs out and when is kept: no numbers, names or birth dates, even if the AI copies one. The picture is only read on the Mac.
- **Done:** the ✓ on an event (in the list view, in the event itself, or on the dashboard) takes it off the calendar once it's done, even early. A copy stays on the Mac, so Undo puts it back exactly as it was, and the dashboard counts it as done today. Repeating events are left to the Calendar app.
- **Added lately** lists what came from pictures, text and the phone, with Undo.

```
src/Agenda.Core/   CalDAV for iCloud, .ics with Ical.Net, the AI reader and the phone emails
src/Agenda.Web/    the website, with the mail check every 2 minutes
tests/Agenda.Tests/ a fake calendar, mailbox and AI, so nothing touches iCloud
```

Undo with `scripts/uninstall-agenda.sh`.

## Dashboard: everything in one window

http://localhost:5300 puts the apps in one place. The side bar (tabs at the bottom on a phone) opens each one inside the same window, and an app stays as I left it when I switch away.

```bash
scripts/install-dashboard.sh
scripts/install-hifz.sh
```

Home is built around today:

- **On top, the one thing that matters most right now**, in a big orange card: something happening within the hour, then a job whose last day is today, then important email, then Hifz, then the rest of today. Done, Open and Skip are right on it.
- **Today:** everything due today with a round ✓ to tick it off: today's events, important email, jobs that close today or tomorrow (✕ for not interested), and Hifz. Each tick has Undo. A ring and a bar show how much is done.
- **What I did:** ticked events, emails dealt with, jobs applied for today and Hifz show as done, with the time. While things are left, the card says "So far: you applied for 1 job and did your Hifz". When everything is ticked, it turns green, sums up the day and tells me what's tomorrow, with a small burst of confetti (not with reduced motion).
- **Below:** the coming week (with ✓ to tick things off early), job numbers and the best open jobs, and email numbers.

How it fits together:

- The apps on this Mac are passed through the dashboard under `/apps/<id>/` (with YARP), so anything that can reach the dashboard can use all of them. The apps use relative addresses, so they work both on their own port and under the prefix.
- Home reads the apps' own data. Ticks go straight to the app (the calendar removes the event, the inbox marks the email done, the job site marks the job). Only the Hifz tick is kept by the dashboard, in `~/.dashboard/hifz.json`, since Hifz keeps its progress in its own app. When everything in Hifz's Today is done, Hifz tells the dashboard and Home ticks it off by itself.
- If an app isn't running, its card says so and the rest still show.
- Hifz runs on the Mac too: `scripts/install-hifz.sh` builds `../HifzTracker` under `/apps/hifz` and keeps it running at port 5320. Run it again after changing Hifz. The dashboard shows it from its own address, because the iPhone forgets the sign-in of a site from another address inside it. Sign in to Hifz there once to get your progress. This build is its own edition, just for me (`HifzTracker/src/me`): no tab bar and no guide, a big Start button that goes through today's parts one at a time with the mushaf text, Listen and Hide text, rated Weak, Okay or Strong, and a celebration with the day's ayah at the end. Once the day is done, Today shows the next day's page to look over. Test me, under More, starts me off at a random spot in what I know. The Quran, progress, plan and settings are the normal Hifz pages with a back button. The public app on Vercel doesn't change.
- The strip under the iPhone's clock takes the colour of the app on screen.
- **It installs like an app**, the same way the Hifz tracker does. On the iPhone: open it in Safari, tap Share, then Add to Home Screen. On Android: Install in the browser menu. On the Mac: Safari, File > Add to Dock. Home shows a short hint until it's installed or closed. From the Home Screen it opens full screen with its own icon (and a plain bar under the clock, or the iPhone blurs the top of the page), and `sw.js` keeps a copy of the page so it opens even when the Mac can't be reached (data and the apps are always fetched fresh).
- The apps are listed in `~/.dashboard/settings.json`, so adding one later is a new line there. `kind` says what Home sums up from it. Restart the dashboard after changing it.
- **On the phone, through Tailscale.** The dashboard only listens on this Mac, since it can read my email. Tailscale links my own devices, so the phone reaches it on Wi-Fi or mobile data and nobody else can. Set up once:
  1. `brew install --cask tailscale-app`, open Tailscale and sign in.
  2. Install Tailscale on the iPhone from the App Store and sign in with the same account.
  3. `tailscale serve --bg 5300` on the Mac. It gives an address like `https://<mac-name>.<tailnet>.ts.net`, HTTPS, only for my devices. The first time it may ask to turn on HTTPS certificates for the tailnet, with a link.
  4. Open that address in Safari on the phone and add it to the Home Screen.

  The dashboard's allowed host names include `*.ts.net` for this. The Mac has to be on and awake for the phone to reach it.

```
src/Dashboard.Web/      the side bar, the home page, /api/home that reads the other apps, and the pass-through
tests/Dashboard.Tests/  fake apps behind it, one of them down
```

Undo with `scripts/uninstall-dashboard.sh`.

## How it works

```
src/JobSearch.Core/
  Fetching/   JobSearch API → ads. Retries, and splits big searches into time windows
  Scoring/    points and reasons from settings.json
  Storage/    SQLite: seen ads, their points, the last fetch
src/JobSearch.Cli/   the command and the morning check
src/JobSearch.Core/Letters/   cover letters through a local model, and the PDF
src/JobSearch.Core/Mail/      IMAP with MailKit, matching emails to jobs, sorting, replies
src/JobSearch.Web/   the website: a small ASP.NET Core API and one plain HTML page
tests/               xUnit, with saved ads so no internet is needed
```

- **Ads:** the [JobSearch API](https://jobsearch.api.jobtechdev.se) is Arbetsförmedlingen's open data, no key needed. It stops paging at 2,000 results, so a bigger search is split in half by date until each half fits.
- **Points:** places, full-time or part-time, my skills (capped, so a long list of buzzwords can't win alone), good and bad words, and the years of experience the ad asks for. A word in the title counts double, and some words, like "erfaren", only count in the title, since "erfarna kollegor" in the text is often a junior role. A number only counts as years of experience when a word like "erfarenhet" or "dokumenterad" is close by.
- **Checked by hand:** on 3 December I read 30 random ads. The first version showed 15 of them and only about 3 suited me. After the changes above it shows 6, 4 of them good, and it hides none of the good ones. The tests use 17 real ads from that day (contact lines removed), so a change that moves their points shows up.
- **When things go wrong:** if the API is down it tries three times, then shows what's saved from earlier. Odd ads are skipped and counted instead of stopping the run.
- **Safety:** the website only listens on 127.0.0.1. Changes need an `X-Jobs` header, which a page on another site can't send without the browser asking first, so other sites can't mark ads behind my back.
- **Privacy:** contact names, emails and phone numbers are never read. The ad text is used for points and not stored.
