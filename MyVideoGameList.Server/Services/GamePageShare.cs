namespace MyVideoGameList.Server.Services;

/// <summary>
/// Says which IGDB calls a game page makes, so that <see cref="IgdbResilience"/> can hold all of them together to
/// half of what IGDB allows (ADR 0034 §6).
/// </summary>
/// <remarks>
/// Game pages are what a crawler walks, one uncached game after another, and until this they could spend every call
/// there was: the home page, a search and a member's releases waited behind them, or were refused. Held in the
/// flow of the call rather than handed down, because the limiter sits inside the HTTP client, as
/// <c>IgdbCallLog.UnderDeadline</c> is for the same reason.
/// </remarks>
public static class GamePageShare
{
    /// <summary>
    /// What a page is charged when it asks for its game: that call, and the two for its completion times and its
    /// related games that follow it. All at once, so that a page let in is a whole one. Charged one by one, a crawl
    /// would leave most pages without their parts, and a page without a part is one the edge may not keep.
    /// </summary>
    public const int CallsPerPage = 3;

    private static readonly AsyncLocal<int> Charge = new();

    /// <summary>How many calls of the game pages' share the IGDB call now being made is charged; none for any other.</summary>
    internal static int Charged => Charge.Value;

    /// <summary>Makes a game page's IGDB calls, each of them charged <paramref name="calls"/> of its share.</summary>
    public static async Task<T> ChargeAsync<T>(int calls, Func<Task<T>> make)
    {
        // Gone again when this returns: what an async method sets, its caller never sees.
        Charge.Value = calls;
        return await make();
    }
}
