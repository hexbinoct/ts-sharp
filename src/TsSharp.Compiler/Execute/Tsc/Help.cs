// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc/help.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.TsOptions;

namespace TsSharp.Execute.Tsc;

/// <summary>Go: <c>tsc.valueCandidate</c>.</summary>
internal sealed class valueCandidate
{
    // "one or more" or "any of"
    internal string valueType = "";
    internal string possibleValues = "";
}

public static partial class TscUtil
{
    public static void PrintVersion(ISystem sys, Locale locale)
    {
        sys.Writer().Write(Diagnostics.Version_0.Localize(locale, CoreUtil.Version()) + "\n");
    }

    public static void PrintHelp(ISystem sys, Locale locale, ParsedCommandLine commandLine)
    {
        if (commandLine.CompilerOptions().All.IsFalseOrUnknown())
        {
            printEasyHelp(sys, locale, getOptionsForHelp(commandLine));
        }
        else
        {
            printAllHelp(sys, locale, getOptionsForHelp(commandLine));
        }
    }

    internal static List<CommandLineOption> getOptionsForHelp(ParsedCommandLine commandLine)
    {
        // Sort our options by their names, (e.g. "--noImplicitAny" comes before "--watch")
        var opts = new List<CommandLineOption>(TsOptionsUtil.OptionsDeclarations);
        opts.Add(TsOptionsUtil.TscBuildOption);

        if (commandLine.CompilerOptions().All.IsTrue())
        {
            var arr = opts.ToArray();
            GoSort.SortFunc<CommandLineOption>(arr, static (a, b) => StringUtil.CompareCodePoints(a.Name.ToLowerInvariant(), b.Name.ToLowerInvariant()));
            return [.. arr];
        }
        return opts.FindAll(static opt => opt.ShowInSimplifiedHelpView);
    }

    internal static List<string> getHeader(ISystem sys, string message)
    {
        var colors = createColors(sys);
        var header = new List<string>(3);
        int terminalWidth = sys.GetWidthOfTerminal();
        const string tsIcon = "     ";
        const string tsIconTS = "  TS ";
        int tsIconLength = tsIcon.Length;

        string tsIconFirstLine = colors.blueBackground(tsIcon);
        string tsIconSecondLine = colors.blueBackground(colors.brightWhite(tsIconTS));
        // If we have enough space, print TS icon.
        // UTF16: Go compares the UTF-8 byte length of the message.
        if (terminalWidth >= GoFmt.Utf8Len(message) + tsIconLength)
        {
            // right align of the icon is 120 at most.
            int rightAlign = terminalWidth > 120 ? 120 : terminalWidth;
            int leftAlign = rightAlign - tsIconLength;
            header.Add(GoFmt.PadRightRunes(message, leftAlign));
            header.Add(tsIconFirstLine);
            header.Add("\n");
            header.Add(new string(' ', Math.Max(0, leftAlign)));
            header.Add(tsIconSecondLine);
            header.Add("\n");
        }
        else
        {
            header.Add(message);
            header.Add("\n");
            header.Add("\n");
        }
        return header;
    }

    internal static void printEasyHelp(ISystem sys, Locale locale, List<CommandLineOption> simpleOptions)
    {
        var colors = createColors(sys);
        var output = new List<string>();
        void example(string[] examples, Message desc)
        {
            foreach (var example in examples)
            {
                output.Add("  ");
                output.Add(colors.blue(example));
                output.Add("\n");
            }
            output.Add("  ");
            output.Add(desc.Localize(locale));
            output.Add("\n");
            output.Add("\n");
        }

        string msg = Diagnostics.X_tsc_Colon_The_TypeScript_Compiler.Localize(locale) + " - " + Diagnostics.Version_0.Localize(locale, CoreUtil.Version());
        output.AddRange(getHeader(sys, msg));

        output.Add(colors.bold(Diagnostics.COMMON_COMMANDS.Localize(locale)));
        output.Add("\n");
        output.Add("\n");

        example(["tsc"], Diagnostics.Compiles_the_current_project_tsconfig_json_in_the_working_directory);
        example(["tsc app.ts util.ts"], Diagnostics.Ignoring_tsconfig_json_compiles_the_specified_files_with_default_compiler_options);
        example(["tsc -b"], Diagnostics.Build_a_composite_project_in_the_working_directory);
        example(["tsc --init"], Diagnostics.Creates_a_tsconfig_json_with_the_recommended_settings_in_the_working_directory);
        example(["tsc -p ./path/to/tsconfig.json"], Diagnostics.Compiles_the_TypeScript_project_located_at_the_specified_path);
        example(["tsc --help --all"], Diagnostics.An_expanded_version_of_this_information_showing_all_possible_compiler_options);
        example(["tsc --noEmit", "tsc --target esnext"], Diagnostics.Compiles_the_current_project_with_additional_settings);

        var cliCommands = new List<CommandLineOption>();
        var configOpts = new List<CommandLineOption>();
        foreach (var opt in simpleOptions)
        {
            if (opt.IsCommandLineOnly || opt.Category == Diagnostics.Command_line_Options)
            {
                cliCommands.Add(opt);
            }
            else
            {
                configOpts.Add(opt);
            }
        }

        output.AddRange(generateSectionOptionsOutput(sys, locale, Diagnostics.COMMAND_LINE_FLAGS.Localize(locale), cliCommands, false /*subCategory*/, null /*beforeOptionsDescription*/, null /*afterOptionsDescription*/));

        string after = Diagnostics.You_can_learn_about_all_of_the_compiler_options_at_0.Localize(locale, "https://aka.ms/tsc");
        output.AddRange(generateSectionOptionsOutput(sys, locale, Diagnostics.COMMON_COMPILER_OPTIONS.Localize(locale), configOpts, false /*subCategory*/, null, after));

        var w = sys.Writer();
        foreach (var chunk in output)
        {
            w.Write(chunk);
        }
    }

