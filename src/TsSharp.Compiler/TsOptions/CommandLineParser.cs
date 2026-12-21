// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/commandlineparser.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.DiagnosticWriter;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>type commandLineParser struct</c>.</summary>
internal sealed class CommandLineParser
{
    internal ParseCommandLineWorkerDiagnostics WorkerDiagnostics = null!;
    internal NameMap OptionsMap = null!;
    internal IFS? Fs;
    internal RootedDirectoryPath CurrentDirectory;
    internal OrderedMap<string, object?> Options = new();
    internal List<string> FileNames = [];
    internal List<Diagnostic> Errors = [];
    private readonly Set<PathKey> _responseFileStack = new();

    internal AlternateModeDiagnostics? AlternateMode() => WorkerDiagnostics.DidYouMean.AlternateMode;

    internal CommandLineOption[] OptionsDeclarations() => WorkerDiagnostics.DidYouMean.OptionDeclarations;

    internal Message UnknownOptionDiagnostic() => WorkerDiagnostics.DidYouMean.UnknownOptionDiagnostic;

    internal Message UnknownDidYouMeanDiagnostic() => WorkerDiagnostics.DidYouMean.UnknownDidYouMeanDiagnostic;

    /// <summary>Go: <c>(*commandLineParser).createUnknownOptionError</c> (errors.go).</summary>
    internal Diagnostic CreateUnknownOptionError(string unknownOption, string unknownOptionErrorText, Node? node, SourceFile? sourceFile) =>
        TsOptionsUtil.CreateUnknownOptionError(
            unknownOption,
            UnknownOptionDiagnostic(),
            unknownOptionErrorText,
            node,
            sourceFile,
            AlternateMode(),
            UnknownDidYouMeanDiagnostic(),
            TsOptionsUtil.CommandLineOptionsToMap(WorkerDiagnostics.DidYouMean.OptionDeclarations));

    internal void ParseStrings(ReadOnlySpan<string> args)
    {
        int i = 0;
        while (i < args.Length)
        {
            string s = args[i];
            i++;
            if (s == "")
            {
                continue;
            }
            switch (s[0])
            {
                case '@':
                    ParseResponseFile(s[1..]);
                    break;
                case '-':
                    string inputOptionName = TsOptionsUtil.GetInputOptionName(s);
                    CommandLineOption? opt = OptionsMap.GetOptionDeclarationFromName(inputOptionName, true /*allowShort*/);
                    if (opt is not null)
                    {
                        i = ParseOptionValue(args, i, opt, WorkerDiagnostics.OptionTypeMismatchDiagnostic);
                    }
                    else
                    {
                        Errors.Add(CreateUnknownOptionError(inputOptionName, s, null, null));
                    }
                    break;
                default:
                    FileNames.Add(s);
                    break;
            }
        }
    }

