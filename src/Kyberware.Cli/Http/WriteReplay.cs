namespace Kyberware.Cli.Http;

/// <summary>Which failed attempts of a write <see cref="WriteRetryPolicy"/> may send again.</summary>
internal enum WriteReplay
{
    /// <summary>
    /// The full policy: the idempotency key, or the nature of the write, makes a second delivery harmless.
    /// </summary>
    Safe,

    /// <summary>
    /// Only an attempt the server cannot have processed, which is a 429: a write the server does not deduplicate
    /// by its idempotency key, and that would act twice, such as <c>POST /api/v1/webhooks</c>, whose second delivery
    /// would create a second webhook with a second secret. No answer, 502, 503, 504 and <c>in_progress</c> end the
    /// attempts.
    /// </summary>
    NotProcessedOnly,
}