    internal static void printAllHelp(ISystem sys, Locale locale, List<CommandLineOption> options)
    {
        var output = new List<string>();
        string msg = Diagnostics.X_tsc_Colon_The_TypeScript_Compiler.Localize(locale) + " - " + Diagnostics.Version_0.Localize(locale, CoreUtil.Version());
        output.AddRange(getHeader(sys, msg));

        // ALL COMPILER OPTIONS section
        string afterCompilerOptions = Diagnostics.You_can_learn_about_all_of_the_compiler_options_at_0.Localize(locale, "https://aka.ms/tsc");
        output.AddRange(generateSectionOptionsOutput(sys, locale, Diagnostics.ALL_COMPILER_OPTIONS.Localize(locale), options, true, null, afterCompilerOptions));

        // BUILD OPTIONS section
        string beforeBuildOptions = Diagnostics.Using_build_b_will_make_tsc_behave_more_like_a_build_orchestrator_than_a_compiler_This_is_used_to_trigger_building_composite_projects_which_you_can_learn_more_about_at_0.Localize(locale, "https://aka.ms/tsc-composite-builds");
        var buildOptions = new List<CommandLineOption>();
        foreach (var option in TsOptionsUtil.OptionsForBuild)
        {
            if (option != TsOptionsUtil.TscBuildOption)
            {
                buildOptions.Add(option);
            }
        }
        output.AddRange(generateSectionOptionsOutput(sys, locale, Diagnostics.BUILD_OPTIONS.Localize(locale), buildOptions, false, beforeBuildOptions, null));

        var w = sys.Writer();
        foreach (var chunk in output)
        {
            w.Write(chunk);
        }
    }

    public static void PrintBuildHelp(ISystem sys, Locale locale, CommandLineOption[] buildOptions)
    {
        var output = new List<string>();
        output.AddRange(getHeader(sys, Diagnostics.X_tsc_Colon_The_TypeScript_Compiler.Localize(locale) + " - " + Diagnostics.Version_0.Localize(locale, CoreUtil.Version())));
        string before = Diagnostics.Using_build_b_will_make_tsc_behave_more_like_a_build_orchestrator_than_a_compiler_This_is_used_to_trigger_building_composite_projects_which_you_can_learn_more_about_at_0.Localize(locale, "https://aka.ms/tsc-composite-builds");
        var options = new List<CommandLineOption>();
        foreach (var option in buildOptions)
        {
            if (option != TsOptionsUtil.TscBuildOption)
            {
                options.Add(option);
            }
        }
        output.AddRange(generateSectionOptionsOutput(sys, locale, Diagnostics.BUILD_OPTIONS.Localize(locale), options, false, before, null));

        var w = sys.Writer();
        foreach (var chunk in output)
        {
            w.Write(chunk);
        }
    }

    internal static List<string> generateSectionOptionsOutput(
        ISystem sys,
        Locale locale,
        string sectionName,
        List<CommandLineOption> options,
        bool subCategory,
        string beforeOptionsDescription,
        string afterOptionsDescription)
    {
        var output = new List<string> { createColors(sys).bold(sectionName), "\n", "\n" };

        if (beforeOptionsDescription != null)
        {
            output.Add(beforeOptionsDescription);
            output.Add("\n");
            output.Add("\n");
        }
        if (!subCategory)
        {
            output.AddRange(generateGroupOptionOutput(sys, locale, options));
            if (afterOptionsDescription != null)
            {
                output.Add(afterOptionsDescription);
                output.Add("\n");
                output.Add("\n");
            }
            return output;
        }
        var categoryMap = new Dictionary<string, List<CommandLineOption>>(StringComparer.Ordinal);
        var categoryOrder = new List<string>();
        foreach (var option in options)
        {
            if (option.Category == null)
            {
                continue;
            }
            string curCategory = option.Category.Localize(locale);
            if (!categoryMap.TryGetValue(curCategory, out var list))
            {
                categoryOrder.Add(curCategory);
                list = [];
                categoryMap[curCategory] = list;
            }
            list.Add(option);
        }
        foreach (var key in categoryOrder)
        {
            var value = categoryMap[key];
            output.Add("### ");
            output.Add(key);
            output.Add("\n");
            output.Add("\n");
            output.AddRange(generateGroupOptionOutput(sys, locale, value));
        }
        if (afterOptionsDescription != null)
        {
            output.Add(afterOptionsDescription);
            output.Add("\n");
            output.Add("\n");
        }

        return output;
    }

