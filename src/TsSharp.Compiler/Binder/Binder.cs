// Ported from TypeScript v7.1.2: tsc/internal/binder/binder.go (lines 1-1561: state, declarations, symbols, strict mode checks)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// binder.go is split into partial files in Go order: Binder.cs and Binder.Flow.cs (bindContainer onwards).
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using static TsSharp.Ast.AstUtil;
using static TsSharp.Binding.BinderUtil;
using static TsSharp.Scanning.ScannerUtil;

namespace TsSharp.Binding;

[Flags]
public enum ContainerFlags : int
{
    // The current node is not a container, and no container manipulation should happen before
    // recursing into it.
    None = 0,
    // The current node is a container.  It should be set as the current container (and block-
    // container) before recursing into it.  The current node does not have locals.  Examples:
    //
    //      Classes, ObjectLiterals, TypeLiterals, Interfaces...
    IsContainer = 1 << 0,
    // The current node is a block-scoped-container.  It should be set as the current block-
    // container before recursing into it.  Examples:
    //
    //      Blocks (when not parented by functions), Catch clauses, For/For-in/For-of statements...
    IsBlockScopedContainer = 1 << 1,
    // The current node is the container of a control flow path. The current control flow should
    // be saved and restored, and a new control flow initialized within the container.
    IsControlFlowContainer = 1 << 2,
    IsFunctionLike = 1 << 3,
    IsFunctionExpression = 1 << 4,
    HasLocals = 1 << 5,
    IsInterface = 1 << 6,
    IsObjectLiteralOrClassExpressionMethodOrAccessor = 1 << 7,
    IsThisContainer = 1 << 8,
    PropagatesThisKeyword = 1 << 9,
}

public struct ExpandoAssignmentInfo
{
    internal Node node;
    internal Node container;
    internal Node blockScopeContainer;
}

public sealed partial class Binder
{
    internal SourceFile file;
    internal Visitor bindFunc;
    internal FlowNode unreachableFlow;

    internal Node container;
    internal Node thisContainer;
    internal Node blockScopeContainer;
    internal Node lastContainer;
    internal FlowNode currentFlow;
    internal FlowNode currentBreakTarget;
    internal FlowNode currentContinueTarget;
    internal FlowNode currentReturnTarget;
    internal FlowNode currentTrueTarget;
    internal FlowNode currentFalseTarget;
    internal FlowNode currentExceptionTarget;
    internal FlowNode preSwitchCaseFlow;
    internal ActiveLabel activeLabelList;
    internal NodeFlags emitFlags;
    internal bool seenThisKeyword;
    internal bool hasExplicitReturn;
    internal bool hasFlowEffects;
    internal bool inAssignmentPattern;
    internal bool seenParseError;
    internal int symbolCount;
    internal HashSet<Symbol> notConstEnumOnlyModules;
    internal SymbolExtraArena symbolExtraArena = new();
    internal List<ExpandoAssignmentInfo> expandoAssignments;
    // PERF: Go appends each diagnostic to the file's slice (SetBindDiagnostics(append(...))); the binder collects them
    // in a list and publishes the same sequence when binding finishes (nothing reads them while binding).
    internal List<Diagnostic> bindDiagnostics;
    internal List<PatternAmbientModule> patternAmbientModules;

    internal bool seenCommonJSModuleIndicator;

    private Binder()
    {
        bindFunc = bind; // Allocate closure once
    }

    internal static Binder create() => new();
}

public sealed class ActiveLabel
{
    internal ActiveLabel next;
    internal FlowNode breakTarget;
    internal FlowNode continueTarget;
    internal string name;
    internal bool referenced;

    public FlowNode BreakTarget() => breakTarget;

    public FlowNode ContinueTarget() => continueTarget;
}

public static partial class BinderUtil
{
    /// <param name="inParts">C#-only: whether several threads may bind a large file.</param>
    public static void BindSourceFile(SourceFile file, bool inParts = false)
    {
        // This is constructed this way to make the compiler "out-line" the function,
        // avoiding most work in the common case where the file has already been bound.
        if (!file.IsBound())
        {
            bindSourceFile(file, inParts);
        }
    }

    // PERF: Go keeps binders in a sync.Pool; a binder is cheap to allocate, so each bind gets a fresh one.
    internal static Binder getBinder() => Binder.create();

    internal static void bindSourceFile(SourceFile file, bool inParts)
    {
        file.BindOnce(() =>
        {
            var b = getBinder();
            b.file = file;
            b.unreachableFlow = b.newFlowNode(FlowFlags.Unreachable);
            if (inParts)
            {
                b.parts = BindParts.Create(b);
            }
            try
            {
                try
                {
                    b.bind(file.AsNode());
                }
                finally
                {
                    b.parts?.Wait();
                }
                b.parts?.Join();
                b.bindDeferredExpandoAssignments();
                file.PatternAmbientModules = b.patternAmbientModules;
                file.SymbolCount = b.symbolCount;
            }
            finally
            {
                if (b.bindDiagnostics != null)
                {
                    file.SetBindDiagnostics(b.bindDiagnostics.ToArray());
                }
            }
        });
    }

    public static string GetSymbolNameForPrivateIdentifier(Symbol containingClassSymbol, string description) =>
        InternalSymbolNamePrefix + "#" + unchecked((long)GetSymbolId(containingClassSymbol)).ToString(CultureInfo.InvariantCulture) + "@" + description;

    // Should be called only on prologue directives (ast.IsPrologueDirective(node) should be true)
    internal static bool isUseStrictPrologueDirective(SourceFile sourceFile, Node node)
    {
        var nodeText = GetSourceTextOfNodeFromSourceFile(sourceFile, node.Expression(), false /*includeTrivia*/);
        // Note: the node text must be exactly "use strict" or 'use strict'.  It is not ok for the
        // string to contain unicode escapes (as per ES5).
        return nodeText == "\"use strict\"" || nodeText == "'use strict'";
    }

    public static Node FindUseStrictPrologue(SourceFile sourceFile, Node[] statements)
    {
        if (statements != null)
        {
            foreach (var statement in statements)
            {
                if (IsPrologueDirective(statement))
                {
                    if (isUseStrictPrologueDirective(sourceFile, statement))
                    {
                        return statement;
                    }
                }
                else
                {
                    return null;
                }
            }
        }
        return null;
    }

    internal static bool isEvalOrArgumentsIdentifier(Node node)
    {
        if (IsIdentifier(node))
        {
            var text = node.Text();
            return text == "eval" || text == "arguments";
        }
        return false;
    }
}

public sealed partial class Binder
{
    internal Symbol newSymbol(SymbolFlags flags, string name)
    {
        symbolCount++;
        // PERF: Go allocates from a core.Arena.
        var result = NewSymbol();
        result.SetFlags(flags);
        result.SetName(name);
        return result;
    }

    /**
     * Declares a Symbol for the node and adds it to symbols. Reports errors for conflicting identifier names.
     * @param symbolTable - The symbol table which node will be added to.
     * @param parent - node's parent declaration.
     * @param node - The declaration to be added to the symbol table
     * @param includes - The SymbolFlags that node has in addition to its declaration type (eg: export, ambient, etc.)
     * @param excludes - The flags which node cannot be declared alongside in a symbol table. Used to report forbidden declarations.
     */
    internal Symbol declareSymbol(SymbolTable symbolTable, Symbol parent, Node node, SymbolFlags includes, SymbolFlags excludes) =>
        declareSymbolEx(symbolTable, parent, node, includes, excludes, false /*isReplaceableByMethod*/, false /*isComputedName*/);

