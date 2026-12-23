// Ported from TypeScript v7.1.2: tsc/internal/ls/codeactions_fixmissingtypeannotation.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.Change;
using TsSharp.Localization;
using TsSharp.Printing;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;
using Flags = TsSharp.NodeBuilding.Flags;
using InternalFlags = TsSharp.NodeBuilding.InternalFlags;
using Kind = TsSharp.Ast.Kind;
using NodeFactory = TsSharp.Ast.NodeFactory;
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

internal enum typePrintMode
{
    Full,
    Relative, // typeof X
    Widened, // widened literal type
}

public static partial class LanguageServiceUtil
{
    private static readonly int[] isolatedDeclarationsFixErrorCodes =
    [
        Diagnostics.Function_must_have_an_explicit_return_type_annotation_with_isolatedDeclarations.Code(),
        Diagnostics.Method_must_have_an_explicit_return_type_annotation_with_isolatedDeclarations.Code(),
        Diagnostics.At_least_one_accessor_must_have_an_explicit_type_annotation_with_isolatedDeclarations.Code(),
        Diagnostics.Variable_must_have_an_explicit_type_annotation_with_isolatedDeclarations.Code(),
        Diagnostics.Parameter_must_have_an_explicit_type_annotation_with_isolatedDeclarations.Code(),
        Diagnostics.Property_must_have_an_explicit_type_annotation_with_isolatedDeclarations.Code(),
        Diagnostics.Expression_type_can_t_be_inferred_with_isolatedDeclarations.Code(),
        Diagnostics.Binding_elements_with_initializers_can_t_be_exported_directly_with_isolatedDeclarations.Code(),
        Diagnostics.Computed_property_names_on_class_or_object_literals_cannot_be_inferred_with_isolatedDeclarations.Code(),
        Diagnostics.Computed_properties_must_be_number_or_string_literals_variables_or_dotted_expressions_with_isolatedDeclarations.Code(),
        Diagnostics.Enum_member_initializers_must_be_computable_without_references_to_external_symbols_with_isolatedDeclarations.Code(),
        Diagnostics.Extends_clause_can_t_contain_an_expression_with_isolatedDeclarations.Code(),
        Diagnostics.Objects_that_contain_shorthand_properties_can_t_be_inferred_with_isolatedDeclarations.Code(),
        Diagnostics.Objects_that_contain_spread_assignments_can_t_be_inferred_with_isolatedDeclarations.Code(),
        Diagnostics.Arrays_with_spread_elements_can_t_inferred_with_isolatedDeclarations.Code(),
        Diagnostics.Default_exports_can_t_be_inferred_with_isolatedDeclarations.Code(),
        Diagnostics.Only_const_arrays_can_be_inferred_with_isolatedDeclarations.Code(),
        Diagnostics.Assigning_properties_to_functions_without_declaring_them_is_not_supported_with_isolatedDeclarations_Add_an_explicit_declaration_for_the_properties_assigned_to_this_function.Code(),
        Diagnostics.Declaration_emit_for_this_parameter_requires_implicitly_adding_undefined_to_its_type_This_is_not_supported_with_isolatedDeclarations.Code(),
        Diagnostics.Type_containing_private_name_0_can_t_be_used_with_isolatedDeclarations.Code(),
        Diagnostics.Add_satisfies_and_a_type_assertion_to_this_expression_satisfies_T_as_T_to_make_the_type_explicit.Code(),
    ];

    private const string fixMissingTypeAnnotationOnExportsFixID = "fixMissingTypeAnnotationOnExports";

    /// <summary>IsolatedDeclarationsFixProvider is the CodeFixProvider for isolatedDeclarations-related type annotation fixes.</summary>
    private static readonly CodeFixProvider IsolatedDeclarationsFixProvider = new()
    {
        ErrorCodes = isolatedDeclarationsFixErrorCodes,
        GetCodeActions = getIsolatedDeclarationsCodeActions,
        FixIds = [fixMissingTypeAnnotationOnExportsFixID],
        GetAllCodeActions = getAllIsolatedDeclarationsCodeActions,
    };

    /// <summary>canHaveTypeAnnotationKinds are the node kinds that can have type annotations added.</summary>
    private static bool canHaveTypeAnnotation(Kind kind) => kind is
        Kind.GetAccessor or
        Kind.MethodDeclaration or
        Kind.PropertyDeclaration or
        Kind.FunctionDeclaration or
        Kind.FunctionExpression or
        Kind.ArrowFunction or
        Kind.VariableDeclaration or
        Kind.Parameter or
        Kind.ExportAssignment or
        Kind.ClassDeclaration or
        Kind.ObjectBindingPattern or
        Kind.ArrayBindingPattern;

    private static (List<LsCodeAction> actions, Exception err) getIsolatedDeclarationsCodeActions(Context ctx, CodeFixContext fixContext)
    {
        var (ch, done) = fixContext.Program.GetTypeCheckerForFile(ctx, fixContext.SourceFile);
        try
        {
            List<LsCodeAction> fixes = [];

            // Match TS ordering: Full annotation, Relative annotation, Widened annotation,
            // Full inline, Relative inline, Widened inline, Full extract
            ReadOnlySpan<typePrintMode> modes = [typePrintMode.Full, typePrintMode.Relative, typePrintMode.Widened];
            foreach (var mode in modes)
            {
                addFix(tryCodeAction(ctx, fixContext, ch, mode, static (f, span) => f.addTypeAnnotation(span)));
            }
            foreach (var mode in modes)
            {
                addFix(tryCodeAction(ctx, fixContext, ch, mode, static (f, span) => f.addInlineAssertion(span)));
            }
            // extractAsVariable only in Full mode
            addFix(tryCodeAction(ctx, fixContext, ch, typePrintMode.Full, static (f, span) => f.extractAsVariable(span)));

            return (fixes, null);

            void addFix(LsCodeAction action)
            {
                if (action != null)
                {
                    fixes.Add(action);
                }
            }
        }
        finally
        {
            done();
        }
    }

    private static (CombinedCodeActions actions, Exception err) getAllIsolatedDeclarationsCodeActions(Context ctx, CodeFixContext fixContext)
    {
        var allDiags = getAllDiagnostics(ctx, fixContext.Program, fixContext.SourceFile);

        var (ch, done) = fixContext.Program.GetTypeCheckerForFile(ctx, fixContext.SourceFile);
        try
        {
            var changeTracker = newChangeTracker(ctx, fixContext);
            var fixer = new isolatedDeclarationsFixer(fixContext.SourceFile, ch, changeTracker, LocaleUtil.FromContext(ctx), typePrintMode.Full);

            foreach (var diag in allDiags)
            {
                if (isFixableDiagnostic(diag, isolatedDeclarationsFixErrorCodes))
                {
                    fixer.addTypeAnnotation(diag.Loc());
                }
            }

            fixer.addSymbolsToExistingImports();

            var fileChanges = changeTracker.GetChanges().changes.GetValueOrDefault(fixContext.SourceFile.OriginalFileName());
            return fileChanges is not { Length: > 0 }
                ? (null, null)
                : (new CombinedCodeActions(Diagnostics.Add_all_missing_type_annotations.Localize(LocaleUtil.FromContext(ctx)), fileChanges), null);
        }
        finally
        {
            done();
        }
    }

