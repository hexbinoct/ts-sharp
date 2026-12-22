// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc/init.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Json;
using TsSharp.Localization;
using TsSharp.TsOptions;

namespace TsSharp.Execute.Tsc;

public static partial class TscUtil
{
    public static void WriteConfigFile(ISystem sys, Locale locale, DiagnosticReporter reportDiagnostic, OrderedMap<string, object> options)
    {
        var getCurrentDirectory = sys.GetCurrentDirectory();
        var file = getCurrentDirectory.ResolveFile("tsconfig.json");
        if (sys.FS().FileExists(file))
        {
            reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.A_tsconfig_json_file_is_already_defined_at_Colon_0, file));
        }
        else
        {
            _ = sys.FS().WriteFile(file, generateTSConfig(options, locale));
            var output = new List<string> { "\n" };
            output.AddRange(getHeader(sys, "Created a new tsconfig.json"));
            output.Add("You can learn more at https://aka.ms/tsconfig");
            output.Add("\n");
            sys.Writer().Write(string.Join("", output));
        }
    }

    private enum Commented
    {
        commentedNever,
        commentedAlways,
        commentedOptional,
    }

    internal static string generateTSConfig(OrderedMap<string, object> options, Locale locale)
    {
        const string tab = "  ";
        var result = new List<string>();

        var allSetOptions = new List<string>(options.Size());
        foreach (var k in options.Keys())
        {
            if (k != "init" && k != "help" && k != "watch")
            {
                allSetOptions.Add(k);
            }
        }

        void emitHeader(Message header)
        {
            result.Add(tab + tab + "// " + header.Localize(locale));
        }
        void newline()
        {
            result.Add("");
        }
        void push(params string[] args)
        {
            result.AddRange(args);
        }

        string formatSingleValue(object value, OrderedMap<string, object> enumMap)
        {
            if (enumMap != null)
            {
                bool found = false;
                foreach (var entry in enumMap.Entries())
                {
                    if (Equals(value, entry.Value))
                    {
                        value = entry.Key;
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    throw new InvalidOperationException("No matching value of " + GoFmt.FormatV(value));
                }
            }

            var (b, err) = JsonUtil.MarshalIndent(value, "", "");
            if (err != null)
            {
                throw new InvalidOperationException("should not happen: " + err.Message);
            }
            return b;
        }

        string formatValueOrArray(string settingName, object value)
        {
            CommandLineOption option = null;
            foreach (var decl in TsOptionsUtil.OptionsDeclarations)
            {
                if (decl.Name == settingName)
                {
                    option = decl;
                }
            }
            if (option == null)
            {
                throw new InvalidOperationException("No option named " + settingName);
            }

            if (value is IList rval && value is not string)
            {
                OrderedMap<string, object> enumMap = null;
                var elemOption = option.Elements();
                if (elemOption != null)
                {
                    enumMap = elemOption.EnumMap();
                }

                var elems = new List<string>();
                for (int i = 0; i < rval.Count; i++)
                {
                    elems.Add(formatSingleValue(rval[i], enumMap));
                }
                return "[" + string.Join(", ", elems) + "]";
            }
            return formatSingleValue(value, option.EnumMap());
        }

        // commentedNever': Never comment this out
        // commentedAlways': Always comment this out, even if it's on commandline
        // commentedOptional': Comment out unless it's on commandline
        void emitOption(string setting, object defaultValue, Commented commented)
        {
            if ((int)commented > 2)
            {
                throw new InvalidOperationException("should not happen: invalid `commented`, must be a bug.");
            }

            int existingOptionIndex = allSetOptions.IndexOf(setting);
            if (existingOptionIndex >= 0)
            {
                allSetOptions.RemoveAt(existingOptionIndex);
            }

            bool comment;
            switch (commented)
            {
                case Commented.commentedAlways:
                    comment = true;
                    break;
                case Commented.commentedNever:
                    comment = false;
                    break;
                default:
                    comment = !options.Has(setting);
                    break;
            }

            var (value, ok) = options.Get(setting);
            if (!ok)
            {
                value = defaultValue;
            }

            if (comment)
            {
                push(tab + tab + "// \"" + setting + "\": " + formatValueOrArray(setting, value) + ",");
            }
            else
            {
                push(tab + tab + "\"" + setting + "\": " + formatValueOrArray(setting, value) + ",");
            }
        }

        push("{");
        push(tab + "// " + Diagnostics.Visit_https_Colon_Slash_Slashaka_ms_Slashtsconfig_to_read_more_about_this_file.Localize(locale));
        push(tab + "\"compilerOptions\": {");

        emitHeader(Diagnostics.File_Layout);
        emitOption("rootDir", "./src", Commented.commentedOptional);
        emitOption("outDir", "./dist", Commented.commentedOptional);

        newline();

        emitHeader(Diagnostics.Environment_Settings);
        emitHeader(Diagnostics.See_also_https_Colon_Slash_Slashaka_ms_Slashtsconfig_Slashmodule);
        emitOption("module", ModuleKind.NodeNext, Commented.commentedNever);
        emitOption("target", ScriptTarget.ESNext, Commented.commentedNever);
        emitOption("types", Array.Empty<object>(), Commented.commentedNever);
        var (lib, hasLib) = options.Get("lib");
        if (hasLib)
        {
            emitOption("lib", lib, Commented.commentedNever);
        }
        emitHeader(Diagnostics.For_nodejs_Colon);
        push(tab + tab + "// \"lib\": [\"esnext\"],");
        push(tab + tab + "// \"types\": [\"node\"],");
        emitHeader(Diagnostics.X_and_npm_install_D_types_Slashnode);

        newline();

        emitHeader(Diagnostics.Other_Outputs);
        emitOption("sourceMap", true /*defaultValue*/, Commented.commentedNever);
        emitOption("declaration", true /*defaultValue*/, Commented.commentedNever);
        emitOption("declarationMap", true /*defaultValue*/, Commented.commentedNever);

        newline();

        emitHeader(Diagnostics.Stricter_Typechecking_Options);
        emitOption("noUncheckedIndexedAccess", true /*defaultValue*/, Commented.commentedNever);
        emitOption("exactOptionalPropertyTypes", true /*defaultValue*/, Commented.commentedNever);

        newline();

        emitHeader(Diagnostics.Style_Options);
        emitOption("noImplicitReturns", true /*defaultValue*/, Commented.commentedOptional);
        emitOption("noImplicitOverride", true /*defaultValue*/, Commented.commentedOptional);
        emitOption("noUnusedLocals", true /*defaultValue*/, Commented.commentedOptional);
        emitOption("noUnusedParameters", true /*defaultValue*/, Commented.commentedOptional);
        emitOption("noFallthroughCasesInSwitch", true /*defaultValue*/, Commented.commentedOptional);
        emitOption("noPropertyAccessFromIndexSignature", true /*defaultValue*/, Commented.commentedOptional);

        newline();

        emitHeader(Diagnostics.Recommended_Options);
        emitOption("strict", true /*defaultValue*/, Commented.commentedNever);
        emitOption("jsx", JsxEmit.ReactJSX, Commented.commentedNever);
        emitOption("verbatimModuleSyntax", true /*defaultValue*/, Commented.commentedNever);
        emitOption("isolatedModules", true /*defaultValue*/, Commented.commentedNever);
        emitOption("noUncheckedSideEffectImports", true /*defaultValue*/, Commented.commentedNever);
        emitOption("moduleDetection", ModuleDetectionKind.Force, Commented.commentedNever);
        emitOption("skipLibCheck", true /*defaultValue*/, Commented.commentedNever);

        // Write any user-provided options we haven't already
        if (allSetOptions.Count > 0)
        {
            newline();
            while (allSetOptions.Count > 0)
            {
                emitOption(allSetOptions[0], options.GetOrZero(allSetOptions[0]), Commented.commentedNever);
            }
        }

        push(tab + "}");
        push("}");
        push("");

        return string.Join("\n", result);
    }
}