    private void ParseResponseFile(string fileName)
    {
        RootedFilePath typedFileName = TsPathUtil.RootedFilePathFromPath(CurrentDirectory.AsPath());
        if (fileName != "")
        {
            typedFileName = TsPathUtil.ToRootedFilePath(fileName, CurrentDirectory);
        }
        // Go: p.fs.CaseSensitivity() — a nil fs would panic here in Go as well.
        PathKey path = Fs!.CaseSensitivity().PathKey(typedFileName.AsPath());
        if (_responseFileStack.Has(path))
        {
            return;
        }
        _responseFileStack.Add(path);
        try
        {
            string fileContents = TsOptionsUtil.TryReadFile(typedFileName, name => Fs is null ? ("", false) : Fs.ReadFile(name), Errors);

            if (fileContents == "")
            {
                return;
            }

            var args = new List<string>();
            // Go iterates []rune(fileContents); the only comparisons are against ' ' and '"' (ASCII), so iterating
            // UTF-16 units gives the same tokens (surrogate halves are > ' ' like the runes they encode).
            ReadOnlySpan<char> text = fileContents;
            int textLength = text.Length;
            int pos = 0;
            while (pos < textLength)
            {
                while (pos < textLength && text[pos] <= ' ')
                {
                    pos++;
                }
                if (pos >= textLength)
                {
                    break;
                }
                int start = pos;
                if (text[pos] == '"')
                {
                    pos++;
                    while (pos < textLength && text[pos] != '"')
                    {
                        pos++;
                    }
                    if (pos < textLength)
                    {
                        args.Add(text[(start + 1)..pos].ToString());
                        pos++;
                    }
                    else
                    {
                        Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Unterminated_quoted_string_in_response_file_0, fileName));
                    }
                }
                else
                {
                    while (pos < textLength && text[pos] > ' ')
                    {
                        pos++;
                    }
                    args.Add(text[start..pos].ToString());
                }
            }
            ParseStrings(args.ToArray());
        }
        finally
        {
            _responseFileStack.Delete(path);
        }
    }

    private int ParseOptionValue(ReadOnlySpan<string> args, int i, CommandLineOption opt, Message diag)
    {
        if (opt.Name == "runExternalCode" && _responseFileStack.Len() > 0)
        {
            Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Option_0_can_only_be_specified_on_command_line, opt.Name));
            if (i < args.Length && (args[i] == "true" || args[i] == "false" || args[i] == "null"))
            {
                i++;
            }
            return i;
        }
        if (opt.IsTSConfigOnly && i <= args.Length)
        {
            string optValue = "";
            if (i < args.Length)
            {
                optValue = args[i];
            }
            if (optValue == "null")
            {
                Options.Set(opt.Name, null);
                i++;
            }
            else if (opt.Kind == CommandLineOptionKind.Boolean)
            {
                if (optValue == "false")
                {
                    Options.Set(opt.Name, false);
                    i++;
                }
                else
                {
                    if (optValue == "true")
                    {
                        i++;
                    }
                    Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Option_0_can_only_be_specified_in_tsconfig_json_file_or_set_to_false_or_null_on_command_line, opt.Name));
                }
            }
            else
            {
                Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Option_0_can_only_be_specified_in_tsconfig_json_file_or_set_to_null_on_command_line, opt.Name));
                if (optValue.Length != 0 && !optValue.StartsWith('-'))
                {
                    i++;
                }
            }
        }
        else
        {
            // Check to see if no argument was provided (e.g. "--locale" is the last command-line argument).
            if (i >= args.Length)
            {
                if (opt.Kind != CommandLineOptionKind.Boolean)
                {
                    Errors.Add(AstUtil.NewCompilerDiagnostic(diag, opt.Name, TsOptionsUtil.GetCompilerOptionValueTypeString(opt)));
                    if (opt.Kind == CommandLineOptionKind.List)
                    {
                        Options.Set(opt.Name, Array.Empty<string>());
                    }
                    else if (opt.Kind == CommandLineOptionKind.Enum)
                    {
                        Errors.Add(TsOptionsUtil.CreateDiagnosticForInvalidEnumType(opt, null, null));
                    }
                }
                else
                {
                    Options.Set(opt.Name, true);
                }
                return i;
            }
            if (args[i] != "null")
            {
                switch (opt.Kind)
                {
                    case CommandLineOptionKind.Number:
                        // !!! Make sure this parseInt matches JS parseInt
                        // Go strconv.Atoi: optional sign and decimal digits only, 64-bit range.
                        if (long.TryParse(args[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long num))
                        {
                            if (num >= opt.MinValue)
                            {
                                Options.Set(opt.Name, unchecked((int)num)); // DIVERGENCE: Go int is 64-bit; option ints are int here
                            }
                            else
                            {
                                Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Option_0_requires_value_to_be_greater_than_1, opt.Name, opt.MinValue.ToString(CultureInfo.InvariantCulture)));
                            }
                        }
                        else
                        {
                            Errors.Add(AstUtil.NewCompilerDiagnostic(diag, opt.Name, "number"));
                        }
                        i++;
                        break;
                    case CommandLineOptionKind.Boolean:
                        // boolean flag has optional value true, false, others
                        string optValue = args[i];

                        // check next argument as boolean flag value
                        Options.Set(opt.Name, optValue != "false");
                        // try to consume next argument as value for boolean flag; do not consume argument if it is not "true" or "false"
                        if (optValue == "false" || optValue == "true")
                        {
                            i++;
                        }
                        break;
                    case CommandLineOptionKind.String:
                        (object? val, List<Diagnostic>? err) = TsOptionsUtil.ValidateJsonOptionValue(opt, args[i], null, null);
                        if (val is string path && err is null && opt.PathKind.IsRooted() && TsOptionsUtil.IsNetworkPathValue(path, CurrentDirectory))
                        {
                            Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Network_path_0_is_not_supported, path));
                        }
                        else if (err is null)
                        {
                            Options.Set(opt.Name, val);
                        }
                        else
                        {
                            Errors.AddRange(err);
                        }
                        i++;
                        break;
                    case CommandLineOptionKind.List:
                        (object?[] result, List<Diagnostic>? listErr) = TsOptionsUtil.ParseListTypeOption(opt, args[i]);
                        Options.Set(opt.Name, result);
                        if (listErr is not null)
                        {
                            Errors.AddRange(listErr);
                        }
                        if (result.Length > 0 || (listErr is not null && listErr.Count > 0))
                        {
                            i++;
                        }
                        break;
                    case CommandLineOptionKind.ListOrElement:
                        // If not a primitive, the possible types are specified in what is effectively a map of options.
                        throw new InvalidOperationException("listOrElement not supported here");
                    default:
                        (object? enumVal, List<Diagnostic>? enumErr) = TsOptionsUtil.ConvertJsonOptionOfEnumType(opt, TsOptionsUtil.TrimWhiteSpaceLike(args[i]), null, null);
                        Options.Set(opt.Name, enumVal);
                        if (enumErr is not null)
                        {
                            Errors.AddRange(enumErr);
                        }
                        i++;
                        break;
                }
            }
            else
            {
                Options.Set(opt.Name, null);
                i++;
            }
        }
        return i;
    }
}