    private static LsCodeAction tryCodeAction(Context ctx, CodeFixContext fixContext, Checker ch, typePrintMode mode, Func<isolatedDeclarationsFixer, TextRange, string> fn)
    {
        var changeTracker = newChangeTracker(ctx, fixContext);

        // (Go declares an import adder here that is always nil. Type nodes are transformed without it, just without adding imports.)
        var fixer = new isolatedDeclarationsFixer(fixContext.SourceFile, ch, changeTracker, LocaleUtil.FromContext(ctx), mode);

        string description = fn(fixer, fixContext.Span);
        if (description == "")
        {
            return null;
        }

        // Add any symbols that need to be imported to existing import declarations
        fixer.addSymbolsToExistingImports();

        var fileChanges = changeTracker.GetChanges().changes.GetValueOrDefault(fixContext.SourceFile.OriginalFileName());
        if (fileChanges is not { Length: > 0 })
        {
            return null;
        }

        return new LsCodeAction
        {
            Description = description,
            Changes = fileChanges,
            FixID = fixMissingTypeAnnotationOnExportsFixID,
            FixAllDescription = Diagnostics.Add_all_missing_type_annotations.Localize(LocaleUtil.FromContext(ctx)),
        };
    }

    /// <summary>needsParenthesizedExpressionForAssertion checks if an expression needs parentheses for an assertion.</summary>
    internal static bool needsParenthesizedExpressionForAssertion(Node node) =>
        !IsEntityNameExpression(node) && !IsCallExpression(node) && !IsObjectLiteralExpression(node) && !IsArrayLiteralExpression(node);

    /// <summary>createAsExpression creates an `expr as Type` expression, parenthesizing if needed.</summary>
    internal static Node createAsExpression(NodeFactory factory, Node node, Node typeNode)
    {
        if (needsParenthesizedExpressionForAssertion(node))
        {
            node = factory.NewParenthesizedExpression(node);
        }
        return factory.NewAsExpression(node, typeNode);
    }

    /// <summary>
    /// isExpandoPropertyDeclarationForFix matches TS's isExpandoPropertyDeclaration which includes
    /// PropertyAccessExpression, ElementAccessExpression, and BinaryExpression. The shared
    /// ast.IsExpandoPropertyDeclaration was narrowed to BinaryExpression only for checker purposes.
    /// </summary>
    private static bool isExpandoPropertyDeclarationForFix(Node node) =>
        node != null && (IsPropertyAccessExpression(node) || IsElementAccessExpression(node) || IsBinaryExpression(node));

    /// <summary>findExpandoFunction finds the function declaration that has expando properties assigned to it.</summary>
    internal static Node findExpandoFunction(Checker ch, Node node)
    {
        var expandoDeclaration = FindAncestorOrQuit(node, static n =>
            IsStatement(n) ? FindAncestorResult.Quit
            : isExpandoPropertyDeclarationForFix(n) ? FindAncestorResult.True
            : FindAncestorResult.False);

        if (expandoDeclaration == null)
        {
            return null;
        }

        var assignmentTarget = expandoDeclaration;
        // Some late bound expando members use the whole expression as the declaration.
        if (IsBinaryExpression(assignmentTarget))
        {
            assignmentTarget = assignmentTarget.AsBinaryExpression().Left;
            if (!isExpandoPropertyDeclarationForFix(assignmentTarget))
            {
                return null;
            }
        }

        if (!IsPropertyAccessExpression(assignmentTarget) && !IsElementAccessExpression(assignmentTarget))
        {
            return null;
        }

        var targetType = ch.GetTypeAtLocation(assignmentTarget.Expression());
        if (targetType == null)
        {
            return null;
        }

        bool found = false;
        foreach (var p in ch.GetPropertiesOfType(targetType) ?? [])
        {
            if (p.ValueDeclaration() == expandoDeclaration || p.ValueDeclaration() == expandoDeclaration.Parent)
            {
                found = true;
                break;
            }
        }
        if (!found)
        {
            return null;
        }

        var fn = targetType.Symbol()?.ValueDeclaration();
        if (fn == null)
        {
            return null;
        }

        if ((IsFunctionExpression(fn) || IsArrowFunction(fn)) && IsVariableDeclaration(fn.Parent))
        {
            return fn.Parent;
        }
        return IsFunctionDeclaration(fn) ? fn : null;
    }

    /// <summary>isConstAssertion checks if a node is an `as const` or `&lt;const>` assertion.</summary>
    internal static bool isConstAssertion(Node node) => IsAssertionExpression(node) && IsConstTypeReference(node.Type());

    /// <summary>
    /// endOfRequiredTypeParameters finds the number of type arguments that are
    /// actually required (i.e., differ from their defaults). Ported from TS's
    /// services/codefixes/helpers.ts endOfRequiredTypeParameters.
    /// </summary>
    internal static int endOfRequiredTypeParameters(Checker ch, Type t)
    {
        var typeArgs = ch.GetTypeArguments(t) ?? [];
        var target = typeArgs.Length == 0 ? null : t.Target()?.AsInterfaceType();
        if (target == null)
        {
            return typeArgs.Length;
        }
        var typeParams = target.TypeParameters() ?? [];
        var localTypeParams = target.LocalTypeParameters() ?? [];
        int outerCount = typeParams.Length - localTypeParams.Length;
        for (int cutoff = 0; cutoff < typeArgs.Length; cutoff++)
        {
            // Skip cutoff positions where the local type parameter has no default.
            // This matches TS's check for constraint === undefined on localTypeParameters,
            // which in practice skips type parameters without defaults (e.g. Set<T>
            // where T has no default should not have <unknown> elided).
            int localIdx = cutoff - outerCount;
            if (localIdx < 0 || localIdx >= localTypeParams.Length || !typeParamHasDefault(localTypeParams[localIdx]))
            {
                continue;
            }
            var filledIn = ch.FillMissingTypeArguments(typeArgs[..cutoff], typeParams, cutoff, false);
            bool allMatch = true;
            for (int i = 0; i < filledIn.Length; i++)
            {
                if (filledIn[i] != typeArgs[i])
                {
                    allMatch = false;
                    break;
                }
            }
            if (allMatch)
            {
                return cutoff;
            }
        }
        return typeArgs.Length;
    }

