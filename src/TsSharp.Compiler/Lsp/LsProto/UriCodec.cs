// The parts of Go's net/url that TypeScript v7.1.2's tsc/internal/lsp/lsproto/lsp.go needs: Parse, String, PathUnescape.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using TsSharp.Semver;

namespace TsSharp.Lsp.LsProto;

/// <summary>
/// Go: <c>url.URL</c>. Go's strings hold bytes, and a decoded path need not be valid UTF-8, so the strings here are
/// bytes too: one char each (Latin-1).
/// </summary>
internal sealed class GoUrl
{
    [Flags]
    private enum Part
    {
        Path = 1,
        PathSegment = 2,
        Host = 4,
        Zone = 8,
        UserPassword = 16,
        Fragment = 32,
    }

    public string Scheme = "";
    public string Opaque = "";
    public string Host = "";
    public string Path = "";
    public bool OmitHost;
    private string? _user;
    private string? _password;
    private string _fragment = "";
    private string _rawQuery = "";
    private string _rawPath = "";
    private string _rawFragment = "";
    private bool _forceQuery;

    public static string ToBytes(string text) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text));

    public static string FromBytes(string bytes) => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(bytes));

    // ---- escapes -----------------------------------------------------------------------------------------------

    private static bool ShouldEscape(char c, Part part)
    {
        if (char.IsAsciiLetterOrDigit(c))
        {
            return false;
        }
        Part allowed = c switch
        {
            '-' or '.' or '_' or '~' => Part.Path | Part.PathSegment | Part.Host | Part.Zone | Part.UserPassword | Part.Fragment,
            '$' or '&' or '+' or '=' => Part.Path | Part.PathSegment | Part.Host | Part.Zone | Part.UserPassword | Part.Fragment,
            ',' or ';' => Part.Path | Part.Host | Part.Zone | Part.UserPassword | Part.Fragment,
            ':' => Part.Path | Part.PathSegment | Part.Host | Part.Zone | Part.Fragment,
            '@' => Part.Path | Part.PathSegment | Part.Fragment,
            '/' => Part.Path | Part.Fragment,
            '?' => Part.Fragment,
            '!' or '(' or ')' or '*' => Part.Host | Part.Zone | Part.Fragment,
            '"' or '\'' or '<' or '>' or '[' or ']' => Part.Host | Part.Zone,
            _ => 0,
        };
        return (allowed & part) == 0;
    }

    private static int Unhex(char c) => char.IsAsciiHexDigit(c) ? Convert.ToInt32(c.ToString(), 16) : -1;

    private static bool TryUnescape(string s, Part part, out string result)
    {
        result = s;
        var text = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != '%')
            {
                if (part is Part.Host or Part.Zone && c < 0x80 && ShouldEscape(c, part))
                {
                    return false;
                }
                text.Append(c);
                continue;
            }
            if (i + 2 >= s.Length || Unhex(s[i + 1]) < 0 || Unhex(s[i + 2]) < 0)
            {
                return false;
            }
            char value = (char)((Unhex(s[i + 1]) << 4) | Unhex(s[i + 2]));
            bool isPercent = value == '%';
            if (part == Part.Host && value < 0x80 && !isPercent)
            {
                return false;
            }
            if (part == Part.Zone && !isPercent && value != ' ' && ShouldEscape(value, Part.Host))
            {
                return false;
            }
            text.Append(value);
            i += 2;
        }
        result = text.ToString();
        return true;
    }

    public static bool TryPathUnescape(string s, out string result) => TryUnescape(s, Part.PathSegment, out result);

    private static string Escape(string s, Part part)
    {
        var text = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (ShouldEscape(c, part))
            {
                text.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            }
            else
            {
                text.Append(c);
            }
        }
        return text.ToString();
    }

    private static bool IsValidEncoded(string s, Part part)
    {
        foreach (char c in s)
        {
            if (!"!$&'()*+,;=:@[]%".Contains(c) && ShouldEscape(c, part))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The text as it was, if that is a valid way to write the value.</summary>
    private static string Escaped(string value, string raw, Part part) =>
        raw.Length != 0 && IsValidEncoded(raw, part) && TryUnescape(raw, part, out string decoded) && decoded == value ? raw : Escape(value, part);

    // ---- parsing ----------------------------------------------------------------------------------------------

    private static (string before, string after, bool found) Cut(string s, char separator)
    {
        int i = s.IndexOf(separator);
        return i < 0 ? (s, "", false) : (s[..i], s[(i + 1)..], true);
    }

    /// <summary>Go: <c>url.Parse</c>; null for its errors, whose text the callers do not use.</summary>
    public static GoUrl? Parse(string rawUrl)
    {
        (string text, string fragment, _) = Cut(rawUrl, '#');
        var url = new GoUrl();
        if (!url.ParseUrl(text))
        {
            return null;
        }
        if (fragment.Length != 0)
        {
            if (!TryUnescape(fragment, Part.Fragment, out url._fragment))
            {
                return null;
            }
            url._rawFragment = Escape(url._fragment, Part.Fragment) == fragment ? "" : fragment;
        }
        return url;
    }

    private bool ParseUrl(string rawUrl)
    {
        foreach (char c in rawUrl)
        {
            if (c is < ' ' or '\x7F')
            {
                return false;
            }
        }
        if (rawUrl == "*")
        {
            Path = "*";
            return true;
        }
        if (!TryCutScheme(rawUrl, out string rest))
        {
            return false;
        }
        if (rest.EndsWith('?') && rest.IndexOf('?') == rest.Length - 1)
        {
            _forceQuery = true;
            rest = rest[..^1];
        }
        else
        {
            (rest, _rawQuery, _) = Cut(rest, '?');
        }
        if (!rest.StartsWith('/'))
        {
            if (Scheme.Length != 0)
            {
                Opaque = rest;
                return true;
            }
            if (Cut(rest, '/').before.Contains(':'))
            {
                return false;
            }
        }
        if ((Scheme.Length != 0 || !rest.StartsWith("///", StringComparison.Ordinal)) && rest.StartsWith("//", StringComparison.Ordinal))
        {
            string authority = rest[2..];
            int slash = authority.IndexOf('/');
            (authority, rest) = slash < 0 ? (authority, "") : (authority[..slash], authority[slash..]);
            if (!ParseAuthority(authority))
            {
                return false;
            }
        }
        else if (Scheme.Length != 0 && rest.StartsWith('/'))
        {
            OmitHost = true;
        }
        if (!TryUnescape(rest, Part.Path, out Path))
        {
            return false;
        }
        _rawPath = Escape(Path, Part.Path) == rest ? "" : rest;
        return true;
    }

    private bool TryCutScheme(string rawUrl, out string rest)
    {
        rest = rawUrl;
        for (int i = 0; i < rawUrl.Length; i++)
        {
            char c = rawUrl[i];
            if (char.IsAsciiLetter(c) || (i != 0 && (char.IsAsciiDigit(c) || c is '+' or '-' or '.')))
            {
                continue;
            }
            if (c == ':')
            {
                if (i == 0)
                {
                    return false;
                }
                Scheme = rawUrl[..i].ToLowerInvariant();
                rest = rawUrl[(i + 1)..];
            }
            break;
        }
        return true;
    }

    private bool ParseAuthority(string authority)
    {
        int at = authority.LastIndexOf('@');
        if (!ParseHost(authority[(at + 1)..]))
        {
            return false;
        }
        if (at < 0)
        {
            return true;
        }
        string userInfo = authority[..at];
        foreach (char c in userInfo)
        {
            if (!char.IsAsciiLetterOrDigit(c) && !"-._:~!$&'()*+,;=%@".Contains(c))
            {
                return false;
            }
        }
        (string user, string password, bool hasPassword) = Cut(userInfo, ':');
        if (!TryUnescape(user, Part.UserPassword, out user) || !TryUnescape(password, Part.UserPassword, out password))
        {
            return false;
        }
        _user = user;
        _password = hasPassword ? password : null;
        return true;
    }

    private bool ParseHost(string host)
    {
        int open = host.LastIndexOf('[');
        if (open > 0)
        {
            return false;
        }
        if (open == 0)
        {
            int close = host.LastIndexOf(']');
            if (close < 0)
            {
                return false;
            }
            string port = host[(close + 1)..];
            string name = host[1..close];
            int zone = name.IndexOf("%25", StringComparison.Ordinal);
            string zoneText = "";
            if (!IsValidPort(port)
                || !TryUnescape(zone < 0 ? name : name[..zone], Part.Host, out string address)
                || (zone >= 0 && !TryUnescape(name[zone..], Part.Zone, out zoneText))
                || !IsIPv6(address, zoneText, zone >= 0))
            {
                return false;
            }
            Host = "[" + address + zoneText + "]" + port;
            return true;
        }
        int colon = Scheme is "http" or "https" ? host.IndexOf(':') : host.LastIndexOf(':');
        return (colon < 0 || IsValidPort(host[colon..])) && TryUnescape(host, Part.Host, out Host);
    }

    private static bool IsValidPort(string port)
    {
        if (port.Length == 0)
        {
            return true;
        }
        if (port[0] != ':')
        {
            return false;
        }
        for (int i = 1; i < port.Length; i++)
        {
            if (!char.IsAsciiDigit(port[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Go: whether <c>netip.ParseAddr</c> takes the text for an IPv6 address.</summary>
    private static bool IsIPv6(string address, string zone, bool hasZone)
    {
        if (address.Contains('%') || (hasZone && zone.Length < 2))
        {
            return false;
        }
        ReadOnlySpan<char> s = address;
        int groups = 0;
        bool hasEllipsis = false;
        if (s.StartsWith("::"))
        {
            hasEllipsis = true;
            s = s[2..];
            if (s.Length == 0)
            {
                return true;
            }
        }
        while (groups < 8)
        {
            int digits = 0;
            while (digits < s.Length && char.IsAsciiHexDigit(s[digits]))
            {
                digits++;
            }
            if (digits is 0 or > 4)
            {
                return false;
            }
            if (digits < s.Length && s[digits] == '.')
            {
                // An IPv4 address in the last four bytes.
                if ((!hasEllipsis && groups != 6) || groups > 6 || !IsIPv4(s))
                {
                    return false;
                }
                groups += 2;
                s = default;
                break;
            }
            groups++;
            s = s[digits..];
            if (s.Length == 0)
            {
                break;
            }
            if (s[0] != ':' || s.Length == 1)
            {
                return false;
            }
            s = s[1..];
            if (s[0] == ':')
            {
                if (hasEllipsis)
                {
                    return false;
                }
                hasEllipsis = true;
                s = s[1..];
                if (s.Length == 0)
                {
                    break;
                }
            }
        }
        return s.Length == 0 && (hasEllipsis ? groups < 8 : groups == 8);
    }

    private static bool IsIPv4(ReadOnlySpan<char> s)
    {
        for (int field = 0; field < 4; field++)
        {
            int digits = 0;
            int value = 0;
            while (digits < s.Length && char.IsAsciiDigit(s[digits]))
            {
                value = (value * 10) + s[digits++] - '0';
                if (value > 255 || (digits == 2 && s[0] == '0'))
                {
                    return false;
                }
            }
            if (digits == 0 || (field < 3 && (digits == s.Length || s[digits] != '.')))
            {
                return false;
            }
            s = s[(field < 3 ? digits + 1 : digits)..];
        }
        return s.Length == 0;
    }

    // ---- printing ----------------------------------------------------------------------------------------------

    /// <summary>Go: <c>URL.String</c>.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        if (Scheme.Length != 0)
        {
            text.Append(Scheme).Append(':');
        }
        if (Opaque.Length != 0)
        {
            text.Append(Opaque);
        }
        else
        {
            bool omitHost = OmitHost && Host.Length == 0 && _user is null;
            if (!omitHost && (Scheme.Length != 0 || Host.Length != 0 || _user is not null))
            {
                if (Host.Length != 0 || Path.Length != 0 || _user is not null)
                {
                    text.Append("//");
                }
                if (_user is not null)
                {
                    text.Append(Escape(_user, Part.UserPassword));
                    if (_password is not null)
                    {
                        text.Append(':').Append(Escape(_password, Part.UserPassword));
                    }
                    text.Append('@');
                }
                text.Append(Escape(Host, Part.Host));
            }
            string path = Path == "*" ? "*" : Escaped(Path, _rawPath, Part.Path);
            if (omitHost && path.StartsWith("//", StringComparison.Ordinal))
            {
                text.Append("%2F");
                path = path[1..];
            }
            if (path.Length != 0 && path[0] != '/' && Host.Length != 0)
            {
                text.Append('/');
            }
            if (text.Length == 0 && Cut(path, '/').before.Contains(':'))
            {
                text.Append("./");
            }
            text.Append(path);
        }
        if (_forceQuery || _rawQuery.Length != 0)
        {
            text.Append('?').Append(_rawQuery);
        }
        if (_fragment.Length != 0)
        {
            text.Append('#').Append(Escaped(_fragment, _rawFragment, Part.Fragment));
        }
        return text.ToString();
    }
}

/// <summary>The normalization of URIs that come from the client.</summary>
internal static class UriCodec
{
    private static readonly SearchValues<char> s_plain = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~$&+=,;:@/!'()*[]");

    /// <summary>Go: <c>unmarshalURI</c>, without the reading.</summary>
    public static bool TryNormalize(ref string value, [NotNullWhen(false)] out string? error)
    {
        error = null;
        if (IsNormal(value))
        {
            return true;
        }
        GoUrl? parsed = GoUrl.Parse(GoUrl.ToBytes(value));
        if (parsed is null)
        {
            error = "invalid URI " + SemverUtil.GoQuote(value);
            return false;
        }
        // Match vscode-uri's compatibility behavior, which is used by vscode-languageclient: schemeless values use the
        // file scheme, and file URI paths are resolved against the root.
        if (parsed.Scheme.Length == 0)
        {
            parsed.Scheme = "file";
        }
        if (parsed.Scheme == "file")
        {
            parsed.OmitHost = false;
            if (parsed.Opaque.Length != 0)
            {
                if (!GoUrl.TryPathUnescape(parsed.Opaque, out parsed.Path))
                {
                    error = "invalid URI " + SemverUtil.GoQuote(value);
                    return false;
                }
                parsed.Opaque = "";
            }
            if (!parsed.Path.StartsWith('/'))
            {
                parsed.Path = "/" + parsed.Path;
            }
            if (parsed.Host.Length == 0 && parsed.Path.StartsWith("//", StringComparison.Ordinal))
            {
                error = "invalid URI " + SemverUtil.GoQuote(value) + ": path cannot start with // without an authority";
                return false;
            }
            value = GoUrl.FromBytes(parsed.ToString());
        }
        return true;
    }

    /// <summary>
    /// Whether the text is a file URI that normalization would not change, as all of them are that VS Code sends: no
    /// host, no query, and in the path only what may stand there and complete escapes.
    /// </summary>
    private static bool IsNormal(ReadOnlySpan<char> uri)
    {
        if (!uri.StartsWith("file:///"))
        {
            return false;
        }
        ReadOnlySpan<char> path = uri[8..];
        if (path.StartsWith("/") || path.StartsWith("%2F", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        while (true)
        {
            int i = path.IndexOfAnyExcept(s_plain);
            if (i < 0)
            {
                return true;
            }
            if (path[i] != '%' || path.Length < i + 3 || !char.IsAsciiHexDigit(path[i + 1]) || !char.IsAsciiHexDigit(path[i + 2]))
            {
                return false;
            }
            path = path[(i + 3)..];
        }
    }
}