    internal Symbol declareSymbolEx(SymbolTable symbolTable, Symbol parent, Node node, SymbolFlags includes, SymbolFlags excludes, bool isReplaceableByMethod, bool isComputedName)
    {
        Debug.Assert(isComputedName || !HasDynamicName(node));
        var isDefaultExport = HasSyntacticModifier(node, ModifierFlags.Default) || IsExportSpecifier(node) && ModuleExportNameIsDefault(node.AsExportSpecifier().Name());
        // The exported symbol for an export default function/class node is always named "default"
        string name;
        if (isComputedName)
        {
            name = InternalSymbolNameComputed;
        }
        else if (isDefaultExport && parent != null)
        {
            name = InternalSymbolNameDefault;
        }
        else
        {
            name = getDeclarationName(node);
        }
        Symbol symbol;
        if (name == InternalSymbolNameMissing)
        {
            symbol = newSymbol(SymbolFlags.None, InternalSymbolNameMissing);
        }
        else
        {
            // Check and see if the symbol table already has a symbol with this name.  If not,
            // create a new symbol with this name and add it to the table.  Note that we don't
            // give the new symbol any flags *yet*.  This ensures that it will not conflict
            // with the 'excludes' flags we pass in.
            //
            // If we do get an existing symbol, see if it conflicts with the new symbol we're
            // creating.  For example, a 'var' symbol and a 'class' symbol will conflict within
            // the same symbol table.  If we have a conflict, report the issue on each
            // declaration we have for this symbol, and then create a new symbol for this
            // declaration.
            //
            // Note that when properties declared in Javascript constructors
            // (marked by isReplaceableByMethod) conflict with another symbol, the property loses.
            // Always. This allows the common Javascript pattern of overwriting a prototype method
            // with an bound instance method of the same type: `this.method = this.method.bind(this)`
            //
            // If we created a new symbol, either because we didn't have a symbol with this name
            // in the symbol table, or we conflicted with an existing symbol, then just add this
            // node as the sole declaration of the new symbol.
            //
            // Otherwise, we'll be merging into a compatible existing symbol (for example when
            // you have multiple 'vars' with the same name in the same container).  In this case
            // just add this node into the declarations list of the symbol.
            symbol = symbolTable.Get(name);
            if (symbol == null)
            {
                symbol = newSymbol(SymbolFlags.None, name);
                symbolTable.Set(name, symbol);
                if (isReplaceableByMethod)
                {
                    symbol.SetFlags(symbol.Flags() | SymbolFlags.ReplaceableByMethod);
                }
            }
            else if (isReplaceableByMethod && (symbol.Flags() & SymbolFlags.ReplaceableByMethod) == 0)
            {
                // A symbol already exists, so don't add this as a declaration.
                return symbol;
            }
            else if ((symbol.Flags() & excludes) != 0)
            {
                if ((symbol.Flags() & SymbolFlags.ReplaceableByMethod) != 0)
                {
                    // Javascript constructor-declared symbols can be discarded in favor of
                    // prototype symbols like methods.
                    symbol = newSymbol(SymbolFlags.None, name);
                    symbolTable.Set(name, symbol);
                }
                else if (!((includes & SymbolFlags.Variable) != 0 && (symbol.Flags() & SymbolFlags.Assignment) != 0 ||
                    (includes & SymbolFlags.Assignment) != 0 && (symbol.Flags() & SymbolFlags.Variable) != 0))
                {
                    // Assignment declarations are allowed to merge with variables, no matter what other flags they have.
                    // Report errors every position with duplicate declaration
                    // Report errors on previous encountered declarations
                    Message message;
                    if ((symbol.Flags() & SymbolFlags.BlockScopedVariable) != 0)
                    {
                        message = Diagnostics.Cannot_redeclare_block_scoped_variable_0;
                    }
                    else
                    {
                        message = Diagnostics.Duplicate_identifier_0;
                    }
                    var messageNeedsName = true;
                    if ((symbol.Flags() & SymbolFlags.Enum) != 0 || (includes & SymbolFlags.Enum) != 0)
                    {
                        message = Diagnostics.Enum_declarations_can_only_merge_with_namespace_or_other_enum_declarations;
                        messageNeedsName = false;
                    }
                    var multipleDefaultExports = false;
                    if (len(symbol.Declarations()) != 0)
                    {
                        // If the current node is a default export of some sort, then check if
                        // there are any other default exports that we need to error on.
                        // We'll know whether we have other default exports depending on if `symbol` already has a declaration list set.
                        if (isDefaultExport)
                        {
                            message = Diagnostics.A_module_cannot_have_multiple_default_exports;
                            messageNeedsName = false;
                            multipleDefaultExports = true;
                        }
                        else
                        {
                            // This is to properly report an error in the case "export default { }" is after export default of class declaration or function declaration.
                            // Error on multiple export default in the following case:
                            // 1. multiple export default of class declaration or function declaration by checking NodeFlags.Default
                            // 2. multiple export default of export assignment. This one doesn't have NodeFlags.Default on (as export default doesn't considered as modifiers)
                            if (len(symbol.Declarations()) != 0 && IsExportAssignment(node) && !node.AsExportAssignment().IsExportEquals)
                            {
                                message = Diagnostics.A_module_cannot_have_multiple_default_exports;
                                messageNeedsName = false;
                                multipleDefaultExports = true;
                            }
                        }
                    }
                    var declarationName = GetNameOfDeclaration(node);
                    if (declarationName == null)
                    {
                        declarationName = node;
                    }
                    Diagnostic diag;
                    if (messageNeedsName)
                    {
                        diag = createDiagnosticForNode(declarationName, message, getDisplayName(node));
                    }
                    else
                    {
                        diag = createDiagnosticForNode(declarationName, message);
                    }
                    if (IsTypeAliasDeclaration(node) && NodeIsMissing(node.Type()) && HasSyntacticModifier(node, ModifierFlags.Export) && (symbol.Flags() & (SymbolFlags.Alias | SymbolFlags.Type | SymbolFlags.Namespace)) != 0)
                    {
                        // export type T; - may have meant export type { T }?
                        diag.AddRelatedInfo(createDiagnosticForNode(node, Diagnostics.Did_you_mean_0, "export type { " + node.AsTypeAliasDeclaration().Name().Text() + " }"));
                    }
                    var declarations = symbol.Declarations();
                    for (var index = 0; index < len(declarations); index++)
                    {
                        var declaration = declarations[index];
                        var decl = GetNameOfDeclaration(declaration);
                        if (decl == null)
                        {
                            decl = declaration;
                        }
                        Diagnostic d;
                        if (messageNeedsName)
                        {
                            d = createDiagnosticForNode(decl, message, getDisplayName(declaration));
                        }
                        else
                        {
                            d = createDiagnosticForNode(decl, message);
                        }
                        if (multipleDefaultExports)
                        {
                            d.AddRelatedInfo(createDiagnosticForNode(declarationName, index == 0 ? Diagnostics.Another_export_default_is_here : Diagnostics.X_and_here));
                        }
                        addDiagnostic(d);
                        if (multipleDefaultExports)
                        {
                            diag.AddRelatedInfo(createDiagnosticForNode(decl, Diagnostics.The_first_export_default_is_here));
                        }
                    }
                    addDiagnostic(diag);
                    // When get or set accessor conflicts with a non-accessor or an accessor of a different kind, we mark
                    // the symbol as a full accessor such that all subsequent declarations are considered conflicting. This
                    // for example ensures that a get accessor followed by a non-accessor followed by a set accessor with the
                    // same name are all marked as duplicates.
                    if ((symbol.Flags() & SymbolFlags.Accessor) != 0 && (symbol.Flags() & SymbolFlags.Accessor) != (includes & SymbolFlags.Accessor))
                    {
                        symbol.SetFlags(symbol.Flags() | SymbolFlags.Accessor);
                    }
                    symbol = newSymbol(SymbolFlags.None, name);
                }
            }
        }
        addDeclarationToSymbol(symbol, node, includes);
        if (symbol.Parent() == null)
        {
            symbol.SetParent(parent);
        }
        else if (symbol.Parent() != parent)
        {
            throw new InvalidOperationException("Existing symbol parent should match new one");
        }
        return symbol;
    }

    // Should not be called on a declaration with a computed property name,
    // unless it is a well known Symbol.
    internal string getDeclarationName(Node node)
    {
        if (IsExportAssignment(node))
        {
            return node.AsExportAssignment().IsExportEquals ? InternalSymbolNameExportEquals : InternalSymbolNameDefault;
        }
        var name = GetNameOfDeclaration(node);
        if (name != null)
        {
            if (IsAmbientModule(node))
            {
                var moduleName = name.Text();
                if (IsGlobalScopeAugmentation(node))
                {
                    return InternalSymbolNameGlobal;
                }
                var pattern = CoreUtil.TryParsePattern(moduleName);
                if (pattern.IsValid() && pattern.StarIndex >= 0)
                {
                    var attributes = node.AsModuleDeclaration().Attributes;
                    if (attributes != null)
                    {
                        return InternalSymbolNamePrefix + "\"" + moduleName + "\"pattern@" + GetNodeId(attributes).ToString(CultureInfo.InvariantCulture);
                    }
                }
                return "\"" + moduleName + "\"";
            }
            if (IsPrivateIdentifier(name))
            {
                // containingClass exists because private names only allowed inside classes
                var containingClass = GetContainingClass(node);
                if (containingClass == null)
                {
                    // we can get here in cases where there is already a parse error.
                    return InternalSymbolNameMissing;
                }
                return GetSymbolNameForPrivateIdentifier(containingClass.Symbol(), name.Text());
            }
            if (IsPropertyNameLiteral(name) || IsJsxNamespacedName(name))
            {
                return name.Text();
            }
            if (IsComputedPropertyName(name))
            {
                var nameExpression = name.Expression();
                // treat computed property names where expression is string/numeric literal as just string/numeric literal
                if (IsStringOrNumericLiteralLike(nameExpression))
                {
                    return nameExpression.Text();
                }
                if (IsSignedNumericLiteral(nameExpression))
                {
                    var unaryExpression = nameExpression.AsPrefixUnaryExpression();
                    return TokenToString(unaryExpression.Operator) + unaryExpression.Operand.Text();
                }
                throw new InvalidOperationException("Only computed properties with literal names have declaration names");
            }
            return InternalSymbolNameMissing;
        }
        switch (node.Kind)
        {
            case Kind.Constructor:
                return InternalSymbolNameConstructor;
            case Kind.FunctionType:
            case Kind.CallSignature:
                return InternalSymbolNameCall;
            case Kind.ConstructorType:
            case Kind.ConstructSignature:
                return InternalSymbolNameNew;
            case Kind.IndexSignature:
                return InternalSymbolNameIndex;
            case Kind.ExportDeclaration:
                return InternalSymbolNameExportStar;
            case Kind.SourceFile:
            case Kind.BinaryExpression:
                return InternalSymbolNameExportEquals;
        }
        return InternalSymbolNameMissing;
    }