    /// <summary>typeParamHasDefault checks if a type parameter has a default type declaration.</summary>
    private static bool typeParamHasDefault(Type tp)
    {
        foreach (var decl in tp.Symbol()?.Declarations() ?? [])
        {
            if (IsTypeParameterDeclaration(decl) && decl.AsTypeParameterDeclaration().DefaultType != null)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// typeToStringForDiag converts a type node to a string for use in diagnostic descriptions.
    /// It reuses the change tracker's EmitContext so that generated identifier names are resolved
    /// consistently with the actual code edits, and passes the source file so that the printer's
    /// name generator can check for conflicts with existing file-level identifiers.
    /// </summary>
    internal static string typeToStringForDiag(Node typeNode, SourceFile sourceFile, Tracker ct)
    {
        var savedFlags = ct.EmitContext.EmitFlags(typeNode);
        ct.EmitContext.SetEmitFlags(typeNode, savedFlags | EmitFlags.EFSingleLine);
        var p = PrinterUtil.NewPrinter(new PrinterOptions { NewLine = NewLineKind.LF }, default, ct.EmitContext);
        var (writer, release) = PrinterUtil.GetSingleLineStringWriter();
        using (release)
        {
            p.Write(typeNode, sourceFile, writer, null);
            ct.EmitContext.SetEmitFlags(typeNode, savedFlags);
            return truncate(writer.String());
        }
    }

    /// <summary>At most 160 bytes of UTF-8.</summary>
    // UTF16: Go cuts after byte 157, which can be within a character; here that character is left out.
    private static string truncate(string s)
    {
        if (s.Length * 3 <= 160 || Encoding.UTF8.GetByteCount(s) <= 160)
        {
            return s;
        }
        int bytes = 0, length = 0;
        foreach (var rune in s.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > 157)
            {
                break;
            }
            length += rune.Utf16SequenceLength;
        }
        return string.Concat(s.AsSpan(0, length), "...");
    }

    /// <summary>
    /// findAncestorWithMissingType walks up the ancestor chain to find a node that
    /// can have a type annotation and is missing one.
    /// </summary>
    internal static Node findAncestorWithMissingType(Node node) => FindAncestor(node, static n =>
        canHaveTypeAnnotation(n.Kind) && (!IsBindingPattern(n) || IsVariableDeclaration(n.Parent)));

    /// <summary>findBestFittingNode walks up from the token to find the node that best fits the diagnostic span.</summary>
    internal static Node findBestFittingNode(Node node, TextRange span)
    {
        while (node != null && node.End() < span.End)
        {
            node = node.Parent;
        }
        if (node == null)
        {
            // DIVERGENCE: Go crashes if no node reaches the end of the span.
            return null;
        }
        while (node.Parent != null && node.Parent.Pos() == node.Pos() && node.Parent.End() == node.End())
        {
            node = node.Parent;
        }
        if (IsIdentifier(node) && HasInitializer(node.Parent) && node.Parent.Initializer() != null)
        {
            return node.Parent.Initializer();
        }
        if (IsIdentifier(node) && IsShorthandPropertyAssignment(node.Parent))
        {
            return node.Parent;
        }
        return node;
    }

    /// <summary>
    /// isNamedDeclarationKind matches TS's isDeclarationKind, which is narrower than Go's IsDeclaration.
    /// Go's IsDeclaration returns true for any node with DeclarationData (including CallExpression),
    /// while TS's isDeclaration only returns true for specific named declaration kinds.
    /// </summary>
    internal static bool isNamedDeclarationKind(Node node) => node.Kind is
        Kind.ArrowFunction or Kind.BindingElement or Kind.ClassDeclaration or Kind.ClassExpression or
        Kind.ClassStaticBlockDeclaration or Kind.Constructor or Kind.EnumDeclaration or Kind.EnumMember or
        Kind.ExportSpecifier or Kind.FunctionDeclaration or Kind.FunctionExpression or
        Kind.GetAccessor or Kind.ImportClause or Kind.ImportEqualsDeclaration or
        Kind.ImportSpecifier or Kind.InterfaceDeclaration or Kind.JsxAttribute or
        Kind.MethodDeclaration or Kind.MethodSignature or Kind.ModuleDeclaration or
        Kind.NamespaceExportDeclaration or Kind.NamespaceImport or Kind.NamespaceExport or
        Kind.Parameter or Kind.PropertyAssignment or Kind.PropertyDeclaration or
        Kind.PropertySignature or Kind.SetAccessor or Kind.ShorthandPropertyAssignment or
        Kind.TypeAliasDeclaration or Kind.TypeParameter or Kind.VariableDeclaration or
        Kind.JSDocTypedefTag or Kind.JSDocCallbackTag or Kind.JSDocPropertyTag or
        Kind.NamedTupleMember;

    /// <summary>isValueSignatureDeclaration checks if a node is a function-like declaration that produces a value.</summary>
    internal static bool isValueSignatureDeclaration(Node node) =>
        IsFunctionExpression(node) || IsArrowFunction(node) || IsMethodDeclaration(node) ||
        IsAccessor(node) || IsFunctionDeclaration(node) || IsConstructorDeclaration(node);

    /// <summary>
    /// getIdentifierNameForNode derives a meaningful variable name from a node expression.
    /// For property access expressions like `obj.foo`, returns "foo". Otherwise returns "newLocal".
    /// Ported from TS's getIdentifierForNode in services/refactors/helpers.ts.
    /// </summary>
    internal static string getIdentifierNameForNode(Node node)
    {
        if (IsPropertyAccessExpression(node))
        {
            var name = node.Name();
            if (IsIdentifier(name) && ScannerUtil.IdentifierToKeywordKind(name.AsIdentifier()) == Kind.Unknown)
            {
                return name.Text();
            }
        }
        return "newLocal";
    }
}

/// <summary>
/// isolatedDeclarationsFixer encapsulates the state for fixing isolated declarations errors. Its methods return the
/// description of the fix, or "" if there is none.
/// </summary>
internal sealed class isolatedDeclarationsFixer(SourceFile sourceFile, Checker checker, Tracker changeTracker, Locale locale, typePrintMode typePrintMode)
{
    /// <summary>declarationEmitNodeBuilderFlags are the node builder flags used for declaration emit.</summary>
    private const Flags declarationEmitNodeBuilderFlags = Flags.MultilineObjectLiterals |
        Flags.WriteClassExpressionAsTypeLiteral |
        Flags.UseTypeOfFunction |
        Flags.UseStructuralFallback |
        Flags.AllowEmptyTuple |
        Flags.GenerateNamesForShadowedTypeParams |
        Flags.NoTruncation;

