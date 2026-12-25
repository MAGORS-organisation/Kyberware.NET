namespace Kyberware.Domain.Crypto;

/// <summary>
/// Turns a database sequence value into a link slug and back: sequence, keyed permutation, then
/// base62 over exactly eight characters.
/// </summary>
/// <remarks>
/// Because the mapping is a bijection, two sequence values never give the same slug. The caller still
/// looks each slug up and takes the next sequence value when it is in use: links compare slugs without
/// letter case, and a custom slug can have the spelling of any generated one. The reverse direction is
/// available only to the holder of the key, which makes support questions such as "which link is this?"
/// answerable offline while keeping slugs unguessable to everyone else.
/// </remarks>
public interface ISlugGenerator
{
    /// <summary>Generates the slug for a sequence value.</summary>
    /// <param name="sequenceValue">The next value of the link sequence.</param>
    /// <returns>An eight character base62 slug.</returns>
    string FromSequence(long sequenceValue);

    /// <summary>Recovers the sequence value behind a generated slug.</summary>
    /// <param name="slug">The slug to reverse.</param>
    /// <param name="sequenceValue">The recovered sequence value, or zero on failure.</param>
    /// <returns><see langword="false"/> when the slug is not an eight character base62 string or
    /// does not map back into the sequence space. <see langword="true"/> does not prove that the
    /// generator made the slug: a custom slug of eight letters and digits can map back to a value that
    /// was never given out, and so can a generated slug in lower case, as links store it.</returns>
    bool TryRecoverSequence(string slug, out long sequenceValue);
}
