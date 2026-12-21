// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/runtimesyntax.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable

// !!! SourceMaps and Comments need to be validated

using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.JsNum;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Transformers.TsTransforms;

/// <summary>Transforms TypeScript-specific runtime syntax into JavaScript-compatible syntax.</summary>
public sealed partial class RuntimeSyntaxTransformer : Transformer
{
    internal CompilerOptions compilerOptions;
    internal Node parentNode;
    internal Node currentNode;
    internal Node currentSourceFile;
    internal Node currentScope; // SourceFile | Block | ModuleBlock | CaseBlock
    internal Dictionary<string, Node> currentScopeFirstDeclarationsOfName;
    internal Node currentEnum;
    internal Node currentNamespace;
    internal ReferenceResolver resolver;
    internal EmitResolver emitResolver;
}

public static partial class TsTransformsUtil
{
    public static Transformer NewRuntimeSyntaxTransformer(TransformOptions opt)
    {
        var compilerOptions = opt.CompilerOptions;
        var emitContext = opt.Context;
        var tx = new RuntimeSyntaxTransformer { compilerOptions = compilerOptions, resolver = opt.Resolver, emitResolver = opt.EmitResolver };
        return tx.NewTransformer(tx.visit, emitContext);
    }
}

public sealed partial class RuntimeSyntaxTransformer
{
    /// <summary>Pushes a new child node onto the ancestor tracking stack, returning the grandparent node to be restored later via `popNode`.</summary>
    internal Node pushNode(Node node)
    {
        var grandparentNode = parentNode;
        parentNode = currentNode;
        currentNode = node;
        return grandparentNode;
    }

    /// <summary>Pops the last child node off the ancestor tracking stack, restoring the grandparent node.</summary>
    internal void popNode(Node grandparentNode)
    {
        currentNode = parentNode;
        parentNode = grandparentNode;
    }

    internal (Node savedCurrentScope, Dictionary<string, Node> savedCurrentScopeFirstDeclarationsOfName) pushScope(Node node)
    {
        var savedCurrentScope = currentScope;
        var savedCurrentScopeFirstDeclarationsOfName = currentScopeFirstDeclarationsOfName;
        switch (node.Kind)
        {
            case Kind.SourceFile:
                currentScope = node;
                currentSourceFile = node;
                currentScopeFirstDeclarationsOfName = null;
                break;
            case Kind.CaseBlock:
            case Kind.ModuleBlock:
            case Kind.Block:
                currentScope = node;
                currentScopeFirstDeclarationsOfName = null;
                break;
            case Kind.FunctionDeclaration:
            case Kind.ClassDeclaration:
            case Kind.VariableStatement:
                recordDeclarationInScope(node);
                break;
        }
        return (savedCurrentScope, savedCurrentScopeFirstDeclarationsOfName);
    }

    internal void popScope(Node savedCurrentScope, Dictionary<string, Node> savedCurrentScopeFirstDeclarationsOfName)
    {
        if (currentScope != savedCurrentScope)
        {
            // only reset the first declaration for a name if we are exiting the scope in which it was declared
            currentScopeFirstDeclarationsOfName = savedCurrentScopeFirstDeclarationsOfName;
        }

        currentScope = savedCurrentScope;
    }

    /// <summary>Visits each node in the AST</summary>
    internal Node visit(Node node)
    {
        var grandparentNode = pushNode(node);
        var (savedCurrentScope, savedCurrentScopeFirstDeclarationsOfName) = pushScope(node);
        try
        {
            if ((node.SubtreeFacts() & SubtreeContainsTypeScript) == 0 && (currentNamespace == null && currentEnum == null || (node.SubtreeFacts() & SubtreeContainsIdentifier) == 0))
            {
                return node;
            }

            switch (node.Kind)
            {
                // TypeScript parameter property modifiers are elided
                case Kind.PublicKeyword:
                case Kind.PrivateKeyword:
                case Kind.ProtectedKeyword:
                case Kind.ReadonlyKeyword:
                case Kind.OverrideKeyword:
                    node = null;
                    break;
                case Kind.EnumDeclaration:
                    node = visitEnumDeclaration(node.AsEnumDeclaration());
                    break;
                case Kind.ModuleDeclaration:
                    node = visitModuleDeclaration(node.AsModuleDeclaration());
                    break;
                case Kind.ClassDeclaration:
                    node = visitClassDeclaration(node.AsClassDeclaration());
                    break;
                case Kind.ClassExpression:
                    node = visitClassExpression(node.AsClassExpression());
                    break;
                case Kind.Constructor:
                    node = visitConstructorDeclaration(node.AsConstructorDeclaration());
                    break;
                case Kind.FunctionDeclaration:
                    node = visitFunctionDeclaration(node.AsFunctionDeclaration());
                    break;
                case Kind.VariableStatement:
                    node = visitVariableStatement(node.AsVariableStatement());
                    break;
                case Kind.ExportDeclaration:
                case Kind.ImportDeclaration:
                case Kind.ImportClause:
                    if (currentNamespace != null && currentScope != null && currentScope.Kind != Kind.Block)
                    {
                        // do not emit ES6 imports and exports since they are illegal inside a namespace
                        node = null;
                    }
                    else
                    {
                        node = Visitor().VisitEachChild(node);
                    }
                    break;
                case Kind.ImportEqualsDeclaration:
                    if (currentNamespace != null && currentScope != null && currentScope.Kind != Kind.Block && node.AsImportEqualsDeclaration().ModuleReference.Kind == Kind.ExternalModuleReference)
                    {
                        // do not emit ES6 imports and exports since they are illegal inside a namespace
                        node = null;
                    }
                    else if (currentNamespace != null && currentScope != null && currentScope.Kind == Kind.Block && node.AsImportEqualsDeclaration().ModuleReference.Kind != Kind.ExternalModuleReference)
                    {
                        // inside a block within a namespace, elide internal import aliases
                        node = null;
                    }
                    else
                    {
                        node = visitImportEqualsDeclaration(node.AsImportEqualsDeclaration());
                    }
                    break;
                case Kind.Identifier:
                    node = visitIdentifier(node);
                    break;
                case Kind.ShorthandPropertyAssignment:
                    node = visitShorthandPropertyAssignment(node.AsShorthandPropertyAssignment());
                    break;
                default:
                    node = Visitor().VisitEachChild(node);
                    break;
            }
            return node;
        }
        finally
        {
            popScope(savedCurrentScope, savedCurrentScopeFirstDeclarationsOfName);
            popNode(grandparentNode);
        }
    }