    private readonly NodeFactory factory = changeTracker.NodeFactory;
    private readonly HashSet<Node> fixedNodes = [];
    private readonly List<Symbol> symbolsToImport = [];

    /// <summary>set by inferType/relativeType when the target was mutated (e.g., spread decomposition)</summary>
    private bool mutatedTarget;

    // ---- small nodes that are needed often --------------------------------------------------------------------------

    /// <summary><c>const name: typeNode = initializer</c></summary>
    private Node newConst(Node name, Node typeNode, Node initializer, ModifierList modifiers = null) =>
        factory.NewVariableStatement(modifiers, factory.NewVariableDeclarationList(
            factory.NewNodeList([factory.NewVariableDeclaration(name, null, typeNode, initializer)]), NodeFlags.Const));

    private Node newConstReference() => factory.NewTypeReferenceNode(factory.NewIdentifier("const"), null);

    private Node newOptimisticName(string text) =>
        changeTracker.EmitContext.Factory.NewUniqueNameEx(text, new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });

    // ---- the three kinds of fixes -------------------------------------------------------------------------------------

    public string addTypeAnnotation(TextRange span)
    {
        var nodeWithDiag = AstNavUtil.GetTokenAtPosition(sourceFile, span.Pos);

        var expandoFunction = LanguageServiceUtil.findExpandoFunction(checker, nodeWithDiag);
        if (expandoFunction != null)
        {
            return IsFunctionDeclaration(expandoFunction)
                ? createNamespaceForExpandoProperties(expandoFunction)
                : fixIsolatedDeclarationError(expandoFunction);
        }

        var nodeMissingType = LanguageServiceUtil.findAncestorWithMissingType(nodeWithDiag);
        return nodeMissingType != null ? fixIsolatedDeclarationError(nodeMissingType) : "";
    }

    private string createNamespaceForExpandoProperties(Node expandoFunc)
    {
        var funcName = expandoFunc.Name();
        if (funcName == null)
        {
            return "";
        }

        List<Node> newProperties = [];
        foreach (var symbol in checker.GetPropertiesOfType(checker.GetTypeAtLocation(expandoFunc)) ?? [])
        {
            if (!ScannerUtil.IsIdentifierText(symbol.Name(), LanguageVariant.Standard))
            {
                continue;
            }
            // skip symbols that already have a variable declaration
            if (symbol.ValueDeclaration() != null && IsVariableDeclaration(symbol.ValueDeclaration()))
            {
                continue;
            }

            var typeNode = typeToMinimizedReferenceType(checker.GetTypeOfSymbol(symbol), expandoFunc, declarationEmitNodeBuilderFlags);
            if (typeNode == null)
            {
                continue;
            }

            var varDecl = factory.NewVariableDeclaration(factory.NewIdentifier(symbol.Name()), null, typeNode, null);
            var varDeclList = factory.NewVariableDeclarationList(factory.NewNodeList([varDecl]), NodeFlags.None);
            newProperties.Add(factory.NewVariableStatement(factory.NewModifierList([factory.NewToken(Kind.ExportKeyword)]), varDeclList));
        }

        if (newProperties.Count == 0)
        {
            return "";
        }

        Node[] modifiers = HasSyntacticModifier(expandoFunc, ModifierFlags.Export)
            ? [factory.NewToken(Kind.ExportKeyword), factory.NewToken(Kind.DeclareKeyword)]
            : [factory.NewToken(Kind.DeclareKeyword)];

        var @namespace = factory.NewModuleDeclaration(
            factory.NewModifierList(modifiers),
            Kind.NamespaceKeyword,
            factory.NewIdentifier(funcName.Text()),
            null /*attributes*/,
            factory.NewModuleBlock(factory.NewNodeList(newProperties.ToArray())));
        // Set the flags for namespace
        @namespace.Flags = NodeFlags.Ambient | NodeFlags.ExportContext | NodeFlags.ContextFlags;

        changeTracker.InsertNodeAfter(sourceFile, expandoFunc, @namespace);
        return Diagnostics.Annotate_types_of_properties_expando_function_in_a_namespace.Localize(locale);
    }

    public string addInlineAssertion(TextRange span)
    {
        var nodeWithDiag = AstNavUtil.GetTokenAtPosition(sourceFile, span.Pos);

        // No inline assertions for expando members
        if (LanguageServiceUtil.findExpandoFunction(checker, nodeWithDiag) != null)
        {
            return "";
        }

        var targetNode = LanguageServiceUtil.findBestFittingNode(nodeWithDiag, span);
        if (targetNode == null || LanguageServiceUtil.isValueSignatureDeclaration(targetNode) || LanguageServiceUtil.isValueSignatureDeclaration(targetNode.Parent))
        {
            return "";
        }

        bool isExpressionTarget = IsExpression(targetNode);
        bool isShorthandPropertyAssignmentTarget = IsShorthandPropertyAssignment(targetNode);

        // Go's IsDeclaration is broader than TS's isDeclaration (e.g. CallExpression has DeclarationData
        // in Go but is not a declaration kind in TS). Use isNamedDeclarationKind to match TS behavior.
        if (!isShorthandPropertyAssignmentTarget && LanguageServiceUtil.isNamedDeclarationKind(targetNode))
        {
            return "";
        }
        // No inline assertions on binding patterns or enum members
        if (FindAncestor(targetNode, IsBindingPattern) != null || FindAncestor(targetNode, IsEnumMember) != null)
        {
            return "";
        }
        // No support for typeof in extends clauses
        if (isExpressionTarget && (FindAncestorKind(targetNode, Kind.HeritageClause) != null || FindAncestor(targetNode, IsTypeNode) != null))
        {
            return "";
        }
        // Can't inline type spread elements
        if (IsSpreadElement(targetNode))
        {
            return "";
        }

        var variableDeclaration = FindAncestorKind(targetNode, Kind.VariableDeclaration);
        var variableType = variableDeclaration != null ? checker.GetTypeAtLocation(variableDeclaration) : null;
        // Can't use typeof on unique symbols
        if (variableType != null && (variableType.Flags() & TypeFlags.UniqueESSymbol) != 0)
        {
            return "";
        }

        if (!isExpressionTarget && !isShorthandPropertyAssignmentTarget)
        {
            return "";
        }

        var typeNode = inferType(targetNode, variableType);
        if (typeNode == null || mutatedTarget)
        {
            return "";
        }

        if (isShorthandPropertyAssignmentTarget)
        {
            // Insert `: expr as Type` after the shorthand property name
            var asExpr = LanguageServiceUtil.createAsExpression(factory, factory.DeepCloneNode(targetNode.Name()), typeNode);
            changeTracker.InsertNodeAt(sourceFile, targetNode.End(), asExpr, new NodeOptions { Prefix = ": " });
        }
        else
        {
            // Replace expression with `(expression) satisfies Type as Type` or `expression satisfies Type as Type`
            var clonedTarget = factory.DeepCloneNode(targetNode);
            if (LanguageServiceUtil.needsParenthesizedExpressionForAssertion(targetNode))
            {
                clonedTarget = factory.NewParenthesizedExpression(clonedTarget);
            }
            var satisfiesAsExpr = factory.NewAsExpression(factory.NewSatisfiesExpression(clonedTarget, factory.DeepCloneNode(typeNode)), typeNode);
            changeTracker.ReplaceNode(sourceFile, targetNode, satisfiesAsExpr);
        }

        return Diagnostics.Add_satisfies_and_an_inline_type_assertion_with_0.Localize(locale, LanguageServiceUtil.typeToStringForDiag(typeNode, sourceFile, changeTracker));
    }