    internal static List<string> generateGroupOptionOutput(ISystem sys, Locale locale, List<CommandLineOption> optionsList)
    {
        int maxLength = 0;
        foreach (var option in optionsList)
        {
            int curLenght = getDisplayNameTextOfOption(option).Length;
            maxLength = Math.Max(curLenght, maxLength);
        }

        // left part should be right align, right part should be left align

        // assume 2 space between left margin and left part.
        int rightAlignOfLeftPart = maxLength + 2;
        // assume 2 space between left and right part
        int leftAlignOfRightPart = rightAlignOfLeftPart + 2;

        var lines = new List<string>();
        foreach (var option in optionsList)
        {
            lines.AddRange(generateOptionOutput(sys, locale, option, rightAlignOfLeftPart, leftAlignOfRightPart));
        }

        // make sure always a blank line in the end.
        if (lines.Count < 2 || lines[^2] != "\n")
        {
            lines.Add("\n");
        }

        return lines;
    }

    internal static List<string> generateOptionOutput(
        ISystem sys,
        Locale locale,
        CommandLineOption option,
        int rightAlignOfLeft,
        int leftAlignOfRight)
    {
        var text = new List<string>();
        var colors = createColors(sys);

        // name and description
        string name = getDisplayNameTextOfOption(option);

        // value type and possible value
        var valueCandidates = getValueCandidate(sys, locale, option);

        string defaultValueDescription;
        if (option.DefaultValueDescription is Message msg && msg != null)
        {
            defaultValueDescription = msg.Localize(locale);
        }
        else
        {
            defaultValueDescription = formatDefaultValue(
                option.DefaultValueDescription,
                option.Kind == CommandLineOptionKind.List || option.Kind == CommandLineOptionKind.ListOrElement
                    ? option.Elements()
                    : option);
        }

        int terminalWidth = sys.GetWidthOfTerminal();

        if (terminalWidth >= 80)
        {
            string description = "";
            if (option.Description != null)
            {
                description = option.Description.Localize(locale);
            }
            text.AddRange(getPrettyOutput(colors, name, description, rightAlignOfLeft, leftAlignOfRight, terminalWidth, true /*colorLeft*/));
            text.Add("\n");
            if (showAdditionalInfoOutput(valueCandidates, option))
            {
                if (valueCandidates != null)
                {
                    text.AddRange(getPrettyOutput(colors, valueCandidates.valueType, valueCandidates.possibleValues, rightAlignOfLeft, leftAlignOfRight, terminalWidth, false /*colorLeft*/));
                    text.Add("\n");
                }
                if (defaultValueDescription != "")
                {
                    text.AddRange(getPrettyOutput(colors, Diagnostics.X_default_Colon.Localize(locale), defaultValueDescription, rightAlignOfLeft, leftAlignOfRight, terminalWidth, false /*colorLeft*/));
                    text.Add("\n");
                }
            }
            text.Add("\n");
        }
        else
        {
            text.Add(colors.blue(name));
            text.Add("\n");
            if (option.Description != null)
            {
                text.Add(option.Description.Localize(locale));
            }
            text.Add("\n");
            if (showAdditionalInfoOutput(valueCandidates, option))
            {
                if (valueCandidates != null)
                {
                    text.Add(valueCandidates.valueType);
                    text.Add(" ");
                    text.Add(valueCandidates.possibleValues);
                }
                if (defaultValueDescription != "")
                {
                    if (valueCandidates != null)
                    {
                        text.Add("\n");
                    }
                    text.Add(Diagnostics.X_default_Colon.Localize(locale));
                    text.Add(" ");
                    text.Add(defaultValueDescription);
                }

                text.Add("\n");
            }
            text.Add("\n");
        }

        return text;
    }

