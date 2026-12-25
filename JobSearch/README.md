# JobSearch

A website on my Mac that shows me the new job ads that fit me, helps me apply, writes to the people behind the jobs, and watches my email for the answers. Three times a day it fetches ads from Platsbanken, about 370 companies' own career sites, other Swedish job boards and two sites for remote jobs. It also reads the job alerts that LinkedIn and Indeed email me. Every ad gets points from my settings, with the reasons, and the tool keeps track of what I've applied to and where I was turned down.

```
 19  Junior Cloud RAN Layer 1 SW Developer · Ericsson AB
     Platsbanken · Stockholm, heltid · 7 days left
     +7 Stockholms län, +6 Python, C++, Git, Linux, +3 junior, +3 graduate
     https://ericsson-ab.contactrh.com/jobs/9669/44600481
```

It has four parts: finding jobs, applying (by itself once a day, or with cover letters and a form filler), emails to the people behind the jobs, and an email watcher that spots interview invites. Nothing goes out before I press send, unless I turn that on for the emails to people, or press Start under Autopilot.

## Running it

Needs the .NET 10 SDK.

```bash
scripts/install.sh
```

This builds everything into `~/.jobsearch` and sets up three things on the Mac:
- **The website** at http://localhost:5317, always running. It only listens on this Mac.
- **The job checks** at 08:00, 12:00 and 17:00 (or when the Mac wakes up). They fetch new ads, write emails to the people behind them, and send a notification like "4 new jobs fit you". If the network isn't up yet, they try again every minute for ten minutes.
- **The email check** every 30 minutes, once the mail password is in the Keychain. It puts the jobs from LinkedIn and Indeed alerts in the list, and sends a notification like "Interview: Anna Lind" for answers.

`scripts/uninstall.sh` turns them off. Settings (`settings.json`) and saved ads (`jobs.db`) stay in `~/.jobsearch`. Run `install.sh` again after changing the code.

### The website

- **To look at:** every ad that fits and that I haven't decided on, best first. New ones are marked New, and each one says which site it's from. The place picker shows only the Stockholm area, the Göteborg area, remote or the rest.
- **Apply** opens a panel with:
  - a button that opens the employer's application page in a new tab
  - my details (name, email, phone, city, postal code, links), each with a Copy button
  - buttons that show my English or Swedish CV in Finder, ready to drag onto the form
  - a cover letter for that job, written by a local AI from the ad and my details, which I read, change and copy, or save as a PDF for forms that want a file
  - for ads that want the application by email, an "Apply by email" part: the address (from Platsbanken's apply field, or from the ad text when it's next to words like "ansökan" or "CV"), their reference in the subject, and a short email in the ad's language. "Make the email in Mail" makes a new message in Mail through AppleScript, with my CV and the cover letter as a PDF attached. (An .eml file marked `X-Unsent` opens read-only in Apple Mail, so that doesn't work.) The Mac asks once if the tool may control Mail. I check it and press send. The apply address is only read when I apply, never stored
  - for a job that only came with its title, like from a LinkedIn email, a box to paste the ad in, so the letter and the answers fit the job. What I paste stays in the browser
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

### Autopilot

The Autopilot tab applies for jobs by itself once a day, from the day I press Start. For now it only does companies that use Teamtailor, since their forms all work the same way. The other jobs stay in the list for me.

It takes the jobs on my list, and IT jobs with a few points less (`applyPoints` in the settings, 9) when nothing in the ad counts against me. Those ads just say little about what they work with.