    public string extractAsVariable(TextRange span)
    {
        var nodeWithDiag = AstNavUtil.GetTokenAtPosition(sourceFile, span.Pos);
        var targetNode = LanguageServiceUtil.findBestFittingNode(nodeWithDiag, span);
        if (targetNode == null || LanguageServiceUtil.isValueSignatureDeclaration(targetNode) || LanguageServiceUtil.isValueSignatureDeclaration(targetNode.Parent)
            || !IsExpression(targetNode))
        {
            return "";
        }

        // Array literals should be marked as const
        if (IsArrayLiteralExpression(targetNode))
        {
            changeTracker.ReplaceNode(sourceFile, targetNode, LanguageServiceUtil.createAsExpression(factory, factory.DeepCloneNode(targetNode), newConstReference()));
            return Diagnostics.Mark_array_literal_as_const.Localize(locale);
        }

        var parentPropertyAssignment = FindAncestorKind(targetNode, Kind.PropertyAssignment);
        if (parentPropertyAssignment == null)
        {
            return "";
        }

        // Identifiers or entity names can already be typeof-ed
        if (parentPropertyAssignment == targetNode.Parent && IsEntityNameExpression(targetNode))
        {
            return "";
        }

        var tempName = newOptimisticName(LanguageServiceUtil.getIdentifierNameForNode(targetNode));

        var replacementTarget = targetNode;
        var initializationNode = targetNode;

        // Handle spread elements: walk up to the spread's parent and handle const assertions
        if (IsSpreadElement(replacementTarget))
        {
            replacementTarget = WalkUpParenthesizedExpressions(replacementTarget.Parent);
            if (LanguageServiceUtil.isConstAssertion(replacementTarget.Parent))
            {
                replacementTarget = replacementTarget.Parent;
                initializationNode = replacementTarget;
            }
            else
            {
                initializationNode = LanguageServiceUtil.createAsExpression(factory, factory.DeepCloneNode(replacementTarget), newConstReference());
            }
        }

        if (IsEntityNameExpression(replacementTarget))
        {
            return "";
        }

        var varStmt = newConst(tempName, null, factory.DeepCloneNode(initializationNode));

        var statement = FindAncestor(targetNode, IsStatement);
        if (statement == null)
        {
            return "";
        }
        changeTracker.InsertNodeBefore(sourceFile, statement, varStmt, false, LeadingTriviaOption.None);
        changeTracker.ReplaceNode(sourceFile, replacementTarget, factory.NewAsExpression(tempName, factory.NewTypeQueryNode(tempName, null)));

        string idText = LanguageServiceUtil.typeToStringForDiag(tempName, sourceFile, changeTracker);
        return Diagnostics.Extract_to_variable_and_replace_with_0_as_typeof_0.Localize(locale, idText);
    }

    // ---- annotations --------------------------------------------------------------------------------------------------

    private string fixIsolatedDeclarationError(Node node)
    {
        // Avoid creating duplicate fixes for the same node
        if (!fixedNodes.Add(node))
        {
            return "";
        }

        return node.Kind switch
        {
            Kind.Parameter or Kind.PropertyDeclaration or Kind.VariableDeclaration => addTypeToVariableLike(node),
            Kind.ArrowFunction or Kind.FunctionExpression or Kind.FunctionDeclaration or Kind.MethodDeclaration or Kind.GetAccessor => addTypeToSignatureDeclaration(node),
            Kind.ExportAssignment => transformExportAssignment(node),
            Kind.ClassDeclaration => transformExtendsClauseWithExpression(node),
            Kind.ObjectBindingPattern or Kind.ArrayBindingPattern => transformDestructuringPatterns(node),
            _ => "",
        };
    }

    private string addTypeToSignatureDeclaration(Node funcNode)
    {
        if (funcNode.Type() != null)
        {
            return "";
        }
        var typeNode = inferType(funcNode, null);
        if (typeNode == null)
        {
            return "";
        }
        changeTracker.TryInsertTypeAnnotation(sourceFile, funcNode, typeNode);
        return Diagnostics.Add_return_type_0.Localize(locale, LanguageServiceUtil.typeToStringForDiag(typeNode, sourceFile, changeTracker));
    }

    private string transformExportAssignment(Node defaultExport)
    {
        var exportAssignment = defaultExport.AsExportAssignment();
        if (exportAssignment.IsExportEquals)
        {
            return "";
        }

        var expression = exportAssignment.Expression;
        var typeNode = inferType(expression, null);
        if (typeNode == null)
        {
            return "";
        }

        var defaultIdentifier = changeTracker.EmitContext.Factory.NewUniqueName("_default");

        // Deep clone the expression so synthesized nodes don't reference original source positions
        var varStmt = newConst(defaultIdentifier, typeNode, factory.DeepCloneNode(expression));
        var newExport = factory.UpdateExportAssignment(exportAssignment, defaultExport.Modifiers(), false, null, defaultIdentifier);

        changeTracker.ReplaceNodeWithNodes(sourceFile, defaultExport, [varStmt, newExport]);
        return Diagnostics.Extract_default_export_to_variable.Localize(locale);
    }

