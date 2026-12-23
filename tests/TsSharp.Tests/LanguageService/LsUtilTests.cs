// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/utilities_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Printing;
using TsSharp.Tests.AstNav;
using Xunit;

namespace TsSharp.Tests.LanguageServices;

public sealed class LsUtilTests
{
    private static SourceFile Parse(string text) => TokensTests.ParseSourceFile("/test.ts", text, ScriptKind.TS);

    [Theory]
    // First five observations: 2 with semicolon, 3 without. Real ratio 2/3 > 1/5.
    // Integer division bug compared against 1/5==0 and used with/without as ints,
    // so the old check was effectively (with/without) > 0, which failed here.
    [InlineData("let a = 1;\nlet b = 2;\nlet c = 3\nlet d = 4\nlet e = 5\n", true)]
    [InlineData("let a = 1\nlet b = 2\nlet c = 3\n", false)]
    [InlineData("let a = 1;\nlet b = 2;\nlet c = 3;\n", true)]
    // Not in the Go test.
    [InlineData("", true)]
    [InlineData("let a = 1", true)]
    [InlineData("function f(p: { x: string }) { return 1 }\nlet a = 1", false)]
    [InlineData("function f(p: { x: string }) {}\nlet a = 1", true)]
    [InlineData("interface I { a: 1\n b: 2\n }", false)]
    [InlineData("interface I { a: 1,\n b: 2,\n }", true)]
    [InlineData("a;\nb\nc\nd\ne", true)]
    [InlineData("a\nb\nc\nd\ne\nf;", false)]
    public void ProbablyUsesSemicolons(string text, bool expected) => Assert.Equal(expected, LsUtilities.ProbablyUsesSemicolons(Parse(text)));

    [Theory]
    [InlineData(OrganizeImportsSort.Ordinal, OrganizeImportsCollation.Unicode, Tristate.TSTrue, OrganizeImportsSort.Ordinal)]
    [InlineData(OrganizeImportsSort.Auto, OrganizeImportsCollation.Unicode, Tristate.TSFalse, OrganizeImportsSort.Natural)]
    [InlineData(OrganizeImportsSort.Auto, OrganizeImportsCollation.Unicode, Tristate.TSTrue, OrganizeImportsSort.NaturalIgnoreCase)]
    [InlineData(OrganizeImportsSort.Auto, OrganizeImportsCollation.Unicode, Tristate.TSUnknown, OrganizeImportsSort.Auto)]
    [InlineData(OrganizeImportsSort.Auto, OrganizeImportsCollation.Ordinal, Tristate.TSTrue, OrganizeImportsSort.OrdinalIgnoreCase)]
    [InlineData(OrganizeImportsSort.Auto, OrganizeImportsCollation.Ordinal, Tristate.TSFalse, OrganizeImportsSort.Ordinal)]
    [InlineData(OrganizeImportsSort.Auto, OrganizeImportsCollation.Ordinal, Tristate.TSUnknown, OrganizeImportsSort.Auto)]
    public void ResolveOrganizeImportsSort(OrganizeImportsSort sort, OrganizeImportsCollation collation, Tristate ignoreCase, OrganizeImportsSort expected) =>
        Assert.Equal(expected, LsUtilities.ResolveOrganizeImportsSort(new UserPreferences
        {
            OrganizeImportsSort = sort,
            OrganizeImportsCollation = collation,
            OrganizeImportsIgnoreCase = ignoreCase,
        }));

    [Theory]
    [InlineData("a2", "a100")] // numeric runs sort by numeric value
    [InlineData("a02", "a2")] // numeric runs with equal value use raw tie break
    [InlineData("À", "B")] // accents are folded for primary comparison
    [InlineData("A", "À")] // raw comparison breaks accent ties
    [InlineData("app-init", "app/app")] // hyphen sorts before slash like Intl.Collator fallback
    // Not in the Go test.
    [InlineData("a0", "a1")]
    [InlineData("a0", "a00")]
    [InlineData("a9", "a10")]
    [InlineData("a1b", "a1c")]
    [InlineData("가", "각")]
    [InlineData("각", "갂")]
    [InlineData("\uFF5E", "\U0001F600")] // by code point, not by UTF-16 unit
    [InlineData("i\u0307", "\u0130")]
    public void CompareOrganizeImportsNaturalStrings(string smaller, string larger)
    {
        Comparison<string> comparer = LsUtilities.getOrganizeImportsPresetStringComparer(OrganizeImportsSort.NaturalIgnoreCase);
        Assert.Equal(-1, Math.Sign(comparer(smaller, larger)));
        Assert.Equal(1, Math.Sign(comparer(larger, smaller)));
        Assert.Equal(0, comparer(smaller, smaller));
    }