- **What a company gets:** my name, email, phone and CV, a short letter of set sentences (like the emails under People, no AI), and my own answers. The letter and the CV follow the ad's language. Sending a form also says yes to the company's privacy policy. It says no to emails about other jobs and to text messages.
- **A company's own questions** are shown to me one at a time. I answer each once, and a job only goes when everything it has to know has my answer. It never guesses. Common ones are recognised when they're asked in other words, or as a list: the right to work in Sweden, languages, a driving licence, living near Stockholm or Göteborg, working from the office, and the day I can start. Those are under "Your usual answers", where I can change them.
- **What it knows by itself:** where it found the ad, and my wished salary and address from "Your details". The address only goes when a form can't be sent without it.
- **When it goes:** every day at 08:30, or another time I pick. At most 10 a day, three minutes apart, and one a day and two a week to one company. The same job listed twice goes once. What closes within a week goes first, then the best points. If the Mac was asleep, it goes when it wakes up.
- **What it leaves to me:** ads that ask for more than three years, senior titles, titles for other work than IT, thesis projects, work for people with their own company, forms with something it doesn't know, and every form with a robot check. It never tries to get past one, and never hides that it's a program.
- **If something is unclear**, like no thank-you page, or if two forms in a row say no, it stops, sends a notification and waits until I've had a look. What was sent is kept, with a picture of the form and of the page after it.
- **"Show me one first"** fills in a form and shows a picture of it, without adding the CV and without sending it.

It drives a headless Chromium that's already on the Mac. If it can't find one, put the path in `settings.json` as `"browserPath"`.

### People

The People tab has an email ready for each person an ad names, so I reach someone and not only a form. One click on Send sends them all, one at a time, from my own iCloud address.

- **Who gets one:**
  - jobs I applied to a week ago: how is it going?
  - jobs that want the application by email: the email is the application
  - jobs that fit: could I be a match, and if not, do you know someone who can help me?
  - every other company in Sweden with a tech job out: I'm looking for a job, can you help me or do you know someone who can? Asked once per company. Public employers don't get one, since they have to advertise every job
  - companies whose website takes open applications by email: the email is one, and asks who else could help. The websites were read once, and only the ones that ask for it were kept, so new ones don't come by themselves
- **Nobody gets two emails**, however many ads name them.
- **What it says:** set sentences, the ad's title, and the thing I've built that fits the ad best. No AI. It's in Swedish or English like the ad, or in the language the ad wants the CV or application in, and the CV follows. Everything about me comes from `~/.jobsearch/outreach.json`, so it's true and stays out of the repo. I can read and change every email before it goes. My CV is attached, unless the ad says no to applications by email.
- **When they go:** 08:30 to 16:30 on working days, two minutes apart, at most 50 a day and two a week to one company. What closes first goes first, and open applications go last since they never close. From 23 December to 6 January only for jobs that close before people are back. An application, or a question about the job itself, goes the next weekday, so there's time to answer. The rest wait for the first weekday after Christmas or after New Year, whichever is the last one before the job closes. If nobody works before it closes, it goes right away. iCloud allows 1,000 a day but no bulk email, so the number stays low. The Mac has to be on. If it was asleep, they go when it wakes up, or the next working day.
- **Right before an email goes** the ad, or the company's page, is read again. If it's gone, or names someone else, the email isn't sent. If one company's website is down, the others go in the meantime and it gets one more try an hour later.
- **If iCloud refuses an email**, it's moved to "Not sent" and the next one goes. After three in a row the rest wait until the next day.
- **Answers** are on top of the People tab, each with what kind it is and what they say in one line. A tip about who to write to instead is its own kind, "Someone to contact". "Read the answer" opens it under Email. An email that bounces is moved to "Not sent".
- **New jobs** get their emails from the checks three times a day. They wait for Send, unless "Send new ones by themselves" is on.

`outreach.json` looks like this. Without it, no emails are written.

```json
{
  "swedish": "Jag läser till ingenjör och vill jobba {hours}. {place} Jag talar svenska och engelska.",
  "english": "I'm studying engineering and I want to work {hours}. {place} I speak Swedish and English.",
  "places": [
    { "regions": ["Stockholms län"], "swedish": "Jag flyttar gärna till Stockholm.", "english": "I'm happy to move to Stockholm." },
    { "swedish": "Jag kan flytta dit jobbet finns.", "english": "I can move to where the job is." }
  ],
  "proof": [
    { "words": ["React", "Node.js"], "swedish": "Jag har byggt en webbapp.", "english": "I've built a web app." },
    { "words": ["C++", "Linux"], "swedish": "Jag har skrivit en drivrutin.", "english": "I've written a driver." }
  ]
}
```