    private string transformExtendsClauseWithExpression(Node classDecl)
    {
        var cd = classDecl.AsClassDeclaration();
        Node extendsClause = null;
        foreach (var clause in cd.HeritageClauses?.Nodes ?? [])
        {
            if (clause.AsHeritageClause().Token == Kind.ExtendsKeyword)
            {
                extendsClause = clause;
                break;
            }
        }

        if (extendsClause?.AsHeritageClause().Types?.Nodes is not [var heritageExpression, ..])
        {
            return "";
        }
        var expression = heritageExpression.Expression();

        var heritageTypeNode = inferType(expression, null);
        if (heritageTypeNode == null)
        {
            return "";
        }

        var baseClassName = newOptimisticName(cd.Name() != null ? cd.Name().Text() + "Base" : "Anonymous");

        // Create: const <BaseName>: <type> = <expression>;
        changeTracker.InsertNodeBefore(sourceFile, classDecl, newConst(baseClassName, heritageTypeNode, factory.DeepCloneNode(expression)), false, LeadingTriviaOption.None);

        // Replace the heritage expression with the base class name
        changeTracker.ReplaceNode(sourceFile, heritageExpression, factory.NewExpressionWithTypeArguments(baseClassName, null));

        return Diagnostics.Extract_base_class_to_variable.Localize(locale);
    }

    private string transformDestructuringPatterns(Node bindingPattern)
    {
        var enclosingVariableDeclaration = bindingPattern.Parent;
        if (!IsVariableDeclaration(enclosingVariableDeclaration))
        {
            return "";
        }
        var enclosingVarStmt = enclosingVariableDeclaration.Parent.Parent;
        if (!IsVariableStatement(enclosingVarStmt))
        {
            return "";
        }

        var initializer = enclosingVariableDeclaration.Initializer();
        if (initializer == null)
        {
            return "";
        }

        List<Node> newNodes = [];

        Node baseExprNode;
        if (!IsIdentifier(initializer))
        {
            // Create a temporary variable for complex expressions
            baseExprNode = newOptimisticName("dest");
            newNodes.Add(newConst(baseExprNode, null, factory.DeepCloneNode(initializer)));
        }
        else
        {
            // Use a new identifier to avoid referencing original source positions
            baseExprNode = factory.NewIdentifier(initializer.Text());
        }

        // Extract each binding element as a separate variable with type annotation
        extractBindingElements(bindingPattern, baseExprNode, newNodes, enclosingVarStmt);

        if (newNodes.Count == 0)
        {
            return "";
        }

        // If the enclosing variable statement has multiple declarations, preserve the non-destructuring ones
        var variableStatement = enclosingVarStmt.AsVariableStatement();
        var declList = variableStatement.DeclarationList.AsVariableDeclarationList();
        if (declList.Declarations.Nodes.Length > 1)
        {
            var remainingDecls = Array.FindAll(declList.Declarations.Nodes, d => d != enclosingVariableDeclaration);
            if (remainingDecls.Length > 0)
            {
                newNodes.Add(factory.UpdateVariableStatement(
                    variableStatement,
                    variableStatement.Modifiers(),
                    factory.UpdateVariableDeclarationList(declList, factory.NewNodeList(remainingDecls), declList.Flags)));
            }
        }

        changeTracker.ReplaceNodeWithNodes(sourceFile, enclosingVarStmt, newNodes.ToArray());
        return Diagnostics.Extract_binding_expressions_to_variable.Localize(locale);
    }

    private void extractBindingElements(Node bindingPattern, Node baseExpr, List<Node> newNodes, Node enclosingVarStmt)
    {
        bool isObjectPattern = IsObjectBindingPattern(bindingPattern);
        var elements = bindingPattern.AsBindingPattern().Elements.Nodes;
        for (int i = 0; i < elements.Length; i++)
        {
            if (IsOmittedExpression(elements[i]))
            {
                continue;
            }
            var be = elements[i].AsBindingElement();
            var name = be.Name();
            if (name == null)
            {
                continue;
            }

            // Build property access expression
            Node accessExpr;
            if (!isObjectPattern)
            {
                accessExpr = factory.NewElementAccessExpression(baseExpr, null, factory.NewNumericLiteral(i.ToString(CultureInfo.InvariantCulture), TokenFlags.None), NodeFlags.None);
            }
            else if (be.PropertyName != null && IsComputedPropertyName(be.PropertyName))
            {
                // Handle computed property names: create a temp variable for the computed expression
                var computedExpression = be.PropertyName.Expression();
                var identifierForComputedProperty = changeTracker.EmitContext.Factory.NewGeneratedNameForNode(computedExpression);
                newNodes.Add(newConst(identifierForComputedProperty, null, computedExpression));
                accessExpr = factory.NewElementAccessExpression(baseExpr, null, identifierForComputedProperty, NodeFlags.None);
            }
            else if (be.PropertyName != null)
            {
                string propText = be.PropertyName.Text();
                accessExpr = IsIdentifier(be.PropertyName) || ScannerUtil.IsIdentifierText(propText, LanguageVariant.Standard)
                    ? factory.NewPropertyAccessExpression(baseExpr, null, factory.NewIdentifier(propText), NodeFlags.None)
                    // String and numeric literal names that aren't identifiers need an element access.
                    : factory.NewElementAccessExpression(baseExpr, null, factory.DeepCloneNode(be.PropertyName), NodeFlags.None);
            }
            else if (IsIdentifier(name))
            {
                accessExpr = factory.NewPropertyAccessExpression(baseExpr, null, factory.NewIdentifier(name.Text()), NodeFlags.None);
            }
            else
            {
                continue;
            }

            if (IsBindingPattern(name))
            {
                extractBindingElements(name, accessExpr, newNodes, enclosingVarStmt);
            }
            else
            {
                emitBindingElementVariable(name, be, accessExpr, newNodes, enclosingVarStmt);
            }
        }
    }

    /// <summary>
    /// emitBindingElementVariable creates a variable declaration for a single binding element,
    /// handling default initializers by creating a ternary `temp === undefined ? default : temp`.
    /// </summary>
    private void emitBindingElementVariable(Node name, BindingElement be, Node accessExpr, List<Node> newNodes, Node enclosingVarStmt)
    {
        var typeNode = inferType(name, null);
        var variableInitializer = accessExpr;

        if (be.Initializer != null)
        {
            // Create a temp variable to hold the accessed value, then use a conditional expression
            // to apply the default: temp === undefined ? defaultValue : temp
            var tempName = newOptimisticName(be.PropertyName != null && IsIdentifier(be.PropertyName) ? be.PropertyName.Text() : "temp");
            newNodes.Add(newConst(tempName, null, variableInitializer));

            variableInitializer = factory.NewConditionalExpression(
                factory.NewBinaryExpression(null, tempName, null, factory.NewToken(Kind.EqualsEqualsEqualsToken), factory.NewIdentifier("undefined")),
                factory.NewToken(Kind.QuestionToken),
                be.Initializer,
                factory.NewToken(Kind.ColonToken),
                variableInitializer);
        }

        // Go: getExportModifier
        var exportModifier = HasSyntacticModifier(enclosingVarStmt, ModifierFlags.Export) ? factory.NewModifierList([factory.NewToken(Kind.ExportKeyword)]) : null;
        newNodes.Add(newConst(factory.NewIdentifier(name.Text()), typeNode, variableInitializer, exportModifier));
    }