    // ---- not in the Go tests -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("Àé\u1EAF", "Aea")]
    [InlineData("e\u0301\u0327x", "ex")]
    [InlineData("각", "\u1100\u1161\u11A8")]
    [InlineData("\u0344", "")] // a mark that decomposes into marks
    [InlineData("\u212B\u00B5", "A\u00B5")] // canonical, not compatibility, decomposition
    [InlineData("\u09CB\U0001D15F", "\u09C7\u09BE\U0001D158\U0001D165")]
    [InlineData("\uD83D\u0301", "\uD83D")]
    public void RemoveDiacritics(string text, string expected) => Assert.Equal(expected, CharUtil.RemoveDiacritics(text));

    private static Node[] Specifiers(string names) =>
        Parse($"import {{ {names} }} from 'x'").Statements.Nodes[0].AsImportDeclaration().ImportClause.AsImportClause().NamedBindings.AsNamedImports().Elements.Nodes;

    [Theory]
    [InlineData(OrganizeImportsTypeOrder.Auto, "a, C, type B", true)] // type imports last; ignoring case
    [InlineData(OrganizeImportsTypeOrder.Auto, "a, type B, C", true)] // inline
    [InlineData(OrganizeImportsTypeOrder.Auto, "type b, a, c", true)] // first
    [InlineData(OrganizeImportsTypeOrder.Auto, "B, a", true)] // case sensitive
    [InlineData(OrganizeImportsTypeOrder.Auto, "b, a, C, B", false)]
    [InlineData(OrganizeImportsTypeOrder.First, "a, type b", false)]
    public void Detection(OrganizeImportsTypeOrder typeOrder, string names, bool sorted)
    {
        SourceFile file = Parse($"import {{ {names} }} from 'x'");
        UserPreferences preferences = UserPreferences.Default with { OrganizeImportsTypeOrder = typeOrder };
        (Comparison<Node> comparer, Tristate isSorted) = LsUtilities.GetNamedImportSpecifierComparerWithDetection(file.Statements.Nodes[0], file, preferences);
        Assert.Equal(CoreUtil.BoolToTristate(sorted), isSorted);
        Node[] specifiers = Specifiers(names);
        for (int i = 1; sorted && i < specifiers.Length; i++)
        {
            Assert.Equal(-1, Math.Sign(comparer(specifiers[i - 1], specifiers[i])));
            Assert.Equal(i, LsUtilities.GetImportSpecifierInsertionIndex(specifiers, specifiers[i], comparer));
        }
    }

    [Fact]
    public void Detection_FromTheRestOfTheFile()
    {
        SourceFile file = Parse("import x from 'x';\nimport { B, a } from 'y';\nimport { D, c } from 'z';");
        (Comparison<Node> comparer, Tristate isSorted) = LsUtilities.GetNamedImportSpecifierComparerWithDetection(file.Statements.Nodes[0], file, UserPreferences.Default);
        Assert.Equal(Tristate.TSTrue, isSorted);
        Node[] specifiers = Specifiers("a, B");
        Assert.Equal(1, Math.Sign(comparer(specifiers[0], specifiers[1])));

        (_, isSorted) = LsUtilities.GetNamedImportSpecifierComparerWithDetection(file.Statements.Nodes[0], null, UserPreferences.Default);
        Assert.Equal(Tristate.TSUnknown, isSorted);
    }

    [Fact]
    public void ImportOrder()
    {
        string[] sorted =
        [
            "import 'a'",
            "import type { T } from 'a'",
            "import * as ns from 'a'",
            "import d from 'a'",
            "import { n } from 'a'",
            "import e = require('a')",
            "const r = require('a')",
            "import 'b'",
            "import './a'",
        ];
        Node[] statements = Array.ConvertAll(sorted, static text => Parse(text).Statements.Nodes[0]);
        for (int i = 0; i < statements.Length; i++)
        {
            for (int j = 0; j < statements.Length; j++)
            {
                Assert.Equal(i.CompareTo(j), Math.Sign(LsUtilities.CompareImportsOrRequireStatements(statements[i], statements[j], StringUtil.CompareStringsCaseSensitive)));
            }
        }
        Assert.Equal(
            4,
            LsUtilities.GetImportDeclarationInsertIndex(statements, statements[4], static (a, b) => LsUtilities.CompareImportsOrRequireStatements(a, b, StringUtil.CompareStringsCaseSensitive)));
    }

