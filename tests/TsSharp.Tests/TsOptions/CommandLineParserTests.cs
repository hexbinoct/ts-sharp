// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/commandlineparser_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The Go tests run the parser against osvfs.FS() in a temp directory; nothing they parse reads the file system, so an
// empty in-memory FS stands in (the vfs lane owns osvfs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Json;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;

namespace TsSharp.Tests.TsOptions;

public class CommandLineParserTests
{
    private static readonly RootedDirectoryPath TempDir = TsPathUtil.RootedDirectoryPathFromAbsolute("/tmp/tsoptions-test");

    private static IFS EmptyFS() => TsOptionsTestUtil.NewVFS([], CaseSensitivity.CaseSensitive);

    // ---- TestCommandLineParseResult ------------------------------------------------------------------------------

    public static TheoryData<string, string[]> ParseCommandLineSubScenarios() => new()
    {
        // --lib es6 0.ts
        { "Parse single option of library flag", ["--lib", "es6", "0.ts"] },
        { "Handles may only be used with --build flags", ["--build", "--clean", "--dry", "--force", "--verbose"] },
        // --declarations --allowTS
        { "Handles did you mean for misspelt flags", ["--declarations", "--allowTS"] },
        // --lib es5,es2015.symbol.wellknown 0.ts
        { "Parse multiple options of library flags", ["--lib", "es5,es2015.symbol.wellknown", "0.ts"] },
        // --lib es5,invalidOption 0.ts
        { "Parse invalid option of library flags", ["--lib", "es5,invalidOption", "0.ts"] },
        // 0.ts --jsx
        { "Parse empty options of --jsx", ["0.ts", "--jsx"] },
        // 0.ts --
        { "Parse empty options of --module", ["0.ts", "--module"] },
        // 0.ts --newLine
        { "Parse empty options of --newLine", ["0.ts", "--newLine"] },
        // 0.ts --target
        { "Parse empty options of --target", ["0.ts", "--target"] },
        // 0.ts --moduleResolution
        { "Parse empty options of --moduleResolution", ["0.ts", "--moduleResolution"] },
        // 0.ts --lib
        { "Parse empty options of --lib", ["0.ts", "--lib"] },
        // 0.ts --lib
        // This test is an error because the empty string is falsey
        { "Parse empty string of --lib", ["0.ts", "--lib", ""] },
        // 0.ts --lib
        { "Parse immediately following command line argument of --lib", ["0.ts", "--lib", "--sourcemap"] },
        // --lib es5, es7 0.ts
        { "Parse --lib option with extra comma", ["--lib", "es5,", "es7", "0.ts"] },
        // --lib es5, es7 0.ts
        { "Parse --lib option with trailing white-space", ["--lib", "es5, ", "es7", "0.ts"] },
        // --lib es5,es2015.symbol.wellknown --target es5 0.ts
        { "Parse multiple compiler flags with input files at the end", ["--lib", "es5,es2015.symbol.wellknown", "--target", "es5", "0.ts"] },
        // --module commonjs --target es5 0.ts --lib es5,es2015.symbol.wellknown
        { "Parse multiple compiler flags with input files in the middle", ["--module", "commonjs", "--target", "es5", "0.ts", "--lib", "es5,es2015.symbol.wellknown"] },
        // --module commonjs --target es5 --lib es5 0.ts --library es2015.array,es2015.symbol.wellknown
        { "Parse multiple library compiler flags ", ["--module", "commonjs", "--target", "es5", "--lib", "es5", "0.ts", "--lib", "es2015.core, es2015.symbol.wellknown "] },
        { "Parse explicit boolean flag value", ["--strictNullChecks", "false", "0.ts"] },
        { "Parse non boolean argument after boolean flag", ["--noImplicitAny", "t", "0.ts"] },
        { "Parse implicit boolean flag value", ["--strictNullChecks"] },
        { "parse --incremental", ["--incremental", "0.ts"] },
        { "parse --tsBuildInfoFile", ["--tsBuildInfoFile", "build.tsbuildinfo", "0.ts"] },
        { "allows tsconfig only option to be set to null", ["--composite", "null", "-tsBuildInfoFile", "null", "0.ts"] },
    };

    [Theory]
    [MemberData(nameof(ParseCommandLineSubScenarios))]
    public void TestCommandLineParseResult(string name, string[] commandLineArgs) =>
        CreateSubScenario("parseCommandLine", name, commandLineArgs).AssertParseResult();

