// Ported from TypeScript v7.1.2: tsc/internal/ls/codeactions_fixclassincorrectlyimplementsinterface.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.Change;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    private const string fixClassIncorrectlyImplementsInterfaceFixID = "fixClassIncorrectlyImplementsInterface";

    private static readonly int[] fixClassIncorrectlyImplementsInterfaceErrorCodes =
    [
        Diagnostics.Class_0_incorrectly_implements_interface_1.Code(),
        Diagnostics.Class_0_incorrectly_implements_class_1_Did_you_mean_to_extend_1_and_inherit_its_members_as_a_subclass.Code(),
    ];

    private static readonly CodeFixProvider FixClassIncorrectlyImplementsInterfaceProvider = new()
    {
        ErrorCodes = fixClassIncorrectlyImplementsInterfaceErrorCodes,
        GetCodeActions = getCodeActionsToFixClassIncorrectlyImplementsInterface,
        FixIds = [fixClassIncorrectlyImplementsInterfaceFixID],
        GetAllCodeActions = getAllCodeActionsToFixClassIncorrectlyImplementsInterface,
    };

    private static (List<LsCodeAction> actions, Exception err) getCodeActionsToFixClassIncorrectlyImplementsInterface(Context context, CodeFixContext fixContext)
    {
        var classDeclaration = getClass(fixContext.SourceFile, fixContext.Span);
        if (classDeclaration == null)
        {
            return (null, null);
        }

        var locale = LocaleUtil.FromContext(context);

        var (typeChecker, done) = fixContext.Program.GetTypeCheckerForFile(context, fixContext.SourceFile);
        try
        {
            List<LsCodeAction> actions = [];
            foreach (var implementedTypeNode in GetImplementsHeritageClauseElements(classDeclaration) ?? [])
            {
                var changeTracker = newChangeTracker(context, fixContext);
                var (importAdder, err) = createImportAdder(context, fixContext, typeChecker);
                if (err != null)
                {
                    return (null, err);
                }

                addChanges(context, fixContext, changeTracker, importAdder, typeChecker, classDeclaration, implementedTypeNode);
                var changes = getChanges(changeTracker, importAdder, fixContext.SourceFile);
                if (changes.Length == 0)
                {
                    continue;
                }

                actions.Add(new LsCodeAction
                {
                    Description = Diagnostics.Implement_interface_0.Localize(locale, ScannerUtil.GetTextOfNode(implementedTypeNode)),
                    Changes = changes,
                    FixID = fixClassIncorrectlyImplementsInterfaceFixID,
                    FixAllDescription = Diagnostics.Implement_all_unimplemented_interfaces.Localize(locale),
                });
            }
            return (actions, null);
        }
        finally
        {
            done();
        }
    }

    private static (CombinedCodeActions actions, Exception err) getAllCodeActionsToFixClassIncorrectlyImplementsInterface(Context context, CodeFixContext fixContext)
    {
        var allDiags = getAllDiagnostics(context, fixContext.Program, fixContext.SourceFile);

        var (typeChecker, done) = fixContext.Program.GetTypeCheckerForFile(context, fixContext.SourceFile);
        try
        {
            var changeTracker = newChangeTracker(context, fixContext);
            var (importAdder, err) = createImportAdder(context, fixContext, typeChecker);
            if (err != null)
            {
                return (null, err);
            }

            var seenClassDeclarations = new HashSet<Node>();
            foreach (var diag in allDiags)
            {
                if (!isFixableDiagnostic(diag, fixClassIncorrectlyImplementsInterfaceErrorCodes))
                {
                    continue;
                }
                var classDeclaration = getClass(fixContext.SourceFile, diag.Loc());
                if (classDeclaration == null || !seenClassDeclarations.Add(classDeclaration))
                {
                    continue;
                }
                foreach (var implementedTypeNode in GetImplementsHeritageClauseElements(classDeclaration) ?? [])
                {
                    addChanges(context, fixContext, changeTracker, importAdder, typeChecker, classDeclaration, implementedTypeNode);
                }
            }

            var changes = getChanges(changeTracker, importAdder, fixContext.SourceFile);
            return changes.Length == 0
                ? (null, null)
                : (new CombinedCodeActions(Diagnostics.Implement_all_unimplemented_interfaces.Localize(LocaleUtil.FromContext(context)), changes), null);
        }
        finally
        {
            done();
        }
    }

    private static Tracker newChangeTracker(Context context, CodeFixContext fixContext) =>
        new(context, fixContext.Program.Options(), fixContext.LS.FormatOptions(), fixContext.LS.converters);

    private static void addChanges(
        Context context,
        CodeFixContext fixContext,
        Tracker changeTracker,
        ImportAdder importAdder,
        Checker typeChecker,
        Node classDeclaration,
        Node implementedTypeNode)
    {
        var missingMemberFixer = new missingMemberFixer(changeTracker, fixContext.Program, typeChecker, fixContext.LS.UserPreferences(), importAdder, LocaleUtil.FromContext(context));
        var constructor = getConstructor(classDeclaration);
        var implementedType = typeChecker.GetTypeAtLocation(implementedTypeNode);
        var classType = typeChecker.GetTypeAtLocation(classDeclaration);

        if (typeChecker.GetNumberIndexType(classType) == null)
        {
            insert(missingMemberFixer.createIndexSignatureDeclarationFromType(classDeclaration, implementedType, typeChecker.GetNumberType()));
        }

        if (typeChecker.GetStringIndexType(classType) == null)
        {
            insert(missingMemberFixer.createIndexSignatureDeclarationFromType(classDeclaration, implementedType, typeChecker.GetStringType()));
        }

        foreach (var member in getMissingMembers(typeChecker, classDeclaration, implementedType))
        {
            foreach (var memberNode in missingMemberFixer.createMemberFromSymbol(member, classDeclaration, fixContext.SourceFile, null /*body*/, preserveOptionalFlags.All, false /*abstract*/))
            {
                insert(memberNode);
            }
        }

        // Go: insertInterfaceMemberNode
        void insert(Node member)
        {
            if (member == null)
            {
                return;
            }
            if (constructor == null)
            {
                changeTracker.InsertMemberAtStart(fixContext.SourceFile, classDeclaration, member);
            }
            else
            {
                changeTracker.InsertNodeAfter(fixContext.SourceFile, constructor, member);
            }
        }
    }

    private static TextEdit[] getChanges(Tracker changeTracker, ImportAdder importAdder, SourceFile sourceFile)
    {
        var (changes, unmappable) = changeTracker.GetChanges();
        if (unmappable is { Length: > 0 })
        {
            return [];
        }
        var fileChanges = changes.GetValueOrDefault(sourceFile.OriginalFileName()) ?? [];
        return importAdder != null && importAdder.HasFixes() ? [.. fileChanges, .. importAdder.Edits()] : fileChanges;
    }

    private static Node getClass(SourceFile sourceFile, TextRange span)
    {
        var token = AstNavUtil.GetTokenAtPosition(sourceFile, span.Pos);
        return token == null ? null : GetContainingClass(token);
    }

    private static Node getConstructor(Node classDeclaration)
    {
        foreach (var member in classDeclaration.MemberList()?.Nodes ?? [])
        {
            if (member != null && IsConstructorDeclaration(member))
            {
                return member;
            }
        }
        return null;
    }

    private static List<Symbol> getMissingMembers(Checker typeChecker, Node classDeclaration, TsSharp.Checking.Type implementedType)
    {
        // The names of members that the class has, inherits, or already gets.
        var seenMembers = getInheritedMembers(typeChecker, classDeclaration);
        var classMembers = classDeclaration.Symbol()?.Members();

        List<Symbol> missingMembers = [];
        foreach (var symbol in typeChecker.GetPropertiesOfType(implementedType) ?? [])
        {
            if (symbol == null || classMembers?.Get(symbol.Name()) != null || seenMembers.Contains(symbol.Name()))
            {
                continue;
            }
            if ((CheckerUtil.GetDeclarationModifierFlagsFromSymbol(symbol) & ModifierFlags.Private) == 0)
            {
                seenMembers.Add(symbol.Name());
                missingMembers.Add(symbol);
            }
        }
        return missingMembers;
    }

    private static HashSet<string> getInheritedMembers(Checker typeChecker, Node classDeclaration)
    {
        HashSet<string> inheritedMembers = [];
        var typeNode = GetClassExtendsHeritageElement(classDeclaration);
        var baseType = typeNode == null ? null : typeChecker.GetTypeAtLocation(typeNode);
        if (baseType == null)
        {
            return inheritedMembers;
        }

        foreach (var symbol in typeChecker.GetPropertiesOfType(baseType) ?? [])
        {
            if (symbol != null && (CheckerUtil.GetDeclarationModifierFlagsFromSymbol(symbol) & ModifierFlags.Private) == 0)
            {
                inheritedMembers.Add(symbol.Name());
            }
        }
        return inheritedMembers;
    }

    private static (ImportAdder importAdder, Exception err) createImportAdder(Context context, CodeFixContext fixContext, Checker typeChecker)
    {
        var (view, err) = fixContext.LS.getPreparedAutoImportView(fixContext.SourceFile, typeChecker);
        return err != null
            ? (null, err)
            : (AutoImportUtil.NewImportAdder(context, typeChecker, view, fixContext.LS.FormatOptions(), fixContext.LS.converters, fixContext.LS.UserPreferences()), null);
    }
}