    /// <summary>Records that a declaration was emitted in the current scope, if it was the first declaration for the provided symbol.</summary>
    internal void recordDeclarationInScope(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableStatement:
                recordDeclarationInScope(node.AsVariableStatement().DeclarationList);
                return;
            case Kind.VariableDeclarationList:
                foreach (var decl in node.AsVariableDeclarationList().Declarations.Nodes)
                {
                    recordDeclarationInScope(decl);
                }
                return;
            case Kind.ArrayBindingPattern:
            case Kind.ObjectBindingPattern:
                foreach (var element in node.Elements())
                {
                    recordDeclarationInScope(element);
                }
                return;
        }
        var name = node.Name();
        if (name != null)
        {
            if (AstUtil.IsIdentifier(name))
            {
                currentScopeFirstDeclarationsOfName ??= new Dictionary<string, Node>();
                var text = name.Text();
                currentScopeFirstDeclarationsOfName.TryAdd(text, node);
            }
            else if (AstUtil.IsBindingPattern(name))
            {
                recordDeclarationInScope(name);
            }
        }
    }

    /// <summary>Determines whether a declaration is the first declaration with the same name emitted in the current scope.</summary>
    internal bool isFirstDeclarationInScope(Node node)
    {
        var name = node.Name();
        if (name != null && AstUtil.IsIdentifier(name))
        {
            var text = name.Text();
            if (currentScopeFirstDeclarationsOfName != null && currentScopeFirstDeclarationsOfName.TryGetValue(text, out var firstDeclaration))
            {
                return firstDeclaration == node;
            }
        }
        return false;
    }

    internal bool isExportOfNamespace(Node node)
    {
        return currentNamespace != null && (currentScope == null || currentScope.Kind != Kind.Block) && (node.ModifierFlags() & ModifierFlags.Export) != 0;
    }

    /// <summary>Gets an expression that represents a property name, such as `"foo"` for the identifier `foo`.</summary>
    internal Node getExpressionForPropertyName(EnumMember member)
    {
        var name = member.Name();
        switch (name.Kind)
        {
            case Kind.PrivateIdentifier:
                return Factory().NewIdentifier("");
            case Kind.ComputedPropertyName:
                var n = name.AsComputedPropertyName();
                // enums don't support computed properties so we always generate the 'expression' part of the name as-is.
                return Visitor().VisitNode(n.Expression);
            case Kind.Identifier:
                return Factory().NewStringLiteral(name.Text(), TokenFlags.None);
            case Kind.StringLiteral: // !!! propagate token flags (will produce new diffs)
                return Factory().NewStringLiteral(name.Text(), TokenFlags.None);
            case Kind.NumericLiteral:
                return Factory().NewNumericLiteral(name.Text(), TokenFlags.None);
            default:
                return name;
        }
    }

    /// <summary>Gets an expression like `E["A"]` that references an enum member.</summary>
    internal Node getEnumQualifiedElement(EnumDeclaration @enum, EnumMember member)
    {
        var prop = getNamespaceQualifiedElement(getNamespaceContainerName(@enum.AsNode()), getExpressionForPropertyName(member));
        EmitContext().AddEmitFlags(prop, EFNoComments | EFNoNestedComments | EFNoSourceMap | EFNoNestedSourceMaps);
        return prop;
    }

    /// <summary>Gets an expression used to refer to a namespace or enum from within the body of its declaration.</summary>
    internal Node getNamespaceContainerName(Node node)
    {
        return Factory().NewGeneratedNameForNode(node);
    }

    /// <summary>Gets an expression used to refer to an export of a namespace or a member of an enum by property name.</summary>
    internal Node getNamespaceQualifiedProperty(Node ns, Node name)
    {
        return Factory().GetNamespaceMemberName(ns, name, new NameOptions { AllowSourceMaps = true });
    }

    /// <summary>Gets an expression used to refer to an export of a namespace or a member of an enum by indexed access.</summary>
    internal Node getNamespaceQualifiedElement(Node ns, Node expression)
    {
        var qualifiedName = EmitContext().Factory.NewElementAccessExpression(ns, null /*questionDotToken*/, expression, NodeFlags.None);
        EmitContext().AssignCommentAndSourceMapRanges(qualifiedName, expression);
        return qualifiedName;
    }

    /// <summary>Gets an expression used within the provided node's container for any exported references.</summary>
    internal Node getExportQualifiedReferenceToDeclaration(Node node)
    {
        if (isExportOfNamespace(node.AsNode()))
        {
            return Factory().GetExternalModuleOrNamespaceExportName(getNamespaceContainerName(currentNamespace), node, false /*allowComments*/, true /*allowSourceMaps*/);
        }
        return Factory().GetDeclarationNameEx(node.AsNode(), new NameOptions { AllowSourceMaps = true });
    }

    internal bool addVarForDeclaration(List<Node> statements, Node node)
    {
        recordDeclarationInScope(node);
        if (!isFirstDeclarationInScope(node))
        {
            return false;
        }

        // var name;
        var name = Factory().GetLocalNameEx(node, new AssignedNameOptions { AllowSourceMaps = true });
        var varDecl = Factory().NewVariableDeclaration(name, null, null, null);
        var varFlags = CoreUtil.IfElse(currentScope == currentSourceFile, NodeFlags.None, NodeFlags.Let);
        var varDecls = Factory().NewVariableDeclarationList(Factory().NewNodeList([varDecl]), varFlags);
        // Replicate modifierVisitor: strip decorators, TypeScript modifiers, and export when in namespace.
        var modifierMask = ~(ModifierFlags.TypeScriptModifier | ModifierFlags.Decorator);
        if (currentNamespace != null)
        {
            modifierMask &= ~ModifierFlags.Export;
        }
        var modifiers = TransformersUtil.ExtractModifiers(EmitContext(), node.Modifiers(), modifierMask);
        var varStatement = Factory().NewVariableStatement(modifiers, varDecls);

        EmitContext().SetOriginal(varDecl, node);
        // !!! synthetic comments
        EmitContext().SetOriginal(varStatement, node);

        // Adjust the source map emit to match the old emitter.
        if (AstUtil.IsEnumDeclaration(node))
        {
            EmitContext().SetSourceMapRange(varDecls, node.Loc);
        }
        else
        {
            EmitContext().SetSourceMapRange(varStatement, node.Loc);
        }

        // Trailing comments for enum declaration should be emitted after the function closure
        // instead of the variable statement:
        //
        //     /** Leading comment*/
        //     enum E {
        //         A
        //     } // trailing comment
        //
        // Should emit:
        //
        //     /** Leading comment*/
        //     var E;
        //     (function (E) {
        //         E[E["A"] = 0] = "A";
        //     })(E || (E = {})); // trailing comment
        //
        EmitContext().SetCommentRange(varStatement, node.Loc);
        EmitContext().AddEmitFlags(varStatement, EFNoTrailingComments);
        statements.Add(varStatement);

        return true;
    }

    internal Node visitEnumDeclaration(EnumDeclaration node)
    {
        if (!shouldEmitEnumDeclaration(node))
        {
            return EmitContext().NewNotEmittedStatement(node.AsNode());
        }

        var statements = new List<Node>();

        // If needed, we should emit a variable declaration for the enum:
        //  var name;
        var varAdded = addVarForDeclaration(statements, node.AsNode());

        // If we emit a leading variable declaration, we should not emit leading comments for the enum body, but we should
        // still emit the comments if we are emitting to a System module.
        var emitFlags = EFNone;
        if (varAdded && (compilerOptions.GetEmitModuleKind() != ModuleKind.System || currentScope != currentSourceFile))
        {
            emitFlags |= EFNoLeadingComments;
        }

        //  x || (x = {})
        //  exports.x || (exports.x = {})
        var enumArg = Factory().NewLogicalORExpression(
            getExportQualifiedReferenceToDeclaration(node.AsNode()),
            Factory().NewAssignmentExpression(
                getExportQualifiedReferenceToDeclaration(node.AsNode()),
                Factory().NewObjectLiteralExpression(Factory().NewNodeList([]), false)));

        if (isExportOfNamespace(node.AsNode()))
        {
            // `localName` is the expression used within this node's containing scope for any local references.
            var localName = Factory().GetLocalNameEx(node.AsNode(), new AssignedNameOptions { AllowSourceMaps = true });

            //  x = (exports.x || (exports.x = {}))
            enumArg = Factory().NewAssignmentExpression(localName, enumArg);
        }

        // (function (name) { ... })(name || (name = {}))
        var enumParamName = Factory().NewGeneratedNameForNode(node.AsNode());
        EmitContext().SetSourceMapRange(enumParamName, node.Name().Loc);

        var enumParam = Factory().NewParameterDeclaration(null, null, enumParamName, null, null, null);
        var enumBody = transformEnumBody(node);
        var enumFunc = Factory().NewFunctionExpression(null, null, null, null, Factory().NewNodeList([enumParam]), null, null, enumBody);
        var enumCall = Factory().NewCallExpression(Factory().NewParenthesizedExpression(enumFunc), null, null, Factory().NewNodeList([enumArg]), NodeFlags.None);
        var enumStatement = Factory().NewExpressionStatement(enumCall);
        EmitContext().SetOriginal(enumStatement, node.AsNode());
        EmitContext().AssignCommentAndSourceMapRanges(enumStatement, node.AsNode());
        EmitContext().AddEmitFlags(enumStatement, emitFlags);
        statements.Add(enumStatement);
        return Factory().NewSyntaxList(statements.ToArray());
    }

    /// <summary>Transforms the body of an enum declaration.</summary>
    internal Node transformEnumBody(EnumDeclaration node)
    {
        var savedCurrentEnum = currentEnum;
        currentEnum = node.AsNode();

        // visit the children of `node` in advance to capture any references to enum members
        node = Visitor().VisitEachChild(node.AsNode()).AsEnumDeclaration();

        var statements = new List<Node>();
        for (var i = 0; i < node.Members.Nodes.Length; i++)
        {
            //  E[E["A"] = 0] = "A";
            transformEnumMember(
                statements,
                node,
                i);
        }

        var statementList = Factory().NewNodeList(statements.ToArray());
        statementList.Loc = node.Members.Loc;

        currentEnum = savedCurrentEnum;
        return Factory().NewBlock(statementList, true /*multiline*/);
    }

    /// <summary>Transforms an enum member into a statement. It is expected that `enum` has already been visited.</summary>
    internal void transformEnumMember(
        List<Node> statements,
        EnumDeclaration @enum,
        int index)
    {
        var memberNode = @enum.Members.Nodes[index];
        var member = memberNode.AsEnumMember();

        var savedParent = parentNode;
        parentNode = currentNode;
        currentNode = memberNode;

        //  E[E["A"] = x] = "A";
        //             ^
        var expression = member.Initializer; // NOTE: already visited

        bool useExplicitReverseMapping;

        var parseNode = EmitContext().ParseNode(memberNode);
        var result = emitResolver.GetEnumMemberValue(parseNode);
        switch (result.Value)
        {
            case Number value:
                expression = CoreUtil.Coalesce(TsTransformsUtil.constantExpression(value, Factory()), expression);
                useExplicitReverseMapping = true;
                break;
            case string value:
                expression = CoreUtil.Coalesce(TsTransformsUtil.constantExpression(value, Factory()), expression);
                useExplicitReverseMapping = false;
                break;
            default:
                if (expression == null)
                {
                    expression = Factory().NewVoidZeroExpression();
                }
                useExplicitReverseMapping = !result.IsSyntacticallyString;
                break;
        }

        // Define the enum member property:
        //  E[E["A"] = 0] = "A";
        //    ^^^^^^^^--_____
        expression = Factory().NewAssignmentExpression(
            getEnumQualifiedElement(@enum, member),
            expression);

        if (useExplicitReverseMapping)
        {
            //  E[E["A"] = 0] = "A";
            //  ^^--------------^^^^^
            expression = Factory().NewAssignmentExpression(
                Factory().NewElementAccessExpression(
                    getNamespaceContainerName(@enum.AsNode()),
                    null, /*questionDotToken*/
                    expression,
                    NodeFlags.None),
                getExpressionForPropertyName(member));
        }

        var memberStatement = Factory().NewExpressionStatement(expression);
        EmitContext().AssignCommentAndSourceMapRanges(expression, member.AsNode());
        EmitContext().AssignCommentAndSourceMapRanges(memberStatement, member.AsNode());
        statements.Add(memberStatement);

        currentNode = parentNode;
        parentNode = savedParent;
    }

    internal Node visitModuleDeclaration(ModuleDeclaration node)
    {
        if (!shouldEmitModuleDeclaration(node))
        {
            return EmitContext().NewNotEmittedStatement(node.AsNode());
        }

        var statements = new List<Node>();

        // If needed, we should emit a variable declaration for the module:
        //  var name;
        var varAdded = addVarForDeclaration(statements, node.AsNode());

        // If we emit a leading variable declaration, we should not emit leading comments for the module body, but we should
        // still emit the comments if we are emitting to a System module.
        var emitFlags = EFNone;
        if (varAdded && (compilerOptions.GetEmitModuleKind() != ModuleKind.System || currentScope != currentSourceFile))
        {
            emitFlags |= EFNoLeadingComments;
        }

        //  x || (x = {})
        //  exports.x || (exports.x = {})
        var moduleArg = Factory().NewLogicalORExpression(
            getExportQualifiedReferenceToDeclaration(node.AsNode()),
            Factory().NewAssignmentExpression(
                getExportQualifiedReferenceToDeclaration(node.AsNode()),
                Factory().NewObjectLiteralExpression(Factory().NewNodeList([]), false)));

        if (isExportOfNamespace(node.AsNode()))
        {
            // `localName` is the expression used within this node's containing scope for any local references.
            var localName = Factory().GetLocalNameEx(node.AsNode(), new AssignedNameOptions { AllowSourceMaps = true });

            //  x = (exports.x || (exports.x = {}))
            moduleArg = Factory().NewAssignmentExpression(localName, moduleArg);
        }

        // (function (name) { ... })(name || (name = {}))
        var moduleParamName = Factory().NewGeneratedNameForNode(node.AsNode());
        EmitContext().SetSourceMapRange(moduleParamName, node.Name().Loc);

        var moduleParam = Factory().NewParameterDeclaration(null, null, moduleParamName, null, null, null);
        var moduleBody = transformModuleBody(node, getNamespaceContainerName(node.AsNode()));
        var moduleFunc = Factory().NewFunctionExpression(null, null, null, null, Factory().NewNodeList([moduleParam]), null, null, moduleBody);
        var moduleCall = Factory().NewCallExpression(Factory().NewParenthesizedExpression(moduleFunc), null, null, Factory().NewNodeList([moduleArg]), NodeFlags.None);
        var moduleStatement = Factory().NewExpressionStatement(moduleCall);
        EmitContext().SetOriginal(moduleStatement, node.AsNode());
        EmitContext().AssignCommentAndSourceMapRanges(moduleStatement, node.AsNode());
        EmitContext().AddEmitFlags(moduleStatement, emitFlags);
        statements.Add(moduleStatement);
        return Factory().NewSyntaxList(statements.ToArray());
    }

    internal Node transformModuleBody(ModuleDeclaration node, Node namespaceLocalName)
    {
        var savedCurrentNamespace = currentNamespace;
        var savedCurrentScope = currentScope;
        var savedCurrentScopeFirstDeclarationsOfName = currentScopeFirstDeclarationsOfName;

        currentNamespace = node.AsNode();
        currentScopeFirstDeclarationsOfName = null;

        Node[] statements = null;
        EmitContext().StartVariableEnvironment();

        TextRange statementsLocation = default;
        TextRange blockLocation = default;
        if (node.Body != null)
        {
            if (node.Body.Kind == Kind.ModuleBlock)
            {
                // visit the children of `node` in advance to capture any references to namespace members
                node = Visitor().VisitEachChild(node.AsNode()).AsModuleDeclaration();
                var body = node.Body.AsModuleBlock();
                statements = body.Statements.Nodes;
                statementsLocation = body.Statements.Loc;
                blockLocation = body.Loc;
            }
            else
            { // node.Body.Kind == Kind.ModuleDeclaration
                // !!! Strada didn't do this; why?
                // tx.currentScope = node.AsNode()
                (statements, _) = Visitor().VisitSlice([node.Body]);
                var moduleBlock = TsTransformsUtil.getInnermostModuleDeclarationFromDottedModule(node).Body.AsModuleBlock();
                statementsLocation = moduleBlock.Statements.Loc.WithPos(-1);
            }
        }

        currentNamespace = savedCurrentNamespace;
        currentScope = savedCurrentScope;
        currentScopeFirstDeclarationsOfName = savedCurrentScopeFirstDeclarationsOfName;

        statements = EmitContext().EndAndMergeVariableEnvironment(statements);
        var statementList = Factory().NewNodeList(statements);
        statementList.Loc = statementsLocation;
        var block = Factory().NewBlock(statementList, true /*multiline*/);
        block.Loc = blockLocation;

        //  namespace hello.hi.world {
        //       function foo() {}
        //
        //       // TODO, blah
        //  }
        //
        // should be emitted as
        //
        //  var hello;
        //  (function (hello) {
        //      var hi;
        //      (function (hi) {
        //          var world;
        //          (function (world) {
        //              function foo() { }
        //              // TODO, blah
        //          })(world = hi.world || (hi.world = {}));
        //      })(hi = hello.hi || (hello.hi = {}));
        //  })(hello || (hello = {}));
        //
        // We only want to emit comment on the namespace which contains block body itself, not the containing namespaces.
        if (node.Body == null || node.Body.Kind != Kind.ModuleBlock)
        {
            EmitContext().AddEmitFlags(block, EFNoComments);
        }
        return block;
    }

    internal Node visitImportEqualsDeclaration(ImportEqualsDeclaration node)
    {
        if (node.ModuleReference.Kind == Kind.ExternalModuleReference)
        {
            return Visitor().VisitEachChild(node.AsNode());
        }

        var moduleReference = Factory().CreateExpressionFromEntityName(node.ModuleReference);
        if (AstUtil.IsIdentifier(moduleReference))
        {
            moduleReference = visitExpressionIdentifier(moduleReference);
        }
        else
        {
            moduleReference = Visitor().VisitNode(moduleReference);
        }
        EmitContext().SetEmitFlags(moduleReference, EFNoComments | EFNoNestedComments);
        if (!isExportOfNamespace(node.AsNode()))
        {
            //  export var ${name} = ${moduleReference};
            //  var ${name} = ${moduleReference};
            var varDecl = Factory().NewVariableDeclaration(node.Name(), null /*exclamationToken*/, null /*type*/, moduleReference);
            EmitContext().SetOriginal(varDecl, node.AsNode());
            var varList = Factory().NewVariableDeclarationList(Factory().NewNodeList([varDecl]), NodeFlags.None);
            var varModifiers = TransformersUtil.ExtractModifiers(EmitContext(), node.Modifiers(), ModifierFlags.Export);
            var varStatement = Factory().NewVariableStatement(varModifiers, varList);
            EmitContext().SetOriginal(varStatement, node.AsNode());
            EmitContext().AssignCommentAndSourceMapRanges(varStatement, node.AsNode());
            return varStatement;
        }
        else
        {
            // exports.${name} = ${moduleReference};
            var statement = createExportStatement(node.Name(), moduleReference, node.Loc, node.Loc, node.AsNode());
            statement.Loc = node.Loc;
            return statement;
        }
    }

    internal Node visitVariableStatement(VariableStatement node)
    {
        if (isExportOfNamespace(node.AsNode()))
        {
            var expressions = new List<Node>();
            foreach (var declaration in node.DeclarationList.AsVariableDeclarationList().Declarations.Nodes)
            {
                var v = declaration.AsVariableDeclaration();
                if (v.Initializer == null)
                {
                    continue;
                }
                if (AstUtil.IsBindingPattern(v.Name()))
                {
                    var expression = TransformersUtil.FlattenDestructuringAssignment(
                        this,
                        Visitor().VisitNode(declaration),
                        false, /*needsValue*/
                        FlattenLevel.All,
                        createNamespaceExportExpression);
                    if (expression != null)
                    {
                        expressions.Add(expression);
                    }
                }
                else
                {
                    var expression = TransformersUtil.ConvertVariableDeclarationToAssignmentExpression(EmitContext(), v);
                    if (expression != null)
                    {
                        expressions.Add(expression);
                    }
                }
            }
            if (expressions.Count == 0)
            {
                return null;
            }
            var inlined = Factory().InlineExpressions(expressions.ToArray());
            var statement = Factory().NewExpressionStatement(inlined);
            EmitContext().SetOriginal(statement, node.AsNode());
            EmitContext().AssignCommentAndSourceMapRanges(statement, node.AsNode());

            // re-visit as the new node
            var savedCurrent = currentNode;
            currentNode = statement;
            statement = Visitor().VisitEachChild(statement);
            currentNode = savedCurrent;
            return statement;
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    /// <summary>
    /// createNamespaceExportExpression creates an assignment to a namespace member for use as a
    /// callback during destructuring flattening.
    /// </summary>
    internal Node createNamespaceExportExpression(Node exportName, Node exportValue, TextRange? location)
    {
        var memberName = getNamespaceQualifiedProperty(getNamespaceContainerName(currentNamespace), exportName);
        var expression = Factory().NewAssignmentExpression(memberName, exportValue);
        if (location != null)
        {
            expression.Loc = location.Value;
        }
        return expression;
    }

    internal Node visitFunctionDeclaration(FunctionDeclaration node)
    {
        if (isExportOfNamespace(node.AsNode()))
        {
            var updated = Factory().UpdateFunctionDeclaration(
                node,
                Visitor().VisitModifiers(TransformersUtil.ExtractModifiers(EmitContext(), node.Modifiers(), ~ModifierFlags.Export)),
                node.AsteriskToken,
                Visitor().VisitNode(node.Name()),
                null, /*typeParameters*/
                Visitor().VisitNodes(node.Parameters),
                null, /*returnType*/
                null, /*fullSignature*/
                Visitor().VisitNode(node.Body));
            var export = createExportStatementForDeclaration(node.AsNode());
            if (export != null)
            {
                return Factory().NewSyntaxList([updated, export]);
            }
            return updated;
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal List<ParameterDeclaration> getParameterProperties(Node constructor)
    {
        List<ParameterDeclaration> parameterProperties = null;
        if (constructor != null)
        {
            foreach (var parameter in constructor.Parameters())
            {
                if (AstUtil.IsParameterPropertyDeclaration(parameter, constructor))
                {
                    parameterProperties ??= new List<ParameterDeclaration>();
                    parameterProperties.Add(parameter.AsParameterDeclaration());
                }
            }
        }
        return parameterProperties;
    }

    internal Node visitClassDeclaration(ClassDeclaration node)
    {
        var exported = isExportOfNamespace(node.AsNode());
        ModifierList modifiers;
        if (exported)
        {
            modifiers = Visitor().VisitModifiers(TransformersUtil.ExtractModifiers(EmitContext(), node.Modifiers(), ~ModifierFlags.ExportDefault));
        }
        else
        {
            modifiers = Visitor().VisitModifiers(node.Modifiers());
        }

        var name = Visitor().VisitNode(node.Name());
        if (name == null && (exported ||
            AstUtil.ChildIsDecorated(compilerOptions.ExperimentalDecorators.IsTrue(), node.AsNode(), null) ||
            (node.ModifierFlags() & ModifierFlags.ExportDefault) != ModifierFlags.ExportDefault &&
                AstUtil.NodeIsDecorated(compilerOptions.ExperimentalDecorators.IsTrue(), node.AsNode(), null, null)))
        {
            name = Factory().NewGeneratedNameForNode(node.AsNode());
        }
        var heritageClauses = Visitor().VisitNodes(node.HeritageClauses);
        var members = Visitor().VisitNodes(node.Members);
        var parameterProperties = getParameterProperties(CoreUtil.Find<Node>(node.Members.Nodes, AstUtil.IsConstructorDeclaration));

        if (parameterProperties != null && parameterProperties.Count > 0)
        {
            List<Node> newMembers = null;
            foreach (var parameter in parameterProperties)
            {
                if (AstUtil.IsIdentifier(parameter.Name()))
                {
                    var parameterProperty = Factory().NewPropertyDeclaration(
                        null, /*modifiers*/
                        parameter.Name().Clone(Factory()),
                        null, /*questionOrExclamationToken*/
                        null, /*type*/
                        null /*initializer*/);
                    EmitContext().SetOriginal(parameterProperty, parameter.AsNode());
                    newMembers ??= new List<Node>();
                    newMembers.Add(parameterProperty);
                }
            }
            if (newMembers != null && newMembers.Count > 0)
            {
                newMembers.AddRange(members.Nodes);
                members = Factory().NewNodeList(newMembers.ToArray());
                members.Loc = node.Members.Loc;
            }
        }

        var updated = Factory().UpdateClassDeclaration(node, modifiers, name, null /*typeParameters*/, heritageClauses, members);
        if (exported)
        {
            var export = createExportStatementForDeclaration(node.AsNode());
            if (export != null)
            {
                return Factory().NewSyntaxList([updated, export]);
            }
        }
        return updated;
    }

    internal Node visitClassExpression(ClassExpression node)
    {
        var modifiers = Visitor().VisitModifiers(TransformersUtil.ExtractModifiers(EmitContext(), node.Modifiers(), ~ModifierFlags.ExportDefault));
        var name = Visitor().VisitNode(node.Name());
        var heritageClauses = Visitor().VisitNodes(node.HeritageClauses);
        var members = Visitor().VisitNodes(node.Members);
        var parameterProperties = getParameterProperties(CoreUtil.Find<Node>(node.Members.Nodes, AstUtil.IsConstructorDeclaration));

        if (parameterProperties != null && parameterProperties.Count > 0)
        {
            List<Node> newMembers = null;
            foreach (var parameter in parameterProperties)
            {
                if (AstUtil.IsIdentifier(parameter.Name()))
                {
                    var parameterProperty = Factory().NewPropertyDeclaration(
                        null, /*modifiers*/
                        parameter.Name().Clone(Factory()),
                        null, /*questionOrExclamationToken*/
                        null, /*type*/
                        null /*initializer*/);
                    EmitContext().SetOriginal(parameterProperty, parameter.AsNode());
                    newMembers ??= new List<Node>();
                    newMembers.Add(parameterProperty);
                }
            }
            if (newMembers != null && newMembers.Count > 0)
            {
                newMembers.AddRange(members.Nodes);
                members = Factory().NewNodeList(newMembers.ToArray());
                members.Loc = node.Members.Loc;
            }
        }

        return Factory().UpdateClassExpression(node, modifiers, name, null /*typeParameters*/, heritageClauses, members);
    }

    internal Node visitConstructorDeclaration(ConstructorDeclaration node)
    {
        var modifiers = Visitor().VisitModifiers(node.Modifiers());
        var parameters = EmitContext().VisitParameters(node.ParameterList(), Visitor());
        var body = visitConstructorBody(node.Body.AsBlock(), node.AsNode());
        return Factory().UpdateConstructorDeclaration(node, modifiers, null /*typeParameters*/, parameters, null /*returnType*/, null /*fullSignature*/, body);
    }

    internal Node visitConstructorBody(Block body, Node constructor)
    {
        var parameterProperties = getParameterProperties(constructor);
        if (parameterProperties == null || parameterProperties.Count == 0)
        {
            return EmitContext().VisitFunctionBody(body.AsNode(), Visitor());
        }

        var grandparentOfBody = pushNode(body.AsNode());
        var (savedCurrentScope, savedCurrentScopeFirstDeclarationsOfName) = pushScope(body.AsNode());

        EmitContext().StartVariableEnvironment();
        var (prologue, rest) = Factory().SplitStandardPrologue(body.Statements.Nodes);
        var statements = new List<Node>(prologue ?? []);

        // Transform parameters into property assignments. Transforms this:
        //
        //  constructor (public x, public y) {
        //  }
        //
        // Into this:
        //
        //  constructor (x, y) {
        //      this.x = x;
        //      this.y = y;
        //  }
        //

        var parameterPropertyAssignments = new List<Node>();
        foreach (var parameter in parameterProperties)
        {
            if (AstUtil.IsIdentifier(parameter.Name()))
            {
                var propertyName = parameter.Name().Clone(Factory());
                propertyName.Parent = parameter.Name().Parent; // .Parent set to get node to printback using text from original file instead of processed text; TODO: this should be achievable via EmitFlags instead
                EmitContext().AddEmitFlags(propertyName, EFNoComments | EFNoSourceMap);

                var localName = parameter.Name().Clone(Factory());
                localName.Parent = parameter.Name().Parent; // .Parent set to get node to printback using text from original file instead of processed text; TODO: this should be achievable via EmitFlags instead
                EmitContext().AddEmitFlags(localName, EFNoComments);

                var parameterProperty = Factory().NewExpressionStatement(
                    Factory().NewAssignmentExpression(
                        Factory().NewPropertyAccessExpression(
                            Factory().NewThisExpression(),
                            null, /*questionDotToken*/
                            propertyName,
                            NodeFlags.None),
                        localName));
                EmitContext().SetOriginal(parameterProperty, parameter.AsNode());
                EmitContext().AddEmitFlags(parameterProperty, EFStartOnNewLine);
                parameterPropertyAssignments.Add(parameterProperty);
            }
        }

        var superPath = TransformersUtil.FindSuperStatementIndexPath(rest, 0);

        if (superPath != null && superPath.Length > 0)
        {
            statements.AddRange(transformConstructorBodyWorker(rest, superPath, parameterPropertyAssignments));
        }
        else
        {
            statements.AddRange(parameterPropertyAssignments);
            statements.AddRange(Visitor().VisitSlice(rest).result ?? []);
        }

        var merged = EmitContext().EndAndMergeVariableEnvironment(statements.ToArray());
        var statementList = Factory().NewNodeList(merged);
        statementList.Loc = body.Statements.Loc;

        popScope(savedCurrentScope, savedCurrentScopeFirstDeclarationsOfName);
        popNode(grandparentOfBody);
        var updated = Factory().NewBlock(statementList /*multiline*/, true);
        EmitContext().SetOriginal(updated, body.AsNode());
        updated.Loc = body.Loc;
        return updated;
    }

    internal List<Node> transformConstructorBodyWorker(Node[] statementsIn, int[] superPath, List<Node> initializerStatements)
    {
        var statementsOut = new List<Node>();
        var superStatementIndex = superPath[0];
        var superStatement = statementsIn[superStatementIndex];

        // visit up to the statement containing `super`
        statementsOut.AddRange(Visitor().VisitSlice(statementsIn[..superStatementIndex]).result ?? []);

        // if the statement containing `super` is a `try` statement, transform the body of the `try` block
        if (AstUtil.IsTryStatement(superStatement))
        {
            var tryStatement = superStatement.AsTryStatement();
            var tryBlock = tryStatement.TryBlock.AsBlock();

            // keep track of hierarchy as we descend
            var grandparentOfTryStatement = pushNode(tryStatement.AsNode());
            var grandparentOfTryBlock = pushNode(tryBlock.AsNode());
            var (savedCurrentScope, savedCurrentScopeFirstDeclarationsOfName) = pushScope(tryBlock.AsNode());

            // visit the `try` block
            var tryBlockStatements = transformConstructorBodyWorker(
                tryBlock.Statements.Nodes,
                superPath[1..],
                initializerStatements);

            // restore hierarchy as we ascend to the `try` statement
            popScope(savedCurrentScope, savedCurrentScopeFirstDeclarationsOfName);
            popNode(grandparentOfTryBlock);

            var tryBlockStatementList = Factory().NewNodeList(tryBlockStatements.ToArray());
            tryBlockStatementList.Loc = tryBlock.Statements.Loc;
            statementsOut.Add(Factory().UpdateTryStatement(
                tryStatement,
                Factory().UpdateBlock(tryBlock, tryBlockStatementList, tryBlock.MultiLine),
                Visitor().VisitNode(tryStatement.CatchClause),
                Visitor().VisitNode(tryStatement.FinallyBlock)));

            // restore hierarchy as we ascend to the parent of the `try` statement
            popNode(grandparentOfTryStatement);
        }
        else
        {
            // visit the statement containing `super`
            statementsOut.AddRange(Visitor().VisitSlice(statementsIn[superStatementIndex..(superStatementIndex + 1)]).result ?? []);

            // insert the initializer statements
            statementsOut.AddRange(initializerStatements);
        }

        // visit the statements after `super`
        statementsOut.AddRange(Visitor().VisitSlice(statementsIn[(superStatementIndex + 1)..]).result ?? []);
        return statementsOut;
    }

    internal Node visitShorthandPropertyAssignment(ShorthandPropertyAssignment node)
    {
        var name = node.Name();
        var exportedOrImportedName = visitExpressionIdentifier(name);
        if (exportedOrImportedName != name)
        {
            var expression = exportedOrImportedName;
            if (node.ObjectAssignmentInitializer != null)
            {
                var equalsToken = node.EqualsToken;
                if (equalsToken == null)
                {
                    equalsToken = Factory().NewToken(Kind.EqualsToken);
                }
                expression = Factory().NewBinaryExpression(
                    null, /*modifiers*/
                    expression,
                    null, /*typeNode*/
                    equalsToken,
                    Visitor().VisitNode(node.ObjectAssignmentInitializer));
            }

            var updated = Factory().NewPropertyAssignment(null /*modifiers*/, node.Name(), null /*postfixToken*/, null /*typeNode*/, expression);
            updated.Loc = node.Loc;
            EmitContext().SetOriginal(updated, node.AsNode());
            EmitContext().AssignCommentAndSourceMapRanges(updated, node.AsNode());
            return updated;
        }
        return Factory().UpdateShorthandPropertyAssignment(
            node,
            null, /*modifiers*/
            exportedOrImportedName,
            null, /*postfixToken*/
            null, /*typeNode*/
            node.EqualsToken,
            Visitor().VisitNode(node.ObjectAssignmentInitializer));
    }

    internal Node visitIdentifier(Node node)
    {
        if (TransformersUtil.IsIdentifierReference(node, parentNode))
        {
            return visitExpressionIdentifier(node);
        }
        return node;
    }

    internal Node visitExpressionIdentifier(Node node)
    {
        if ((currentEnum != null || currentNamespace != null) && !TransformersUtil.IsGeneratedIdentifier(EmitContext(), node) && !TransformersUtil.IsLocalName(EmitContext(), node))
        {
            var location = EmitContext().MostOriginal(node.AsNode());
            var container = resolver.GetReferencedExportContainer(location, false /*prefixLocals*/);
            if (container != null && (AstUtil.IsEnumDeclaration(container) || AstUtil.IsModuleDeclaration(container)))
            {
                var containerName = getNamespaceContainerName(container);

                var memberName = node.Clone(Factory());
                EmitContext().SetEmitFlags(memberName, EFNoComments | EFNoSourceMap);

                var expression = Factory().GetNamespaceMemberName(containerName, memberName, new NameOptions { AllowSourceMaps = true });
                EmitContext().AssignCommentAndSourceMapRanges(expression, node.AsNode());
                return expression;
            }
        }
        return node;
    }

    internal Node createExportStatementForDeclaration(Node node)
    {
        var exportName = Factory().GetExternalModuleOrNamespaceExportName(getNamespaceContainerName(currentNamespace), node, false /*allowComments*/, true /*allowSourceMaps*/);
        var localName = Factory().GetLocalName(node);
        var expression = Factory().NewAssignmentExpression(exportName, localName);
        var exportAssignmentSourceMapRange = node.Loc;
        if (node.Name() != null)
        {
            exportAssignmentSourceMapRange = exportAssignmentSourceMapRange.WithPos(node.Name().Pos());
        }
        EmitContext().SetSourceMapRange(expression, exportAssignmentSourceMapRange);

        var statement = Factory().NewExpressionStatement(expression);
        var exportStatementSourceMapRange = node.Loc.WithPos(-1);
        EmitContext().SetSourceMapRange(statement, exportStatementSourceMapRange);
        return statement;
    }

    internal Node createExportAssignment(Node name, Node expression, TextRange exportAssignmentSourceMapRange, Node original)
    {
        var exportName = getNamespaceQualifiedProperty(getNamespaceContainerName(currentNamespace), name);
        var exportAssignment = Factory().NewAssignmentExpression(exportName, expression);
        EmitContext().SetOriginal(exportAssignment, original);
        EmitContext().SetSourceMapRange(exportAssignment, exportAssignmentSourceMapRange);
        return exportAssignment;
    }

    internal Node createExportStatement(Node name, Node expression, TextRange exportAssignmentSourceMapRange, TextRange exportStatementSourceMapRange, Node original)
    {
        var exportStatement = Factory().NewExpressionStatement(createExportAssignment(name, expression, exportAssignmentSourceMapRange, original));
        EmitContext().SetOriginal(exportStatement, original);
        EmitContext().SetSourceMapRange(exportStatement, exportStatementSourceMapRange);
        return exportStatement;
    }

    internal bool shouldEmitEnumDeclaration(EnumDeclaration node)
    {
        return !AstUtil.IsEnumConst(node.AsNode()) || compilerOptions.ShouldPreserveConstEnums();
    }

    internal bool shouldEmitModuleDeclaration(ModuleDeclaration node)
    {
        var pn = EmitContext().ParseNode(node.AsNode());
        if (pn == null)
        {
            // If we can't find a parse tree node, assume the node is instantiated.
            return true;
        }
        return AstUtil.IsInstantiatedModule(pn, compilerOptions.ShouldPreserveConstEnums());
    }
}

public static partial class TsTransformsUtil
{
    internal static ModuleDeclaration getInnermostModuleDeclarationFromDottedModule(ModuleDeclaration moduleDeclaration)
    {
        while (moduleDeclaration.Body != null && moduleDeclaration.Body.Kind == Kind.ModuleDeclaration)
        {
            moduleDeclaration = moduleDeclaration.Body.AsModuleDeclaration();
        }
        return moduleDeclaration;
    }
}