public static partial class TsOptionsUtil
{
    /// <summary>Go: <c>ParseCommandLine</c>.</summary>
    public static ParsedCommandLine ParseCommandLine(string[]? commandLine, IFS fs, RootedDirectoryPath currentDirectory)
    {
        commandLine ??= [];
        CommandLineParser parser = ParseCommandLineWorker(CompilerOptionsDidYouMeanDiagnostics, commandLine, fs, currentDirectory);
        OrderedMap<string, object?> options = ConvertToOptionsWithAbsolutePaths(parser.Options.Clone(), CommandLineCompilerOptionsMap, currentDirectory)!;
        CompilerOptions compilerOptions = ConvertMapToOptions(options, new CompilerOptionsParser(new CompilerOptions())).CompilerOptions;
        CaseSensitivity caseSensitivity = fs.CaseSensitivity();
        var fileNames = new RootedFilePath[parser.FileNames.Count];
        for (int i = 0; i < fileNames.Length; i++)
        {
            fileNames[i] = TsPathUtil.ToRootedFilePath(parser.FileNames[i], currentDirectory);
        }
        ParsedCommandLine result = NewParsedCommandLine(compilerOptions, fileNames, null, currentDirectory, caseSensitivity);
        result.RootFileNamesForDiagnostics = parser.FileNames.ToArray();
        result.Errors = parser.Errors;
        result.Raw = parser.Options;
        return result;
    }