    private string addTypeToVariableLike(Node decl)
    {
        var typeNode = inferType(decl, null);
        if (typeNode == null)
        {
            return "";
        }
        if (decl.Type() != null)
        {
            changeTracker.ReplaceNode(sourceFile, decl.Type(), typeNode);
        }
        else
        {
            changeTracker.TryInsertTypeAnnotation(sourceFile, decl, typeNode);
            // Parenthesize paren-less arrow function parameters (`x => ...`) so the inserted `: T`
            // produces `(x: T) => ...` instead of the invalid `x: T => ...`. Queued after the type
            // annotation so that the `)` edit at param.End() sorts after the annotation insertion.
            if (IsParameterDeclaration(decl) && decl.Parent != null && IsArrowFunction(decl.Parent))
            {
                changeTracker.ParenthesizeArrowParameters(sourceFile, decl.Parent);
            }
        }
        return Diagnostics.Add_annotation_of_type_0.Localize(locale, LanguageServiceUtil.typeToStringForDiag(typeNode, sourceFile, changeTracker));
    }

    // ---- types ----------------------------------------------------------------------------------------------------------

    private Node inferType(Node node, Type variableType)
    {
        mutatedTarget = false;

        // Handle Relative mode first: return typeof X for identifiers
        if (typePrintMode == typePrintMode.Relative)
        {
            return relativeType(node);
        }

        Type t = null;

        if (LanguageServiceUtil.isValueSignatureDeclaration(node))
        {
            var signature = checker.GetSignatureFromDeclaration(node);
            if (signature != null)
            {
                var typePredicate = checker.GetTypePredicateOfSignature(signature);
                if (typePredicate != null)
                {
                    if (typePredicate.Type() == null)
                    {
                        return null;
                    }
                    var predicateFlags = declarationEmitNodeBuilderFlags;
                    if ((typePredicate.Type().Flags() & TypeFlags.UniqueESSymbol) != 0)
                    {
                        predicateFlags |= Flags.AllowUniqueESSymbolType;
                    }
                    return checker.TypePredicateToTypePredicateNode(typePredicate, getEnclosingDeclaration(node), predicateFlags, null);
                }
                t = checker.GetReturnTypeOfSignature(signature);
            }
        }
        else
        {
            t = checker.GetTypeAtLocation(node);
        }

        if (t == null)
        {
            return null;
        }

        // Handle Widened mode: return widened literal type if different
        if (typePrintMode == typePrintMode.Widened)
        {
            t = variableType ?? t;
            var widenedType = checker.GetWidenedLiteralType(t);
            if (checker.IsTypeAssignableTo(widenedType, t))
            {
                return null; // widened type is same, no fix needed
            }
            t = widenedType;
        }

        var flags = declarationEmitNodeBuilderFlags | getExtraFlags(node, t);

        // For parameters that require adding implicit undefined, add it to the type
        if (IsParameterDeclaration(node) && checker.RequiresAddingImplicitUndefined(node))
        {
            t = checker.GetUnionTypeEx([checker.GetUndefinedType(), t], UnionReduction.None);
        }

        return typeToMinimizedReferenceType(t, getEnclosingDeclaration(node), flags);
    }

    private Node getEnclosingDeclaration(Node node) => FindAncestor(node, IsDeclaration) ?? sourceFile.AsNode();

    private static Flags getExtraFlags(Node node, Type t) =>
        (IsVariableDeclaration(node) || IsPropertyDeclaration(node) && HasSyntacticModifier(node, ModifierFlags.Static | ModifierFlags.Readonly)) &&
        (t.Flags() & TypeFlags.UniqueESSymbol) != 0
            ? Flags.AllowUniqueESSymbolType
            : Flags.None;

    /// <summary>createTypeOfFromEntityNameExpression creates a `typeof X` type query node.</summary>
    private Node createTypeOfFromEntityNameExpression(Node node) => factory.NewTypeQueryNode(PrinterUtil.CreateEntityNameFromExpression(factory, node), null);

    /// <summary>
    /// Go: <c>typeFromSpreads</c> with <c>typeFromArraySpreadElements</c> and <c>typeFromObjectSpreadAssignment</c>.
    /// Splits an array or object literal with spread elements into separate const variables, and returns the type composed
    /// of their typeof references: a tuple or an intersection.
    /// </summary>
    private Node typeFromSpreads(Node node, string name)
    {
        bool isArray = IsArrayLiteralExpression(node);
        bool isInConstContext = FindAncestor(node, LanguageServiceUtil.isConstAssertion) != null;
        if (isArray && !isInConstContext)
        {
            return null;
        }
        if (name == "")
        {
            name = "temp";
        }

        List<Node> types = [];
        List<Node> newSpreads = [];
        List<Node> currentVariableProperties = [];

        var statement = FindAncestor(node, IsStatement);

        foreach (var prop in (isArray ? node.AsArrayLiteralExpression().Elements : node.AsObjectLiteralExpression().Properties)?.Nodes ?? [])
        {
            if (isArray ? IsSpreadElement(prop) : IsSpreadAssignment(prop))
            {
                finalizesVariablePart();
                if (IsEntityNameExpression(prop.Expression()))
                {
                    types.Add(createTypeOfFromEntityNameExpression(prop.Expression()));
                    newSpreads.Add(prop);
                }
                else
                {
                    makeSpreadVariable(prop.Expression());
                }
            }
            else
            {
                currentVariableProperties.Add(prop);
            }
        }

        if (newSpreads.Count == 0)
        {
            return null;
        }

        finalizesVariablePart();

        changeTracker.ReplaceNode(sourceFile, node, makeNodeOfKind(newSpreads));
        mutatedTarget = true;

        return isArray
            ? factory.NewTupleTypeNode(factory.NewNodeList(types.ConvertAll(factory.NewRestTypeNode).ToArray()))
            : factory.NewIntersectionTypeNode(factory.NewNodeList(types.ToArray()));

        Node makeNodeOfKind(List<Node> elements) => isArray
            ? factory.NewArrayLiteralExpression(factory.NewNodeList(elements.ToArray()), true)
            : factory.NewObjectLiteralExpression(factory.NewNodeList(elements.ToArray()), true);

        // makeSpreadVariable creates a const variable for a spread expression and adds it to the decomposition.
        void makeSpreadVariable(Node expression)
        {
            var tempName = newOptimisticName(name + "_Part" + (newSpreads.Count + 1).ToString(CultureInfo.InvariantCulture));

            var initializer = factory.DeepCloneNode(expression);
            if (isInConstContext)
            {
                initializer = factory.NewAsExpression(initializer, newConstReference());
            }

            var varStmt = newConst(tempName, null, initializer);
            if (statement != null)
            {
                changeTracker.InsertNodeBefore(sourceFile, statement, varStmt, false, LeadingTriviaOption.None);
            }

            types.Add(createTypeOfFromEntityNameExpression(tempName));
            newSpreads.Add(isArray ? factory.NewSpreadElement(tempName) : factory.NewSpreadAssignment(tempName));
        }

        // finalizesVariablePart finalizes accumulated non-spread properties into a variable.
        void finalizesVariablePart()
        {
            if (currentVariableProperties.Count > 0)
            {
                makeSpreadVariable(makeNodeOfKind(currentVariableProperties));
                currentVariableProperties.Clear();
            }
        }
    }

