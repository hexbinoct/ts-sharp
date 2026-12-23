// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/organizeimports.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.LanguageServices.LsUtil;

public static partial class LsUtilities
{
    /// <summary>FilterImportDeclarations filters out non-import declarations from a list of statements.</summary>
    public static Node[] FilterImportDeclarations(Node[] statements) =>
        Array.FindAll(statements, static stmt => stmt.Kind == Kind.ImportDeclaration);

    /// <summary>GetDetectionLists returns the lists of comparers and type orders to test for organize imports detection.</summary>
    public static (Comparison<string>[] comparersToTest, OrganizeImportsTypeOrder[] typeOrdersToTest) GetDetectionLists(UserPreferences preferences)
    {
        Comparison<string>[] comparersToTest;
        if (preferences.OrganizeImportsSort != OrganizeImportsSort.Auto)
        {
            comparersToTest = [getOrganizeImportsPresetStringComparer(preferences.OrganizeImportsSort)];
        }
        else if (!preferences.OrganizeImportsIgnoreCase.IsUnknown())
        {
            comparersToTest = [getOrganizeImportsStringComparer(preferences, preferences.OrganizeImportsIgnoreCase.IsTrue())];
        }
        else
        {
            comparersToTest = [getOrganizeImportsStringComparer(preferences, true), getOrganizeImportsStringComparer(preferences, false)];
        }

        OrganizeImportsTypeOrder[] typeOrdersToTest = preferences.OrganizeImportsTypeOrder != OrganizeImportsTypeOrder.Auto
            ? [preferences.OrganizeImportsTypeOrder]
            : [OrganizeImportsTypeOrder.Last, OrganizeImportsTypeOrder.Inline, OrganizeImportsTypeOrder.First];

        return (comparersToTest, typeOrdersToTest);
    }

    public static OrganizeImportsSort ResolveOrganizeImportsSort(UserPreferences preferences)
    {
        if (preferences.OrganizeImportsSort != OrganizeImportsSort.Auto)
        {
            return preferences.OrganizeImportsSort;
        }

        bool unicode = preferences.OrganizeImportsCollation == OrganizeImportsCollation.Unicode;
        return preferences.OrganizeImportsIgnoreCase switch
        {
            Tristate.TSTrue => unicode ? OrganizeImportsSort.NaturalIgnoreCase : OrganizeImportsSort.OrdinalIgnoreCase,
            Tristate.TSFalse => unicode ? OrganizeImportsSort.Natural : OrganizeImportsSort.Ordinal,
            _ => OrganizeImportsSort.Auto,
        };
    }

    private static readonly Comparison<string> s_ordinalIgnoreCaseComparer = StringUtil.CompareStringsCaseInsensitiveEslintCompatible;
    private static readonly Comparison<string> s_ordinalComparer = StringUtil.CompareStringsCaseSensitive;
    private static readonly Comparison<string> s_naturalComparer = static (a, b) => compareOrganizeImportsNaturalStrings(a, b, caseSensitive: true);
    private static readonly Comparison<string> s_naturalIgnoreCaseComparer = static (a, b) => compareOrganizeImportsNaturalStrings(a, b, caseSensitive: false);

    private static Comparison<string> getOrganizeImportsOrdinalStringComparer(bool ignoreCase) =>
        ignoreCase ? s_ordinalIgnoreCaseComparer : s_ordinalComparer;

    private static Comparison<string> getOrganizeImportsUnicodeStringComparer(bool ignoreCase, UserPreferences preferences)
    {
        var caseFirst = preferences.OrganizeImportsCaseFirst;
        bool numeric = preferences.OrganizeImportsNumericCollation.IsTrue();
        bool accents = !preferences.OrganizeImportsAccentCollation.IsFalse();

        return (a, b) => compareOrganizeImportsUnicodeStrings(a, b, ignoreCase, caseFirst, numeric, accents);
    }

