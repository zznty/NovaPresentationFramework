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
    /// <summary>Maximum serialized journal value payload size accepted by <see cref="TryRead"/> (4 MiB).</summary>
    public const int MaxPayloadBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    /// <summary>
    /// Writes <paramref name="value"/> tagged with its runtime type. Returns false when the
    /// type is neither round-trip JSON-serializable nor string-convertible via <see cref="TypeConverter"/>.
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

            // Try JSON serialization into a temporary buffer AND verify deserialization
            // succeeds before committing to the caller's stream — types with abstract members
            // (e.g. WPF Brush.Transform) serialize but throw on Deserialize, so verifying here
            // lets them fall through cleanly to TypeConverter instead of writing unreadable JSON.
            try
            {
                byte[] jsonValue = JsonSerializer.SerializeToUtf8Bytes(value, type, SerializerOptions);
                if (jsonValue.Length <= MaxPayloadBytes)
                {
                    object? probe = JsonSerializer.Deserialize(jsonValue, type, SerializerOptions);
                    if (probe is not null || Nullable.GetUnderlyingType(type) is not null || type == typeof(string))
                    {
                        using var writer = new Utf8JsonWriter(stream);
                        writer.WriteStartObject();
                        writer.WriteString("t", typeTag);
                        writer.WritePropertyName("v");
                        writer.WriteRawValue(jsonValue, skipInputValidation: true);
                        writer.WriteEndObject();
                        writer.Flush();
                        return true;
                    }
                }
            }
            catch (Exception ex) when (IsTolerable(ex))
            {
                // Fall through to TypeConverter for types without public settable properties
                // or with abstract members (e.g., WPF Brush/Geometry/Thickness/GridLength).
            }

            TypeConverter converter = TypeDescriptor.GetConverter(type);
            if (converter.CanConvertTo(typeof(string)) && converter.CanConvertFrom(typeof(string)))
            {
                string? invariant = converter.ConvertToInvariantString(value);
                if (invariant is not null && invariant.Length <= MaxPayloadBytes)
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
    /// Reads a value written by <see cref="TryWrite"/>. Returns false when the payload exceeds
    /// <see cref="MaxPayloadBytes"/>, is not this format, or the type cannot be resolved.
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based JSON/TypeConverter deserialization of the runtime value type.")]
    [RequiresDynamicCode("Reflection-based JSON deserialization of the runtime value type.")]
    public static bool TryRead(Stream stream, out object? value)
    {
        ArgumentNullException.ThrowIfNull(stream);
        value = null;
        try
        {
            if (stream is MemoryStream memoryStream && memoryStream.TryGetBuffer(out ArraySegment<byte> segment))
            {
                long pos = memoryStream.Position;
                long remaining = memoryStream.Length - pos;
                if (remaining <= 0 || remaining > MaxPayloadBytes)
                {
                    return false;
                }

                memoryStream.Position = memoryStream.Length;
                return TryReadFromSpan(segment.AsSpan((int)pos, (int)remaining), out value);
            }

            if (stream.CanSeek)
            {
                long remaining = stream.Length - stream.Position;
                if (remaining <= 0 || remaining > MaxPayloadBytes)
                {
                    return false;
                }
            }

            using var copy = new MemoryStream();
            byte[] chunk = new byte[8192];
            int totalRead = 0;
            while (true)
            {
                int n = stream.Read(chunk, 0, chunk.Length);
                if (n <= 0)
                {
                    break;
                }

                totalRead += n;
                if (totalRead > MaxPayloadBytes)
                {
                    return false;
                }

                copy.Write(chunk, 0, n);
            }

            if (totalRead == 0)
            {
                return false;
            }

            return copy.TryGetBuffer(out ArraySegment<byte> copySeg)
                && TryReadFromSpan(copySeg.AsSpan(0, totalRead), out value);
        }
        catch (Exception ex) when (IsTolerable(ex))
        {
            value = null;
            return false;
        }
    }

    [RequiresUnreferencedCode("Reflection-based JSON/TypeConverter deserialization of the runtime value type.")]
    [RequiresDynamicCode("Reflection-based JSON deserialization of the runtime value type.")]
    private static bool TryReadFromSpan(ReadOnlySpan<byte> bytes, out object? value)
    {
        value = null;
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

        // Strip Version/Culture/PublicKeyToken at top-level comma boundaries (bracketDepth == 0)
        // so generic type argument lists like Dictionary`2[[System.String, ...],[System.Int32, ...]]
        // are never truncated mid-argument.
        int firstTopComma = FindTopLevelComma(typeName, startIndex: 0);
        if (firstTopComma > 0)
        {
            int secondTopComma = FindTopLevelComma(typeName, startIndex: firstTopComma + 1);
            if (secondTopComma > firstTopComma)
            {
                string simplified = typeName[..secondTopComma].Trim();
                return Type.GetType(simplified, throwOnError: false);
            }
        }

        return null;
    }

    private static int FindTopLevelComma(string text, int startIndex)
    {
        int depth = 0;
        for (int i = startIndex; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '[')
            {
                depth++;
            }
            else if (c == ']' && depth > 0)
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsTolerable(Exception ex)
    {
        return ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException);
    }
}
