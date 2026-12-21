// Ported from TypeScript v7.1.2: tsc/internal/tspath/dynamic.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace TsSharp.TsPath;

public static partial class TsPathUtil
{
    public const string DynamicURIFileNamePrefix = "^/~ts-uri~/";
    internal const string DynamicURIPathSegmentEscapePrefix = "~ts-uri-escape~";
    internal const string DynamicURIModuleSpecifierEscapePrefix = "~ts-uri-spec~";
    internal const string DynamicURINoPathEscapePrefix = "~ts-uri-no-path~";

    public static bool IsEncodedDynamicFileName(string path) => path.StartsWith(DynamicURIFileNamePrefix, StringComparison.Ordinal);

    internal static string CanonicalDynamicURIPath(string path)
    {
        if (IsEncodedDynamicFileName(path) &&
            GetRootLength(path) == path.Length &&
            !HasTrailingDirectorySeparator(path))
        {
            return path + "/";
        }
        return path;
    }

    public static string EncodeDynamicURIPath(string path) => EncodeDynamicURIPathRootAware(path, true);

    public static string EncodeDynamicURIPathWithSuffix(string path, string suffix)
    {
        if (suffix == "")
        {
            return EncodeDynamicURIPath(path);
        }
        int slash = path.LastIndexOf('/');
        string before = "";
        if (slash != -1)
        {
            before = EncodeDynamicURIDirectoryPath(path[..slash]) + "/";
        }
        return before + ForceEncodeDynamicURIPathSegmentWithSuffix(path[(slash + 1)..], suffix);
    }

    public static string EncodeDynamicURIDirectoryPath(string path) => EncodeDynamicURIPathRootAware(path, false);

    internal static string EncodeDynamicURIPathRootAware(string path, bool preserveFinalExtension)
    {
        string encoded = EncodeDynamicURIPathInternal(path, preserveFinalExtension);
        if (!PathIsAbsolute(encoded))
        {
            return encoded;
        }
        // first, rest, found := strings.Cut(encoded, "/")
        int slash = encoded.IndexOf('/');
        if (slash == -1)
        {
            return ForceEncodeDynamicURIPathSegmentInternal(encoded, preserveFinalExtension);
        }
        return ForceEncodeDynamicURIPathSegmentInternal(encoded[..slash], false) + "/" + encoded[(slash + 1)..];
    }

    public static string EncodeDynamicRelativeURIPath(string path) => EncodeDynamicRelativeURIPathInternal(path, true);

    public static string EncodeDynamicRelativeURIDirectoryPath(string path) => EncodeDynamicRelativeURIPathInternal(path, false);

    internal static string EncodeDynamicRelativeURIPathInternal(string path, bool preserveFinalExtension) =>
        EncodeDynamicURIPathRootAware(path, preserveFinalExtension);

    internal static string EncodeDynamicURIPathInternal(string path, bool preserveFinalExtension)
    {
        if (!DynamicURIPathNeedsEncoding(path))
        {
            return path;
        }

        StringBuilder result = new(path.Length + DynamicURIPathSegmentEscapePrefix.Length);
        while (true)
        {
            int slash = path.IndexOf('/');
            bool found = slash != -1;
            string segment = found ? path[..slash] : path;
            result.Append(EncodeDynamicURIPathSegment(segment, preserveFinalExtension && !found));
            if (!found)
            {
                return result.ToString();
            }
            result.Append('/');
            path = path[(slash + 1)..];
        }
    }

    public static string ForceEncodeDynamicURIPathSegment(string segment, bool preserveExtension) =>
        ForceEncodeDynamicURIPathSegmentInternal(segment, preserveExtension);

    public static string EncodeDynamicModuleSpecifier(string specifier) => EncodeDynamicModuleSpecifierInternal(specifier, true);

    public static string EncodeDynamicDirectorySpecifier(string specifier) => EncodeDynamicModuleSpecifierInternal(specifier, false);

    internal static string EncodeDynamicModuleSpecifierInternal(string specifier, bool preserveFinalExtension)
    {
        if (!specifier.Contains(DynamicURIPathSegmentEscapePrefix, StringComparison.Ordinal) &&
            !specifier.Contains(DynamicURIModuleSpecifierEscapePrefix, StringComparison.Ordinal))
        {
            return specifier;
        }

        StringBuilder result = new(specifier.Length + DynamicURIPathSegmentEscapePrefix.Length);
        while (true)
        {
            int separator = specifier.AsSpan().IndexOfAny('/', '\\');
            if (separator == -1)
            {
                result.Append(EncodeDynamicModuleSpecifierSegment(specifier, preserveFinalExtension));
                return result.ToString();
            }
            result.Append(EncodeDynamicModuleSpecifierSegment(specifier[..separator], false));
            result.Append(specifier[separator]);
            specifier = specifier[(separator + 1)..];
        }
    }