    internal static string formatDefaultValue(object defaultValue, CommandLineOption option)
    {
        if (defaultValue == null || defaultValue is Tristate.TSUnknown)
        {
            return "undefined";
        }

        if (option.Kind == CommandLineOptionKind.Enum)
        {
            // e.g. ScriptTarget.ES2015 -> "es6/es2015"
            var names = new List<string>();
            foreach (var entry in option.EnumMap().Entries())
            {
                if (Equals(entry.Value, defaultValue))
                {
                    names.Add(entry.Key);
                }
            }
            return string.Join("/", names);
        }
        return GoFmt.FormatV(defaultValue);
    }

    internal static bool showAdditionalInfoOutput(valueCandidate valueCandidates, CommandLineOption option)
    {
        if (option.Category == Diagnostics.Command_line_Options)
        {
            return false;
        }
        if (valueCandidates != null && valueCandidates.possibleValues == "string" &&
            (option.DefaultValueDescription == null ||
                Equals(option.DefaultValueDescription, "false") ||
                Equals(option.DefaultValueDescription, "n/a")))
        {
            return false;
        }
        return true;
    }

    internal static valueCandidate getValueCandidate(ISystem sys, Locale locale, CommandLineOption option)
    {
        // option.type might be "string" | "number" | "boolean" | "object" | "list" | Map<string, number | string>
        // string -- any of: string
        // number -- any of: number
        // boolean -- any of: boolean
        // object -- null
        // list -- one or more: , content depends on `option.element.type`, the same as others
        // Map<string, number | string> -- any of: key1, key2, ....
        if (option.Kind == CommandLineOptionKind.Object)
        {
            return null;
        }

        var res = new valueCandidate();
        if (option.Kind == CommandLineOptionKind.ListOrElement)
        {
            // assert(option.type !== "listOrElement")
            throw new InvalidOperationException("no value candidate for list or element");
        }

        switch (option.Kind)
        {
            case CommandLineOptionKind.String:
            case CommandLineOptionKind.Number:
            case CommandLineOptionKind.Boolean:
                res.valueType = Diagnostics.X_type_Colon.Localize(locale);
                break;
            case CommandLineOptionKind.List:
                res.valueType = Diagnostics.X_one_or_more_Colon.Localize(locale);
                break;
            default:
                res.valueType = Diagnostics.X_one_of_Colon.Localize(locale);
                break;
        }

        res.possibleValues = getPossibleValues(option);

        return res;
    }

    internal static string getPossibleValues(CommandLineOption option)
    {
        switch (option.Kind)
        {
            case CommandLineOptionKind.String:
            case CommandLineOptionKind.Number:
            case CommandLineOptionKind.Boolean:
                return option.Kind.AsString();
            case CommandLineOptionKind.List:
            case CommandLineOptionKind.ListOrElement:
                return getPossibleValues(option.Elements());
            case CommandLineOptionKind.Object:
                return "";
            default:
                // Map<string, number | string>
                // Group synonyms: es6/es2015
                var enumMap = option.EnumMap();
                var inverted = new OrderedMap<object, List<string>>(enumMap.Size());
                var deprecatedKeys = option.DeprecatedKeys();

                foreach (var entry in enumMap.Entries())
                {
                    if (deprecatedKeys == null || !deprecatedKeys.Has(entry.Key))
                    {
                        var list = inverted.GetOrZero(entry.Value) ?? [];
                        list.Add(entry.Key);
                        inverted.Set(entry.Value, list);
                    }
                }
                var syns = new List<string>();
                foreach (var synonyms in inverted.Values())
                {
                    syns.Add(string.Join("/", synonyms));
                }
                return string.Join(", ", syns);
        }
    }

    internal static List<string> getPrettyOutput(Colors colors, string left, string right, int rightAlignOfLeft, int leftAlignOfRight, int terminalWidth, bool colorLeft)
    {
        // !!! How does terminalWidth interact with UTF-8 encoding? Strada just assumed UTF-16.
        var res = new List<string>(4);
        bool isFirstLine = true;
        string remainRight = right;
        int rightCharacterNumber = terminalWidth - leftAlignOfRight;
        while (remainRight.Length > 0)
        {
            string curLeft;
            if (isFirstLine)
            {
                curLeft = GoFmt.PadLeftRunes(left, rightAlignOfLeft);
                curLeft = GoFmt.PadRightRunes(curLeft, leftAlignOfRight);
                if (colorLeft)
                {
                    curLeft = colors.blue(curLeft);
                }
            }
            else
            {
                curLeft = new string(' ', leftAlignOfRight);
            }

            // UTF16: Go slices UTF-8 bytes; the help text is ASCII.
            int idx = Math.Min(rightCharacterNumber, remainRight.Length);
            string curRight = remainRight[..idx];
            remainRight = remainRight[idx..];
            res.Add(curLeft);
            res.Add(curRight);
            res.Add("\n");
            isFirstLine = false;
        }
        return res;
    }

    internal static string getDisplayNameTextOfOption(CommandLineOption option) =>
        "--" + option.Name + (option.ShortName != "" ? ", -" + option.ShortName : "");
}