    /// <summary>Go: <c>ParseBuildCommandLine</c>.</summary>
    public static ParsedBuildCommandLine ParseBuildCommandLine(string[]? commandLine, IFS fs, RootedDirectoryPath currentDirectory)
    {
        commandLine ??= [];
        CommandLineParser parser = ParseCommandLineWorker(BuildOptionsDidYouMeanDiagnostics, commandLine, fs, currentDirectory);
        var compilerOptions = new CompilerOptions();
        foreach (KeyValuePair<string, object?> entry in parser.Options.Entries())
        {
            CommandLineOption? buildOption = BuildNameMap.Get(entry.Key);
            if (ReferenceEquals(buildOption, TscBuildOption) || ReferenceEquals(buildOption, CompilerNameMap.Get(entry.Key)))
            {
                ParseCompilerOptions(entry.Key, entry.Value, compilerOptions);
            }
        }
        var result = new ParsedBuildCommandLine
        {
            BuildOptions = ConvertMapToOptions(parser.Options, new BuildOptionsParser(new BuildOptions())).BuildOptions,
            CompilerOptions = compilerOptions,
            Projects = parser.FileNames,
            Errors = parser.Errors,
            Raw = parser.Options,
            CurrentDirectory = currentDirectory,
        };

        if (result.Projects.Count == 0)
        {
            // tsc -b invoked with no extra arguments; act as if invoked with "tsc -b ."
            result.Projects.Add(".");
        }

        // Nonsensical combinations
        if (result.BuildOptions.Clean.IsTrue() && result.BuildOptions.Force.IsTrue())
        {
            result.Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Options_0_and_1_cannot_be_combined, "clean", "force"));
        }
        if (result.BuildOptions.Clean.IsTrue() && result.BuildOptions.Verbose.IsTrue())
        {
            result.Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Options_0_and_1_cannot_be_combined, "clean", "verbose"));
        }
        if (result.BuildOptions.Clean.IsTrue() && result.CompilerOptions.Watch.IsTrue())
        {
            result.Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Options_0_and_1_cannot_be_combined, "clean", "watch"));
        }
        if (result.CompilerOptions.Watch.IsTrue() && result.BuildOptions.Dry.IsTrue())
        {
            result.Errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Options_0_and_1_cannot_be_combined, "watch", "dry"));
        }

        return result;
    }

    internal static CommandLineParser ParseCommandLineWorker(
        ParseCommandLineWorkerDiagnostics parseCommandLineWithDiagnostics,
        ReadOnlySpan<string> commandLine,
        IFS? fs,
        RootedDirectoryPath currentDirectory)
    {
        var parser = new CommandLineParser
        {
            Fs = fs,
            CurrentDirectory = currentDirectory,
            WorkerDiagnostics = parseCommandLineWithDiagnostics,
        };
        parser.OptionsMap = GetNameMapFromList(parser.OptionsDeclarations());
        parser.ParseStrings(commandLine);
        return parser;
    }

    /// <summary>Go: <c>getInputOptionName</c> — removes at most two leading '-' from the input string.</summary>
    internal static string GetInputOptionName(string input)
    {
        ReadOnlySpan<char> s = input;
        if (s.StartsWith('-'))
        {
            s = s[1..];
        }
        if (s.StartsWith('-'))
        {
            s = s[1..];
        }
        return s.Length == input.Length ? input : s.ToString();
    }

    /// <summary>Go: <c>tryReadFile</c> — adds a compiler diagnostic if the file cannot be read.</summary>
    internal static string TryReadFile(RootedFilePath fileName, Func<RootedFilePath, (string contents, bool ok)> readFile, List<Diagnostic> errors)
    {
        (string text, bool e) = readFile(fileName);

        if (!e)
        {
            // !!! Divergence: the returned error will not give a useful message
            // errors = append(errors, ast.NewCompilerDiagnostic(diagnostics.Cannot_read_file_0_Colon_1, *e));
            text = "";
            errors.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Cannot_read_file_0, fileName.AsString()));
        }
        return text;
    }

    /// <summary>Go: <c>ParseListTypeOption</c>.</summary>
    public static (object?[] values, List<Diagnostic>? errors) ParseListTypeOption(CommandLineOption opt, string value)
    {
        value = GoTrimSpace(value);
        List<Diagnostic>? errors = null;
        if (value.StartsWith('-'))
        {
            return ([], errors);
        }
        if (opt.Kind == CommandLineOptionKind.ListOrElement && !value.Contains(','))
        {
            (object? val, List<Diagnostic>? err) = ValidateJsonOptionValue(opt, value, null, null);
            if (err is not null)
            {
                return ([], err);
            }
            return ([(string)val!], errors);
        }
        if (value == "")
        {
            return ([], errors);
        }
        string[] values = value.Split(',');
        CommandLineOption elements = opt.Elements()!;
        switch (elements.Kind)
        {
            case CommandLineOptionKind.String:
            {
                var result = new List<object?>(values.Length);
                foreach (string v in values)
                {
                    (object? val, List<Diagnostic>? err) = ValidateJsonOptionValue(elements, v, null, null);
                    if (val is string s && (err is null || err.Count == 0) && s != "")
                    {
                        result.Add(s);
                        continue;
                    }
                    if (err is not null)
                    {
                        (errors ??= []).AddRange(err);
                    }
                }
                return (result.ToArray(), errors);
            }
            case CommandLineOptionKind.Boolean:
            case CommandLineOptionKind.Object:
            case CommandLineOptionKind.Number:
                // do nothing: only string and enum/object types currently allowed as list entries
                // 				!!! we don't actually have number list options, so I didn't implement number list parsing
                throw new InvalidOperationException("List of " + elements.Kind.AsString() + " is not yet supported.");
            default:
            {
                var result = new List<object?>(values.Length);
                foreach (string v in values)
                {
                    (object? val, List<Diagnostic>? err) = ConvertJsonOptionOfEnumType(elements, TrimWhiteSpaceLike(v), null, null);
                    if (val is string s && (err is null || err.Count == 0) && s != "")
                    {
                        result.Add(s);
                        continue;
                    }
                    if (err is not null)
                    {
                        (errors ??= []).AddRange(err);
                    }
                }
                return (result.ToArray(), errors);
            }
        }
    }

    internal static (object? value, List<Diagnostic>? errors) ConvertJsonOptionOfEnumType(
        CommandLineOption opt,
        string value,
        Node? valueExpression,
        SourceFile? sourceFile)
    {
        if (value == "")
        {
            return (null, null);
        }
        string key = StringUtil.GoToLower(value);
        OrderedMap<string, object?>? typeMap = opt.EnumMap();
        if (typeMap is null)
        {
            return (null, null);
        }
        (object? val, bool ok) = typeMap.Get(key);
        if (ok)
        {
            return ValidateJsonOptionValue(opt, val, valueExpression, sourceFile);
        }
        return (null, [CreateDiagnosticForInvalidEnumType(opt, sourceFile, valueExpression)]);
    }

    /// <summary>Go: <c>strings.TrimFunc(s, stringutil.IsWhiteSpaceLike)</c>.</summary>
    internal static string TrimWhiteSpaceLike(string s)
    {
        // UTF16: every IsWhiteSpaceLike character is in the BMP, so trimming per UTF-16 unit equals Go's per-rune trim.
        ReadOnlySpan<char> span = s;
        int start = 0;
        while (start < span.Length && StringUtil.IsWhiteSpaceLike(span[start]))
        {
            start++;
        }
        int end = span.Length;
        while (end > start && StringUtil.IsWhiteSpaceLike(span[end - 1]))
        {
            end--;
        }
        return start == 0 && end == span.Length ? s : span[start..end].ToString();
    }

    /// <summary>Go: <c>strings.TrimSpace</c> (Unicode White_Space, as Go's unicode.IsSpace).</summary>
    internal static string GoTrimSpace(string s)
    {
        ReadOnlySpan<char> span = s;
        int start = 0;
        while (start < span.Length && DiagnosticWriterUtil.IsGoSpace(span[start]))
        {
            start++;
        }
        int end = span.Length;
        while (end > start && DiagnosticWriterUtil.IsGoSpace(span[end - 1]))
        {
            end--;
        }
        return start == 0 && end == span.Length ? s : span[start..end].ToString();
    }
}
