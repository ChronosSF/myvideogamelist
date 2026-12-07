---
name: calendar-events
description: Researches the store sales, fests and showcases coming up on MyVideoGameList's release calendar and hands the owner what to enter on the admin page, as two tables - the showcase names that make IGDB's own events show, and the curated events IGDB cannot have, field by field as the form takes them. Use when asked for this month's calendar events, the sales and showcases to enter, or what to put on the admin page's calendar cards.
argument-hint: "[from <YYYY-MM-DD>] [to <YYYY-MM-DD>]"
---

# Calendar events

The release calendar, the two-week line and the home page's panel show two kinds of dated event.

- **IGDB's own events.** An IGDB event is shown when its name starts with one of the names on the admin
  page's **Showcase names** card, ignoring case (spec §5, E1). The owner types in a name, never an event.
- **Curated events.** These are the store sales, fests and showcases IGDB does not have, typed in on the
  **Curated events** card. No store publishes its sales in a form a program can read (spec §6), so they
  are researched by hand. That research is what this skill does.

The owner runs this about once a month. The answer is a suggestion: you research and report, and the owner
types it in.

## Ground rules

- **Research only.** Change no file and write nothing into the repository. Put working files in your
  scratchpad. Never sign in to the site, use a credential, post anything or touch AWS. Reading the site's
  public pages and its public API is fine, a few requests at a time.
- **A date or a name goes into a table only once you have seen it on a live page in this session**, on the
  store's or organiser's own page where there is one. Memory, last year's dates, a leak, a forum rumour or a
  third-party calendar is a lead, never a source. An event with only a lead goes in the "not announced or
  not confirmed" list.
- **Keep the owner's name and email out of every request** to an outside service.
- **Never solve a CAPTCHA or get past a bot challenge.** That includes Cloudflare's "Just a moment…" page,
  which The Game Awards' site served in November 2026. Say the page refused, and use another first-party
  source.
- **Choose the most private option on a cookie banner**: "Reject all", or decline the non-essential cookies.
- **Read Sony's and Nintendo's pages by hand, one at a time, in the Browser pane.** Their site terms forbid
  automated access (spec §10), so never script them, loop over them or fetch them in bulk.

## The window

- **Default:** from today to the last day of next month. Monthly runs then overlap, so nothing falls between
  two of them.
- **Arguments:** `from <day>` and `to <day>` replace either end.
- **What counts:** an event under way on the first day, entered with its real first day. An event that starts
  inside the window and ends after it, entered with its real last day.

## 1. Confirm what the form takes

These held on 2026-12-02. Before using them, re-read the files below, and where they differ the files win.

| Field (form label) | Takes |
|---|---|
| Kind | `Sale`, `Fest` or `Showcase` |
| Store | `None`, `Steam`, `Epic Games Store`, `PlayStation Store`, `Xbox`, `Nintendo eShop` or `GOG` |
| Name | Required, at most 120 characters. The name it was announced under |
| First day | Required, a date |
| Last day | Inclusive. Left empty, it is the first day. It cannot be before the first day |
| Announced at | Required, at most 512 characters, `http://` or `https://` |

The Showcase names card takes **Name starts with**, at most 100 characters. It refuses a name already on the
list, ignoring case.

Re-read these files for the form:
- `myvideogamelist.client/src/components/CuratedEventForm.tsx`
- `myvideogamelist.client/src/types/calendarAdmin.ts`
- `MyVideoGameList.Server/DTOs/CalendarAdminDtos.cs`
- `MyVideoGameList.Server/Models/CuratedEvent.cs`

And these for the showcase names:
- `myvideogamelist.client/src/components/ShowcaseNamesCard.tsx`
- `MyVideoGameList.Server/Models/ShowcaseName.cs`
- `MyVideoGameList.Server/Services/CalendarEventService.cs` (`Showcases`)

## 2. The rules that decide what goes in

These come from `specs/release-timeline-and-calendar.md` §5 and §6 and from `CuratedEvent`'s remarks.

