using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Kiota.Abstractions.Serialization;
using Microsoft.Kiota.Serialization.Json;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Parses JSON in Jellyfin's own shape into the SDK's models. Jellyfin writes IDs without dashes, which Kiota alone does not read.
/// </summary>
public static class JellyfinJson
{
    private static readonly KiotaJsonSerializationContext Context = new(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new AnyGuidConverter(), new AnyNullableGuidConverter() },
    });

    /// <summary>
    /// Parses one object.
    /// </summary>
    /// <typeparam name="T">The SDK model.</typeparam>
    /// <param name="json">The JSON text, as bytes.</param>
    /// <param name="factory">Builds the model, such as its CreateFromDiscriminatorValue.</param>
    /// <returns>The model, or null when the JSON holds none.</returns>
    /// <exception cref="JsonException">The bytes are not JSON.</exception>
    public static T? Object<T>(byte[] json, ParsableFactory<T> factory)
        where T : IParsable
    {
        using var doc = JsonDocument.Parse(json);
        return new JsonParseNode(doc.RootElement, Context).GetObjectValue(factory);
    }

    /// <summary>
    /// Parses a list of objects.
    /// </summary>
    /// <typeparam name="T">The SDK model.</typeparam>
    /// <param name="json">The JSON text, as bytes.</param>
    /// <param name="factory">Builds each model, such as its CreateFromDiscriminatorValue.</param>
    /// <returns>The models, empty when the JSON holds none.</returns>
    /// <exception cref="JsonException">The bytes are not JSON.</exception>
    public static List<T> List<T>(byte[] json, ParsableFactory<T> factory)
        where T : IParsable
    {
        using var doc = JsonDocument.Parse(json);
        return new JsonParseNode(doc.RootElement, Context).GetCollectionOfObjectValues(factory)?.ToList() ?? new List<T>();
    }

    /// <summary>
    /// Reads a GUID in any of its text forms, and writes it the way Jellyfin does.
    /// </summary>
    private sealed class AnyGuidConverter : JsonConverter<Guid>
    {
        /// <inheritdoc />
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => Guid.TryParse(reader.GetString(), out var id) ? id : Guid.Empty;

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            writer.WriteStringValue(value.ToString("N", System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// Reads a GUID that may be missing in any of its text forms, and writes it the way Jellyfin does.
    /// </summary>
    private sealed class AnyNullableGuidConverter : JsonConverter<Guid?>
    {
        /// <inheritdoc />
        public override Guid? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.TokenType == JsonTokenType.String && Guid.TryParse(reader.GetString(), out var id) ? id : null;

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, Guid? value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            if (value is { } id)
            {
                writer.WriteStringValue(id.ToString("N", System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                writer.WriteNullValue();
            }
        }
    }
}