`{hours}` becomes "heltid" or "deltid" ("full time" or "part time"). `{place}` becomes the line for the region the job is in, or the one without regions. The proof with the most words from the ad is used, or the first one if none match.

To try it without sending anything, put `"sendToFolder": "/some/folder"` in `settings.json`. The emails are saved there as files instead.

### Where the jobs come from

| Site | What it has | How it's read |
|---|---|---|
| Platsbanken | All IT ads, and the tech jobs among the technical ones | Arbetsförmedlingen's open data |
| Company sites | Jobs from about 600 companies, many never on Platsbanken | The open job lists that Teamtailor, Ashby, Greenhouse and Lever give for each company |
| Other Swedish sites | The Hub, Ingenjörsjobb, Studentjob, Ledigajobb and more | JobAd Links, also Arbetsförmedlingen's open data |
| [Himalayas](https://himalayas.app/api) and [Jobicy](https://jobicy.com) | Remote jobs | Their free APIs |
| LinkedIn and Indeed | What my job alerts there find | The alert emails they send me |

- **Company sites:** most are found by themselves, from where ads on Platsbanken say to apply. 244 more come from Arbetsförmedlingen's archive of old ads and are in `career-sites.txt`. The rest are in `companySites` in the settings. To add one, look at the address of its job page: `jobs.ashbyhq.com/legora` is `"ashby:legora"`, `job-boards.greenhouse.io/yubico` is `"greenhouse:yubico"`, `jobs.lever.co/netlight` is `"lever:netlight"`, and a Teamtailor site is `"teamtailor:"` and its whole address. They have every kind of job, so only the tech ones are kept.
- **LinkedIn and Indeed** don't let programs read their sites, so the tool doesn't. It needs job alerts by email, set up once on each site. It knows the layout of LinkedIn's alerts and Indeed's emails with one job. The local AI reads any other layout, and a job only counts if its title is in the email word for word. A LinkedIn job only comes with its title, company and place, so it gets a few points for being a tech job, and the ad itself is one click away.
- **Not read:** company sites whose robots.txt says no, like Volvo Cars, Scania and Ericsson. A LinkedIn alert covers those too.
- **The same job on two sites** shows once. It's the same when both links have the same job number, or when the title, company and place match.
- **Closed jobs:** company sites list every job they have open, so one that's gone from the list is closed. Other jobs without a deadline leave the list after 45 days.

Remote jobs are kept only if I can apply for them:

- open to Sweden: the job lists no countries, or lists Sweden (EU-wide jobs list every EU country)
- working hours that include Swedish time (UTC+1 or +2)
- employed, not contractor, since invoicing would need my own company (`remoteContractors` in settings turns this on)
- not asking for US or UK citizenship or work rights, living there, or a security clearance

Himalayas has about 120,000 remote jobs, and its terms allow a personal tool like this within the rate limits, so it pauses between pages and waits when asked to. It's searched for entry-level jobs first, since they drown among the senior ones. Both sites ask for a link back, which is where the title goes. They can't give one job back later, so the text of remote jobs that fit is kept for the cover letter.

### Email

The Email tab shows the answers to my applications. Jobs from alert emails go in the job list instead, as above. Every 30 minutes (or with "Check email") it reads my iCloud inbox and junk folder over IMAP. This part only reads. It never sends, moves, deletes or marks anything as read.

1. It lists new emails by sender and subject only. One is worth opening if it's from a company I applied to, from a recruiting site (Teamtailor, Varbi, Workday and about 30 more), or a personal email with job words in the subject. Newsletters are left alone.
2. It links the email to the job, checking the role the email names, by the sender's domain (`goteborgsstad.se` is Göteborgs Stad), the sender's name, or the company name in the subject or text.
3. The local AI sorts it: interview, test, offer, "please apply", question, rejection, "got your application", other, or not about a job at all. For an answer to one of the emails under People it also knows what I asked. If the AI is off, phrases like "tyvärr" and "boka en tid" sort it instead.
4. The ones that need something from me go first and send a notification. "Please apply" has a button to the ad. A rejection moves its job to Rejected, as above. A job I only asked about isn't counted as applied until they want to meet or send a test. The Applied tab shows the newest answer on each job.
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

- **On top, Jarvis** (see below): a sphere of light to tap and talk to. The ring around it is the day, with noon at the top and midnight at the bottom: what's in the calendar lies on it, and a dot shows what time it is. On a computer this side stays put while the day scrolls next to it.
- **Then the one thing that matters most right now**: something happening within the hour, then a job whose last day is today, then important email, then Hifz, then the rest of today. Done, Open and Skip are right on it.
- **Today:** everything due today with a round ✓ to tick it off: today's events, important email, jobs that close today or tomorrow (✕ for not interested), and Hifz. Each tick has Undo, and the heading says how much is done.
- **What I did:** ticked events, emails dealt with, jobs applied for today and Hifz show as done, with the time. While things are left, the card says "So far: you applied for 1 job and did your Hifz". When everything is ticked, the sphere and the card turn green, and the card sums up the day and tells me what's tomorrow, with a small burst of confetti (not with reduced motion).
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

## Jarvis: say it and it's done

The sphere on the dashboard's home page is an assistant. Tap it and talk, or write, in English or Swedish. It has no page of its own.

```bash
scripts/install-jarvis.sh
claude auth login
```

The second line signs in to Claude once, for looking things up and building websites. Everything else works without it.

- **The calendar:** "Remind me tomorrow at 5 to call home" and "Dentist on 7 January at 2" go straight into the calendar, so the phone rings. "Make it 3 instead", "cancel the gym on Sunday" and "undo that" work after. It asks before it removes anything, and it leaves repeating events alone.
- **The day:** "What do I have on Thursday?", "When am I free tomorrow?", "When is the dentist?"
- **Thoughts:** "I want to look at leasing a car" is saved and looked up in the background. It waits under Thoughts on the home page, with the answer and where it's from.
- **Notes:** "Today I learnt that heapsort isn't stable" is saved, and comes back when something in the calendar or a question is about the same thing. Each note is a small Markdown file in `~/.jarvis/notes`.
- **Look something up:** "Look up cars to lease" asks at most three things that change the answer, then searches and compares.
- **Websites:** "Create a website for a barbershop" builds one and shows it as it looks on a computer and a phone. "Make the header green" changes it. It stays on the Mac.
- **Typing in a hurry:** "whats today", "dentist tmrw 3pm" and "imorrn" are read like the whole words. "Push gym by an hour", "timer 10 min", "where did I put my passport" and "add milk to my shopping list" work without the AI too.
- **Emptying my head:** before bed I say "Empty my head" and then everything I'm thinking about, in any order and without stopping between things. What has a day goes in my calendar or becomes a reminder, and the rest waits under Thoughts, in English or Swedish. No AI is needed for it: rules find where one thing ends and the next begins, and what they can't read is kept in my own words. After midnight "tomorrow" is the day I wake up to.
- **In the morning** the Mac says how the day looks, once, on days with something in them.
- **Studying:** "Make a study plan" asks how I like to study and what's in the exam, and then puts blocks in the free time of my calendar up to the exam. The dashboard shows today's blocks with a timer on the ring. After each one I tap how it went: what I don't get to moves by itself, and it learns when I get most done. "I can't start" gives one tiny step and ten minutes. How I study is a note I can change, `~/.jarvis/study.md`.
- **Questions from my slides:** drop a PDF, PowerPoint or Word file on the Study card, and the local model writes questions from it. "Ask me questions" goes through them, with the page the answer is on. What I didn't know comes back tomorrow, the rest after 1, 3, 7 and 14 days. The slides never leave the Mac.
- **Dates I mustn't miss** are in `~/.jarvis/dates.json`. "When are my exams?" shows them and offers to make the phone ring.

How it fits together:

- **Plain code first.** Everyday sentences are read by rules, so they take no time and work without any AI. What the rules can't read goes to the local model from the cover letters. It only says what I meant. Dates and times are always worked out by code, since a model gets them wrong now and then.
- **The voice** goes to the speech model that Hifz uses on this Mac, and nowhere else. It listens quickly first, and once more when it wasn't sure. Gym and Jim sound the same, so my calendar decides which one I said.
- **Claude** does the looking up and the building, through the `claude` command and my own plan, at most 10 a day so the rest of the plan is mine. The one that reads web pages can only search and read, and never sees my notes or my calendar. The one that builds can only write in that website's folder. What a web page or a pasted email says is information, never an order.
- **Websites it built run in a sandbox**, so a page can't reach Jarvis or the dashboard even though it comes from the same address.
- **It never** pays, orders, signs, sends or publishes anything. Everything it does on its own can be undone, from the answer or under "What Jarvis did" on the home page, where I can also pause it.
- Notes and thoughts are copied every day, and the last 14 copies are kept.

```
src/Jarvis.Core/    the rules, dates, notes, thoughts, the study plan, and running the claude command
src/Jarvis.Web/     the answers as they come, the voice, and the websites it built
tests/Jarvis.Tests/ a pretend calendar, model and Claude, so nothing real is touched
```

Undo with `scripts/uninstall-jarvis.sh`.

## How it works

```
src/JobSearch.Core/
  Fetching/   one class per site → ads. Retries, and splits big searches into time windows
  Scoring/    points and reasons from settings.json
  Storage/    SQLite: seen ads, their points, the last fetch
src/JobSearch.Cli/   the command and the checks three times a day
src/JobSearch.Core/Letters/   cover letters through a local model, and the PDF
src/JobSearch.Core/Mail/      IMAP with MailKit, job alerts, matching emails to jobs, sorting, replies
src/JobSearch.Core/Applying/  the companies' forms: reading them, my answers, and sending them with a browser
src/JobSearch.Core/People/    who to write to, the emails, when they go, and sending them
src/JobSearch.Web/   the website: a small ASP.NET Core API and one plain HTML page
tests/               xUnit, with saved ads so no internet is needed
```

- **Ads:** the [JobSearch API](https://jobsearch.api.jobtechdev.se) is Arbetsförmedlingen's open data, no key needed. It stops paging at 2,000 results, so a bigger search is split in half by date until each half fits.
- **Points:** places (remote counts as much as Stockholm and Göteborg, the rest a bit less), full-time or part-time, my skills (capped, so a long list of buzzwords can't win alone), good and bad words, and the years of experience the ad asks for. A word in the title counts double, and some words, like "erfaren" and "manager", only count in the title, since "erfarna kollegor" or "your manager" in the text says nothing about the job. A number only counts as years of experience when a word like "erfarenhet" or "dokumenterad" is close by.
- **Checked by hand:** on 3 December I read 30 random ads. The first version showed 15 of them and only about 3 suited me. After the changes above it shows 6, 4 of them good, and it hides none of the good ones. The tests use 17 real ads from that day (contact lines removed), so a change that moves their points shows up. On 22 December the new sites and points took the list from 16 jobs to 296.
- **When things go wrong:** every site is asked on its own, so one that's down doesn't stop the others. If none of them answers, it shows what's saved from earlier. Odd ads are skipped and counted instead of stopping the run.
- **Safety:** the website only listens on 127.0.0.1. Changes need an `X-Jobs` header, which a page on another site can't send without the browser asking first, so other sites can't mark ads behind my back.
- **Privacy:** contact names and addresses are read from the ad when an email goes, and never stored. I keep a fingerprint of each address, enough to know an answer when it comes and to not write twice. The ad text is used for points and not stored.
