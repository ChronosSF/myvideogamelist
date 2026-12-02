import type { Look } from '@/types/look';

/** Whether an account has a public page at `/u/{publicId}/{userName}`. */
export type ProfileVisibility = 'public' | 'private';

/**
 * The signed-in user, mirroring `UserProfileDto` on the server.
 *
 * `userName` is the public handle, and what the navbar renders; with `publicId` it is the address of the
 * account's own profile, `/u/{publicId}/{userName}` (ADR 0096). The email is still here because the
 * account settings page shows it, and nothing public does.
 */
export interface UserProfile extends ProfileDetails {
    id: string;
    email: string;
    /** The half of the profile's address that is looked up and never changes. Never the account `id`. */
    publicId: string;
    userName: string;
    /**
     * Carried on every page load so the navbar can tell whether there is a public profile to link
     * to, without a second request for a one-word answer.
     */
    profileVisibility: ProfileVisibility;
    /**
     * Whether the navbar links to the admin page. Presentation only: every admin endpoint asks the
     * server's policy for itself, so a client that believed this wrongly would be refused, not let in.
     */
    isAdmin: boolean;
    /**
     * How the site looks to this account, on every page and every device it signs in on (ADR 0082). Here
     * rather than a request of its own because every page needs it as soon as it knows who is reading.
     */
    look: Look;
    /**
     * Whether the account may choose a look: an admin, for now (ADR 0082). Everybody else is answered
     * with the default look and shown the choices as coming soon; the server refuses their saves.
     */
    canChooseLook: boolean;
    /**
     * Whether the account has a password. One made through a provider has none until its owner sets one,
     * through the reset link (ADR 0113 §5), and the confirmations that ask for a password say so rather
     * than asking. Absent from an API that predates it, which had no other kind of account: read
     * `hasPassword !== false`.
     */
    hasPassword?: boolean;
}

/** A provider this deployment offers sign-in with, mirroring `SignInProviderDto` (ADR 0113). */
export interface SignInProvider {
    /** Its id in the API's addresses: `/api/auth/external/{id}`. */
    id: string;
    /** What a person knows it by. */
    name: string;
}

/**
 * Where a sign-in through a provider stands, as the API names it: `ExternalStep` on the server, and
 * `expired` for no answer at all.
 */
export type ExternalStep =
    | 'sign-in'
    | 'link'
    | 'choose-name'
    | 'password'
    | 'unconfirmed'
    | 'other-method'
    | 'linked-elsewhere'
    | 'no-address'
    | 'expired';

/** A sign-in through a provider that needs the reader, mirroring `ExternalPendingDto`. */
export interface ExternalPending {
    provider: string;
    providerName: string;
    /** The address the provider gave, or null where it vouches for none. */
    email: string | null;
    step: ExternalStep;
    /** For `other-method`: the providers the account holding the address signs in with. */
    otherProviders: string[];
}

/** How the signed-in account signs in, mirroring `SignInMethodsDto`. */
export interface SignInMethods {
    hasPassword: boolean;
    providers: { id: string; name: string; linked: boolean }[];
}

/**
 * What an account says about itself on its public profile, mirroring the three fields of
 * `UpdateProfileDetailsDto` on the server. Null is "none": the handle alone, its initial for a
 * picture, no bio. See `docs/decisions/0056-*`.
 */
export interface ProfileDetails {
    /** Shown beside the handle, never instead of it. Never unique, never in a URL. */
    displayName: string | null;
    /** An `https:` address on one of `AVATAR_HOSTS`, which each reader's browser loads from there. */
    avatarUrl: string | null;
    /** Plain text, its line breaks its owner's. */
    bio: string | null;
}

/**
 * The limits `DisplayNamePolicy`, `AvatarUrlPolicy` and `BioPolicy` hold on the server, here for the
 * inputs' `maxLength`. Both sides count UTF-16 code units, which is what `maxLength` counts.
 */
export const DISPLAY_NAME_MAX_LENGTH = 50;
export const AVATAR_URL_MAX_LENGTH = 512;
export const BIO_MAX_LENGTH = 500;

/**
 * A save of the profile details that the server refused, with the reason for each field it refused
 * keyed by that field, so the form can put each message beside its input. `message` is the one to
 * show when no field is named — the server unreachable, a conflict, or a body that was not the
 * validation problem it should have been.
 */
export class ProfileDetailsError extends Error {
    readonly fieldErrors: Partial<Record<keyof ProfileDetails, string>>;

    constructor(message: string, fieldErrors: Partial<Record<keyof ProfileDetails, string>> = {}) {
        super(message);
        this.name = 'ProfileDetailsError';
        this.fieldErrors = fieldErrors;
    }
}

/**
 * A sign-in refused because the account's address is not confirmed yet (ADR 0089). The API says so only
 * to somebody who gave the right password, so the dialog can offer to send the link again.
 */
export class UnconfirmedEmailError extends Error {
    constructor(message: string) {
        super(message);
        this.name = 'UnconfirmedEmailError';
    }
}

/**
 * A password reset refused because its link is no good: expired, used already, or not the account's
 * (ADR 0090). The page then offers a new link rather than another password, which would be refused the
 * same way.
 */
export class InvalidResetLinkError extends Error {
    constructor(message: string) {
        super(message);
        this.name = 'InvalidResetLinkError';
    }
}

/**
 * The shortest password `Program.cs` lets Identity accept, for the two forms that ask for a new one to say
 * so before a round trip. The server's rules are the enforcement, and its sentences replace this.
 */
export const PASSWORD_MIN_LENGTH = 8;

/** What a registration did: the account is made, and whether its confirmation went (ADR 0089). */
export interface RegisterResult {
    emailSent: boolean;
}

/**
 * What a username may be, mirroring `UserNamePolicy` on the server.
 *
 * Here so the form can say what is wrong before a round trip, **never** as the enforcement: the
 * server checks the same rules plus a reserved list this does not carry, and plus availability,
 * which only the database can answer.
 */
export const USERNAME_MIN_LENGTH = 3;
export const USERNAME_MAX_LENGTH = 20;
export const USERNAME_PATTERN = /^[A-Za-z0-9_]+$/;

export function userNameProblem(userName: string): string | null {
    if (userName.length < USERNAME_MIN_LENGTH || userName.length > USERNAME_MAX_LENGTH) {
        return `A username is ${USERNAME_MIN_LENGTH} to ${USERNAME_MAX_LENGTH} characters long.`;
    }

    return USERNAME_PATTERN.test(userName)
        ? null
        : 'A username can use letters, numbers and underscores only.';
}
