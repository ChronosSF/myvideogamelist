# 0115. A release tells the Discord server what it brought players, in its pull requests' words

**Status:** Implemented; posts nothing until an environment holds its webhook. Runs inside
[0099](0099-dev-is-deployed-by-hand.md)'s and [0103](0103-production-is-the-same-stacks-behind-an-approval.md)'s
deploy, and starts from the commit [0059](0059-a-request-is-known-by-its-trace-and-a-build-by-its-commit.md)'s
`/api/version` names.

## Context

The site's community is on its Discord server, which has an `#announcements` channel for the test,
downtime, releases and the launch. The owner wanted a release to say there what it brought, without
writing it by hand each time.

A release is a run of `deploy.yml`, dispatched by hand: dev's while the open test runs, production's from
launch. Nothing tags a release. It is a commit, which both processes report at `/version` and `/api/version`,
and the smoke test holds each to it.

Most of what merges is nothing a player would notice. Of the fifteen pull requests merged before
2026-12-02, five were dependency updates, most of the rest were alarms, the edge, backups and the
deploy itself, and one, #502's change to Just out, was plainly something a player would see. The titles are
written for the owner reviewing them: "send the API's HSTS on documents through a response headers
policy". And most pull requests are opened by agents and reviewed by the owner.

## Decision

### 1. A webhook, not a bot

A Discord webhook posts to one channel, as a name and picture set in Discord, and can do nothing else.
It needs nothing hosted and costs nothing. The server's bot, MVGL-Bot, was made an administrator to lay
the server out, and its token can do anything the bot can, so the deploy holds a webhook instead.

### 2. The words are the pull request's: a label and a section

A pull request a player would notice gets the `changelog` label and a `## Changelog` section in its
description: a bullet or two, a sentence each, written for players. The label is the switch, visible in
the list of pull requests and taken off in review with a click. The section is the text, which runs to
the next heading, with HTML comments dropped. A tool's signature at the foot of the description, such as
"🤖 Generated with Claude Code", ends it too: it follows the last section with no heading between them, and
the first release posted it to the server as a change. Whoever opens the pull request writes both, which for an
agent `CLAUDE.md` says how to; the owner reviews them with the rest of the change. A label with no
section says nothing, and the deploy warns of it.

### 3. A release carries what was merged after the commit the site ran

Before it deploys `App`, the job reads `/api/version` through the distribution, with the basic-auth
pair where the door asks for one, and keeps the commit. Once the release is out, `scripts/changelog.mjs`
asks GitHub's compare for every commit from that one to the release's, and GitHub's search for the
labelled pull requests merged since a week before it. A pull request is in the release when its merge
commit is among those commits, whatever way it was merged. The search's week only bounds it, for a
commit dated earlier than it reached master.

The descriptions are read on the day of the release, so a label or a section can still be put right
after the merge. Not by just anyone, though: the repository is public, and an outside author can edit
their own description after it was reviewed. So a pull request whose author has no write access
(`authorAssociation` other than `OWNER`, `MEMBER` or `COLLABORATOR`) and whose description that author
last edited after the merge (`lastEditedAt`, `editor`) says nothing, with a warning. An edit by
somebody who can write to the repository is posted.

### 4. Posted after the smoke test, and never a failure

The step runs after the smoke test, which is the first point at which the release is known to be out and
to be this commit, and only when the smoke test did check the commit: behind a door whose pair the
environment does not hold, it skips that check, and nothing is announced. It posts "What's new" and a bullet per line, oldest merge first, split where Discord's
2,000 characters would be passed. It mentions nobody, whatever a line says (`allowed_mentions` empty),
and a link in a line does not unfurl (`flags: 4`, `SUPPRESS_EMBEDS`).

A release that is out is not undone by an announcement that is not. Every problem is a warning in the
run, the text goes in the run's summary to post by hand, and the step is `continue-on-error`, so a fault
in the script itself does not paint a good release red. The step that reads the site's commit is the
same: a site that does not answer is a release that announces nothing.

### 5. One secret per environment, and its absence is the switch

The webhook is `DEV_CHANGELOG_WEBHOOK` or `PROD_CHANGELOG_WEBHOOK` on the GitHub environment, named
outright in `deploy.yml` for 0103 §6's reasons, as the basic-auth pair is. An environment without one
posts nothing, which is how the environment players are not on stays quiet: dev's while the open test
runs, production's from launch, and moving it is a secret set and one deleted, with no change to code.
The job's token is given `pull-requests: read`, in `deploy.yml` and in both callers.

### Rejected

- **The pull requests' titles.** Written for the reviewer, and nearly all of them about nothing a player
  sees.
- **Notes typed when the deploy is dispatched.** Somebody would write them at every deploy, which is the work this
  is meant to spare, and a busy day's would be skipped.
- **A model's summary of what was merged.** A key and a charge per release before the site earns anything
  (0108), and it would have to find what an alarm or a header means to a player, which is to make it up.
- **A `CHANGELOG.md`.** Every pull request in flight would edit the same lines, and with several agents'
  open at once, each merge would leave the rest in conflict.
- **A tag on each announced release, to start the next from.** It would need `contents: write` in the job
  that holds the deploy role.

## Consequences

- **What a release carries can go unannounced.** A release that changed the site and then failed, at the
  smoke test say, posts nothing, and so does `dev-env.mjs resume`, which deploys without the workflow. The
  next release starts from what the site runs by then, so what those carried is never posted. The owner
  posts it by hand, from the pull requests.
- **The Discord half has not met Discord.** GitHub's compare and search were read live while this was
  written; the post's shape is Discord's documented one, and `flags: 4` is what the server's setup tool
  posted with, but the first real post is the test. A run by hand against a webhook on a private channel
  tries it first: `changelog.mjs`'s header says how.
- **Nothing is posted until the owner makes the webhook** and sets the secret (`infra/README.md`).
- **A pull request's section is public before it is posted**, as all of its description is.
- **`scripts/changelog.test.mjs` is the only test of the logic**, run by CI's Infrastructure job with
  stand-ins for GitHub and Discord.
