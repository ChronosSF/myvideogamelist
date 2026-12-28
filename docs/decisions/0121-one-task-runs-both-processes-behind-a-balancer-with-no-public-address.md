# 0121. One task runs both processes, behind a balancer with no public address

**Status:** Implemented; proved only by a deploy. Dev moves to it by the steps in `infra/README.md`, "Moving dev
to one task"; production's first deploy is in this shape. Amends
[0044](0044-what-the-deployment-walkthrough-settled.md), whose two services, Cloud Map name and x86 images it
replaces, [0046](0046-the-balancer-answers-its-own-distribution.md), whose origin-verify header it retires, and
[0092](0092-sign-up-asks-cloudflare-whether-a-person-sent-it-before-anything-else.md), whose pair of keys it moves.

## Context

- **An awake environment costs about $83 a month before tax**, read from dev's bill for the first 27 days of
  December 2026 and AWS's price list for Frankfurt: the balancer $20, two Fargate tasks $21, four public IPv4
  addresses $15, the database $17, the web ACL about $8 from February, and $3 of the rest. That is twice the $40
  hosting was chosen on ([0015](0015-fargate-confirmed-and-nat-less-networking.md)).
- **The tasks do almost nothing.** Over two weeks that included the crawl of
  [0119](0119-a-game-page-is-given-to-a-browser-that-answers-a-challenge-on-dev-alone.md), the API averaged 4% of
  its quarter of a processor and the SSR server 3%, and neither used two thirds of its half gigabyte.
- **Both are one task each and stay so** until the distributed cache of
  [#101](https://github.com/ChronosSF/myvideogamelist/issues/101), so nothing is gained by scaling them apart, and
  the pipeline has only ever released them together.
- **The balancer's two public addresses serve CloudFront alone.** CloudFront's VPC origins, which it reaches over a
  private connection, had come out since 0044 and cost nothing.
- **A host outside AWS would cost less still**: Fly with Neon and Cloudflare is about $29 a month by their price
  pages, and was never compared when this was chosen. It means rebuilding the deployment, its checks and its
  records just before a launch, for some $30 a month against what follows.

## Decision

### 1. One service, `web`, whose task runs the API and the SSR server side by side

A quarter of a processor between them, and the half gigabyte each had. **The SSR server asks its own task's API,
over loopback**, so the two always answer from one release, and a deploy can no longer send a page's call to a
task being stopped, which is what 0044 said Cloud Map lacked. The API trusts loopback for no forwarded header, as
before, so a loader's call is the server's own whatever it carries.

**The SSR server starts once the API is healthy, and stops before it.** The balancer checks each by itself, and
would otherwise send pages to a server whose API was still starting beside it.

**What is given up**: either process failing takes the other down with it, for the minutes a new task needs; the
two share a security group and a task role, so a hold on the SSR server's process is a hold on what the API may
ask AWS for; and a burst in one is felt by the other.

### 2. ARM

The same task for a fifth less. Both images are built for it alone, on GitHub's ARM runners rather than emulated,
and CI builds and starts them there. The migration bundle is the one part of either image made for one kind of
processor, and is built for the image's. **An image pushed before this does not start**, so `resume` needs a run of
the deploy workflow first, which it has always been told to have.

### 3. The balancer is internal, behind a VPC origin

It has private addresses, in subnets with no route to the internet. **The origin-verify header goes**: it proved
that a request came through our distribution and not another's, and a VPC origin can be named only by a distribution
of its own account, or of one it is shared with, which is none. The security group still admits CloudFront's
prefix list and nothing else, which is what AWS asks. HTTPS stays between the two, on the certificate and the
forwarded `Host` that 0044 settled.

**`dev-check.mjs` asks AWS whether the balancer is internal**, where `--alb` used to send it a request from outside.
Its name is in public DNS with private addresses, so such a request measures the network it is sent from: it can time
out, find no route or find no name, and a mistyped name fails as the last does.

The task keeps its public address, one where there were two: it is how the site reaches IGDB, Steam and AWS
without a NAT gateway (0015).

### 4. IGDB's and Turnstile's keys are Parameter Store's

SecureString parameters under `/mvgl/<env>/igdb` and `/mvgl/<env>/turnstile`, set by hand, free where a secret is
$0.40 a month. The stack asks CloudFormation whether each is there before it changes anything. **`dev-env.mjs resume`
asks first**, as it does for the admin's ([0102](0102-a-deployed-admin-is-a-hand-set-parameter-the-task-reads.md)):
production's first deploy destroys the holding page before it reaches the stack, so one found missing there leaves the
domain answering nothing. `check-site.mjs` holds the script's list to the stack's in CI. The header's secret goes with
the header.

**The database's stays in Secrets Manager.** The instance's user name and password are read from it by reference in
the template, and a changed user name replaces the instance. That is not worth $0.40 a month.

### 5. Dev keeps what the old release reads until it has moved

`Data` is deployed first, by hand, and only adds: the balancer's subnets and one rule. The old secrets, group,
namespace and outputs stay, in one method, `KeepWhatTheOldReleaseReads`, because the old release is still serving
and is what a failed deploy goes back to. The old public subnets stay too, in front, since the order of the groups
decides every subnet's addresses and the database is in one of them. All of it is dev's alone, and goes in a
change of its own once dev has moved.

### Considered and not taken

- **No balancer at all**: an API Gateway in front of the task, at $1.20 a million requests, for another $18 or so.
  It ends any request at thirty seconds, which is IGDB's own ceiling here, and how it drains a task in a deploy
  would have to be proved. The next thing to look at if the bill still matters.
- **Fargate Spot**, about 70% less: one task on it is away whenever AWS wants the capacity back (0044).
- **More processor for the pair.** Half of one is $7 a month more, and one number to change if the alarms say so.

## Consequences

- **An awake environment is about $60 a month before tax from February 2027**, and about $73 until then, while the
  web ACL is charged as [0120](0120-a-search-engine-passes-the-challenge-once-aws-has-verified-it.md) says.
- **Dev is away for several minutes, once, as it moves.** The task has to be told the distribution's id, so
  CloudFormation points the distribution at the new balancer before the new task exists. If the task then fails,
  the stack goes back to the old one, which is still running.
- **Stopping the API stops the site.** On the launch day the freeze is of `web`, and `move-data.mjs dump` asks
  about both names, so that a dev still in the old shape cannot be dumped while it writes.
- **`--service api` is `--service web`** in every command.
