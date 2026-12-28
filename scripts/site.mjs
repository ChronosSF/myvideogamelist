/*
 * site.mjs — what an environment is called and where it answers, for the two scripts that ask it
 * anything, dev-env.mjs and dev-check.mjs. It restates infra/src/Infra/Site.cs, which is where each of
 * these is decided: change one there and change it here.
 */

const DOMAIN = 'myvideogamelist.net';

/** Production's `env`: the one environment that answers at the domain itself (Site.Production). */
const PRODUCTION = 'prod';

/**
 * - `production`: whether this is production (Site.IsProduction).
 * - `host`: the one name the site answers by (Site.Host).
 * - `redirectedHosts`: the names that only redirect to it, production's www (Site.RedirectedHosts).
 * - `indexable`: whether a crawler may index it, production's alone (Site.Indexable).
 * - `trustsCrawlerNames`: whether the challenge on game pages lets a search engine's crawler by on its name
 *   alone, rather than only once AWS WAF has verified it (Site.TrustsCrawlerNames).
 * - `backupRetentionDays`: how many days of automated backups the database keeps
 *   (Site.BackupRetentionDays). No script reads it; check-site.mjs holds each synthesis to it.
 * - `adminParameter`: where the admin's account id is (Site.AdminAccountIdParameter, ADR 0102).
 * - `handSetParameters`: every Parameter Store parameter that is set by hand and that the App stack does not
 *   deploy without, the admin's among them (ADR 0102, 0121).
 * - `basicAuthVariable`: the shell variable that holds the basic-auth pair as `user:password`, when
 *   whoever runs the script has it. Never in the repository, and never printed.
 */
export function site(env) {
    const production = env === PRODUCTION;
    const adminParameter = `/mvgl/${env}/admin-account-id`;
    return {
        production,
        host: production ? DOMAIN : `${env}.${DOMAIN}`,
        redirectedHosts: production ? [`www.${DOMAIN}`] : [],
        indexable: production,
        trustsCrawlerNames: !production,
        backupRetentionDays: production ? 14 : 7,
        adminParameter,
        handSetParameters: [
            adminParameter,
            `/mvgl/${env}/igdb/client-id`,
            `/mvgl/${env}/igdb/client-secret`,
            `/mvgl/${env}/turnstile/site-key`,
            `/mvgl/${env}/turnstile/secret-key`,
        ],
        basicAuthVariable: `MVGL_${env.toUpperCase()}_BASIC_AUTH`,
    };
}