    // ---- TestRemovedWatchOptions ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("watchInterval")]
    [InlineData("watchFile")]
    [InlineData("watchDirectory")]
    [InlineData("fallbackPolling")]
    [InlineData("synchronousWatchDirectory")]
    [InlineData("excludeDirectories")]
    [InlineData("excludeFiles")]
    public void TestRemovedWatchOptions(string option)
    {
        IFS fs = TsOptionsTestUtil.NewVFS([], CaseSensitivity.CaseSensitive);
        var currentDirectory = (RootedDirectoryPath)"/project";
        string[] args = ["--watch", "--" + option];
        ParsedCommandLine parsed = TsOptionsUtil.ParseCommandLine(args, fs, currentDirectory);
        Assert.True(parsed.CompilerOptions()!.Watch.IsTrue());
        Assert.Single(parsed.Errors);
        ParsedBuildCommandLine build = TsOptionsUtil.ParseBuildCommandLine(args, fs, currentDirectory);
        Assert.True(build.CompilerOptions.Watch.IsTrue());
        Assert.Single(build.Errors);
        var errors = new StringBuilder();
        TsOptionsTestUtil.WriteFormatDiagnostics(errors, parsed.Errors);
        TsOptionsTestUtil.WriteFormatDiagnostics(errors, build.Errors);
        TsOptionsTestUtil.RunBaseline(option + ".js", errors.ToString(), "tsoptions/removedWatchOptions");
    }

    // ---- TestResponseFileDoesNotPanic ----------------------------------------------------------------------------

    [Fact]
    public void TestResponseFileDoesNotPanic_EmptyResponseFile()
    {
        // Passing `@` with an empty or relative filename should not panic.
        // It should produce a diagnostic error instead.
        TestCommandLineParser parsed = TsOptionsTestUtil.ParseCommandLineTestWorker(null, ["@"], EmptyFS(), TempDir);
        Assert.True(parsed.Errors.Count > 0, "expected an error for empty response file name");
    }

    [Fact]
    public void TestResponseFileDoesNotPanic_RelativeResponseFile()
    {
        TestCommandLineParser parsed = TsOptionsTestUtil.ParseCommandLineTestWorker(null, ["@blah"], EmptyFS(), TempDir);
        Assert.True(parsed.Errors.Count > 0, "expected an error for non-existent response file");
    }

    // ---- TestResponseFileParsing ---------------------------------------------------------------------------------

