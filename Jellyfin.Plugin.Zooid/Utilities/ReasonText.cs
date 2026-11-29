using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Utilities;

/// <summary>
/// Text that is kept for later and read in each reader's language: a row's reason, a hint's error, a join's last
/// answer. It is kept as a translation key and its values, and turned into words only when a page or a log reads it.
/// Text from elsewhere, such as an error .NET raised, is kept and read as it is.
/// </summary>
public static class ReasonText
{
    // Marks kept text as a key and its values, written as a JSON array after the mark. It is a private use
    // character, which XML can hold, since kept text is saved in the settings file as well as the database.
    private const char Mark = '';

    // The key of several reasons kept together, which reads as each of them in turn.
    private const string ListKey = "ReasonList";

    /// <summary>
    /// Keeps a translation key and its values. A value that is itself kept text is read in the same language.
    /// </summary>
    /// <param name="key">The key, such as <c>TranslationKeys.ReasonHandDeleted</c>.</param>
    /// <param name="args">The values for the key's placeholders, in order.</param>
    /// <returns>The kept text.</returns>
    public static string Of(string key, params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(key);
        var parts = new List<string> { key };
        parts.AddRange((args ?? Array.Empty<object?>()).Select(a => Convert.ToString(a, CultureInfo.InvariantCulture) ?? string.Empty));
        return Mark + JsonSerializer.Serialize(parts);
    }

    /// <summary>
    /// Keeps why something failed: the key and values of an error Zooid raised, or the message of any other.
    /// </summary>
    /// <param name="error">The error.</param>
    /// <returns>The kept text.</returns>
    public static string Of(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error is IHasReason kept ? kept.Reason : error.Message;
    }

    /// <summary>
    /// Makes text from elsewhere safe to keep and show: plain text loses its control characters and is cut to a
    /// length, and kept text keeps its key with each value made safe the same way.
    /// </summary>
    /// <param name="text">The text, such as a reason another server sent.</param>
    /// <param name="maxLength">The most characters of plain text kept.</param>
    /// <returns>The safe text, or null for null.</returns>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Clean(string? text, int maxLength = 300)
    {
        if (text is null)
        {
            return null;
        }

        if (Parse(text) is { } parts)
        {
            return Of(parts[0], parts.Skip(1).Select(a => (object?)Clean(a, maxLength)).ToArray());
        }

        return FormatUtilities.SanitizeForLog(text, maxLength);
    }

    /// <summary>
    /// Reads the body of another server's answer as safe text to keep: kept text it sent, a JSON string, or plain words,
    /// and a body with nothing in it says so.
    /// </summary>
    /// <param name="body">The answer's body.</param>
    /// <param name="maxLength">The most characters of plain text kept.</param>
    /// <returns>The kept text.</returns>
    public static string FromBody(string? body, int maxLength = 200)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return Of(TranslationKeys.ReasonNoDetail);
        }

        var text = body.Trim();
        if (text.Length > 1 && text[0] == '"')
        {
            try
            {
                text = JsonSerializer.Deserialize<string>(text) ?? text;
            }
            catch (JsonException)
            {
                // A body that only starts like a JSON string is read as it is.
            }
        }

        return string.IsNullOrWhiteSpace(text) ? Of(TranslationKeys.ReasonNoDetail) : Clean(text, maxLength);
    }

    /// <summary>
    /// Keeps several reasons together, read as each in turn. One reason is kept as it is.
    /// </summary>
    /// <param name="reasons">The reasons, as kept text or plain words.</param>
    /// <returns>The kept text.</returns>
    public static string Join(IEnumerable<string> reasons)
    {
        ArgumentNullException.ThrowIfNull(reasons);
        var list = reasons.ToList();
        return list.Count == 1 ? list[0] : Of(ListKey, list.Cast<object?>().ToArray());
    }

    /// <summary>
    /// Gets whether kept text names a key.
    /// </summary>
    /// <param name="text">The kept text.</param>
    /// <param name="key">The key.</param>
    /// <returns>True when the text was kept from that key.</returns>
    public static bool Is(string? text, string key) => Parse(text) is { } parts && string.Equals(parts[0], key, StringComparison.Ordinal);

    /// <summary>
    /// Reads kept text in a language. Text that was not kept from a key reads as it is.
    /// </summary>
    /// <param name="text">The kept text, or null.</param>
    /// <param name="language">The language, such as the one a request names, or null for US English.</param>
    /// <returns>The words, or null for null.</returns>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Read(string? text, string? language)
    {
        if (Parse(text) is not { } parts)
        {
            return text;
        }

        var args = parts.Skip(1).Select(a => (object?)Read(a, language)).ToArray();
        return string.Equals(parts[0], ListKey, StringComparison.Ordinal)
            ? string.Join(" ", args)
            : StolonTranslations.Format(parts[0], language, args);
    }

    /// <summary>
    /// Reads kept text in US English, for the server log.
    /// </summary>
    /// <param name="text">The kept text, or null.</param>
    /// <returns>The words, or null for null.</returns>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? English(string? text) => Read(text, null);

    // Whether a name can be a translation key: letters and digits, starting with a letter, as every key in the file is.
    private static bool IsKey(string? name)
        => !string.IsNullOrEmpty(name) && name.Length <= 80 && char.IsAsciiLetter(name[0]) && name.All(char.IsAsciiLetterOrDigit);

    // Splits kept text into its key and values, or gives null for text that was not kept from a key.
    private static List<string>? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text) || text[0] != Mark)
        {
            return null;
        }

        try
        {
            var parts = JsonSerializer.Deserialize<List<string>>(text.AsSpan(1));
            return parts is { Count: > 0 } && IsKey(parts[0]) && parts.All(p => p is not null) ? parts : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