    internal string getDisplayName(Node node)
    {
        var nameNode = node.Name();
        if (nameNode != null)
        {
            return DeclarationNameToString(nameNode);
        }
        var name = getDeclarationName(node);
        if (name != InternalSymbolNameMissing)
        {
            return name;
        }
        return "(Missing)";
    }

    internal Symbol declareModuleMember(Node node, SymbolFlags symbolFlags, SymbolFlags symbolExcludes)
    {
        var container = this.container;
        var hasExportModifier = (GetCombinedModifierFlags(node) & ModifierFlags.Export) != 0 || IsImplicitlyExportedJSDocDeclaration(node);
        if ((symbolFlags & SymbolFlags.Alias) != 0)
        {
            if (node.Kind == Kind.ExportSpecifier || (node.Kind == Kind.ImportEqualsDeclaration && hasExportModifier))
            {
                return declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), node, symbolFlags, symbolExcludes);
            }
            return declareSymbol(GetLocals(container), null /*parent*/, node, symbolFlags, symbolExcludes);
        }
        // Exported module members are given 2 symbols: A local symbol that is classified with an ExportValue flag,
        // and an associated export symbol with all the correct flags set on it. There are 2 main reasons:
        //
        //   1. We treat locals and exports of the same name as mutually exclusive within a container.
        //      That means the binder will issue a Duplicate Identifier error if you mix locals and exports
        //      with the same name in the same container.
        //      TODO: Make this a more specific error and decouple it from the exclusion logic.
        //   2. When we checkIdentifier in the checker, we set its resolved symbol to the local symbol,
        //      but return the export symbol (by calling getExportSymbolOfValueSymbolIfExported). That way
        //      when the emitter comes back to it, it knows not to qualify the name if it was found in a containing scope.
        //
        // NOTE: Nested ambient modules always should go to to 'locals' table to prevent their automatic merge
        //       during global merging in the checker. Why? The only case when ambient module is permitted inside another module is module augmentation
        //       and this case is specially handled. Module augmentations should only be merged with original module definition
        //       and should never be merged directly with other augmentation, and the latter case would be possible if automatic merge is allowed.
        if (!IsAmbientModule(node) && (hasExportModifier || (container.Flags & NodeFlags.ExportContext) != 0))
        {
            if (!IsLocalsContainer(container) || (HasSyntacticModifier(node, ModifierFlags.Default) && getDeclarationName(node) == InternalSymbolNameMissing))
            {
                return declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), node, symbolFlags, symbolExcludes);
                // No local symbol for an unnamed default!
            }
            var exportKind = SymbolFlags.None;
            if ((symbolFlags & SymbolFlags.Value) != 0)
            {
                exportKind = SymbolFlags.ExportValue;
            }
            var local = declareSymbol(GetLocals(container), null /*parent*/, node, exportKind, symbolExcludes);
            local.SetExportSymbol(declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), node, symbolFlags, symbolExcludes), symbolExtraArena);
            node.ExportableData().LocalSymbol = local;
            return local;
        }
        return declareSymbol(GetLocals(container), null /*parent*/, node, symbolFlags, symbolExcludes);
    }

    internal Symbol declareClassMember(Node node, SymbolFlags symbolFlags, SymbolFlags symbolExcludes)
    {
        if (IsStatic(node))
        {
            return declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), node, symbolFlags, symbolExcludes);
        }
        return declareSymbol(GetMembers(container.Symbol(), symbolExtraArena), container.Symbol(), node, symbolFlags, symbolExcludes);
    }

    internal Symbol declareSourceFileMember(Node node, SymbolFlags symbolFlags, SymbolFlags symbolExcludes)
    {
        if (IsExternalModule(file))
        {
            return declareModuleMember(node, symbolFlags, symbolExcludes);
        }
        return declareSymbol(GetLocals(file.AsNode()), null /*parent*/, node, symbolFlags, symbolExcludes);
    }

    internal Symbol declareSymbolAndAddToSymbolTable(Node node, SymbolFlags symbolFlags, SymbolFlags symbolExcludes)
    {
        switch (container.Kind)
        {
            case Kind.ModuleDeclaration:
                return declareModuleMember(node, symbolFlags, symbolExcludes);
            case Kind.SourceFile:
                return declareSourceFileMember(node, symbolFlags, symbolExcludes);
            case Kind.ClassExpression:
            case Kind.ClassDeclaration:
                return declareClassMember(node, symbolFlags, symbolExcludes);
            case Kind.EnumDeclaration:
                return declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), node, symbolFlags, symbolExcludes);
            case Kind.TypeLiteral:
            case Kind.ObjectLiteralExpression:
            case Kind.InterfaceDeclaration:
            case Kind.JsxAttributes:
                return declareSymbol(GetMembers(container.Symbol(), symbolExtraArena), container.Symbol(), node, symbolFlags, symbolExcludes);
            case Kind.FunctionType:
            case Kind.ConstructorType:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.IndexSignature:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.ClassStaticBlockDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.MappedType:
                return declareSymbol(GetLocals(container), null /*parent*/, node, symbolFlags, symbolExcludes);
        }
        throw new InvalidOperationException("Unhandled case in declareSymbolAndAddToSymbolTable");
    }

    internal FlowNode newFlowNode(FlowFlags flags)
    {
        // PERF: Go allocates from a core.Arena.
        var result = new FlowNode();
        result.Flags = flags;
        return result;
    }

    internal FlowNode newFlowNodeEx(FlowFlags flags, Node node, FlowNode antecedent)
    {
        var result = newFlowNode(flags);
        result.Node = node;
        result.Antecedent = antecedent;
        return result;
    }

    internal FlowNode createLoopLabel() => newFlowNode(FlowFlags.LoopLabel);

    internal FlowNode createBranchLabel() => newFlowNode(FlowFlags.BranchLabel);

    internal FlowNode createReduceLabel(FlowNode target, FlowList antecedents, FlowNode antecedent) =>
        newFlowNodeEx(FlowFlags.ReduceLabel, NewFlowReduceLabelData(target, antecedents), antecedent);

    internal FlowNode createFlowCondition(FlowFlags flags, FlowNode antecedent, Node expression)
    {
        if ((antecedent.Flags & FlowFlags.Unreachable) != 0)
        {
            return antecedent;
        }
        if (expression == null)
        {
            if ((flags & FlowFlags.TrueCondition) != 0)
            {
                return antecedent;
            }
            return unreachableFlow;
        }
        if ((expression.Kind == Kind.TrueKeyword && (flags & FlowFlags.FalseCondition) != 0 || expression.Kind == Kind.FalseKeyword && (flags & FlowFlags.TrueCondition) != 0) && !IsExpressionOfOptionalChainRoot(expression) && !IsNullishCoalesce(expression.Parent))
        {
            return unreachableFlow;
        }
        if (!isNarrowingExpression(expression))
        {
            return antecedent;
        }
        setFlowNodeReferenced(antecedent);
        return newFlowNodeEx(flags, expression, antecedent);
    }

    internal FlowNode createFlowMutation(FlowFlags flags, FlowNode antecedent, Node node)
    {
        setFlowNodeReferenced(antecedent);
        hasFlowEffects = true;
        var result = newFlowNodeEx(flags, node, antecedent);
        if (currentExceptionTarget != null)
        {
            addAntecedent(currentExceptionTarget, result);
        }
        return result;
    }

    internal FlowNode createFlowSwitchClause(FlowNode antecedent, Node switchStatement, int clauseStart, int clauseEnd)
    {
        setFlowNodeReferenced(antecedent);
        return newFlowNodeEx(FlowFlags.SwitchClause, NewFlowSwitchClauseData(switchStatement, clauseStart, clauseEnd), antecedent);
    }

    internal FlowNode createFlowCall(FlowNode antecedent, Node node)
    {
        setFlowNodeReferenced(antecedent);
        hasFlowEffects = true;
        return newFlowNodeEx(FlowFlags.Call, node, antecedent);
    }

    internal FlowList newFlowList(FlowNode head, FlowList tail)
    {
        // PERF: Go allocates from a core.Arena.
        var result = new FlowList();
        result.Flow = head;
        result.Next = tail;
        return result;
    }

    internal FlowList combineFlowLists(FlowList head, FlowList tail)
    {
        if (head == null)
        {
            return tail;
        }
        return newFlowList(head.Flow, combineFlowLists(head.Next, tail));
    }

    // PERF: Go allocates one-element slices from an arena.
    internal Node[] newSingleDeclaration(Node declaration) => [declaration];

    internal void addAntecedent(FlowNode label, FlowNode antecedent)
    {
        if ((antecedent.Flags & FlowFlags.Unreachable) != 0)
        {
            return;
        }
        // If antecedent isn't already on the Antecedents list, add it to the end of the list
        FlowList last = null;
        for (var list = label.Antecedents; list != null; list = list.Next)
        {
            if (list.Flow == antecedent)
            {
                return;
            }
            last = list;
        }
        if (last == null)
        {
            label.Antecedents = newFlowList(antecedent, null);
        }
        else
        {
            last.Next = newFlowList(antecedent, null);
        }
        setFlowNodeReferenced(antecedent);
    }

    internal FlowNode finishFlowLabel(FlowNode label)
    {
        if (label.Antecedents == null)
        {
            return unreachableFlow;
        }
        if (label.Antecedents.Next == null)
        {
            return label.Antecedents.Flow;
        }
        return label;
    }

    internal bool bind(Node node)
    {
        if (node == null)
        {
            return false;
        }
        // Even though in the AST the jsdoc @typedef node belongs to the current node,
        // its symbol might be in the same scope with the current node's symbol. Consider:
        //
        //     /** @typedef {string | number} MyType */
        //     function foo();
        //
        // Here the current node is "foo", which is a container, but the scope of "MyType" should
        // not be inside "foo". Therefore we always bind @typedef before bind the parent node,
        // and skip binding this tag later when binding all the other jsdoc tags.

        // First we bind declaration nodes to a symbol if possible. We'll both create a symbol
        // and then potentially add the symbol to an appropriate symbol table. Possible
        // destination symbol tables are:
        //
        //  1) The 'exports' table of the current container's symbol.
        //  2) The 'members' table of the current container's symbol.
        //  3) The 'locals' table of the current container.
        //
        // However, not all symbols will end up in any of these tables. 'Anonymous' symbols
        // (like TypeLiterals for example) will not be put in any table.
        switch (node.Kind)
        {
            case Kind.Identifier:
                node.AsIdentifier().FlowNode = currentFlow;
                checkContextualIdentifier(node);
                break;
            case Kind.ThisKeyword:
            case Kind.SuperKeyword:
                if (node.Kind == Kind.ThisKeyword)
                {
                    seenThisKeyword = true;
                }
                node.AsKeywordExpression().FlowNode = currentFlow;
                break;
            case Kind.QualifiedName:
                if (currentFlow != null && IsPartOfTypeQuery(node))
                {
                    node.AsQualifiedName().FlowNode = currentFlow;
                }
                break;
            case Kind.MetaProperty:
                node.AsMetaProperty().FlowNode = currentFlow;
                break;
            case Kind.PrivateIdentifier:
                checkPrivateIdentifier(node);
                break;
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
                if (currentFlow != null && isNarrowableReference(node))
                {
                    setFlowNode(node, currentFlow);
                }
                break;
            case Kind.BinaryExpression:
                switch (GetAssignmentDeclarationKind(node))
                {
                    case JSDeclarationKind.ModuleExports:
                        bindModuleExportsAssignment(node);
                        break;
                    case JSDeclarationKind.ExportsProperty:
                        bindExportsOrObjectDefineProperty(node);
                        break;
                    case JSDeclarationKind.Property:
                        bindExpandoPropertyAssignment(node);
                        break;
                    case JSDeclarationKind.ThisProperty:
                        bindThisPropertyAssignment(node);
                        break;
                }
                checkStrictModeBinaryExpression(node);
                break;
            case Kind.CatchClause:
                checkStrictModeCatchClause(node);
                break;
            case Kind.DeleteExpression:
                checkStrictModeDeleteExpression(node);
                break;
            case Kind.PostfixUnaryExpression:
                checkStrictModePostfixUnaryExpression(node);
                break;
            case Kind.PrefixUnaryExpression:
                checkStrictModePrefixUnaryExpression(node);
                break;
            case Kind.WithStatement:
                checkStrictModeWithStatement(node);
                break;
            case Kind.LabeledStatement:
                checkStrictModeLabeledStatement(node);
                break;
            case Kind.ThisType:
                seenThisKeyword = true;
                break;
            case Kind.TypeParameter:
                bindTypeParameter(node);
                break;
            case Kind.Parameter:
                bindParameter(node);
                break;
            case Kind.VariableDeclaration:
                bindVariableDeclarationOrBindingElement(node);
                break;
            case Kind.BindingElement:
                node.AsBindingElement().FlowNode = currentFlow;
                bindVariableDeclarationOrBindingElement(node);
                break;
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
                bindPropertyWorker(node);
                break;
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
                bindPropertyOrMethodOrAccessor(node, SymbolFlags.Property, SymbolFlags.PropertyExcludes);
                break;
            case Kind.EnumMember:
                bindPropertyOrMethodOrAccessor(node, SymbolFlags.EnumMember, SymbolFlags.EnumMemberExcludes);
                break;
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.IndexSignature:
                declareSymbolAndAddToSymbolTable(node, SymbolFlags.Signature, SymbolFlags.None);
                break;
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
                bindPropertyOrMethodOrAccessor(node, SymbolFlags.Method | getOptionalSymbolFlagForNode(node), IsObjectLiteralMethod(node) ? SymbolFlags.Value : SymbolFlags.MethodExcludes);
                break;
            case Kind.FunctionDeclaration:
                bindFunctionDeclaration(node);
                break;
            case Kind.Constructor:
                declareSymbolAndAddToSymbolTable(node, SymbolFlags.Constructor, SymbolFlags.None);
                break;
            case Kind.GetAccessor:
                bindPropertyOrMethodOrAccessor(node, SymbolFlags.GetAccessor, SymbolFlags.GetAccessorExcludes);
                break;
            case Kind.SetAccessor:
                bindPropertyOrMethodOrAccessor(node, SymbolFlags.SetAccessor, SymbolFlags.SetAccessorExcludes);
                break;
            case Kind.FunctionType:
            case Kind.ConstructorType:
                bindFunctionOrConstructorType(node);
                break;
            case Kind.TypeLiteral:
            case Kind.MappedType:
                bindAnonymousDeclaration(node, SymbolFlags.TypeLiteral, InternalSymbolNameType);
                break;
            case Kind.ObjectLiteralExpression:
                bindAnonymousDeclaration(node, SymbolFlags.ObjectLiteral, InternalSymbolNameObject);
                break;
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
                bindFunctionExpression(node);
                break;
            case Kind.ClassExpression:
            case Kind.ClassDeclaration:
                bindClassLikeDeclaration(node);
                break;
            case Kind.InterfaceDeclaration:
                bindBlockScopedDeclaration(node, SymbolFlags.Interface, SymbolFlags.InterfaceExcludes);
                break;
            case Kind.CallExpression:
                switch (GetAssignmentDeclarationKind(node))
                {
                    case JSDeclarationKind.ObjectDefinePropertyValue:
                        bindExpandoPropertyAssignment(node);
                        break;
                    case JSDeclarationKind.ObjectDefinePropertyExports:
                        bindExportsOrObjectDefineProperty(node);
                        break;
                }
                if (IsInJSFile(node))
                {
                    bindCallExpression(node);
                }
                break;
            case Kind.TypeAliasDeclaration:
                bindBlockScopedDeclaration(node, SymbolFlags.TypeAlias, SymbolFlags.TypeAliasExcludes);
                break;
            case Kind.JSTypeAliasDeclaration:
                // Top-level JSTypeAliasDeclaration nodes are processed in bindContainer
                if (!IsSourceFile(blockScopeContainer))
                {
                    bindBlockScopedDeclaration(node, SymbolFlags.TypeAlias, SymbolFlags.TypeAliasExcludes);
                }
                break;
            case Kind.EnumDeclaration:
                bindEnumDeclaration(node);
                break;
            case Kind.ModuleDeclaration:
                bindModuleDeclaration(node);
                break;
            case Kind.ImportEqualsDeclaration:
            case Kind.NamespaceImport:
            case Kind.ImportSpecifier:
            case Kind.ExportSpecifier:
                declareSymbolAndAddToSymbolTable(node, SymbolFlags.Alias, SymbolFlags.AliasExcludes);
                break;
            case Kind.NamespaceExportDeclaration:
                bindNamespaceExportDeclaration(node);
                break;
            case Kind.ImportClause:
                bindImportClause(node);
                break;
            case Kind.ExportDeclaration:
                bindExportDeclaration(node);
                break;
            case Kind.ExportAssignment:
                bindExportAssignment(node);
                break;
            case Kind.SourceFile:
                bindSourceFileIfExternalModule();
                break;
            case Kind.JsxAttributes:
                bindJsxAttributes(node);
                break;
            case Kind.JsxAttribute:
                bindJsxAttribute(node, SymbolFlags.Property, SymbolFlags.PropertyExcludes);
                break;
        }
        // Then we recurse into the children of the node to bind them as well. For certain
        // symbols we do specialized work when we recurse. For example, we'll keep track of
        // the current 'container' node when it changes. This helps us know which symbol table
        // a local should go into for example. Since terminal nodes are known not to have
        // children, as an optimization we don't process those.
        if (parts != null && parts.TryAdd(node))
        {
            return false;
        }
        var thisNodeOrAnySubnodesHasError = (node.Flags & NodeFlags.ThisNodeHasError) != 0;
        if (node.Kind > Kind.LastToken)
        {
            var saveSeenParseError = seenParseError;
            seenParseError = false;
            var containerFlags = GetContainerFlags(node);
            if (containerFlags == ContainerFlags.None)
            {
                bindChildren(node);
            }
            else
            {
                bindContainer(node, containerFlags);
            }
            if (seenParseError)
            {
                thisNodeOrAnySubnodesHasError = true;
            }
            seenParseError = saveSeenParseError;
        }
        if (thisNodeOrAnySubnodesHasError)
        {
            node.Flags |= NodeFlags.ThisNodeOrAnySubNodesHasError;
            seenParseError = true;
        }
        return false;
    }

    internal void bindPropertyWorker(Node node)
    {
        var isAutoAccessor = IsAutoAccessorPropertyDeclaration(node);
        var includes = isAutoAccessor ? SymbolFlags.Accessor : SymbolFlags.Property;
        var excludes = isAutoAccessor ? SymbolFlags.AccessorExcludes : SymbolFlags.PropertyExcludes;
        bindPropertyOrMethodOrAccessor(node, includes | getOptionalSymbolFlagForNode(node), excludes);
    }

    internal void bindSourceFileIfExternalModule()
    {
        setExportContextFlag(file.AsNode());
        if (isExternalOrCommonJSModule())
        {
            bindSourceFileAsExternalModule();
        }
        else if (IsJsonSourceFile(file))
        {
            bindSourceFileAsExternalModule();
            // Create symbol equivalent for the module.exports = {}
            var originalSymbol = file.Symbol;
            declareSymbol(GetExports(file.Symbol, symbolExtraArena), file.Symbol, file.AsNode(), SymbolFlags.Property, SymbolFlags.All);
            file.Symbol = originalSymbol;
        }
    }

    internal void bindSourceFileAsExternalModule()
    {
        bindAnonymousDeclaration(file.AsNode(), SymbolFlags.ValueModule, "\"" + file.FileName().RemoveFileExtension().AsString() + "\"");
    }

    internal void bindModuleDeclaration(Node node)
    {
        setExportContextFlag(node);
        if (IsAmbientModule(node))
        {
            if (HasSyntacticModifier(node, ModifierFlags.Export))
            {
                errorOnFirstToken(node, Diagnostics.X_export_modifier_cannot_be_applied_to_ambient_modules_and_module_augmentations_since_they_are_always_visible);
            }
            if (IsModuleAugmentationExternal(node))
            {
                declareModuleSymbol(node);
            }
            else
            {
                var name = node.AsModuleDeclaration().Name();
                var symbol = declareSymbolAndAddToSymbolTable(node, SymbolFlags.ValueModule, SymbolFlags.ValueModuleExcludes);

                if (IsStringLiteral(name))
                {
                    var attributes = node.AsModuleDeclaration().Attributes;
                    var pattern = CoreUtil.TryParsePattern(name.Text());
                    if (!pattern.IsValid())
                    {
                        // An invalid pattern - must have multiple wildcards.
                        errorOnFirstToken(name, Diagnostics.Pattern_0_can_have_at_most_one_Asterisk_character, name.Text());
                    }
                    else if (pattern.StarIndex >= 0)
                    {
                        patternAmbientModules ??= new List<PatternAmbientModule>();
                        patternAmbientModules.Add(new PatternAmbientModule { Pattern = pattern, Symbol = symbol });
                    }
                    else if (attributes != null)
                    {
                        errorOnNode(name, Diagnostics.An_ambient_module_declaration_with_import_attributes_must_use_a_pattern_name_with_an_Asterisk_character);
                    }
                }
            }
        }
        else
        {
            var state = declareModuleSymbol(node);
            if (state != ModuleInstanceState.NonInstantiated)
            {
                var symbol = node.Symbol();
                // if module was already merged with some function, class or non-const enum, treat it as non-const-enum-only
                var constEnumOnlyModule = ((symbol.Flags() & (SymbolFlags.Function | SymbolFlags.Class | SymbolFlags.RegularEnum)) == 0) &&
                    // Current must be `const enum` only
                    state == ModuleInstanceState.ConstEnumOnly &&
                    // Can't have been set to 'false' in a previous merged symbol. ('undefined' OK)
                    !(notConstEnumOnlyModules != null && notConstEnumOnlyModules.Contains(symbol));
                if (constEnumOnlyModule)
                {
                    symbol.SetFlags(symbol.Flags() | SymbolFlags.ConstEnumOnlyModule);
                }
                else
                {
                    symbol.SetFlags(symbol.Flags() & ~SymbolFlags.ConstEnumOnlyModule);
                    (notConstEnumOnlyModules ??= new HashSet<Symbol>()).Add(symbol);
                }
            }
        }
    }

    internal ModuleInstanceState declareModuleSymbol(Node node)
    {
        var state = GetModuleInstanceState(node);
        var instantiated = state != ModuleInstanceState.NonInstantiated;
        declareSymbolAndAddToSymbolTable(node, instantiated ? SymbolFlags.ValueModule : SymbolFlags.NamespaceModule, instantiated ? SymbolFlags.ValueModuleExcludes : SymbolFlags.NamespaceModuleExcludes);
        return state;
    }

    internal void bindNamespaceExportDeclaration(Node node)
    {
        if (node.Modifiers() != null)
        {
            errorOnNode(node, Diagnostics.Modifiers_cannot_appear_here);
        }
        if (!IsSourceFile(node.Parent))
        {
            errorOnNode(node, Diagnostics.Global_module_exports_may_only_appear_at_top_level);
        }
        else if (!IsExternalModule(node.Parent.AsSourceFile()))
        {
            errorOnNode(node, Diagnostics.Global_module_exports_may_only_appear_in_module_files);
        }
        else if (!node.Parent.AsSourceFile().IsDeclarationFile)
        {
            errorOnNode(node, Diagnostics.Global_module_exports_may_only_appear_in_declaration_files);
        }
        else
        {
            declareSymbol(GetSymbolTable(ref file.GlobalExports), file.Symbol, node, SymbolFlags.Alias, SymbolFlags.AliasExcludes);
        }
    }

    internal void bindImportClause(Node node)
    {
        if (node.AsImportClause().Name() != null)
        {
            declareSymbolAndAddToSymbolTable(node, SymbolFlags.Alias, SymbolFlags.AliasExcludes);
        }
    }

    internal void bindExportDeclaration(Node node)
    {
        var decl = node.AsExportDeclaration();
        if (container.Symbol() == null)
        {
            // Export * in some sort of block construct
            bindAnonymousDeclaration(node, SymbolFlags.ExportStar, getDeclarationName(node));
        }
        else if (decl.ExportClause == null)
        {
            // All export * declarations are collected in an __export symbol
            declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), node, SymbolFlags.ExportStar, SymbolFlags.None);
        }
        else if (IsNamespaceExport(decl.ExportClause))
        {
            declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), decl.ExportClause, SymbolFlags.Alias, SymbolFlags.AliasExcludes);
        }
    }

    internal void bindExportAssignment(Node node)
    {
        var container = this.container;
        if (container.Symbol() == null && IsExportAssignment(node))
        {
            // Incorrect export assignment in some sort of block construct
            bindAnonymousDeclaration(node, SymbolFlags.Value, getDeclarationName(node));
        }
        else
        {
            // If there is an `export default x;` alias declaration, can't `export default` anything else.
            // (In contrast, you can still have `export default function f() {}` and `export default interface I {}`.)
            var flags = ExpressionIsAlias(node.Expression()) ? SymbolFlags.Alias : SymbolFlags.Property;
            var symbol = declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), node, flags, SymbolFlags.All);
            if (node.AsExportAssignment().IsExportEquals)
            {
                // Ensure export assignments have a ValueDeclaration set.
                SetValueDeclaration(symbol, node);
            }
        }
    }

    internal void bindJsxAttributes(Node node)
    {
        bindAnonymousDeclaration(node, SymbolFlags.ObjectLiteral, InternalSymbolNameJSXAttributes);
    }

    internal void bindJsxAttribute(Node node, SymbolFlags symbolFlags, SymbolFlags symbolExcludes)
    {
        declareSymbolAndAddToSymbolTable(node, symbolFlags, symbolExcludes);
    }

    internal void setExportContextFlag(Node node)
    {
        // A declaration source file or ambient module declaration that contains no export declarations (but possibly regular
        // declarations with export modifiers) is an export context in which declarations are implicitly exported.
        if ((node.Flags & NodeFlags.Ambient) != 0 && !hasExportDeclarations(node))
        {
            node.Flags |= NodeFlags.ExportContext;
        }
        else
        {
            node.Flags &= ~NodeFlags.ExportContext;
        }
    }

    internal bool hasExportDeclarations(Node node)
    {
        Node[] statements = null;
        switch (node.Kind)
        {
            case Kind.SourceFile:
                statements = node.Statements();
                break;
            case Kind.ModuleDeclaration:
                var body = node.Body();
                if (body != null && IsModuleBlock(body))
                {
                    statements = body.Statements();
                }
                break;
        }
        return CoreUtil.Some<Node>(statements, static s => IsExportDeclaration(s) || IsExportAssignment(s));
    }

    internal void bindFunctionExpression(Node node)
    {
        if (!file.IsDeclarationFile && (node.Flags & NodeFlags.Ambient) == 0 && IsAsyncFunction(node))
        {
            emitFlags |= NodeFlags.HasAsyncFunctions;
        }
        setFlowNode(node, currentFlow);
        var bindingName = InternalSymbolNameFunction;
        if (IsFunctionExpression(node) && node.AsFunctionExpression().Name() != null)
        {
            checkStrictModeFunctionName(node);
            bindingName = node.AsFunctionExpression().Name().Text();
        }
        bindAnonymousDeclaration(node, SymbolFlags.Function, bindingName);
    }

    internal void bindCallExpression(Node node)
    {
        // We're only inspecting call expressions to detect CommonJS modules, so we can skip
        // this check if we've already seen the module indicator
        if (!seenCommonJSModuleIndicator && IsRequireCall(node, false /*requireStringLiteralLikeArgument*/))
        {
            setCommonJSModuleIndicator(node);
        }
    }

    // setCommonJSModuleIndicator reports whether node's file is a CommonJS module, which the
    // parser has already determined. The file symbol is created at the first CommonJS construct
    // in the walk, rather than up front, to preserve symbol creation order.
    internal bool setCommonJSModuleIndicator(Node node)
    {
        if (file.CommonJSModuleIndicator == null)
        {
            Debug.Assert(file.ExternalModuleIndicator != null && file.ExternalModuleIndicator != file.AsNode(), "parser missed a CommonJS module indicator");
            return false;
        }
        if (!seenCommonJSModuleIndicator)
        {
            seenCommonJSModuleIndicator = true;
            if (file.ExternalModuleIndicator == null)
            {
                bindSourceFileAsExternalModule();
            }
        }
        return true;
    }

    // isExternalOrCommonJSModule is like ast.IsExternalOrCommonJSModule, but a CommonJS file only
    // counts as a module once the walk has reached its first CommonJS construct.
    internal bool isExternalOrCommonJSModule() => file.ExternalModuleIndicator != null || seenCommonJSModuleIndicator;

    internal void bindClassLikeDeclaration(Node node)
    {
        var name = node.Name();
        if ((node.Flags & NodeFlags.Ambient) == 0)
        {
            checkStrictModeEvalOrArguments(node, name);
        }
        switch (node.Kind)
        {
            case Kind.ClassDeclaration:
                bindBlockScopedDeclaration(node, SymbolFlags.Class, SymbolFlags.ClassExcludes);
                break;
            case Kind.ClassExpression:
                var nameText = InternalSymbolNameClass;
                if (name != null)
                {
                    nameText = name.Text();
                }
                bindAnonymousDeclaration(node, SymbolFlags.Class, nameText);
                break;
        }
        var symbol = node.Symbol();
        // TypeScript 1.0 spec (April 2014): 8.4
        // Every class automatically contains a static property member named 'prototype', the
        // type of which is an instantiation of the class type with type Any supplied as a type
        // argument for each type parameter. It is an error to explicitly declare a static
        // property member with the name 'prototype'.
        //
        // Note: we check for this here because this class may be merging into a module.  The
        // module might have an exported variable called 'prototype'.  We can't allow that as
        // that would clash with the built-in 'prototype' for the class.
        var prototypeSymbol = newSymbol(SymbolFlags.Property | SymbolFlags.Prototype, "prototype");
        var symbolExport = GetExports(symbol, symbolExtraArena).Get(prototypeSymbol.Name());
        if (symbolExport != null)
        {
            errorOnNode(symbolExport.Declarations()[0], Diagnostics.Duplicate_identifier_0, SymbolName(prototypeSymbol));
        }
        GetExports(symbol, symbolExtraArena).Set(prototypeSymbol.Name(), prototypeSymbol);
        prototypeSymbol.SetParent(symbol);
    }

    internal void bindPropertyOrMethodOrAccessor(Node node, SymbolFlags symbolFlags, SymbolFlags symbolExcludes)
    {
        if (!file.IsDeclarationFile && (node.Flags & NodeFlags.Ambient) == 0 && IsAsyncFunction(node))
        {
            emitFlags |= NodeFlags.HasAsyncFunctions;
        }
        if (currentFlow != null && IsObjectLiteralOrClassExpressionMethodOrAccessor(node))
        {
            setFlowNode(node, currentFlow);
        }
        if (HasDynamicName(node))
        {
            bindAnonymousDeclaration(node, symbolFlags, InternalSymbolNameComputed);
        }
        else
        {
            declareSymbolAndAddToSymbolTable(node, symbolFlags, symbolExcludes);
        }
    }

    internal void bindFunctionOrConstructorType(Node node)
    {
        // For a given function symbol "<...>(...) => T" we want to generate a symbol identical
        // to the one we would get for: { <...>(...): T }
        //
        // We do that by making an anonymous type literal symbol, and then setting the function
        // symbol as its sole member. To the rest of the system, this symbol will be indistinguishable
        // from an actual type literal symbol you would have gotten had you used the long form.
        var symbol = newSymbol(SymbolFlags.Signature, getDeclarationName(node));
        addDeclarationToSymbol(symbol, node, SymbolFlags.Signature);
        var typeLiteralSymbol = newSymbol(SymbolFlags.TypeLiteral, InternalSymbolNameType);
        addDeclarationToSymbol(typeLiteralSymbol, node, SymbolFlags.TypeLiteral);
        typeLiteralSymbol.SetMembers(NewSymbolTable(), symbolExtraArena);
        typeLiteralSymbol.Members().Set(symbol.Name(), symbol);
    }

    internal void addLateBoundAssignmentDeclarationToSymbol(Node node, Symbol symbol)
    {
        var exports = GetExports(symbol, symbolExtraArena);
        var assignmentSymbol = exports.Get(InternalSymbolNameAssignmentDeclaration);
        if (assignmentSymbol == null)
        {
            assignmentSymbol = newSymbol(SymbolFlags.None, InternalSymbolNameAssignmentDeclaration);
            exports.Set(InternalSymbolNameAssignmentDeclaration, assignmentSymbol);
        }
        assignmentSymbol.SetDeclarations(append(assignmentSymbol.Declarations(), node));
    }

    internal void bindModuleExportsAssignment(Node node)
    {
        if (setCommonJSModuleIndicator(node))
        {
            var container = file.AsNode();
            var flags = ExpressionIsAlias(node.AsBinaryExpression().Right) ? SymbolFlags.Alias : SymbolFlags.Property;
            var symbol = declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), node, flags, 0);
            SetValueDeclaration(symbol, node);
        }
    }

    internal void bindExpandoPropertyAssignment(Node node)
    {
        (expandoAssignments ??= new List<ExpandoAssignmentInfo>()).Add(new ExpandoAssignmentInfo
        {
            node = node,
            container = container,
            blockScopeContainer = blockScopeContainer,
        });
    }

    internal void bindDeferredExpandoAssignments()
    {
        if (expandoAssignments == null)
        {
            return;
        }
        foreach (var info in expandoAssignments)
        {
            container = info.container;
            blockScopeContainer = info.blockScopeContainer;
            bindDeferredExpandoAssignment(info.node);
        }
    }

    // If the given module symbol has an export= symbol, promote exports with a type or namespace meaning
    // from the module symbol onto the export= symbol and, if any such exports exist, mark the export=
    // symbol as a namespace module.
    internal void bindCommonJSTypeExports(Symbol moduleSymbol)
    {
        var moduleExports = moduleSymbol.Exports();
        var exportEquals = moduleExports.Get(InternalSymbolNameExportEquals);
        if (exportEquals != null)
        {
            foreach (var (_, symbol) in moduleExports.All())
            {
                if (symbol.Name() != InternalSymbolNameExportEquals && (symbol.Flags() & (SymbolFlags.Type | SymbolFlags.Namespace)) != 0)
                {
                    GetExports(exportEquals, symbolExtraArena).Set(symbol.Name(), symbol);
                    exportEquals.SetFlags(exportEquals.Flags() | SymbolFlags.NamespaceModule);
                }
            }
        }
    }

    internal void bindDeferredExpandoAssignment(Node node)
    {
        var parent = getParentOfPropertyAssignment(node);
        var symbol = lookupEntity(parent, blockScopeContainer);
        if (symbol == null)
        {
            symbol = lookupEntity(parent, container);
        }
        if ((symbol = getInitializerSymbol(symbol)) != null)
        {
            if (HasDynamicName(node))
            {
                bindAnonymousDeclaration(node, SymbolFlags.Property | SymbolFlags.Assignment, InternalSymbolNameComputed);
                addLateBoundAssignmentDeclarationToSymbol(node, symbol);
            }
            else
            {
                // We declare expandos only when there are no non-expando declarations for that name.
                var exports = GetExports(symbol, symbolExtraArena);
                var existing = exports.Get(getDeclarationName(node));
                if (existing == null || (existing.Flags() & SymbolFlags.Assignment) != 0)
                {
                    declareSymbol(exports, symbol, node, SymbolFlags.Property | SymbolFlags.Assignment, SymbolFlags.PropertyExcludes);
                }
            }
        }
    }

    internal void bindExportsOrObjectDefineProperty(Node node)
    {
        if (setCommonJSModuleIndicator(node))
        {
            var container = file.AsNode();
            var flags = IsBinaryExpression(node) && ExpressionIsAlias(node.AsBinaryExpression().Right) ? SymbolFlags.Alias : SymbolFlags.FunctionScopedVariable;
            declareSymbol(GetExports(container.Symbol(), symbolExtraArena), container.Symbol(), node, flags, SymbolFlags.FunctionScopedVariableExcludes);
        }
    }

    internal void bindThisPropertyAssignment(Node node)
    {
        if (!IsInJSFile(node))
        {
            return;
        }
        var bin = node.AsBinaryExpression();
        if (IsPropertyAccessExpression(bin.Left) && IsPrivateIdentifier(bin.Left.AsPropertyAccessExpression().Name()) ||
            thisContainer == null)
        {
            return;
        }
        var (classSymbol, symbolTable) = getThisClassAndSymbolTable();
        if (symbolTable != null)
        {
            if (HasDynamicName(node))
            {
                declareSymbolEx(symbolTable, classSymbol, node, SymbolFlags.Property, SymbolFlags.None, true /*isReplaceableByMethod*/, true /*isComputedName*/);
                addLateBoundAssignmentDeclarationToSymbol(node, classSymbol);
            }
            else
            {
                declareSymbolEx(symbolTable, classSymbol, node, SymbolFlags.Property | SymbolFlags.Assignment, SymbolFlags.None, true /*isReplaceableByMethod*/, false /*isComputedName*/);
            }
        }
        else if (thisContainer.Kind != Kind.FunctionDeclaration && thisContainer.Kind != Kind.FunctionExpression)
        {
            // !!! constructor functions
            throw new InvalidOperationException("Unhandled case in bindThisPropertyAssignment: " + thisContainer.Kind.String());
        }
    }

    internal (Symbol classSymbol, SymbolTable symbolTable) getThisClassAndSymbolTable()
    {
        Symbol classSymbol = null;
        SymbolTable symbolTable = null;
        if (thisContainer == null)
        {
            return (null, null);
        }
        switch (thisContainer.Kind)
        {
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
                // !!! constructor functions
                break;
            case Kind.Constructor:
            case Kind.PropertyDeclaration:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.ClassStaticBlockDeclaration:
                // this.property assignment in class member -- bind to the containing class
                classSymbol = thisContainer.Parent.Symbol();
                if (IsStatic(thisContainer))
                {
                    symbolTable = GetExports(classSymbol, symbolExtraArena);
                }
                else
                {
                    symbolTable = GetMembers(classSymbol, symbolExtraArena);
                }
                break;
        }
        return (classSymbol, symbolTable);
    }

    internal void bindEnumDeclaration(Node node)
    {
        if (IsEnumConst(node))
        {
            bindBlockScopedDeclaration(node, SymbolFlags.ConstEnum, SymbolFlags.ConstEnumExcludes);
        }
        else
        {
            bindBlockScopedDeclaration(node, SymbolFlags.RegularEnum, SymbolFlags.RegularEnumExcludes);
        }
    }

    internal void bindVariableDeclarationOrBindingElement(Node node)
    {
        checkStrictModeEvalOrArguments(node, node.Name());
        var name = node.Name();
        if (name != null && !IsBindingPattern(name))
        {
            if (IsVariableDeclarationInitializedToRequire(node))
            {
                declareSymbolAndAddToSymbolTable(node, SymbolFlags.Alias, SymbolFlags.AliasExcludes);
            }
            else if (IsBlockOrCatchScoped(node))
            {
                bindBlockScopedDeclaration(node, SymbolFlags.BlockScopedVariable, SymbolFlags.BlockScopedVariableExcludes);
            }
            else if (IsPartOfParameterDeclaration(node))
            {
                // It is safe to walk up parent chain to find whether the node is a destructuring parameter declaration
                // because its parent chain has already been set up, since parents are set before descending into children.
                //
                // If node is a binding element in parameter declaration, we need to use ParameterExcludes.
                // Using ParameterExcludes flag allows the compiler to report an error on duplicate identifiers in Parameter Declaration
                // For example:
                //      function foo([a,a]) {} // Duplicate Identifier error
                //      function bar(a,a) {}   // Duplicate Identifier error, parameter declaration in this case is handled in bindParameter
                //                             // which correctly set excluded symbols
                declareSymbolAndAddToSymbolTable(node, SymbolFlags.FunctionScopedVariable, SymbolFlags.ParameterExcludes);
            }
            else
            {
                declareSymbolAndAddToSymbolTable(node, SymbolFlags.FunctionScopedVariable, SymbolFlags.FunctionScopedVariableExcludes);
            }
        }
    }

    internal void bindParameter(Node node)
    {
        var decl = node.AsParameterDeclaration();
        if ((node.Flags & NodeFlags.Ambient) == 0)
        {
            // It is a SyntaxError if the identifier eval or arguments appears within a FormalParameterList of a
            // strict mode FunctionLikeDeclaration or FunctionExpression(13.1)
            checkStrictModeEvalOrArguments(node, decl.Name());
        }
        if (IsBindingPattern(decl.Name()))
        {
            var index = Array.IndexOf(node.Parent.Parameters(), node);
            bindAnonymousDeclaration(node, SymbolFlags.FunctionScopedVariable, "__" + index.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            declareSymbolAndAddToSymbolTable(node, SymbolFlags.FunctionScopedVariable, SymbolFlags.ParameterExcludes);
        }
        // If this is a property-parameter, then also declare the property symbol into the
        // containing class.
        if (IsParameterPropertyDeclaration(node, node.Parent))
        {
            var classDeclaration = node.Parent.Parent;
            var flags = SymbolFlags.Property | (decl.QuestionToken != null ? SymbolFlags.Optional : SymbolFlags.None);
            declareSymbol(GetMembers(classDeclaration.Symbol(), symbolExtraArena), classDeclaration.Symbol(), node, flags, SymbolFlags.PropertyExcludes);
        }
    }

    internal void bindFunctionDeclaration(Node node)
    {
        if (!file.IsDeclarationFile && (node.Flags & NodeFlags.Ambient) == 0 && IsAsyncFunction(node))
        {
            emitFlags |= NodeFlags.HasAsyncFunctions;
        }
        checkStrictModeFunctionName(node);
        bindBlockScopedDeclaration(node, SymbolFlags.Function, SymbolFlags.FunctionExcludes);
    }

    internal Node getInferTypeContainer(Node node)
    {
        var extendsType = FindAncestor(node, static n =>
        {
            var parent = n.Parent;
            return parent != null && IsConditionalTypeNode(parent) && parent.AsConditionalTypeNode().ExtendsType == n;
        });
        if (extendsType != null)
        {
            return extendsType.Parent;
        }
        return null;
    }

    internal void bindAnonymousDeclaration(Node node, SymbolFlags symbolFlags, string name)
    {
        var symbol = newSymbol(symbolFlags, name);
        if ((symbolFlags & (SymbolFlags.EnumMember | SymbolFlags.ClassMember)) != 0)
        {
            symbol.SetParent(container.Symbol());
        }
        addDeclarationToSymbol(symbol, node, symbolFlags);
    }

    internal void bindBlockScopedDeclaration(Node node, SymbolFlags symbolFlags, SymbolFlags symbolExcludes)
    {
        switch (blockScopeContainer.Kind)
        {
            case Kind.ModuleDeclaration:
                declareModuleMember(node, symbolFlags, symbolExcludes);
                break;
            case Kind.SourceFile:
                if (isExternalOrCommonJSModule())
                {
                    declareModuleMember(node, symbolFlags, symbolExcludes);
                    break;
                }
                goto default;
            default:
                declareSymbol(GetLocals(blockScopeContainer), null /*parent*/, node, symbolFlags, symbolExcludes);
                break;
        }
    }

    internal void bindTypeParameter(Node node)
    {
        if (node.Parent.Kind == Kind.InferType)
        {
            var container = getInferTypeContainer(node.Parent);
            if (container != null)
            {
                declareSymbol(GetLocals(container), null /*parent*/, node, SymbolFlags.TypeParameter, SymbolFlags.TypeParameterExcludes);
            }
            else
            {
                bindAnonymousDeclaration(node, SymbolFlags.TypeParameter, getDeclarationName(node));
            }
        }
        else
        {
            declareSymbolAndAddToSymbolTable(node, SymbolFlags.TypeParameter, SymbolFlags.TypeParameterExcludes);
        }
    }

    internal Symbol lookupEntity(Node node, Node container)
    {
        if (IsIdentifier(node))
        {
            return lookupName(node.Text(), container);
        }
        if (node.Expression().Kind == Kind.ThisKeyword)
        {
            var (_, symbolTable) = getThisClassAndSymbolTable();
            if (symbolTable != null)
            {
                var name = GetElementOrPropertyAccessName(node);
                if (name != null)
                {
                    return symbolTable.Get(name.Text());
                }
            }
            return null;
        }
        var symbol = getInitializerSymbol(lookupEntity(node.Expression(), container));
        if (symbol != null && symbol.Exports() != null)
        {
            var name = GetElementOrPropertyAccessName(node);
            if (name != null)
            {
                return symbol.Exports().Get(name.Text());
            }
        }
        return null;
    }

    internal Symbol lookupName(string name, Node container)
    {
        var localsContainer = container.LocalsContainerData();
        if (localsContainer != null)
        {
            var local = localsContainer.Locals.Get(name);
            if (local != null)
            {
                return CoreUtil.OrElse(local.ExportSymbol(), local);
            }
        }
        var declaration = container.DeclarationData();
        if (declaration != null && declaration.Symbol != null)
        {
            return declaration.Symbol.Exports().Get(name);
        }
        return null;
    }

    // The binder visits every node in the syntax tree so it is a convenient place to perform a single localized
    // check for reserved words used as identifiers in strict mode code, as well as `yield` or `await` in
    // [Yield] or [Await] contexts, respectively.
    internal void checkContextualIdentifier(Node node)
    {
        // Report error only if there are no parse errors in file
        if (len(file.Diagnostics()) == 0 && (node.Flags & NodeFlags.Ambient) == 0 && (node.Flags & NodeFlags.JSDoc) == 0 && !IsIdentifierName(node))
        {
            // strict mode identifiers
            var originalKeywordKind = GetIdentifierToken(node.Text());
            if (originalKeywordKind == Kind.Identifier)
            {
                return;
            }
            if (originalKeywordKind >= Kind.FirstFutureReservedWord && originalKeywordKind <= Kind.LastFutureReservedWord)
            {
                errorOnNode(node, getStrictModeIdentifierMessage(node), DeclarationNameToString(node));
            }
            else if (originalKeywordKind == Kind.AwaitKeyword)
            {
                if (IsExternalModule(file) && IsInTopLevelContext(node))
                {
                    errorOnNode(node, Diagnostics.Identifier_expected_0_is_a_reserved_word_at_the_top_level_of_a_module, DeclarationNameToString(node));
                }
                else if ((node.Flags & NodeFlags.AwaitContext) != 0)
                {
                    errorOnNode(node, Diagnostics.Identifier_expected_0_is_a_reserved_word_that_cannot_be_used_here, DeclarationNameToString(node));
                }
            }
            else if (originalKeywordKind == Kind.YieldKeyword && (node.Flags & NodeFlags.YieldContext) != 0)
            {
                errorOnNode(node, Diagnostics.Identifier_expected_0_is_a_reserved_word_that_cannot_be_used_here, DeclarationNameToString(node));
            }
        }
    }

    internal void checkPrivateIdentifier(Node node)
    {
        if (node.Text() == "#constructor")
        {
            // Report error only if there are no parse errors in file
            if (len(file.Diagnostics()) == 0)
            {
                errorOnNode(node, Diagnostics.X_constructor_is_a_reserved_word, DeclarationNameToString(node));
            }
        }
    }

    internal Message getStrictModeIdentifierMessage(Node node)
    {
        // Provide specialized messages to help the user understand why we think they're in
        // strict mode.
        if (GetContainingClass(node) != null)
        {
            return Diagnostics.Identifier_expected_0_is_a_reserved_word_in_strict_mode_Class_definitions_are_automatically_in_strict_mode;
        }
        if (file.ExternalModuleIndicator != null)
        {
            return Diagnostics.Identifier_expected_0_is_a_reserved_word_in_strict_mode_Modules_are_automatically_in_strict_mode;
        }
        return Diagnostics.Identifier_expected_0_is_a_reserved_word_in_strict_mode;
    }

    internal void checkStrictModeFunctionName(Node node)
    {
        if ((node.Flags & NodeFlags.Ambient) == 0)
        {
            // It is a SyntaxError if the identifier eval or arguments appears within a FormalParameterList of a strict mode FunctionDeclaration or FunctionExpression (13.1))
            checkStrictModeEvalOrArguments(node, node.Name());
        }
    }

    internal Message getStrictModeBlockScopeFunctionDeclarationMessage(Node node)
    {
        // Provide specialized messages to help the user understand why we think they're in strict mode.
        if (GetContainingClass(node) != null)
        {
            return Diagnostics.Function_declarations_are_not_allowed_inside_blocks_in_strict_mode_when_targeting_ES5_Class_definitions_are_automatically_in_strict_mode;
        }
        if (file.ExternalModuleIndicator != null)
        {
            return Diagnostics.Function_declarations_are_not_allowed_inside_blocks_in_strict_mode_when_targeting_ES5_Modules_are_automatically_in_strict_mode;
        }
        return Diagnostics.Function_declarations_are_not_allowed_inside_blocks_in_strict_mode_when_targeting_ES5;
    }

    internal void checkStrictModeBinaryExpression(Node node)
    {
        var expr = node.AsBinaryExpression();
        if (IsLeftHandSideExpression(expr.Left) && IsAssignmentOperator(expr.OperatorToken.Kind))
        {
            // ECMA 262 (Annex C) The identifier eval or arguments may not appear as the LeftHandSideExpression of an
            // Assignment operator(11.13) or of a PostfixExpression(11.3)
            checkStrictModeEvalOrArguments(node, expr.Left);
        }
    }

    internal void checkStrictModeCatchClause(Node node)
    {
        // It is a SyntaxError if a TryStatement with a Catch occurs within strict code and the Identifier of the
        // Catch production is eval or arguments
        var clause = node.AsCatchClause();
        if (clause.VariableDeclaration != null)
        {
            checkStrictModeEvalOrArguments(node, clause.VariableDeclaration.AsVariableDeclaration().Name());
        }
    }

    internal void checkStrictModeDeleteExpression(Node node)
    {
        // Grammar checking
        var expr = node.AsDeleteExpression();
        if (expr.Expression.Kind == Kind.Identifier)
        {
            // When a delete operator occurs within strict mode code, a SyntaxError is thrown if its
            // UnaryExpression is a direct reference to a variable, function argument, or function name
            errorOnNode(expr.Expression, Diagnostics.X_delete_cannot_be_called_on_an_identifier_in_strict_mode);
        }
    }

    internal void checkStrictModePostfixUnaryExpression(Node node)
    {
        // Grammar checking
        // The identifier eval or arguments may not appear as the LeftHandSideExpression of an
        // Assignment operator(11.13) or of a PostfixExpression(11.3) or as the UnaryExpression
        // operated upon by a Prefix Increment(11.4.4) or a Prefix Decrement(11.4.5) operator.
        checkStrictModeEvalOrArguments(node, node.AsPostfixUnaryExpression().Operand);
    }

    internal void checkStrictModePrefixUnaryExpression(Node node)
    {
        // Grammar checking
        var expr = node.AsPrefixUnaryExpression();
        if (expr.Operator == Kind.PlusPlusToken || expr.Operator == Kind.MinusMinusToken)
        {
            checkStrictModeEvalOrArguments(node, expr.Operand);
        }
    }

    internal void checkStrictModeWithStatement(Node node)
    {
        // Grammar checking for withStatement
        errorOnFirstToken(node, Diagnostics.X_with_statements_are_not_allowed_in_strict_mode);
    }

    internal void checkStrictModeLabeledStatement(Node node)
    {
        // Grammar checking for labeledStatement
        var data = node.AsLabeledStatement();
        if (IsDeclarationStatement(data.Statement) || IsVariableStatement(data.Statement))
        {
            errorOnFirstToken(data.Label, Diagnostics.A_label_is_not_allowed_here);
        }
    }

    internal void checkStrictModeEvalOrArguments(Node contextNode, Node name)
    {
        if (name != null && isEvalOrArgumentsIdentifier(name))
        {
            // We check first if the name is inside class declaration or class expression; if so give explicit message
            // otherwise report generic error message.
            errorOnNode(name, getStrictModeEvalOrArgumentsMessage(contextNode), name.Text());
        }
    }

    internal Message getStrictModeEvalOrArgumentsMessage(Node node)
    {
        // Provide specialized messages to help the user understand why we think they're in strict mode
        if (IsClassLike(node) || GetContainingClass(node) != null)
        {
            return Diagnostics.Code_contained_in_a_class_is_evaluated_in_JavaScript_s_strict_mode_which_does_not_allow_this_use_of_0_For_more_information_see_https_Colon_Slash_Slashdeveloper_mozilla_org_Slashen_US_Slashdocs_SlashWeb_SlashJavaScript_SlashReference_SlashStrict_mode;
        }
        if (file.ExternalModuleIndicator != null)
        {
            return Diagnostics.Invalid_use_of_0_Modules_are_automatically_in_strict_mode;
        }
        return Diagnostics.Invalid_use_of_0_in_strict_mode;
    }

    // Go: len(slice) for a possibly-nil slice.
    private static int len<T>(T[] slice) => slice == null ? 0 : slice.Length;

    // Go: append(slice, element) for a possibly-nil slice (a new backing array every time).
    private static Node[] append(Node[] slice, Node element)
    {
        if (slice == null)
        {
            return [element];
        }
        var result = new Node[slice.Length + 1];
        slice.CopyTo(result, 0);
        result[^1] = element;
        return result;
    }
}