    [Theory]
    [InlineData("foo", false, "foo")]
    [InlineData("foo", true, "Foo")]
    [InlineData("./foo-bar/index.ts", false, "fooBar")]
    [InlineData("./foo/index", true, "Foo")]
    [InlineData("@scope/my.package", false, "my")]
    [InlineData("lodash.debounce.js", false, "lodashDebounce")]
    [InlineData("1abc", false, "Abc")]
    [InlineData("-", false, "_")]
    [InlineData("class", false, "_class")]
    [InlineData("type", false, "type")]
    [InlineData("a-\U00010428b", false, "a\U00010400b")]
    public void ModuleSpecifierToValidIdentifier(string specifier, bool capitalize, string expected) =>
        Assert.Equal(expected, LsUtilities.ModuleSpecifierToValidIdentifier(specifier, capitalize));

    [Fact]
    public void Quotes()
    {
        Assert.Equal("'it\\'s *\\/'", LsUtilities.QuoteString("it's */", QuoteChar.SingleQuote));
        Assert.Equal(QuotePreference.Single, LsUtilities.GetQuotePreference(Parse("import 'a'"), UserPreferences.Default));
        Assert.Equal(QuotePreference.Double, LsUtilities.GetQuotePreference(Parse("import \"a\"; import 'b'"), UserPreferences.Default));
        Assert.Equal(QuotePreference.Double, LsUtilities.GetQuotePreference(Parse("x = 'a'"), UserPreferences.Default));
        Assert.Equal(QuotePreference.Double, LsUtilities.GetQuotePreference(Parse("import 'a'"), UserPreferences.Default with { QuotePreference = QuotePreference.Double }));
        Assert.Equal(QuoteChar.SingleQuote, QuotePreference.Single.GetQuoteChar());
        Assert.Equal(QuoteChar.DoubleQuote, QuotePreference.Auto.GetQuoteChar());
    }

    [Theory]
    [InlineData("const x = 1", ScriptElementKind.ConstElement)]
    [InlineData("let x = 1", ScriptElementKind.LetElement)]
    [InlineData("var x = 1", ScriptElementKind.VariableElement)]
    [InlineData("using x = 1", ScriptElementKind.VariableUsingElement)]
    [InlineData("function x() {}", ScriptElementKind.FunctionElement)]
    [InlineData("class x {}", ScriptElementKind.ClassElement)]
    [InlineData("interface x {}", ScriptElementKind.InterfaceElement)]
    [InlineData("type x = 1", ScriptElementKind.TypeElement)]
    [InlineData("enum x {}", ScriptElementKind.EnumElement)]
    [InlineData("namespace x { export let y = 1 }", ScriptElementKind.ModuleElement)]
    public void SymbolKind(string text, ScriptElementKind expected)
    {
        SourceFile file = Parse(text);
        BinderUtil.BindSourceFile(file);
        Assert.Equal(expected, LsUtilities.GetSymbolKind(null, file.Locals.Get("x"), file));
    }

    [Fact]
    public void SymbolModifiers()
    {
        SourceFile file = Parse("export abstract class x { private static y?: 1 }\nexport declare let z: 1");
        BinderUtil.BindSourceFile(file);
        Assert.Equal(
            ScriptElementKindModifier.Exported | ScriptElementKindModifier.Abstract,
            LsUtilities.GetSymbolModifiers(null, file.Symbol().Exports().Get("x")));
        ScriptElementKindModifier modifiers = LsUtilities.GetSymbolModifiers(null, file.Symbol().Exports().Get("x").Exports().Get("y"));
        Assert.Equal(
            ScriptElementKindModifier.Private | ScriptElementKindModifier.Static | ScriptElementKindModifier.Optional,
            modifiers);
        Assert.Equal(["private", "static", "optional"], new List<string>(modifiers.Strings().M!));
        Assert.Equal(
            ScriptElementKindModifier.Exported | ScriptElementKindModifier.Ambient,
            LsUtilities.GetSymbolModifiers(null, file.Symbol().Exports().Get("z")));
        Assert.Equal(ScriptElementKindModifier.None, LsUtilities.GetSymbolModifiers(null, null));
    }
}