    private static int compareOrganizeImportsNaturalStrings(string a, string b, bool caseSensitive)
    {
        int cmp = compareStringsNumeric(naturalCollationKey(a), naturalCollationKey(b));
        if (cmp != 0)
        {
            return cmp;
        }

        if (caseSensitive)
        {
            cmp = compareOrganizeImportsCase(a, b, OrganizeImportsCaseFirst.Upper);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        return StringUtil.CompareCodePoints(a, b);
    }

    private static int compareOrganizeImportsUnicodeStrings(string a, string b, bool ignoreCase, OrganizeImportsCaseFirst caseFirst, bool numeric, bool accents)
    {
        int cmp = compareOrganizeImportsUnicodeKeys(naturalCollationKey(a), naturalCollationKey(b), numeric);
        if (cmp != 0)
        {
            return cmp;
        }

        if (accents)
        {
            cmp = compareOrganizeImportsUnicodeKeys(StringUtil.GoToLower(a), StringUtil.GoToLower(b), numeric);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        if (!ignoreCase)
        {
            cmp = compareOrganizeImportsCase(a, b, caseFirst);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        return StringUtil.CompareCodePoints(a, b);
    }

    private static string naturalCollationKey(string s) => StringUtil.GoToLower(CharUtil.RemoveDiacritics(s));

    private static int compareOrganizeImportsUnicodeKeys(string a, string b, bool numeric) =>
        numeric ? compareStringsNumeric(a, b) : StringUtil.CompareCodePoints(a, b);

    private static int compareStringsNumeric(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        while (a.Length > 0 && b.Length > 0)
        {
            if (char.IsAsciiDigit(a[0]) && char.IsAsciiDigit(b[0]))
            {
                int aRunEnd = asciiDigitRunEnd(a);
                int bRunEnd = asciiDigitRunEnd(b);

                int cmp = compareNumericText(a[..aRunEnd], b[..bRunEnd]);
                if (cmp != 0)
                {
                    return cmp;
                }

                a = a[aRunEnd..];
                b = b[bRunEnd..];
                continue;
            }

            Rune.DecodeFromUtf16(a, out var aRune, out int aSize);
            Rune.DecodeFromUtf16(b, out var bRune, out int bSize);
            if (aRune != bRune)
            {
                return aRune.CompareTo(bRune);
            }

            a = a[aSize..];
            b = b[bSize..];
        }

        return a.Length.CompareTo(b.Length);
    }

    private static int asciiDigitRunEnd(ReadOnlySpan<char> s)
    {
        int i = s.IndexOfAnyExceptInRange('0', '9');
        return i < 0 ? s.Length : i;
    }

    private static int compareNumericText(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        // Zero has no digits left here, where Go puts one "0" back; it is as long as a number of one digit then.
        var aDigits = a.TrimStart('0');
        var bDigits = b.TrimStart('0');
        if (Math.Max(aDigits.Length, 1) != Math.Max(bDigits.Length, 1))
        {
            return aDigits.Length.CompareTo(bDigits.Length);
        }
        int cmp = aDigits.SequenceCompareTo(bDigits);
        return cmp != 0 ? cmp : a.SequenceCompareTo(b);
    }

    private static int compareOrganizeImportsCase(string a, string b, OrganizeImportsCaseFirst caseFirst)
    {
        int i = 0;
        int j = 0;
        while (i < a.Length && j < b.Length)
        {
            bool aUpper = CharUtil.IsUpper(CharUtil.CodePointAt(a, i, out int aSize));
            bool bUpper = CharUtil.IsUpper(CharUtil.CodePointAt(b, j, out int bSize));
            if (aUpper != bUpper)
            {
                // Lower case comes first unless the preference says otherwise.
                return aUpper == (caseFirst == OrganizeImportsCaseFirst.Upper) ? -1 : 1;
            }
            i += aSize;
            j += bSize;
        }

        return (i < a.Length).CompareTo(j < b.Length);
    }

    internal static Comparison<string> getOrganizeImportsPresetStringComparer(OrganizeImportsSort sort) => sort switch
    {
        OrganizeImportsSort.OrdinalIgnoreCase => s_ordinalIgnoreCaseComparer,
        OrganizeImportsSort.Natural => s_naturalComparer,
        OrganizeImportsSort.NaturalIgnoreCase => s_naturalIgnoreCaseComparer,
        _ => s_ordinalComparer,
    };

    internal static Comparison<string> getOrganizeImportsStringComparer(UserPreferences preferences, bool ignoreCase)
    {
        if (preferences.OrganizeImportsSort != OrganizeImportsSort.Auto)
        {
            return getOrganizeImportsPresetStringComparer(preferences.OrganizeImportsSort);
        }
        if (preferences.OrganizeImportsCollation == OrganizeImportsCollation.Unicode)
        {
            return getOrganizeImportsUnicodeStringComparer(ignoreCase, preferences);
        }
        return getOrganizeImportsOrdinalStringComparer(ignoreCase);
    }

    private static Node getModuleSpecifierExpression(Node declaration)
    {
        switch (declaration.Kind)
        {
            case Kind.ImportEqualsDeclaration:
                var moduleReference = declaration.AsImportEqualsDeclaration().ModuleReference;
                return moduleReference.Kind == Kind.ExternalModuleReference ? moduleReference.Expression() : null;
            case Kind.ImportDeclaration:
                return declaration.ModuleSpecifier();
            case Kind.VariableStatement:
                var declarations = declaration.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes;
                if (declarations.Length > 0)
                {
                    var initializer = declarations[0].Initializer();
                    if (initializer != null && initializer.Kind == Kind.CallExpression)
                    {
                        var arguments = initializer.AsCallExpression().Arguments.Nodes;
                        if (arguments.Length > 0)
                        {
                            return arguments[0];
                        }
                    }
                }
                return null;
            default:
                return null;
        }
    }

    /// <summary>GetExternalModuleName returns the module name from a module specifier expression.</summary>
    public static string GetExternalModuleName(Node specifier) =>
        specifier != null && AstUtil.IsStringLiteralLike(specifier) ? specifier.Text() : "";

    /// <summary>CompareModuleSpecifiers compares two module specifiers using the given comparer.</summary>
    public static int CompareModuleSpecifiers(Node m1, Node m2, Comparison<string> comparer)
    {
        string name1 = GetExternalModuleName(m1);
        string name2 = GetExternalModuleName(m2);
        int cmp = CoreUtil.CompareBooleans(name1 == "", name2 == "");
        if (cmp != 0)
        {
            return cmp;
        }
        cmp = CoreUtil.CompareBooleans(TsPathUtil.IsExternalModuleNameRelative(name1), TsPathUtil.IsExternalModuleNameRelative(name2));
        return cmp != 0 ? cmp : comparer(name1, name2);
    }

    private static int compareImportKind(Node s1, Node s2) => getImportKindOrder(s1).CompareTo(getImportKindOrder(s2));

    /// <summary>getImportKindOrder returns the sort order for different import kinds.</summary>
    private static int getImportKindOrder(Node s1)
    {
        const int SideEffect = 0;
        const int TypeOnly = 1;
        const int Namespace = 2;
        const int Default = 3;
        const int Named = 4;
        const int ImportEquals = 5;
        const int Require = 6;
        const int Unknown = 7;
        switch (s1.Kind)
        {
            case Kind.ImportDeclaration:
                var importClause = s1.AsImportDeclaration().ImportClause?.AsImportClause();
                if (importClause == null)
                {
                    return SideEffect;
                }
                if (importClause.IsTypeOnly())
                {
                    return TypeOnly;
                }
                if (importClause.NamedBindings != null && importClause.NamedBindings.Kind == Kind.NamespaceImport)
                {
                    return Namespace;
                }
                return importClause.Name() != null ? Default : Named;
            case Kind.ImportEqualsDeclaration:
                return ImportEquals;
            case Kind.VariableStatement:
                return Require;
            default:
                return Unknown;
        }
    }

    /// <summary>CompareImportsOrRequireStatements compares two import or require statements.</summary>
    public static int CompareImportsOrRequireStatements(Node s1, Node s2, Comparison<string> comparer)
    {
        int cmp = CompareModuleSpecifiers(getModuleSpecifierExpression(s1), getModuleSpecifierExpression(s2), comparer);
        return cmp != 0 ? cmp : compareImportKind(s1, s2);
    }

    /// <summary>Of Go's preferences only the type order matters here.</summary>
    private static int compareImportOrExportSpecifiers(Node s1, Node s2, Comparison<string> comparer, OrganizeImportsTypeOrder typeOrder)
    {
        int cmp = typeOrder switch
        {
            OrganizeImportsTypeOrder.First => CoreUtil.CompareBooleans(s2.IsTypeOnly(), s1.IsTypeOnly()),
            OrganizeImportsTypeOrder.Inline => 0,
            _ => CoreUtil.CompareBooleans(s1.IsTypeOnly(), s2.IsTypeOnly()), // OrganizeImportsTypeOrder.Last
        };
        return cmp != 0 ? cmp : comparer(s1.Name().Text(), s2.Name().Text());
    }

    /// <summary>GetNamedImportSpecifierComparer returns a comparer function for sorting import specifiers.</summary>
    public static Comparison<Node> GetNamedImportSpecifierComparer(UserPreferences preferences, Comparison<string> comparer)
    {
        comparer ??= getOrganizeImportsStringComparer(preferences, preferences.OrganizeImportsIgnoreCase.IsTrue());
        return getNamedImportSpecifierComparer(preferences.OrganizeImportsTypeOrder, comparer);
    }

    private static Comparison<Node> getNamedImportSpecifierComparer(OrganizeImportsTypeOrder typeOrder, Comparison<string> comparer) =>
        (s1, s2) => compareImportOrExportSpecifiers(s1, s2, comparer, typeOrder);

    /// <summary>GetImportSpecifierInsertionIndex returns the index at which to insert a new import specifier.</summary>
    public static int GetImportSpecifierInsertionIndex(Node[] sortedImports, Node newImport, Comparison<Node> comparer) =>
        CoreUtil.BinarySearchUniqueFunc<Node>(sortedImports, (_, value) => comparer(value, newImport)).Item1;

    /// <summary>GetImportDeclarationInsertIndex returns the index at which to insert a new import declaration.</summary>
    public static int GetImportDeclarationInsertIndex(Node[] sortedImports, Node newImport, Comparison<Node> comparer) =>
        CoreUtil.BinarySearchUniqueFunc<Node>(sortedImports, (_, value) => comparer(value, newImport)).Item1;

    /// <summary>GetOrganizeImportsStringComparerWithDetection returns a string comparer based on detecting the order of import statements by the module specifier</summary>
    public static (Comparison<string> comparer, bool isSorted) GetOrganizeImportsStringComparerWithDetection(Node[] originalImportDecls, UserPreferences preferences) =>
        // Go: getComparers, which gives the same comparers.
        DetectModuleSpecifierCaseBySort([originalImportDecls], GetDetectionLists(preferences).comparersToTest);

    private sealed record namedImportSortResult(Comparison<string> namedImportComparer, OrganizeImportsTypeOrder typeOrder, bool isSorted);

    /// <summary>DetectNamedImportOrganizationBySort detects the order of named imports throughout the file by considering the named imports in each statement as a group</summary>
    public static (Comparison<string> comparer, OrganizeImportsTypeOrder typeOrder, bool found) DetectNamedImportOrganizationBySort(
        ReadOnlySpan<Node> originalGroups,
        Comparison<string>[] comparersToTest,
        OrganizeImportsTypeOrder[] typesToTest)
    {
        var result = detectNamedImportOrganizationBySort(originalGroups, comparersToTest, typesToTest);
        return result == null ? (null, OrganizeImportsTypeOrder.Last, false) : (result.namedImportComparer, result.typeOrder, true);
    }

    private static namedImportSortResult detectNamedImportOrganizationBySort(
        ReadOnlySpan<Node> originalGroups,
        Comparison<string>[] comparersToTest,
        OrganizeImportsTypeOrder[] typesToTest)
    {
        bool bothNamedImports = false;
        var namedImportsByDecl = new List<Node[]>();

        foreach (var imp in originalGroups)
        {
            var namedBindings = imp.AsImportDeclaration().ImportClause?.AsImportClause().NamedBindings;
            if (namedBindings == null || namedBindings.Kind != Kind.NamedImports)
            {
                continue;
            }
            var elements = namedBindings.AsNamedImports().Elements.Nodes;
            if (elements.Length == 0)
            {
                continue;
            }

            if (!bothNamedImports)
            {
                bool hasTypeOnly = false;
                bool hasRegular = false;
                foreach (var elem in elements)
                {
                    if (elem.IsTypeOnly())
                    {
                        hasTypeOnly = true;
                    }
                    else
                    {
                        hasRegular = true;
                    }
                }
                bothNamedImports = hasTypeOnly && hasRegular;
            }

            namedImportsByDecl.Add(elements);
        }

        if (namedImportsByDecl.Count == 0)
        {
            return null;
        }

        if (!bothNamedImports || typesToTest.Length == 0)
        {
            var namesList = new List<string[]>(namedImportsByDecl.Count);
            foreach (var imports in namedImportsByDecl)
            {
                namesList.Add(Array.ConvertAll(imports, static imp => imp.Name().Text()));
            }
            var (comparer, isSorted) = detectCaseSensitivityBySort(namesList, comparersToTest);
            return new namedImportSortResult(comparer, typesToTest.Length == 1 ? typesToTest[0] : OrganizeImportsTypeOrder.Last, isSorted);
        }

        // Go: maps with the type order as key.
        const int TypeOrders = (int)OrganizeImportsTypeOrder.First + 1;
        Span<int> bestDiff = stackalloc int[TypeOrders];
        bestDiff.Fill(int.MaxValue);
        var bestComparer = new Comparison<string>[TypeOrders];
        Array.Fill(bestComparer, comparersToTest[0]);

        foreach (var curComparer in comparersToTest)
        {
            foreach (var typeOrder in typesToTest)
            {
                int currDiff = 0;
                foreach (var importDecl in namedImportsByDecl)
                {
                    currDiff += measureSortedness(importDecl, getNamedImportSpecifierComparer(typeOrder, curComparer));
                }
                if (currDiff < bestDiff[(int)typeOrder])
                {
                    bestDiff[(int)typeOrder] = currDiff;
                    bestComparer[(int)typeOrder] = curComparer;
                }
            }
        }

        // The first of the type orders with the smallest difference.
        var best = typesToTest[0];
        foreach (var typeOrder in typesToTest)
        {
            if (bestDiff[(int)typeOrder] < bestDiff[(int)best])
            {
                best = typeOrder;
            }
        }
        return new namedImportSortResult(bestComparer[(int)best], best, bestDiff[(int)best] == 0);
    }

    /// <summary>DetectModuleSpecifierCaseBySort detects the order of module specifiers based on import statements throughout the module/file</summary>
    public static (Comparison<string> comparer, bool isSorted) DetectModuleSpecifierCaseBySort(Node[][] importDeclsByGroup, Comparison<string>[] comparersToTest)
    {
        var moduleSpecifiersByGroup = new List<string[]>(importDeclsByGroup.Length);
        foreach (var importGroup in importDeclsByGroup)
        {
            moduleSpecifiersByGroup.Add(Array.ConvertAll(importGroup, static decl => GetExternalModuleName(getModuleSpecifierExpression(decl))));
        }
        return detectCaseSensitivityBySort(moduleSpecifiersByGroup, comparersToTest);
    }

    private static (Comparison<string> comparer, bool isSorted) detectCaseSensitivityBySort(List<string[]> originalGroups, Comparison<string>[] comparersToTest)
    {
        Comparison<string> bestComparer = null;
        int bestDiff = int.MaxValue;

        foreach (var curComparer in comparersToTest)
        {
            int diffOfCurrentComparer = 0;

            foreach (var listToSort in originalGroups)
            {
                diffOfCurrentComparer += measureSortedness(listToSort, curComparer);
            }

            if (diffOfCurrentComparer < bestDiff)
            {
                bestDiff = diffOfCurrentComparer;
                bestComparer = curComparer;
            }
        }

        return (bestComparer, bestDiff == 0);
    }

    private static int measureSortedness<T>(T[] arr, Comparison<T> comparer)
    {
        int i = 0;
        for (int j = 0; j < arr.Length - 1; j++)
        {
            if (comparer(arr[j], arr[j + 1]) > 0)
            {
                i++;
            }
        }
        return i;
    }

    /// <summary>GetNamedImportSpecifierComparerWithDetection returns a specifier comparer based on detecting the existing sort order within a single import statement</summary>
    public static (Comparison<Node> specifierComparer, Tristate isSorted) GetNamedImportSpecifierComparerWithDetection(Node importDecl, SourceFile sourceFile, UserPreferences preferences)
    {
        var (comparersToTest, typeOrdersToTest) = GetDetectionLists(preferences);

        if ((ResolveOrganizeImportsSort(preferences) == OrganizeImportsSort.Auto || preferences.OrganizeImportsTypeOrder == OrganizeImportsTypeOrder.Auto) &&
            importDecl.Kind == Kind.ImportDeclaration)
        {
            var detected = detectNamedImportOrganizationBySort([importDecl], comparersToTest, typeOrdersToTest);
            if (detected == null && sourceFile != null)
            {
                detected = detectNamedImportOrganizationBySort(FilterImportDeclarations(sourceFile.Statements.Nodes), comparersToTest, typeOrdersToTest);
            }
            if (detected != null)
            {
                return (getNamedImportSpecifierComparer(detected.typeOrder, detected.namedImportComparer), CoreUtil.BoolToTristate(detected.isSorted));
            }
        }

        return (GetNamedImportSpecifierComparer(preferences, comparersToTest[0]), Tristate.TSUnknown);
    }
}
