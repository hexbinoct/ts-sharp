// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/errors.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.TsOptions;

public static partial class TsOptionsUtil
{
    internal static Diagnostic CreateDiagnosticForInvalidEnumType(CommandLineOption opt, SourceFile? sourceFile, Node? node)
    {
        string[] namesOfType = opt.EnumMap()!.KeysSpan.ToArray();
        string stringNames = FormatEnumTypeKeys(opt, namesOfType);
        string optName = "--" + opt.Name;
        return CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(sourceFile, node, Diagnostics.Argument_for_0_option_must_be_Colon_1, optName, stringNames);
    }

    internal static string FormatEnumTypeKeys(CommandLineOption opt, ReadOnlySpan<string> keys)
    {
        Set<string>? deprecated = opt.DeprecatedKeys();
        var sb = new StringBuilder();
        sb.Append('\'');
        bool first = true;
        foreach (string key in keys)
        {
            if (deprecated is not null && deprecated.Has(key))
            {
                continue;
            }
            if (!first)
            {
                sb.Append("', '");
            }
            sb.Append(key);
            first = false;
        }
        sb.Append('\'');
        return sb.ToString();
    }

    internal static string GetCompilerOptionValueTypeString(CommandLineOption option) => option.Kind switch
    {
        CommandLineOptionKind.ListOrElement => GetCompilerOptionValueTypeString(option.Elements()!) + " or Array",
        CommandLineOptionKind.List => "Array",
        _ => option.Kind.AsString(),
    };

    /// <summary>
    /// Go: <c>createUnknownOptionError</c> — creates a diagnostic for an unknown option. If unknownDidYouMeanDiagnostic
    /// and optionsNameMap are provided, it also checks for a spelling suggestion and emits a "did you mean" diagnostic.
    /// </summary>
    internal static Diagnostic CreateUnknownOptionError(
        string unknownOption,
        Message unknownOptionDiagnostic,
        string unknownOptionErrorText, // optional
        Node? node, // optional
        SourceFile? sourceFile, // optional
        AlternateModeDiagnostics? alternateMode, // optional
        Message? unknownDidYouMeanDiagnostic, // optional; null skips suggestion
        CommandLineOptionNameMap? optionsNameMap) // optional; null skips suggestion
    {
        if (alternateMode is not null && alternateMode.OptionsNameMap is not null)
        {
            CommandLineOption? otherOption = alternateMode.OptionsNameMap.Get(StringUtil.GoToLower(unknownOption));
            if (otherOption is not null)
            {
                // tscbuildoption
                Message diagnostic = alternateMode.Diagnostic;
                if (otherOption.Name == "build")
                {
                    diagnostic = Diagnostics.Option_build_must_be_the_first_command_line_argument;
                }
                return CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(sourceFile, node, diagnostic, unknownOption);
            }
        }
        if (unknownOptionErrorText == "")
        {
            unknownOptionErrorText = unknownOption;
        }
        if (unknownDidYouMeanDiagnostic is not null && optionsNameMap is not null)
        {
            if (optionsNameMap.GetSpellingSuggestion(unknownOption) is { } possibleOption)
            {
                return CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(sourceFile, node, unknownDidYouMeanDiagnostic, unknownOptionErrorText, possibleOption.Name);
            }
        }
        return CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(sourceFile, node, unknownOptionDiagnostic, unknownOptionErrorText);
    }

    /// <summary>Go: <c>CreateDiagnosticForNodeInSourceFile</c>.</summary>
    public static Diagnostic CreateDiagnosticForNodeInSourceFile(SourceFile sourceFile, Node node, Message message, params ReadOnlySpan<object> args) =>
        AstUtil.NewDiagnostic(sourceFile, CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(sourceFile.Text(), node.Loc.Pos), node.End()), message, args);

    /// <summary>Go: <c>CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic</c>.</summary>
    public static Diagnostic CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(SourceFile? sourceFile, Node? node, Message message, params ReadOnlySpan<object> args)
    {
        if (sourceFile is not null && node is not null)
        {
            return CreateDiagnosticForNodeInSourceFile(sourceFile, node, message, args);
        }
        return AstUtil.NewCompilerDiagnostic(message, args);
    }

    internal static Message? ExtraKeyDiagnostics(string s) => s switch
    {
        "compilerOptions" => Diagnostics.Unknown_compiler_option_0,
        "typeAcquisition" => Diagnostics.Unknown_type_acquisition_option_0,
        "buildOptions" => Diagnostics.Unknown_build_option_0,
        _ => null,
    };

    internal static Message? ExtraKeyDidYouMeanDiagnostics(string s) => s switch
    {
        "compilerOptions" => Diagnostics.Unknown_compiler_option_0_Did_you_mean_1,
        "typeAcquisition" => Diagnostics.Unknown_type_acquisition_option_0_Did_you_mean_1,
        "buildOptions" => Diagnostics.Unknown_build_option_0_Did_you_mean_1,
        _ => null,
    };
}