    [Fact]
    public void TestResponseFileParsing_FinalTokenWithoutTrailingWhitespace()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new() { ["/project/args.txt"] = "--strict --outDir dist" }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = TsOptionsUtil.ParseCommandLine(["@args.txt"], fs, (RootedDirectoryPath)"/project");
        Assert.Empty(parsed.Errors);
        Assert.True(parsed.CompilerOptions()!.Strict.IsTrue());
        Assert.Equal((RootedDirectoryPath)"/project/dist", parsed.CompilerOptions()!.OutDir);
    }

    [Fact]
    public void TestResponseFileParsing_CyclicResponseFiles()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new()
        {
            ["/project/a.txt"] = "@/project/b.txt --strict",
            ["/project/b.txt"] = "@/project/a.txt --outDir dist",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = TsOptionsUtil.ParseCommandLine(["@a.txt"], fs, (RootedDirectoryPath)"/project");
        Assert.Empty(parsed.Errors);
        Assert.True(parsed.CompilerOptions()!.Strict.IsTrue());
        Assert.Equal((RootedDirectoryPath)"/project/dist", parsed.CompilerOptions()!.OutDir);
    }

    [Fact]
    public void TestResponseFileParsing_NetworkPath()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new() { ["/project/args.txt"] = @"--pprofDir \\server\share --outDir dist" }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = TsOptionsUtil.ParseCommandLine(["@args.txt"], fs, (RootedDirectoryPath)"/project");
        Assert.Single(parsed.Errors);
        Assert.Equal(Diagnostics.Network_path_0_is_not_supported.Code(), parsed.Errors[0].Code());
        Assert.Equal((RootedDirectoryPath)"", parsed.CompilerOptions()!.PprofDir);
        Assert.Equal((RootedDirectoryPath)"/project/dist", parsed.CompilerOptions()!.OutDir);
    }

    public static TheoryData<string, string, bool, string[]?> RunExternalCodeCases() => new()
    {
        { "bare flag", "--runExternalCode", false, null },
        { "single dash case-insensitive", "-RUNEXTERNALCODE", false, null },
        { "explicit true", "--runExternalCode true --strict", true, null },
        { "explicit false", "--runExternalCode false --strict", true, null },
        { "explicit null", "--runExternalCode null --strict", true, null },
        { "followed by filename", "--runExternalCode index.ts", false, ["/project/index.ts"] },
    };

    [Theory]
    [MemberData(nameof(RunExternalCodeCases))]
    public void TestResponseFileParsing_RunExternalCodeRejectedInResponseFile(string name, string content, bool strict, string[]? fileNames)
    {
        _ = name;
        IFS fs = TsOptionsTestUtil.NewVFS(new() { ["/project/.flags.ts"] = content }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = TsOptionsUtil.ParseCommandLine(["@.flags.ts"], fs, (RootedDirectoryPath)"/project");
        Assert.Single(parsed.Errors);
        Assert.Equal(Diagnostics.Option_0_can_only_be_specified_on_command_line.Code(), parsed.Errors[0].Code());
        Assert.Equal(Tristate.TSUnknown, parsed.CompilerOptions()!.RunExternalCode);
        Assert.Equal(strict, parsed.CompilerOptions()!.Strict.IsTrue());
        if (fileNames is null)
        {
            Assert.Empty(parsed.FileNames());
        }
        else
        {
            Assert.Equal(Array.ConvertAll(fileNames, static f => (RootedFilePath)f), parsed.FileNames());
        }
    }

    [Fact]
    public void TestResponseFileParsing_RunExternalCodeRejectedInNestedResponseFile()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new()
        {
            ["/project/a.txt"] = "@b.txt",
            ["/project/b.txt"] = "--runExternalCode",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = TsOptionsUtil.ParseCommandLine(["@a.txt"], fs, (RootedDirectoryPath)"/project");
        Assert.Single(parsed.Errors);
        Assert.Equal(Diagnostics.Option_0_can_only_be_specified_on_command_line.Code(), parsed.Errors[0].Code());
        Assert.Equal(Tristate.TSUnknown, parsed.CompilerOptions()!.RunExternalCode);
    }

    [Fact]
    public void TestResponseFileParsing_RunExternalCodeRejectedInBuildModeResponseFile()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new() { ["/project/.flags"] = "--runExternalCode" }, CaseSensitivity.CaseSensitive);
        ParsedBuildCommandLine parsed = TsOptionsUtil.ParseBuildCommandLine(["-b", "@.flags"], fs, (RootedDirectoryPath)"/project");
        Assert.Single(parsed.Errors);
        Assert.Equal(Diagnostics.Option_0_can_only_be_specified_on_command_line.Code(), parsed.Errors[0].Code());
        Assert.Equal(Tristate.TSUnknown, parsed.CompilerOptions.RunExternalCode);
    }

    [Fact]
    public void TestResponseFileParsing_RunExternalCodeAllowedOnCommandLineAlongsideResponseFile()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new()
        {
            ["/project/args.txt"] = "--strict",
            ["/project/build.txt"] = "--verbose",
        }, CaseSensitivity.CaseSensitive);

        foreach (string[] args in new[] { new[] { "--runExternalCode", "@args.txt" }, new[] { "@args.txt", "--runExternalCode" } })
        {
            ParsedCommandLine parsed = TsOptionsUtil.ParseCommandLine(args, fs, (RootedDirectoryPath)"/project");
            Assert.Empty(parsed.Errors);
            Assert.True(parsed.CompilerOptions()!.RunExternalCode.IsTrue());
            Assert.True(parsed.CompilerOptions()!.Strict.IsTrue());
        }

        ParsedBuildCommandLine build = TsOptionsUtil.ParseBuildCommandLine(["-b", "--runExternalCode", "@build.txt"], fs, (RootedDirectoryPath)"/project");
        Assert.Empty(build.Errors);
        Assert.True(build.CompilerOptions.RunExternalCode.IsTrue());
        Assert.True(build.BuildOptions.Verbose.IsTrue());
    }

    // ---- TestParseCommandLineTypeRootsRelativePath ---------------------------------------------------------------

    [Fact]
    public void TestParseCommandLineTypeRootsRelativePath()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new() { ["/home/project/bug.ts"] = "let x = 1;" }, CaseSensitivity.CaseSensitive);

        ParsedCommandLine cmdLine = TsOptionsUtil.ParseCommandLine(["--typeRoots", "t", "bug.ts"], fs, (RootedDirectoryPath)"/home/project");

        RootedDirectoryPath[]? typeRoots = cmdLine.CompilerOptions()!.TypeRoots;
        Assert.NotNull(typeRoots);
        Assert.Single(typeRoots);
        Assert.Equal((RootedDirectoryPath)"/home/project/t", typeRoots[0]);
    }

    // ---- TestCustomConditionsNullOverride ------------------------------------------------------------------------

    [Fact]
    public void TestCustomConditionsNullOverride()
    {
        var files = new Dictionary<string, string>
        {
            ["/project/tsconfig.json"] = """
                {
                  "compilerOptions": {
                    "customConditions": ["condition1", "condition2"]
                  }
                }
                """,
            ["/project/index.ts"] = """console.log("Hello, World!");""",
        };

        IFS fs = TsOptionsTestUtil.NewVFS(files, CaseSensitivity.CaseSensitive);

        // Parse command line with --customConditions null
        ParsedCommandLine cmdLine = TsOptionsUtil.ParseCommandLine(["--project", "/project", "--customConditions", "null"], fs, (RootedDirectoryPath)"/project");

        // Check that the raw options contain null for customConditions
        if (cmdLine.Raw is OrderedMap<string, object?> rawMap)
        {
            (object? customConditionsRaw, bool exists) = rawMap.Get("customConditions");
            Assert.True(exists, "customConditions should exist in raw options");
            Assert.True(customConditionsRaw is null, $"customConditions should be nil in raw options, got: {customConditionsRaw}");
        }
        else
        {
            Assert.Fail("Raw options should be an OrderedMap");
        }

        // Now parse the config file with the command line options
        // Wrap command line options in "compilerOptions" key to match tsconfig.json structure
        var wrappedRaw = new OrderedMap<string, object?>();
        wrappedRaw.Set("compilerOptions", (OrderedMap<string, object?>)cmdLine.Raw);
        (ParsedCommandLine? parsedConfig, List<TsSharp.Ast.Diagnostic>? errors) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(
            (RootedFilePath)"/project/tsconfig.json",
            cmdLine.CompilerOptions(),
            wrappedRaw,
            TsOptionsUtil.NewDefaultParseConfigHost(fs),
            null);

        Assert.True((errors?.Count ?? 0) == 0, "Should not have errors");

        // Check that customConditions is nil (overridden by command line)
        string[]? customConditions = parsedConfig!.CompilerOptions()!.CustomConditions;
        Assert.True(customConditions is null, $"customConditions should be nil after override, got: {customConditions}");
    }

    // ---- TestParseCommandLineVerifyNull --------------------------------------------------------------------------

    private sealed record VerifyNull(string SubScenario, string OptionName, string NonNullValue, CommandLineOption[]? OptDecls);

    private static VerifyNull CreateVerifyNullForNonNullIncluded(string subScenario, CommandLineOptionKind kind, string nonNullValue) =>
        new(subScenario, "optionName", nonNullValue, [.. TsOptionsUtil.OptionsDeclarations, new CommandLineOption
        {
            Name = "optionName",
            Kind = kind,
            IsTSConfigOnly = true,
            Category = Diagnostics.Backwards_Compatibility,
            Description = Diagnostics.Enable_project_compilation,
            DefaultValueDescription = null,
        }]);

    private static VerifyNull[] VerifyNullSubScenarios() =>
    [
        new("option of type boolean", "composite", "true", null),
        new("option of type object", "paths", "", null),
        new("option of type list", "rootDirs", "abc,xyz", null),
        CreateVerifyNullForNonNullIncluded("option of type string", CommandLineOptionKind.String, "hello"),
        CreateVerifyNullForNonNullIncluded("option of type number", CommandLineOptionKind.Number, "10"),
        // todo: make the following work for tests -- currently it is difficult to do extra options of enum type
        // createVerifyNullForNonNullIncluded("option of type custom map", CommandLineOptionTypeEnum, "node"),
    ];

    public static TheoryData<string> VerifyNullTestNames()
    {
        var data = new TheoryData<string> { "allows setting option type boolean to false" };
        foreach (CommandLineSubScenario scenario in VerifyNullScenarios())
        {
            data.Add(scenario.TestName["parseCommandLine/".Length..]);
        }
        return data;
    }

    private static List<CommandLineSubScenario> VerifyNullScenarios()
    {
        var result = new List<CommandLineSubScenario>();
        foreach (VerifyNull verifyNullCase in VerifyNullSubScenarios())
        {
            result.Add(CreateSubScenario(
                "parseCommandLine",
                verifyNullCase.SubScenario + " allows setting it to null",
                ["--" + verifyNullCase.OptionName, "null", "0.ts"],
                verifyNullCase.OptDecls));

            if (verifyNullCase.NonNullValue != "")
            {
                result.Add(CreateSubScenario(
                    "parseCommandLine",
                    verifyNullCase.SubScenario + " errors if non null value is passed",
                    ["--" + verifyNullCase.OptionName, verifyNullCase.NonNullValue, "0.ts"],
                    verifyNullCase.OptDecls));
            }

            result.Add(CreateSubScenario(
                "parseCommandLine",
                verifyNullCase.SubScenario + " errors if its followed by another option",
                ["0.ts", "--strictNullChecks", "--" + verifyNullCase.OptionName],
                verifyNullCase.OptDecls));

            result.Add(CreateSubScenario(
                "parseCommandLine",
                verifyNullCase.SubScenario + " errors if its last option",
                ["0.ts", "--" + verifyNullCase.OptionName],
                verifyNullCase.OptDecls));
        }
        return result;
    }

    [Theory]
    [MemberData(nameof(VerifyNullTestNames))]
    public void TestParseCommandLineVerifyNull(string name)
    {
        if (name == "allows setting option type boolean to false")
        {
            // run test for boolean
            CreateSubScenario("parseCommandLine", name, ["--composite", "false", "0.ts"]).AssertParseResult();
            return;
        }
        foreach (CommandLineSubScenario scenario in VerifyNullScenarios())
        {
            if (scenario.TestName == "parseCommandLine/" + name)
            {
                scenario.AssertParseResult();
                return;
            }
        }
        Assert.Fail("unknown scenario " + name);
    }

    // ---- TestParseBuildCommandLine -------------------------------------------------------------------------------

    public static TheoryData<string, string[], bool> ParseBuildCommandLineSubScenarios() => new()
    {
        { "parse build without any options ", [], true },
        { "Parse multiple options", ["--verbose", "--force", "tests"], true },
        { "Parse option with invalid option", ["--verbose", "--invalidOption"], true },
        { "Parse multiple flags with input projects at the end", ["--force", "--verbose", "src", "tests"], true },
        { "Parse multiple flags with input projects in the middle", ["--force", "src", "tests", "--verbose"], true },
        { "Parse multiple flags with input projects in the beginning", ["src", "tests", "--force", "--verbose"], true },
        { "parse build with --incremental", ["--incremental", "tests"], true },
        { "parse build with --locale en-us", ["--locale", "en-us", "src"], true },
        { "parse build with --tsBuildInfoFile", ["--tsBuildInfoFile", "build.tsbuildinfo", "tests"], true },
        { "reports other common may not be used with --build flags", ["--strict"], true },
        { "--clean and --force together is invalid", ["--clean", "--force"], true },
        { "--clean and --verbose together is invalid", ["--clean", "--verbose"], true },
        { "--clean and --watch together is invalid", ["--clean", "--watch"], true },
        { "--watch and --dry together is invalid", ["--watch", "--dry"], true },
        // extraScenarios: no TypeScript 6 baseline to compare against.
        { "parse --builders", ["--builders", "2"], false },
        { "--singleThreaded and --builders together", ["--singleThreaded", "--builders", "2"], false },
        { "reports error when --builders is 0", ["--builders", "0"], false },
        { "reports error when --builders is negative", ["--builders", "-1"], false },
        { "reports error when --builders is invalid type", ["--builders", "invalid"], false },
    };

    [Theory]
    [MemberData(nameof(ParseBuildCommandLineSubScenarios))]
    public void TestParseBuildCommandLine(string name, string[] commandLineArgs, bool hasTsBaseline)
    {
        CommandLineSubScenario scenario = CreateSubScenario("parseBuildOptions", name, commandLineArgs);
        if (hasTsBaseline)
        {
            scenario.AssertBuildParseResult();
        }
        else
        {
            scenario.AssertBuildParseResultWithTsBaseline(null);
        }
    }

    // ---- helpers (Go: commandLineSubScenario and friends) --------------------------------------------------------

    private sealed class TestCommandLineParserBaseline
    {
        public string Options = "";
        public string FileNames = "";
        public string Errors = "";
    }

    private sealed class TestCommandLineParserBuildBaseline
    {
        public string Options = "";
        public string CompilerOptions = "";
        public string Projects = "";
        public string Errors = "";
    }

    private sealed class CommandLineSubScenario(string baselinePath, string testName, string[] commandLine, CommandLineOption[]? optDecls)
    {
        public readonly string TestName = testName;

        private string ReadBaseline()
        {
            if (!File.Exists(baselinePath))
            {
                Assert.Fail($"Failed to read test fixture \"{baselinePath}\"");
            }
            return File.ReadAllText(baselinePath);
        }

        public void AssertParseResult()
        {
            string originalBaseline = ReadBaseline();
            TestCommandLineParserBaseline tsBaseline = ParseExistingCompilerBaseline(originalBaseline);

            // f.workerDiagnostic is either defined or set to default pointer in `createSubScenario`
            TestCommandLineParser parsed = TsOptionsTestUtil.ParseCommandLineTestWorker(optDecls, commandLine, EmptyFS(), TempDir);

            string newBaselineFileNames = string.Join(",", parsed.FileNames);
            Assert.Equal(tsBaseline.FileNames, newBaselineFileNames);

            (string o, _) = JsonUtil.Marshal(parsed.Options);
            TsOptionsTestUtil.AssertOptionsJsonEquivalent(tsBaseline.Options, o, typeof(CompilerOptions));

            var formattedErrors = new StringBuilder();
            TsOptionsTestUtil.WriteFormatDiagnostics(formattedErrors, parsed.Errors);
            string newBaselineErrors = formattedErrors.ToString();

            // !!!
            // useful for debugging--compares the new errors with the old errors. currently will NOT pass because of unimplemented options, not completely identical enum options, etc
            // assert.Equal(t, tsBaseline.errors, newBaselineErrors)

            TsOptionsTestUtil.RunBaseline(TestName + ".js", FormatNewBaseline(commandLine, o, newBaselineFileNames, newBaselineErrors), "tsoptions/commandLineParsing");
        }

        public void AssertBuildParseResult() =>
            AssertBuildParseResultWithTsBaseline(() => ParseExistingCompilerBaselineBuild(ReadBaseline()));

        public void AssertBuildParseResultWithTsBaseline(Func<TestCommandLineParserBuildBaseline>? getTsBaseline)
        {
            TestCommandLineParserBuildBaseline? tsBaseline = null;
            if (getTsBaseline is not null)
            {
                tsBaseline = getTsBaseline();
            }

            // f.workerDiagnostic is either defined or set to default pointer in `createSubScenario`
            ParsedBuildCommandLine parsed = TsOptionsUtil.ParseBuildCommandLine(commandLine, EmptyFS(), TsPathUtil.RootedDirectoryPathFromAbsolute(TsPathUtil.NormalizeSlashes(TsOptionsTestUtil.TestDataPath())));

            string newBaselineProjects = string.Join(",", parsed.Projects);
            if (tsBaseline is not null)
            {
                Assert.Equal(tsBaseline.Projects, newBaselineProjects);
            }

            (string o, _) = JsonUtil.Marshal(parsed.BuildOptions);
            if (tsBaseline is not null)
            {
                TsOptionsTestUtil.AssertOptionsJsonEquivalent(tsBaseline.Options, o, typeof(BuildOptions));
            }

            (string compilerOpts, _) = JsonUtil.Marshal(parsed.CompilerOptions);
            if (tsBaseline is not null)
            {
                TsOptionsTestUtil.AssertOptionsJsonEquivalent(tsBaseline.CompilerOptions, compilerOpts, typeof(CompilerOptions));
            }

            var formattedErrors = new StringBuilder();
            TsOptionsTestUtil.WriteFormatDiagnostics(formattedErrors, parsed.Errors);
            string newBaselineErrors = formattedErrors.ToString();

            // !!!
            // useful for debugging--compares the new errors with the old errors. currently will NOT pass because of unimplemented options, not completely identical enum options, etc
            // assert.Equal(t, tsBaseline.errors, newBaselineErrors)

            TsOptionsTestUtil.RunBaseline(TestName + ".js", FormatNewBaselineBuild(commandLine, o, compilerOpts, newBaselineProjects, newBaselineErrors), "tsoptions/commandLineParsing");
        }
    }

    /// <summary>Go: <c>strings.Cut</c>.</summary>
    private static (string before, string after, bool found) Cut(string s, string sep)
    {
        int i = s.IndexOf(sep, StringComparison.Ordinal);
        return i < 0 ? (s, "", false) : (s[..i], s[(i + sep.Length)..], true);
    }

    private static TestCommandLineParserBaseline ParseExistingCompilerBaseline(string baseline)
    {
        (_, string rest, _) = Cut(baseline, "CompilerOptions::\n");
        (string compilerOptions, rest, _) = Cut(rest, "\nWatchOptions::\n");
        (_, rest, _) = Cut(rest, "\nFileNames::\n");
        (string fileNames, string errors, _) = Cut(rest, "\nErrors::\n");

        return new TestCommandLineParserBaseline
        {
            Options = compilerOptions,
            FileNames = fileNames,
            Errors = errors,
        };
    }

    private static string FormatNewBaseline(string[] commandLine, string opts, string fileNames, string errors)
    {
        var formatted = new StringBuilder();
        formatted.Append("Args::\n");
        formatted.Append('[');
        for (int i = 0; i < commandLine.Length; i++)
        {
            if (i > 0)
            {
                formatted.Append(", ");
            }
            formatted.Append('"');
            formatted.Append(commandLine[i]);
            formatted.Append('"');
        }
        formatted.Append(']');
        formatted.Append("\n\nCompilerOptions::\n");
        formatted.Append(opts);
        formatted.Append("\n\nFileNames::\n");
        formatted.Append(fileNames);
        formatted.Append("\n\nErrors::\n");
        formatted.Append(errors);
        return formatted.ToString();
    }

    private static TestCommandLineParserBuildBaseline ParseExistingCompilerBaselineBuild(string baseline)
    {
        (_, string rest, _) = Cut(baseline, "buildOptions::\n");
        (string buildOptions, rest, _) = Cut(rest, "\nWatchOptions::\n");
        (_, rest, _) = Cut(rest, "\nProjects::\n");
        (string projects, string errors, _) = Cut(rest, "\nErrors::\n");

        return new TestCommandLineParserBuildBaseline
        {
            Options = buildOptions,
            // Go unmarshals the same buildOptions text into a core.CompilerOptions.
            CompilerOptions = buildOptions,
            Projects = projects,
            Errors = errors,
        };
    }

    private static string FormatNewBaselineBuild(string[] commandLine, string opts, string compilerOpts, string projects, string errors)
    {
        var formatted = new StringBuilder();
        formatted.Append("Args::\n");
        formatted.Append('[');
        for (int i = 0; i < commandLine.Length; i++)
        {
            if (i > 0)
            {
                formatted.Append(", ");
            }
            formatted.Append('"');
            formatted.Append(commandLine[i]);
            formatted.Append('"');
        }
        formatted.Append(']');
        formatted.Append("\n\nbuildOptions::\n");
        formatted.Append(opts);
        formatted.Append("\n\ncompilerOptions::\n");
        formatted.Append(compilerOpts);
        formatted.Append("\n\nProjects::\n");
        formatted.Append(projects);
        formatted.Append("\n\nErrors::\n");
        formatted.Append(errors);
        return formatted.ToString();
    }

    private static CommandLineSubScenario CreateSubScenario(string scenarioKind, string subScenarioName, string[] commandline, CommandLineOption[]? opts = null)
    {
        subScenarioName = scenarioKind + "/" + subScenarioName;
        string baselineFileName = "tests/baselines/reference/config/commandLineParsing/" + subScenarioName + ".js";
        return new CommandLineSubScenario(
            Path.Combine(TsOptionsTestUtil.TestDataPath(), "fixtures", "typescript", baselineFileName),
            subScenarioName,
            commandline,
            opts);
    }
}