// Package-level functions declared among the methods above in binder.go.
public static partial class BinderUtil
{
    internal static Node getParentOfPropertyAssignment(Node node)
    {
        switch (node.Kind)
        {
            case Kind.BinaryExpression:
                return node.AsBinaryExpression().Left.Expression();
            case Kind.CallExpression:
                return node.Arguments()[0];
        }
        throw new InvalidOperationException("Unhandled case in getParentOfPropertyAssignment");
    }

    internal static Symbol getInitializerSymbol(Symbol symbol)
    {
        if (symbol == null || symbol.ValueDeclaration() == null)
        {
            return null;
        }
        var declaration = symbol.ValueDeclaration();
        // For an assignment 'fn.xxx = ...', where 'fn' is a previously declared function or a previously
        // declared const variable initialized with a function expression or arrow function, we add expando
        // property declarations to the function's symbol. This also applies to class expressions in JS files,
        // and empty object literals in JS files when the declaration doesn't have a type annotation.
        if (IsFunctionDeclaration(declaration) || IsInJSFile(declaration) && IsClassDeclaration(declaration))
        {
            return symbol;
        }
        else if (IsVariableDeclaration(declaration) &&
            ((declaration.Parent.Flags & NodeFlags.Const) != 0 || IsInJSFile(declaration)))
        {
            var initializer = declaration.Initializer();
            if (IsExpandoInitializer(declaration, initializer))
            {
                return initializer.Symbol();
            }
        }
        else if (IsBinaryExpression(declaration) && IsInJSFile(declaration))
        {
            var initializer = declaration.AsBinaryExpression().Right;
            if (IsExpandoInitializer(declaration, initializer))
            {
                return initializer.Symbol();
            }
        }
        return null;
    }
}