    /// <summary>
    /// relativeType creates a typeof expression for a node, used in TypePrintMode.Relative.
    /// Instead of spelling out the full type, returns `typeof X` for identifiers.
    /// For object/array literals with spreads, decomposes into separate variables.
    /// </summary>
    private Node relativeType(Node node)
    {
        if (IsParameterDeclaration(node))
        {
            return null;
        }
        if (IsShorthandPropertyAssignment(node))
        {
            return createTypeOfFromEntityNameExpression(node.Name());
        }
        if (IsEntityNameExpression(node))
        {
            return createTypeOfFromEntityNameExpression(node);
        }
        if (LanguageServiceUtil.isConstAssertion(node))
        {
            return relativeType(node.Expression());
        }
        if (IsArrayLiteralExpression(node) || IsObjectLiteralExpression(node))
        {
            var varDecl = FindAncestorKind(node, Kind.VariableDeclaration);
            return typeFromSpreads(node, varDecl != null && IsIdentifier(varDecl.Name()) ? varDecl.Name().Text() : "");
        }
        if (IsVariableDeclaration(node) && node.Initializer() != null)
        {
            return relativeType(node.Initializer());
        }
        if (IsConditionalExpression(node))
        {
            var cond = node.AsConditionalExpression();
            var trueType = relativeType(cond.WhenTrue);
            if (trueType == null)
            {
                return null;
            }
            bool trueMutated = mutatedTarget;
            var falseType = relativeType(cond.WhenFalse);
            if (falseType == null)
            {
                return null;
            }
            mutatedTarget = trueMutated || mutatedTarget;
            return factory.NewUnionTypeNode(factory.NewNodeList([trueType, falseType]));
        }
        return null;
    }

    /// <summary>
    /// typeToMinimizedReferenceType converts a type to a type node, then trims trailing
    /// type arguments that match their defaults. Ported from TS's
    /// services/codefixes/helpers.ts typeToMinimizedReferenceType.
    /// </summary>
    private Node typeToMinimizedReferenceType(Type t, Node enclosingDecl, Flags flags)
    {
        var idToSymbol = new Dictionary<Node, Symbol>();
        // !!! When truncation tracking is supported, check if the type was truncated
        // and return factory.NewKeywordTypeNode(ast.KindAnyKeyword) instead of the truncated node.
        var typeNode = checker.TypeToTypeNodeEx(t, enclosingDecl, flags, InternalFlags.WriteComputedProps, idToSymbol);
        if (typeNode == null)
        {
            return null;
        }
        if (IsTypeReferenceNode(typeNode) && (t.ObjectFlags() & ObjectFlags.Reference) != 0)
        {
            var nodeTypeArgs = typeNode.TypeArguments();
            if (nodeTypeArgs is { Length: > 0 } && checker.GetTypeArguments(t) is { Length: > 0 })
            {
                int cutoff = LanguageServiceUtil.endOfRequiredTypeParameters(checker, t);
                if (cutoff < nodeTypeArgs.Length)
                {
                    // Trim trailing default type arguments
                    var reference = typeNode.AsTypeReferenceNode();
                    typeNode = factory.UpdateTypeReferenceNode(reference, reference.TypeName, factory.NewNodeList(nodeTypeArgs[..cutoff]));
                }
            }
        }
        // Convert import type references (e.g. import("./path").Name) to simple type references
        // and collect symbols that need to be imported
        var (referenceTypeNode, importableSymbols) = AutoImportUtil.TryGetAutoImportableReferenceFromTypeNode(typeNode, idToSymbol);
        if (referenceTypeNode != null)
        {
            typeNode = referenceTypeNode;
            symbolsToImport.AddRange(importableSymbols);
        }
        return typeNode;
    }

    // ---- imports --------------------------------------------------------------------------------------------------------

    public void addSymbolsToExistingImports()
    {
        foreach (var sym in symbolsToImport)
        {
            addSymbolToExistingImport(sym);
        }
    }

    /// <summary>
    /// addSymbolToExistingImport finds the existing import declaration for the symbol's module
    /// and adds the symbol name to the named imports.
    /// </summary>
    private void addSymbolToExistingImport(Symbol sym)
    {
        var moduleSymbol = sym?.Parent();
        if (moduleSymbol == null)
        {
            return;
        }

        // Walk the source file's import declarations to find the one importing from the same module
        foreach (var stmt in sourceFile.Statements.Nodes)
        {
            if (!IsImportDeclaration(stmt))
            {
                continue;
            }
            var importDecl = stmt.AsImportDeclaration();
            if (importDecl.ImportClause == null)
            {
                continue;
            }

            // Check if this import is from the same module
            var importModuleSymbol = checker.GetSymbolAtLocation(importDecl.ModuleSpecifier);
            if (importModuleSymbol == null || checker.GetMergedSymbol(importModuleSymbol) != checker.GetMergedSymbol(moduleSymbol))
            {
                continue;
            }

            // Found the matching import - add the symbol to named imports
            var importClause = importDecl.ImportClause.AsImportClause();
            if (importClause.NamedBindings != null && IsNamedImports(importClause.NamedBindings))
            {
                // Add to existing named imports
                var newSpecifier = factory.NewImportSpecifier(false, null, factory.NewIdentifier(sym.Name()));
                var newNamedImports = factory.NewNamedImports(factory.NewNodeList([.. importClause.NamedBindings.AsNamedImports().Elements.Nodes, newSpecifier]));
                var newImportClause = factory.UpdateImportClause(importClause, importClause.PhaseModifier, importClause.Name(), newNamedImports);
                var newImportDecl = factory.UpdateImportDeclaration(importDecl, importDecl.Modifiers(), newImportClause, importDecl.ModuleSpecifier, importDecl.Attributes);
                changeTracker.ReplaceNode(sourceFile, stmt, newImportDecl);
            }
            return;
        }
    }
}
