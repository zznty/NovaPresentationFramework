using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using JetBrains.Annotations;

namespace Nova.Serialization;

/// <summary>
/// JSON journal-value serializer for the WPF navigation journal's DP values: the Linux
/// replacement for the WindowsDesktop-only NRBF writer (<c>BinaryFormatWriter</c>), while
/// the NRBF reader stays available as a fallback for journal entries created on Windows.
/// Supports named floating-point literals (NaN/Infinity), <see cref="TypeConverter"/>
/// string round-tripping (covering WPF value types like Thickness, GridLength, Color, Brush,
/// Point, Rect, Size), and assembly-version-tolerant type resolution.
/// </summary>
[PublicAPI]
public static class JournalValueSerializer
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    /// <summary>
    /// Writes <paramref name="value"/> tagged with its runtime type. Returns false when the
    /// type is neither JSON-serializable nor string-convertible via <see cref="TypeConverter"/>.
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based JSON/TypeConverter serialization of the runtime value type.")]
    [RequiresDynamicCode("Reflection-based JSON serialization of the runtime value type.")]
    public static bool TryWrite(Stream stream, object value)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(value);
        try
        {
            Type type = value.GetType();
            string typeTag = FormatTypeName(type);

            // Try JSON serialization into a temporary buffer first so a failed serialize never
            // corrupts the caller's stream before we fall back to TypeConverter.
            try
            {
                byte[] jsonValue = JsonSerializer.SerializeToUtf8Bytes(value, type, SerializerOptions);
                using var writer = new Utf8JsonWriter(stream);
                writer.WriteStartObject();
                writer.WriteString("t", typeTag);
                writer.WritePropertyName("v");
                writer.WriteRawValue(jsonValue, skipInputValidation: true);
                writer.WriteEndObject();
                writer.Flush();
                return true;
            }
            catch (Exception ex) when (IsTolerable(ex))
            {
                // Fall through to TypeConverter for types without public settable properties
                // (e.g., WPF Brush/Geometry/Thickness/GridLength).
            }

            TypeConverter converter = TypeDescriptor.GetConverter(type);
            if (converter.CanConvertTo(typeof(string)) && converter.CanConvertFrom(typeof(string)))
            {
                string? invariant = converter.ConvertToInvariantString(value);
                if (invariant is not null)
                {
                    using var writer = new Utf8JsonWriter(stream);
                    writer.WriteStartObject();
                    writer.WriteString("t", typeTag);
                    writer.WriteString("c", invariant);
                    writer.WriteEndObject();
                    writer.Flush();
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (IsTolerable(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Reads a value written by <see cref="TryWrite"/>. Returns false when the payload is
    /// not this format or the type cannot be resolved in this application.
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based JSON/TypeConverter deserialization of the runtime value type.")]
    [RequiresDynamicCode("Reflection-based JSON deserialization of the runtime value type.")]
    public static bool TryRead(Stream stream, out object? value)
    {
        ArgumentNullException.ThrowIfNull(stream);
        value = null;
        try
        {
            byte[] bytes;
            if (stream is MemoryStream memoryStream && memoryStream.TryGetBuffer(out ArraySegment<byte> segment))
            {
                int pos = checked((int)memoryStream.Position);
                int remaining = checked((int)(memoryStream.Length - pos));
                bytes = segment.AsSpan(pos, remaining).ToArray();
                memoryStream.Position = memoryStream.Length;
            }
            else
            {
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                bytes = copy.ToArray();
            }

            var reader = new Utf8JsonReader(bytes);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("t"))
            {
                return false;
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            {
                return false;
            }

            string? typeName = reader.GetString();
            if (ResolveType(typeName) is not { } type)
            {
                return false;
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            if (reader.ValueTextEquals("c"))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                {
                    return false;
                }

                string? text = reader.GetString();
                if (text is null)
                {
                    return false;
                }

                TypeConverter converter = TypeDescriptor.GetConverter(type);
                value = converter.ConvertFromString(null, CultureInfo.InvariantCulture, text);
                return value is not null;
            }

            if (!reader.ValueTextEquals("v") || !reader.Read())
            {
                return false;
            }

            value = JsonSerializer.Deserialize(ref reader, type, SerializerOptions);
            return value is not null || Nullable.GetUnderlyingType(type) is not null || type == typeof(string);
        }
        catch (Exception ex) when (IsTolerable(ex))
        {
            value = null;
            return false;
        }
    }

    private static string FormatTypeName(Type type)
    {
        string? asmName = type.Assembly.GetName().Name;
        return !string.IsNullOrEmpty(type.FullName) && !string.IsNullOrEmpty(asmName)
            ? $"{type.FullName}, {asmName}"
            : type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
    }

    [RequiresUnreferencedCode("Resolves runtime type by name.")]
    private static Type? ResolveType(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return null;
        }

        try
        {
            if (Type.GetType(typeName, throwOnError: false) is { } direct)
            {
                return direct;
            }
        }
        catch (Exception ex) when (ex is FileLoadException or FileNotFoundException or BadImageFormatException)
        {
            // Assembly version mismatch: retry with version/culture/token stripped below.
        }

        // Strip Version/Culture/PublicKeyToken so entries survive assembly version bumps.
        int firstComma = typeName.IndexOf(',', StringComparison.Ordinal);
        if (firstComma > 0)
        {
            int secondComma = typeName.IndexOf(',', firstComma + 1);
            if (secondComma > firstComma)
            {
                string simplified = typeName[..secondComma].Trim();
                return Type.GetType(simplified, throwOnError: false);
            }
        }

        return null;
    }

    private static bool IsTolerable(Exception ex)
    {
        return ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException);
    }
}