    internal static string EncodeDynamicModuleSpecifierSegment(string segment, bool preserveExtension)
    {
        if (segment.StartsWith(DynamicURIModuleSpecifierEscapePrefix, StringComparison.Ordinal))
        {
            string encoded = segment[DynamicURIModuleSpecifierEscapePrefix.Length..];
            string physical = DynamicURIPathSegmentEscapePrefix + encoded;
            if (DecodeDynamicURIPathSegment(physical) != physical)
            {
                return physical;
            }
        }
        if (segment.StartsWith(DynamicURIPathSegmentEscapePrefix, StringComparison.Ordinal))
        {
            return ForceEncodeDynamicURIPathSegmentInternal(segment, preserveExtension);
        }
        return segment;
    }

    public static string DynamicURIPathToModuleSpecifier(string path)
    {
        if (!path.Contains(DynamicURIPathSegmentEscapePrefix, StringComparison.Ordinal))
        {
            return path;
        }
        string[] segments = path.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (segment.StartsWith(DynamicURIPathSegmentEscapePrefix, StringComparison.Ordinal) &&
                DecodeDynamicURIPathSegment(segment) != segment)
            {
                segments[i] = DynamicURIModuleSpecifierEscapePrefix + segment[DynamicURIPathSegmentEscapePrefix.Length..];
            }
        }
        return string.Join('/', segments);
    }

    public static string EncodeDynamicLogicalModuleSpecifier(string specifier)
    {
        if (specifier == "")
        {
            return "";
        }
        bool trailingSeparator = HasTrailingDirectorySeparator(specifier);
        if (trailingSeparator)
        {
            specifier = RemoveTrailingDirectorySeparator(specifier);
        }
        string encoded = DynamicURIPathToModuleSpecifier(EncodeDynamicRelativeURIPath(specifier));
        if (trailingSeparator)
        {
            encoded += "/";
        }
        return encoded;
    }

    internal static bool DynamicURIPathNeedsEncoding(string path)
    {
        ReadOnlySpan<char> rest = path;
        while (true)
        {
            int slash = rest.IndexOf('/');
            ReadOnlySpan<char> segment = slash == -1 ? rest : rest[..slash];
            if (DynamicURIPathSegmentNeedsEncoding(segment))
            {
                return true;
            }
            if (slash == -1)
            {
                return false;
            }
            rest = rest[(slash + 1)..];
        }
    }

    internal static string EncodeDynamicURIPathSegment(string segment, bool preserveExtension)
    {
        if (DynamicURIPathSegmentNeedsEncoding(segment))
        {
            return ForceEncodeDynamicURIPathSegmentInternal(segment, preserveExtension);
        }
        return segment;
    }

    internal static bool DynamicURIPathSegmentNeedsEncoding(ReadOnlySpan<char> segment) =>
        segment.IsEmpty ||
        segment is "." or ".." ||
        segment.StartsWith(DynamicURIPathSegmentEscapePrefix) ||
        segment.StartsWith(DynamicURIModuleSpecifierEscapePrefix) ||
        segment.StartsWith(DynamicURINoPathEscapePrefix) ||
        segment.Contains('\\');

    // UTF16: Go hex-encodes the UTF-8 bytes of the string, so we encode the UTF-8 bytes as well (lone surrogates
    // become EF BF BD, as Go's []byte conversion of a WTF-16 file name decoded by the OS layer would).
    public static string EncodeDynamicURINoPath(string suffix) =>
        DynamicURINoPathEscapePrefix + HexEncodeUtf8(suffix) + "~";

    public static (string decoded, bool ok) DecodeDynamicURINoPath(string path)
    {
        if (!path.StartsWith(DynamicURINoPathEscapePrefix, StringComparison.Ordinal))
        {
            return ("", false);
        }
        ReadOnlySpan<char> encoded = path.AsSpan(DynamicURINoPathEscapePrefix.Length);
        int tilde = encoded.IndexOf('~');
        if (tilde == -1 || tilde != encoded.Length - 1)
        {
            return ("", false);
        }
        return HexDecodeUtf8(encoded[..tilde]);
    }

    // Go: forceEncodeDynamicURIPathSegment ("Internal": it collides with the exported ForceEncodeDynamicURIPathSegment).
    internal static string ForceEncodeDynamicURIPathSegmentInternal(string segment, bool preserveExtension)
    {
        string extension = "";
        if (preserveExtension && segment != "." && segment != "..")
        {
            (segment, extension) = SplitDynamicURIFileExtension(segment);
        }
        return DynamicURIPathSegmentEscapePrefix + HexEncodeUtf8(segment) + "~" + extension;
    }

    internal static string ForceEncodeDynamicURIPathSegmentWithSuffix(string segment, string suffix)
    {
        (segment, string extension) = SplitDynamicURIFileExtension(segment);
        string payload = segment + "\0" + suffix;
        return DynamicURIPathSegmentEscapePrefix + HexEncodeUtf8(payload) + "~" + extension;
    }

    internal static (string @base, string extension) SplitDynamicURIFileExtension(string segment)
    {
        string baseName = segment[(segment.LastIndexOf('\\') + 1)..];
        string extension = GetDeclarationFileExtension(baseName);
        if (extension == "")
        {
            extension = GetAnyExtensionFromPath(baseName, default, CaseSensitivity.CaseSensitive);
        }
        if (extension != "")
        {
            segment = segment[..^extension.Length];
        }
        return (segment, extension);
    }

    public static string DecodeDynamicURIPath(string path)
    {
        if (!path.Contains(DynamicURIPathSegmentEscapePrefix, StringComparison.Ordinal))
        {
            return path;
        }
        string[] segments = path.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            segments[i] = DecodeDynamicURIPathSegment(segments[i]);
        }
        return string.Join('/', segments);
    }

    public static (string decoded, bool ok) TryDecodeDynamicURIPath(string path)
    {
        string[] segments = path.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            (string decoded, bool ok) = TryDecodeDynamicURIPathSegment(segments[i]);
            if (!ok)
            {
                return ("", false);
            }
            segments[i] = decoded;
        }
        return (string.Join('/', segments), true);
    }

    public static (string decoded, bool ok) DecodeDynamicURIPathForDisk(string path)
    {
        string decoded = DecodeDynamicURIPath(path);
        if (PathIsAbsolute(decoded))
        {
            return ("", false);
        }
        ReadOnlySpan<char> remaining = decoded;
        while (true)
        {
            int slash = remaining.IndexOf('/');
            bool found = slash != -1;
            ReadOnlySpan<char> segment = found ? remaining[..slash] : remaining;
            if (segment.IsEmpty)
            {
                if (!found)
                {
                    return (decoded, true);
                }
                return ("", false);
            }
            if (segment is "." or ".." || segment.Contains('\\'))
            {
                return ("", false);
            }
            if (!found)
            {
                return (decoded, true);
            }
            remaining = remaining[(slash + 1)..];
        }
    }

    public static string DecodeDynamicURIPathSegment(string segment)
    {
        (string decoded, bool ok) = TryDecodeDynamicURIPathSegment(segment);
        if (!ok)
        {
            return segment;
        }
        return decoded;
    }

    public static (string decoded, bool ok) TryDecodeDynamicURIPathSegment(string segment)
    {
        if (!segment.StartsWith(DynamicURIPathSegmentEscapePrefix, StringComparison.Ordinal))
        {
            if (DynamicURIPathSegmentNeedsEncoding(segment))
            {
                return ("", false);
            }
            return (segment, true);
        }
        ReadOnlySpan<char> encoded = segment.AsSpan(DynamicURIPathSegmentEscapePrefix.Length);
        int tilde = encoded.IndexOf('~');
        if (tilde == -1)
        {
            return ("", false);
        }
        ReadOnlySpan<char> extension = encoded[(tilde + 1)..];
        (string decoded, bool ok) = HexDecodeUtf8(encoded[..tilde]);
        if (!ok)
        {
            return ("", false);
        }
        int nul = decoded.IndexOf('\0');
        if (nul != -1)
        {
            return (string.Concat(decoded.AsSpan(0, nul), extension, decoded.AsSpan(nul + 1)), true);
        }
        return (string.Concat(decoded, extension), true);
    }

    // Go: hex.EncodeToString([]byte(s)) — lowercase hex of the UTF-8 bytes.
    private static string HexEncodeUtf8(string s)
    {
        int byteCount = Encoding.UTF8.GetByteCount(s);
        byte[]? rented = null;
        Span<byte> bytes = byteCount <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(byteCount));
        try
        {
            int written = Encoding.UTF8.GetBytes(s, bytes);
            return Convert.ToHexStringLower(bytes[..written]);
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    // Go: decoded, err := hex.DecodeString(encoded); if err != nil || !utf8.Valid(decoded) { fail }; string(decoded)
    // hex.DecodeString accepts upper- and lowercase digits and rejects odd lengths and other characters.
    private static (string decoded, bool ok) HexDecodeUtf8(ReadOnlySpan<char> encoded)
    {
        if (encoded.Length % 2 != 0)
        {
            return ("", false);
        }
        int byteCount = encoded.Length / 2;
        byte[]? rented = null;
        Span<byte> bytes = byteCount <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(byteCount));
        try
        {
            bytes = bytes[..byteCount];
            OperationStatus status = Convert.FromHexString(encoded, bytes, out _, out int written);
            if (status != OperationStatus.Done || written != byteCount || !Utf8.IsValid(bytes))
            {
                return ("", false);
            }
            return (Encoding.UTF8.GetString(bytes), true);
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }
}