**The day rule (S3).**
- **Days, not times.** Enter the day the announcement names, in the announcer's own timezone, with no
  conversion. For example, a sale "starting November 19 at 9 PM PST" starts on the 19th, although it is
  already the 20th in Europe.
- **The last day** is the day the announcement says it ends, even when it ends partway through that day.
  Epic's Black Friday sale in 2026 ran "through Dec. 1 at 11:00 AM ET", so its last day is 1 December.
- **A one-day show** has the same first and last day.

**Sale or fest (S2).**
- **Sales:** Steam's seasonal sales are entered, and so is any other store's store-wide sale.
- **Fests:** Next Fest is entered. Steam's themed fests are not entered by default, because games in them
  need not be discounted. List any that fall in the window under "your call".
- **Not sales:**
  - A themed promo (GOG's "RPG Promo", a publisher week) is not a store-wide sale.
  - A hub of discounts that the store says is not its own sale is not one either. In 2026 Valve's
    schedule said this of Steam's Black Friday.
  - Both go under "your call", or are left out.

**Showcases (E1, E2).**
- **An event IGDB has** needs a showcase name, never a curated event. The name matches the start of
  IGDB's name, so:
  - Pick the shortest part that stays the same every year: `The Game Awards`, not `The Game Awards 2026`.
  - Check that the name does not also catch a satellite. `The Game Awards` does not catch
    "Day of the Devs: The Game Awards Digital Showcase" or "The Horror Game Awards".
- **An event IGDB lacks** is a curated event with Kind `Showcase` and Store `None`.
- **The small shows** around the big ones are the owner's call. Spec §5 says "only some are shown".
  Indie and publisher satellites go under "your call", not in the main table.
- **A show entered by hand twice over.** A curated showcase that IGDB later adds is shown twice once a
  name matches it.
  - Never suggest a name that would match a curated showcase still on dev.
  - Once IGDB has the event, suggest deleting the curated row and adding the name.

**Names.**
- Use the name as announced.
- Give Steam's seasonal sales "Steam" in front, as the form's own example does ("Steam Autumn Sale" for
  the schedule's "Autumn Sale").
- Drop a year or month tag that only repeats the dates.
- Where the store's own post does not name its sale, say where the name came from.

## 3. What dev already shows

Ask dev's public calendar for the window, in one request:

```
GET https://dev.myvideogamelist.net/api/calendar/events?from=<first day>&to=<last day>
```

- **The window** may be at most 400 days. The endpoint is anonymous, so send no cookie.
- **`curated`** lists the curated events already entered: `kind`, `store`, `name`, `startsOn`, `endsOn`,
  `url`. Do not suggest any of them again. If one's source now gives different days, say so.
- **`showcases`** lists the IGDB events a showcase name already matches: `name`, `startsAt`, `endsAt`.
- **`degraded: true`** means IGDB could not be asked. The showcases are then missing rather than none, so
  say so and ask again later.

The list of showcase names is admin-only, so read it off the answer instead. An IGDB event inside the window
that is not in `showcases` is one that no name matches yet.

## 4. IGDB's events

Open `https://www.igdb.com/events` in the Browser pane, because curl gets a 403.

- **Upcoming** lists what is to come. The top of **Previous** holds anything already under way.
- **Times** are shown in the browser's own timezone. Give each event's start in UTC and in the organiser's
  own timezone.
- **Sort each event in the window into one of three:**
  - already shown on dev;
  - a tentpole that needs a name: a first-party Direct or showcase, The Game Awards, Summer Game Fest,
    Gamescom Opening Night Live and the like;
  - a small show, for "your call".

## 5. Store sales

Look at each of the six stores for anything in the window, and open the announcement itself. These pages
worked in November 2026.

**Steam**
- **Source:** `https://partner.steamgames.com/doc/marketing/upcoming_events`, Valve's schedule of seasonal
  sales, Next Fest and the themed fests, published half a year ahead. curl works.
- **Last time:** its Black Friday paragraph said Steam was not running a sale of its own.

**Epic Games Store**
- **Source:** the quarter's "Promotional Guide || EGS Promotions" on `forums.unrealengine.com`. Search for
  `<year> Q<n> Promotional Guide EGS Promotions`. It is posted weeks before the quarter, with every sale's
  days.
- **Also:** the player-facing post on `store.epicgames.com/news` appears on the first day and gives the
  hours, 11:00 AM ET.
- **Access:** curl gets a 403, so use the browser.

**PlayStation Store**
- **Source:** PlayStation.Blog (`blog.playstation.com`), which posted the Black Friday sale two weeks
  ahead.
- **Also:** `www.playstation.com/en-us/deals/…` repeats the end day.
- **Access:** by hand only.

**Xbox**
- **Source:** Xbox Wire (`news.xbox.com/en-us/…`), which posted the Black Friday sale three days ahead,
  with its start hour.
- **Access:** curl gets a 403, so use the browser.

**Nintendo eShop**
- **Source:** `www.nintendo.com/us/whatsnew/…` for the Americas, and the eShop sale pages under
  `www.nintendo.com/en-gb/…` for Europe.
- **Regions differ.** The two regions' days differed in 2026. Give the one that states both days, and
  name the other's in the evidence.
- **Access:** by hand only.

**GOG**
- **Source:** `https://www.gog.com/pressroom/`, and the promotions linked from the front page of
  `www.gog.com/en/` with their countdowns. Its summer and autumn sales in 2026 each had a press release
  there.

A console store often announces a sale only on its first day, or a day before. When nothing is announced
yet, say so in the "not announced" list, with where to look later.

## 6. Showcases and awards IGDB lacks

Search for the window's showcases and awards. A roundup, such as GameSpot's "every video game showcase to
watch" gallery, is a lead only. Then open each organiser's own page for the day and the hour.

Organisers seen in 2026:
- **PC Gaming Show:** `www.pcgamingshow.com`, and PC Gamer's own announcement.
- **Wholesome Games (Wholesome Snack, Wholesome Direct):** their press release on `www.gamespress.com`.
  The front page of `wholesomegames.com` has no dates in its text.
- **Day of the Devs:** `www.dayofthedevs.org/showcases/…`, which gives the day but not the hour.
- **The Indie Game Awards:** `www.indiegameawards.gg/faq`.

For "Announced at", prefer a page that will still say the dates after the show, an announcement rather than
a home page that is rewritten for the next one.

## 7. Check before reporting

- **Every address opens.** Check with `curl -s -L -o /dev/null -w "%{http_code}"`. A 403 from bot
  protection is fine if the page opened in the Browser pane this session, and the report says so.
- **Every address** is at most 512 characters. **Every curated name** is at most 120, and **every
  showcase name** at most 100.
- **Every day** in a table is one you saw on the page you name.

## The report

Write it in this order. Name the form's fields and options in the form's own wording.

**1. IGDB events: showcase names**

| IGDB event | Starts (UTC / organiser's time) | On dev now? | Name to add |
|---|---|---|---|

- Put one row for every IGDB event in the window that is worth showing.
- For an event dev already shows, write `Already shown` and leave the name empty.
- Under the table, add one line naming the small IGDB events left out, so the owner can add a name for any
  of them.

**2. Curated events**

| Kind | Store | Name | First day | Last day | Announced at |
|---|---|---|---|---|---|

- Days are `YYYY-MM-DD`.
- Under the table, one line saying how the day rule was applied to anything announced with an hour.
- Then one line of evidence per row: what the page says about the dates, in your own words, and that you
  opened it today.

**Then:**
- **Your call.** Events that are confirmed but that the rules above leave out by default, in the same six
  columns, each with one line on why it is the owner's call.
- **Not announced or not confirmed.** What is expected in the window but has no official date you could
  open: what you found, where, and where to look later.
- **Already on dev.** The curated events and showcases in the window that need nothing, and any curated row
  whose source now gives other days, or that IGDB has since added and so should be deleted once its name
  goes in.

End with what you could not check, such as a page that refused. Stop there. The owner does the typing.
