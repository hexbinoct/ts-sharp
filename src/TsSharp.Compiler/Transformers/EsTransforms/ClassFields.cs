// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/classfields.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Scanning;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Transformers.EsTransforms.classFacts;
using static TsSharp.Transformers.EsTransforms.EsTransformsUtil;
using Debug = TsSharp.Core.Debug;

namespace TsSharp.Transformers.EsTransforms;

/// <summary>classFacts tracks various facts about a class being transformed.</summary>
[Flags]
internal enum classFacts
{
    classFactsNone = 0,
    classFactsClassWasDecorated = 1 << 0,
    classFactsNeedsClassConstructorReference = 1 << 1,
    classFactsNeedsClassSuperReference = 1 << 2,
    classFactsNeedsSubstitutionForThisInClassStaticField = 1 << 3,
    classFactsWillHoistInitializersToConstructor = 1 << 4,
}

/// <summary>
/// privateIdentifierKind represents the kind of private identifier declaration.
/// privateIdentifierInfo stores information about a private identifier during transformation.
/// </summary>
internal sealed class privateIdentifierInfo
{
    internal PrivateIdentifierKind kind;
    // brandCheckIdentifier can contain:
    //  - For instance field: The WeakMap that will be the storage for the field.
    //  - For instance methods or accessors: The WeakSet that will be used for brand checking.
    //  - For static members: The constructor that will be used for brand checking.
    internal Node brandCheckIdentifier;
    // isStatic stores if the identifier is static or not.
    internal bool isStatic;
    // isValid stores if the identifier declaration is valid or not. Reserved names (e.g. #constructor)
    // or duplicate identifiers are considered invalid.
    internal bool isValid;
    // variableName contains the variable that will serve as the storage for a static field.
    internal Node variableName;
    // methodName is the identifier for a variable that will contain the private method implementation.
    internal Node methodName;
    // getterName is the identifier for a variable that will contain the private get accessor implementation, if any.
    internal Node getterName;
    // setterName is the identifier for a variable that will contain the private set accessor implementation, if any.
    internal Node setterName;
}

/// <summary>privateEnvironmentData stores class-scoped environment data for private identifiers.</summary>
internal struct privateEnvironmentData
{
    // className is used for prefixing generated variable names.
    internal Node className;
    // weakSetName is used for brand check on private methods.
    internal Node weakSetName;
}

/// <summary>
/// privateEnvironment stores a map of private identifier names to their transform info.
/// Like Strada, it uses two separate maps: one for non-generated identifiers (keyed by text)
/// and one for generated identifiers (keyed by original AST node). This prevents collisions
/// when different auto-accessors produce generated backing field names with the same text.
/// </summary>
internal sealed class privateEnvironment
{
    internal privateEnvironmentData data;
    internal Dictionary<string, privateIdentifierInfo> members;
    internal Dictionary<Node, privateIdentifierInfo> generatedIdentifiers;
}

/// <summary>classLexicalEnvironment stores information about the lexical environment of a class.</summary>
internal sealed class classLexicalEnvironment
{
    internal classFacts facts;
    // classConstructor is used for brand checks on static members, and `this` references in static initializers.
    internal Node classConstructor;
    internal Node classThis;
    // superClassReference is used for `super` references in static initializers.
    internal Node superClassReference;
}

/// <summary>classLexicalEnv is a linked list of class lexical environments.</summary>
internal sealed class classLexicalEnv
{
    internal classLexicalEnv previous;
    internal classLexicalEnvironment data;
    internal privateEnvironment privateEnv;
}

internal sealed partial class classFieldsTransformer : Transformer
{
    internal CompilerOptions compilerOptions;
    internal ReferenceResolver resolver;

    // Computed configuration flags
    internal bool shouldTransformInitializersUsingSet;
    internal bool shouldTransformInitializersUsingDefine;
    internal bool shouldTransformInitializers;
    internal bool shouldTransformPrivateElementsOrClassStaticBlocks;
    internal bool shouldTransformAutoAccessors;
    internal bool shouldTransformThisInStaticInitializers;
    internal bool shouldTransformSuperInStaticInitializers;
    internal bool shouldTransformPrivateStaticElementsInFile;
    internal bool legacyDecorators;

    // pendingExpressions tracks what computed name expressions originating from elided names
    // must be inlined at the next execution site, in document order.
    internal List<Node> pendingExpressions;
    // pendingStatements tracks what computed name expression statements and static property
    // initializers must be emitted at the next execution site, in document order (for decorated classes).
    internal List<Node> pendingStatements;
    internal classLexicalEnv lexicalEnvironment;
    internal Node currentClassContainer;
    internal Node currentClassElement;
    // classAliases maps class declarations to alias identifiers for substituting class name
    // references in static initializers. Replaces Strada's onSubstituteNode/trySubstituteClassAlias.
    internal Dictionary<Node, Node> classAliases;
    internal readonly Set<Node> enclosingClassDeclarations = new();
    internal bool inIterationStatement;
    // insideComputedPropertyName replaces Strada's onEmitNode for ComputedPropertyName, which
    // switches to the outer lexical environment. Used by visitThisExpression() to apply
    // the outer environment's substitution without requiring currentClassElement to be static.
    internal bool insideComputedPropertyName;
    internal Node parentNode;
    internal Node currentNode;

    // Visitors
    internal NodeVisitor modifierVisitor;
    internal NodeVisitor discardedValueVisitor;
    internal NodeVisitor heritageClauseVisitor;
    internal NodeVisitor assignmentTargetVisitor;
    internal NodeVisitor classElementVisitor;
    internal NodeVisitor accessorFieldResultVisitor;
    internal NodeVisitor arrayAssignmentElementVisitor;
    internal NodeVisitor objectAssignmentElementVisitor;
    internal NodeVisitor substitutionVisitor;

    // Pre-bound callbacks to avoid repeated closure allocation.
    internal Func<Node, bool> isAnonymousClassNeedingAssignedName;
}

public static partial class EsTransformsUtil
{
    internal static Transformer newClassFieldsTransformer(TransformOptions opts)
    {
        var languageVersion = opts.CompilerOptions.GetEmitScriptTarget();
        var useDefineForClassFields = opts.CompilerOptions.GetUseDefineForClassFields();

        // When targeting ESNext+ with useDefineForClassFields (the default), there are no class
        // field transformations to perform and no prior transform sets EFTransformPrivateStaticElements,
        // so every node would be returned unchanged. Skip entirely.
        if (languageVersion >= ScriptTarget.ESNext && useDefineForClassFields)
        {
            return null;
        }

        var tx = new classFieldsTransformer
        {
            compilerOptions = opts.CompilerOptions,
            resolver = opts.Resolver,
            legacyDecorators = opts.CompilerOptions.ExperimentalDecorators.IsTrue(),
        };

        // Always transform field initializers using Set semantics when `useDefineForClassFields: false`.
        tx.shouldTransformInitializersUsingSet = !useDefineForClassFields;

        // Transform field initializers using Define semantics when `useDefineForClassFields: true` and target < ES2022.
        tx.shouldTransformInitializersUsingDefine = useDefineForClassFields && languageVersion < ScriptTarget.ES2022;

        tx.shouldTransformInitializers = tx.shouldTransformInitializersUsingSet || tx.shouldTransformInitializersUsingDefine;

        // We need to transform private members and class static blocks when target < ES2022.
        tx.shouldTransformPrivateElementsOrClassStaticBlocks = languageVersion < ScriptTarget.ES2022;

        // We need to transform `accessor` fields when target < ESNext.
        // We may need to transform `accessor` fields when `useDefineForClassFields: false`
        tx.shouldTransformAutoAccessors = languageVersion < ScriptTarget.ESNext;

        // We need to transform `this` in a static initializer into a reference to the class
        // when target < ES2022 since the assignment will be moved outside of the class body.
        tx.shouldTransformThisInStaticInitializers = languageVersion < ScriptTarget.ES2022;

        // Since target is always >= ES2015, this is always the same as
        // shouldTransformThisInStaticInitializers.
        tx.shouldTransformSuperInStaticInitializers = tx.shouldTransformThisInStaticInitializers;

        var result = tx.NewTransformer(tx.visit, opts.Context);
        tx.modifierVisitor = tx.EmitContext().NewNodeVisitor(tx.visitModifier);
        tx.discardedValueVisitor = tx.EmitContext().NewNodeVisitor(tx.visitDiscardedValue);
        tx.heritageClauseVisitor = tx.EmitContext().NewNodeVisitor(tx.visitHeritageClause);
        tx.assignmentTargetVisitor = tx.EmitContext().NewNodeVisitor(tx.visitAssignmentTarget);
        tx.classElementVisitor = tx.EmitContext().NewNodeVisitor(tx.visitClassElement);
        tx.accessorFieldResultVisitor = tx.EmitContext().NewNodeVisitor(tx.visitAccessorFieldResult);
        tx.arrayAssignmentElementVisitor = tx.EmitContext().NewNodeVisitor(tx.visitArrayAssignmentElement);
        tx.objectAssignmentElementVisitor = tx.EmitContext().NewNodeVisitor(tx.visitObjectAssignmentElement);
        tx.substitutionVisitor = tx.EmitContext().NewNodeVisitor(tx.visitForSubstitution);
        tx.isAnonymousClassNeedingAssignedName = tx.isAnonymousClassNeedingAssignedNameWorker;

        return result;
    }
}

internal sealed partial class classFieldsTransformer
{
    /// <summary>
    /// requiresBlockScopedVar returns true when private field temp variables should be
    /// declared as block-scoped (let) rather than function-scoped (var). This occurs when
    /// a class expression is directly inside a loop body.
    /// Replaces Strada's resolver.hasNodeCheckFlag(node, NodeCheckFlags.BlockScopedBindingInLoop).
    /// </summary>
    internal bool requiresBlockScopedVar() =>
        inIterationStatement && currentClassContainer != null && AstUtil.IsClassExpression(currentClassContainer);

    /// <summary>
    /// classExpressionNeedsBlockScopedTemp returns true when the class expression's temp variable
    /// must be block-scoped. This is more specific than requiresBlockScopedVar: the class temp only
    /// needs to be block-scoped when the class expression has a non-static property with a computed
    /// property name inside a loop (matching the checker's BlockScopedBindingInLoop on the class node).
    /// </summary>
    internal bool classExpressionNeedsBlockScopedTemp()
    {
        if (!requiresBlockScopedVar())
        {
            return false;
        }
        foreach (var member in currentClassContainer.Members())
        {
            if (AstUtil.IsPropertyDeclaration(member) && !AstUtil.HasStaticModifier(member) &&
                member.Name() != null && AstUtil.IsComputedPropertyName(member.Name()))
            {
                return true;
            }
        }
        return false;
    }

    internal Node visitSourceFile(SourceFile node)
    {
        if (node.IsDeclarationFile)
        {
            return node.AsNode();
        }
        lexicalEnvironment = null;
        shouldTransformPrivateStaticElementsInFile = (EmitContext().EmitFlags(node.AsNode()) & EFTransformPrivateStaticElements) != 0;
        classAliases = new Dictionary<Node, Node>();
        enclosingClassDeclarations.Clear();
        var visited = Visitor().VisitEachChild(node.AsNode());
        EmitContext().AddEmitHelper(visited, EmitContext().ReadEmitHelpers());
        classAliases = null;
        enclosingClassDeclarations.Clear();
        return visited;
    }

    internal Node visitModifier(Node node)
    {
        if (node.Kind == Kind.AccessorKeyword)
        {
            if (shouldTransformAutoAccessorsInCurrentClass())
            {
                return null;
            }
            return node;
        }
        if (AstUtil.IsModifier(node))
        {
            return node;
        }
        return null;
    }

    internal Node pushNode(Node node)
    {
        var grandparentNode = parentNode;
        parentNode = currentNode;
        currentNode = node;
        return grandparentNode;
    }

    internal void popNode(Node grandparentNode)
    {
        currentNode = parentNode;
        parentNode = grandparentNode;
    }

    /// <summary>
    /// visitForSubstitution visits nodes solely for class alias substitution in subtrees
    /// that don't contain class field or lexical this/super transforms. It substitutes
    /// identifiers that reference class declarations with their aliases, while skipping
    /// the .Name() of PropertyAccessExpressions since Strada's onSubstituteNode only
    /// fires for EmitHint.Expression, which excludes property access names.
    /// </summary>
    internal Node visitForSubstitution(Node node)
    {
        if (node.Kind == Kind.Identifier)
        {
            return visitIdentifier(node.AsIdentifier());
        }
        if (node.Kind == Kind.PropertyAccessExpression && AstUtil.IsIdentifier(node.AsPropertyAccessExpression().Name()))
        {
            return visitPropertyAccessExpressionForSubstitution(node.AsPropertyAccessExpression(), substitutionVisitor);
        }
        return substitutionVisitor.VisitEachChild(node);
    }

    /// <summary>visit is the main visitor.</summary>
    internal Node visit(Node node)
    {
        var grandparentNode = pushNode(node);
        try
        {
            if ((node.SubtreeFacts() & (SubtreeContainsClassFields | SubtreeContainsLexicalThisOrSuper)) == 0)
            {
                if (currentClassContainer != null && classAliases != null && classAliases.Count > 0)
                {
                    // Continue visiting for alias substitution even in non-class-field subtrees.
                    return visitForSubstitution(node);
                }
                return node;
            }

            switch (node.Kind)
            {
                case Kind.SourceFile:
                    return visitSourceFile(node.AsSourceFile());
                case Kind.ClassDeclaration:
                    return visitClassDeclaration(node.AsClassDeclaration());
                case Kind.ClassExpression:
                    return visitClassExpression(node.AsClassExpression());
                case Kind.ClassStaticBlockDeclaration:
                case Kind.PropertyDeclaration:
                    throw new InvalidOperationException("Use `classElementVisitor` instead.");
                case Kind.PropertyAssignment:
                    return visitPropertyAssignment(node.AsPropertyAssignment());
                case Kind.VariableStatement:
                    return visitVariableStatement(node.AsVariableStatement());
                case Kind.VariableDeclaration:
                    return visitVariableDeclaration(node.AsVariableDeclaration());
                case Kind.Parameter:
                    return visitParameterDeclaration(node.AsParameterDeclaration());
                case Kind.BindingElement:
                    return visitBindingElement(node.AsBindingElement());
                case Kind.ExportAssignment:
                    return visitExportAssignment(node.AsExportAssignment());
                case Kind.PrivateIdentifier:
                    return visitPrivateIdentifier(node);
                case Kind.PropertyAccessExpression:
                    return visitPropertyAccessExpression(node.AsPropertyAccessExpression());
                case Kind.ElementAccessExpression:
                    return visitElementAccessExpression(node.AsElementAccessExpression());
                case Kind.PrefixUnaryExpression:
                case Kind.PostfixUnaryExpression:
                    return visitPreOrPostfixUnaryExpression(node, false /*discarded*/);
                case Kind.BinaryExpression:
                    return visitBinaryExpression(node.AsBinaryExpression(), false /*discarded*/);
                case Kind.ParenthesizedExpression:
                    return visitParenthesizedExpression(node.AsParenthesizedExpression(), false /*discarded*/);
                case Kind.CallExpression:
                    return visitCallExpression(node.AsCallExpression());
                case Kind.ExpressionStatement:
                    return visitExpressionStatement(node.AsExpressionStatement());
                case Kind.TaggedTemplateExpression:
                    return visitTaggedTemplateExpression(node.AsTaggedTemplateExpression());
                case Kind.ForStatement:
                    return visitForStatement(node.AsForStatement());
                case Kind.ForInStatement:
                case Kind.ForOfStatement:
                case Kind.DoStatement:
                case Kind.WhileStatement:
                    return setInIterationStatementAnd(true, static (tx, n) => tx.visitEachChildOfNode(n), node);
                case Kind.ThisKeyword:
                    return visitThisExpression(node);
                case Kind.FunctionDeclaration:
                case Kind.FunctionExpression:
                    return setInIterationStatementAnd(false, static (tx, n) => tx.visitFunctionExpressionOrDeclaration(n), node);
                case Kind.Constructor:
                case Kind.MethodDeclaration:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                    return setInIterationStatementAnd(false, static (tx, n) => tx.setClassElementAndVisitEachChild(n), node);
                default:
                    return Visitor().VisitEachChild(node);
            }
        }
        finally
        {
            popNode(grandparentNode);
        }
    }

    /// <summary>visitDiscardedValue visits a node in an expression whose result is discarded.</summary>
    internal Node visitDiscardedValue(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PrefixUnaryExpression:
            case Kind.PostfixUnaryExpression:
                return visitPreOrPostfixUnaryExpression(node, true /*discarded*/);
            case Kind.BinaryExpression:
                return visitBinaryExpression(node.AsBinaryExpression(), true /*discarded*/);
            case Kind.ParenthesizedExpression:
                return visitParenthesizedExpression(node.AsParenthesizedExpression(), true /*discarded*/);
            default:
                return visit(node);
        }
    }

    /// <summary>visitHeritageClause visits a node in a HeritageClause.</summary>
    internal Node visitHeritageClause(Node node)
    {
        switch (node.Kind)
        {
            case Kind.HeritageClause:
                return heritageClauseVisitor.VisitEachChild(node);
            case Kind.ExpressionWithTypeArguments:
                return visitExpressionWithTypeArgumentsInHeritageClause(node.AsExpressionWithTypeArguments());
            default:
                return visit(node);
        }
    }

    /// <summary>visitAssignmentTarget visits the assignment target of a destructuring assignment.</summary>
    internal Node visitAssignmentTarget(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ObjectLiteralExpression:
            case Kind.ArrayLiteralExpression:
                return visitAssignmentPattern(node);
            default:
                return visit(node);
        }
    }

    internal Node visitDestructuringAssignmentTarget(Node node)
    {
        if (AstUtil.IsObjectLiteralExpression(node) || AstUtil.IsArrayLiteralExpression(node))
        {
            return visitAssignmentPattern(node);
        }
        if (AstUtil.IsPropertyAccessExpression(node) && AstUtil.IsPrivateIdentifier(node.AsPropertyAccessExpression().Name()))
        {
            return wrapPrivateIdentifierForDestructuringTarget(node);
        }
        if (shouldTransformSuperInStaticInitializers && currentClassElement != null &&
            AstUtil.IsSuperProperty(node) &&
            isStaticPropertyDeclarationOrClassStaticBlock(currentClassElement) &&
            lexicalEnvironment != null && lexicalEnvironment.data != null)
        {
            var data = lexicalEnvironment.data;
            if ((data.facts & classFactsClassWasDecorated) != 0)
            {
                return visitInvalidSuperProperty(node);
            }
            if (data.classConstructor != null && data.superClassReference != null)
            {
                Node name = null;
                if (AstUtil.IsElementAccessExpression(node))
                {
                    name = Visitor().VisitNode(node.AsElementAccessExpression().ArgumentExpression);
                }
                else if (AstUtil.IsPropertyAccessExpression(node) && AstUtil.IsIdentifier(node.AsPropertyAccessExpression().Name()))
                {
                    name = Factory().NewStringLiteralFromNode(node.AsPropertyAccessExpression().Name());
                }
                if (name != null)
                {
                    var temp = Factory().NewTempVariable();
                    var setExpr = Factory().NewReflectSetCall(
                        data.superClassReference,
                        name,
                        temp,
                        data.classConstructor);
                    return Factory().NewAssignmentTargetWrapper(temp, setExpr);
                }
            }
        }
        return Visitor().VisitEachChild(node);
    }

    /// <summary>visitClassElement visits a member of a class.</summary>
    internal Node visitClassElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Constructor:
                return setCurrentClassElementAnd(node, static (tx, n) => tx.visitConstructorDeclaration(n), node);
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.MethodDeclaration:
                return setCurrentClassElementAnd(node, static (tx, n) => tx.visitMethodOrAccessorDeclaration(n), node);
            case Kind.PropertyDeclaration:
                return setCurrentClassElementAnd(node, static (tx, n) => tx.visitPropertyDeclaration(n), node);
            case Kind.ClassStaticBlockDeclaration:
                return setCurrentClassElementAnd(node, static (tx, n) => tx.visitClassStaticBlockDeclaration(n), node);
            case Kind.ComputedPropertyName:
                return visitComputedPropertyName(node.AsComputedPropertyName());
            case Kind.SemicolonClassElement:
                return node;
            default:
                if (AstUtil.IsModifierLike(node))
                {
                    return visitModifier(node);
                }
                return visit(node);
        }
    }

    /// <summary>visitPropertyName visits a property name of a class member.</summary>
    internal Node visitPropertyName(Node name)
    {
        if (AstUtil.IsComputedPropertyName(name))
        {
            return visitComputedPropertyName(name.AsComputedPropertyName());
        }
        return Visitor().VisitNode(name);
    }

    /// <summary>visitAccessorFieldResult visits the results of an auto-accessor field transformation in a second pass.</summary>
    internal Node visitAccessorFieldResult(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyDeclaration:
                return transformFieldInitializer(node.AsPropertyDeclaration());
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return visitClassElement(node);
            default:
                // Go: debug.FailBadSyntaxKind(node, ...)
                Debug.Fail("Expected node to either be a PropertyDeclaration, GetAccessorDeclaration, or SetAccessorDeclaration\nNode " + node.KindString() + " was unexpected.");
                return null;
        }
    }

    /// <summary>
    /// visitIdentifier replaces Strada's onSubstituteNode/trySubstituteClassAlias. Instead of
    /// substituting at emit time using NodeCheckFlags.ConstructorReference, we resolve the
    /// identifier to its declaration and check if that declaration has a registered alias.
    /// </summary>
    internal Node visitIdentifier(Identifier node)
    {
        var declaration = resolver.GetReferencedValueDeclaration(EmitContext().MostOriginal(node.AsNode()));
        if (declaration != null)
        {
            // Go: a lookup in a nil map finds nothing.
            if (classAliases != null && classAliases.TryGetValue(declaration, out var alias) && enclosingClassDeclarations.Has(declaration))
            {
                var clone = alias.Clone(Factory());
                EmitContext().SetSourceMapRange(clone, node.Loc);
                EmitContext().SetCommentRange(clone, node.Loc);
                return clone;
            }
        }
        return node.AsNode();
    }

    /// <summary>
    /// visitPrivateIdentifier handles an undeclared private name. Replace it with an empty
    /// identifier to indicate a problem with the code.
    /// Note: private identifiers in statement position (e.g., `#;`) are intercepted earlier
    /// by visitExpressionStatement, which preserves them so the runtime throws a SyntaxError.
    /// </summary>
    internal Node visitPrivateIdentifier(Node node)
    {
        if (!shouldTransformPrivateElementsOrClassStaticBlocks)
        {
            return node;
        }
        if (parentNode != null && AstUtil.IsStatement(parentNode))
        {
            return node;
        }
        var result = Factory().NewIdentifier("");
        EmitContext().SetOriginal(result, node);
        return result;
    }

    /// <summary>transformPrivateIdentifierInInExpression visits `#id in expr`.</summary>
    internal Node transformPrivateIdentifierInInExpression(BinaryExpression node)
    {
        var info = accessPrivateIdentifier(node.Left);
        if (info != null)
        {
            var receiver = Visitor().VisitNode(node.Right);
            var result = Factory().NewClassPrivateFieldInHelper(info.brandCheckIdentifier, receiver);
            EmitContext().SetOriginal(result, node.AsNode());
            return result;
        }
        // Private name has not been declared. Subsequent transformers will handle this error
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitPropertyAssignment(PropertyAssignment node)
    {
        // 13.2.5.5 RS: PropertyDefinitionEvaluation
        //   PropertyAssignment : PropertyName `:` AssignmentExpression
        //     ...
        //     5. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true* and _isProtoSetter_ is *false*, then
        //        a. Let _popValue_ be ? NamedEvaluation of |AssignmentExpression| with argument _propKey_.
        //     ...

        if (isNamedEvaluationAnd(EmitContext(), node.AsNode(), isAnonymousClassNeedingAssignedName))
        {
            node = transformNamedEvaluation(EmitContext(), node.AsNode(), false /*ignoreEmptyStringLiteral*/, "" /*assignedName*/).AsPropertyAssignment();
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitVariableStatement(VariableStatement node)
    {
        var savedPendingStatements = pendingStatements;
        pendingStatements = null;

        var visitedNode = Visitor().VisitEachChild(node.AsNode());

        if (pendingStatements != null && pendingStatements.Count > 0)
        {
            var result = new List<Node>(1 + pendingStatements.Count);
            result.Add(visitedNode);
            result.AddRange(pendingStatements);
            pendingStatements = savedPendingStatements;
            return Factory().NewSyntaxList(result.ToArray());
        }

        pendingStatements = savedPendingStatements;
        return visitedNode;
    }

    internal Node visitVariableDeclaration(VariableDeclaration node)
    {
        // 14.3.1.2 RS: Evaluation
        //   LexicalBinding : BindingIdentifier Initializer
        //     ...
        //     3. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //        a. Let _value_ be ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...
        //
        // 14.3.2.1 RS: Evaluation
        //   VariableDeclaration : BindingIdentifier Initializer
        //     ...
        //     3. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //        a. Let _value_ be ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...

        if (isNamedEvaluationAnd(EmitContext(), node.AsNode(), isAnonymousClassNeedingAssignedName))
        {
            node = transformNamedEvaluation(EmitContext(), node.AsNode(), false, "").AsVariableDeclaration();
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitParameterDeclaration(ParameterDeclaration node)
    {
        // 8.6.3 RS: IteratorBindingInitialization
        //   SingleNameBinding : BindingIdentifier Initializer?
        //     ...
        //     5. If |Initializer| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...
        //
        // 14.3.3.3 RS: KeyedBindingInitialization
        //   SingleNameBinding : BindingIdentifier Initializer?
        //     ...
        //     4. If |Initializer| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...

        if (isNamedEvaluationAnd(EmitContext(), node.AsNode(), isAnonymousClassNeedingAssignedName))
        {
            node = transformNamedEvaluation(EmitContext(), node.AsNode(), false, "").AsParameterDeclaration();
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitBindingElement(BindingElement node)
    {
        // 8.6.3 RS: IteratorBindingInitialization
        //   SingleNameBinding : BindingIdentifier Initializer?
        //     ...
        //     5. If |Initializer| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...
        //
        // 14.3.3.3 RS: KeyedBindingInitialization
        //   SingleNameBinding : BindingIdentifier Initializer?
        //     ...
        //     4. If |Initializer| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...

        if (isNamedEvaluationAnd(EmitContext(), node.AsNode(), isAnonymousClassNeedingAssignedName))
        {
            node = transformNamedEvaluation(EmitContext(), node.AsNode(), false, "").AsBindingElement();
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitExportAssignment(ExportAssignment node)
    {
        // 16.2.3.7 RS: Evaluation
        //   ExportDeclaration : `export` `default` AssignmentExpression `;`
        //     1. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true*, then
        //        a. Let _value_ be ? NamedEvaluation of |AssignmentExpression| with argument `"default"`.
        //     ...

        // NOTE: Since emit for `export =` translates to `module.exports = ...`, the assigned name of the class
        // is `""`.

        if (isNamedEvaluationAnd(EmitContext(), node.AsNode(), isAnonymousClassNeedingAssignedName))
        {
            var assignedName = "";
            if (!node.IsExportEquals)
            {
                assignedName = "default";
            }
            node = transformNamedEvaluation(EmitContext(), node.AsNode(), true /*ignoreEmptyStringLiteral*/, assignedName).AsExportAssignment();
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node injectPendingExpressions(Node expression)
    {
        if (pendingExpressions != null && pendingExpressions.Count > 0)
        {
            if (AstUtil.IsParenthesizedExpression(expression))
            {
                pendingExpressions.Add(expression.Expression());
                expression = Factory().UpdateParenthesizedExpression(
                    expression.AsParenthesizedExpression(),
                    Factory().InlineExpressions(pendingExpressions.ToArray()));
            }
            else
            {
                pendingExpressions.Add(expression);
                expression = Factory().InlineExpressions(pendingExpressions.ToArray());
            }
            pendingExpressions = null;
        }
        return expression;
    }

    internal Node visitComputedPropertyName(ComputedPropertyName node)
    {
        // Computed property names are evaluated in the enclosing scope, not the current class.
        // Replaces Strada's onEmitNode for ComputedPropertyName which switches to
        // lexicalEnvironment?.previous. We do this explicitly during transformation.
        var savedLexicalEnvironment = lexicalEnvironment;
        var savedInsideComputedPropertyName = insideComputedPropertyName;
        insideComputedPropertyName = true;
        if (lexicalEnvironment != null && lexicalEnvironment.previous != null)
        {
            lexicalEnvironment = lexicalEnvironment.previous;
        }
        var expression = Visitor().VisitNode(node.Expression);
        lexicalEnvironment = savedLexicalEnvironment;
        insideComputedPropertyName = savedInsideComputedPropertyName;
        return Factory().UpdateComputedPropertyName(node, injectPendingExpressions(expression));
    }

    internal Node visitConstructorDeclaration(Node node)
    {
        if (currentClassContainer != null)
        {
            return transformConstructor(node.AsConstructorDeclaration(), currentClassContainer);
        }
        return Visitor().VisitEachChild(node);
    }

    internal bool shouldTransformClassElementToWeakMap(Node node)
    {
        if (shouldTransformPrivateElementsOrClassStaticBlocks)
        {
            return true;
        }
        return shouldAlwaysTransformPrivateStaticElements(node);
    }

    internal bool shouldAlwaysTransformPrivateStaticElements(Node node) =>
        AstUtil.HasStaticModifier(node) && (EmitContext().EmitFlags(node) & EFTransformPrivateStaticElements) != 0;

    /// <summary>
    /// nodeHasTransformPrivateStaticElementsFlag checks the emit flag on a class node (not a member).
    /// Unlike shouldAlwaysTransformPrivateStaticElements, this does not check HasStaticModifier,
    /// since class nodes themselves don't have a static modifier.
    /// </summary>
    internal bool nodeHasTransformPrivateStaticElementsFlag(Node node) =>
        (EmitContext().EmitFlags(node) & EFTransformPrivateStaticElements) != 0;

    internal Node visitMethodOrAccessorDeclaration(Node node)
    {
        Debug.Assert(!AstUtil.HasDecorators(node));

        if (!AstUtil.IsPrivateIdentifierClassElementDeclaration(node) || !shouldTransformClassElementToWeakMap(node))
        {
            return classElementVisitor.VisitEachChild(node);
        }

        // leave invalid code untransformed
        var (info, _) = getPrivateIdentifier(getPrivateIdentifierEnvironment(), node.Name());
        Debug.Assert(info != null, "Undeclared private name for property declaration.");
        if (info.kind == PrivateIdentifierKind.Untransformed || !info.isValid)
        {
            return node;
        }

        var functionName = getHoistedFunctionName(node);
        if (functionName != null)
        {
            var modifiers = extractNonStaticNonAccessorModifiers(node);
            EmitContext().StartVariableEnvironment();
            var saved = inIterationStatement;
            inIterationStatement = false;
            var body = EmitContext().VisitFunctionBody(node.Body(), Visitor());
            var @params = Visitor().VisitNodes(node.ParameterList());
            inIterationStatement = saved;

            var funcExpr = Factory().NewFunctionExpression(modifiers, node.BodyData().AsteriskToken, functionName, null, @params, null, null, body);
            var assignment = Factory().NewAssignmentExpression(functionName, funcExpr);
            addPendingExpressions(assignment);
        }

        // remove method declaration from class
        return null;
    }

    internal ModifierList extractNonStaticNonAccessorModifiers(Node node) =>
        TransformersUtil.ExtractModifiers(EmitContext(), node.Modifiers(), ~(ModifierFlags.Static | ModifierFlags.Accessor));

    internal Node setCurrentClassElementAnd(Node classElement, Func<classFieldsTransformer, Node, Node> visitor, Node node)
    {
        if (classElement != currentClassElement)
        {
            var saved = currentClassElement;
            currentClassElement = classElement;
            var result = visitor(this, node);
            currentClassElement = saved;
            return result;
        }
        return visitor(this, node);
    }

    /// <summary>visitEachChildOfNode just calls Visitor.VisitEachChild, but is necessary to avoid repeated closure allocations when passing as a callback.</summary>
    internal Node visitEachChildOfNode(Node node) => Visitor().VisitEachChild(node);

    internal Node setInIterationStatementAnd(bool inIteration, Func<classFieldsTransformer, Node, Node> visitor, Node node)
    {
        if (inIterationStatement != inIteration)
        {
            var saved = inIterationStatement;
            inIterationStatement = inIteration;
            var result = visitor(this, node);
            inIterationStatement = saved;
            return result;
        }
        return visitor(this, node);
    }

    internal Node clearClassElementAndVisitEachChild(Node node) =>
        setCurrentClassElementAnd(null, static (tx, n) => tx.visitEachChildOfNode(n), node);

    /// <summary>
    /// visitFunctionExpressionOrDeclaration handles lexical environment scoping for function
    /// expressions and declarations, mirroring Strada's onEmitNode behavior.
    ///
    /// In Strada, onEmitNode checks whether a FunctionExpression has been registered in
    /// lexicalEnvironmentMap (via its original node). If found, the lexical environment is
    /// restored; otherwise it is cleared (since regular functions create a new `this` scope).
    ///
    /// Since Corsa performs substitution eagerly (no emit-time hooks), we replicate this by
    /// preserving currentClassElement for function expressions whose original node is a class
    /// member of the current class. This allows visitThisExpression to correctly substitute
    /// `this` -> `_classThis` inside synthesized functions (e.g., ES decorator descriptor
    /// methods for static private auto-accessors).
    /// </summary>
    internal Node visitFunctionExpressionOrDeclaration(Node node)
    {
        if (currentClassElement != null)
        {
            var original = EmitContext().MostOriginal(node);
            if (original != node && currentClassContainer != null)
            {
                foreach (var member in currentClassContainer.Members())
                {
                    if (EmitContext().MostOriginal(member) == original && AstUtil.IsStatic(member))
                    {
                        // The function expression originates from a static class member (e.g., a
                        // descriptor method synthesized by the ES decorator transformer for a
                        // static private auto-accessor). Preserve the current class element so
                        // that visitThisExpression can substitute `this` with `_classThis`.
                        // Non-static members must NOT preserve the class element because `this`
                        // inside their descriptor functions should remain dynamic.
                        return visitEachChildOfNode(node);
                    }
                }
            }
        }
        return setCurrentClassElementAnd(null, static (tx, n) => tx.visitEachChildOfNode(n), node);
    }

    internal Node setClassElementAndVisitEachChild(Node node) =>
        setCurrentClassElementAnd(node, static (tx, n) => tx.visitEachChildOfNode(n), node);

    internal Node getHoistedFunctionName(Node node)
    {
        Debug.Assert(node.Name() != null && AstUtil.IsPrivateIdentifier(node.Name()));
        var info = accessPrivateIdentifier(node.Name());
        Debug.Assert(info != null, "Undeclared private name for property declaration.");
        if (info.kind == PrivateIdentifierKind.Method)
        {
            return info.methodName;
        }
        if (info.kind == PrivateIdentifierKind.Accessor)
        {
            if (AstUtil.IsGetAccessorDeclaration(node))
            {
                return info.getterName;
            }
            if (AstUtil.IsSetAccessorDeclaration(node))
            {
                return info.setterName;
            }
        }
        return null;
    }

    internal Node tryGetClassThis()
    {
        var classThis = tryGetClassThisNoContainer();
        if (classThis != null)
        {
            return classThis;
        }
        if (currentClassContainer != null)
        {
            return currentClassContainer.Name();
        }
        return null;
    }

    internal Node tryGetClassThisNoContainer()
    {
        var lex = getClassLexicalEnvironment();
        if (lex.classThis != null)
        {
            return lex.classThis;
        }
        if (lex.classConstructor != null)
        {
            return lex.classConstructor;
        }
        return null;
    }

    /// <summary>
    /// transformAutoAccessor transforms an auto-accessor property:
    ///
    ///	accessor x = 1;
    ///
    /// into:
    ///
    ///	#x = 1;
    ///	get x() { return this.#x; }
    ///	set x(value) { this.#x = value; }
    /// </summary>
    internal Node transformAutoAccessor(PropertyDeclaration node)
    {
        var commentRange = EmitContext().CommentRange(node.AsNode());
        var sourceMapRange = EmitContext().SourceMapRange(node.AsNode());

        // Since we're creating two declarations where there was previously one, cache
        // the expression for any computed property names.
        var name = node.Name();
        var getterName = name;
        var setterName = name;
        if (AstUtil.IsComputedPropertyName(name) && !TransformersUtil.IsSimpleInlineableExpression(name.Expression()))
        {
            var cacheAssignment = findComputedPropertyNameCacheAssignment(EmitContext(), name);
            if (cacheAssignment != null)
            {
                getterName = Factory().UpdateComputedPropertyName(name.AsComputedPropertyName(), Visitor().VisitNode(name.Expression()));
                setterName = Factory().UpdateComputedPropertyName(name.AsComputedPropertyName(), cacheAssignment.Left);
            }
            else
            {
                var temp = Factory().NewTempVariable();
                EmitContext().SetSourceMapRange(temp, name.Expression().Loc);
                EmitContext().AddVariableDeclaration(temp);
                var expression = Visitor().VisitNode(name.Expression());
                var assignment = Factory().NewAssignmentExpression(temp, expression);
                EmitContext().SetSourceMapRange(assignment, name.Expression().Loc);
                getterName = Factory().UpdateComputedPropertyName(name.AsComputedPropertyName(), assignment);
                setterName = Factory().UpdateComputedPropertyName(name.AsComputedPropertyName(), temp);
            }
        }

        var modifiers = modifierVisitor.VisitModifiers(node.Modifiers());
        var backingField = createAccessorPropertyBackingField(Factory(), node, modifiers, node.Initializer);
        EmitContext().SetOriginal(backingField, node.AsNode());
        EmitContext().AddEmitFlags(backingField, EFNoComments);
        EmitContext().SetSourceMapRange(backingField, sourceMapRange);

        Node receiver;
        if (AstUtil.IsStatic(node.AsNode()))
        {
            receiver = tryGetClassThis();
            if (receiver == null)
            {
                receiver = Factory().NewThisExpression();
            }
        }
        else
        {
            receiver = Factory().NewThisExpression();
        }

        var getter = createAccessorPropertyGetRedirector(node, modifiers, getterName, receiver);
        EmitContext().SetOriginal(getter, node.AsNode());
        EmitContext().SetCommentRange(getter, commentRange);
        EmitContext().SetSourceMapRange(getter, sourceMapRange);

        // create a fresh copy of the modifiers so that we don't duplicate comments
        ModifierList setterModifiers = null;
        if (modifiers != null)
        {
            setterModifiers = Factory().NewModifierList(AstUtil.CreateModifiersFromModifierFlags(modifiers.ModifierFlags, Factory().NewModifier));
        }
        var setter = createAccessorPropertySetRedirector(node, setterModifiers, setterName, receiver);
        EmitContext().SetOriginal(setter, node.AsNode());
        EmitContext().AddEmitFlags(setter, EFNoComments);
        EmitContext().SetSourceMapRange(setter, sourceMapRange);

        // Visit the results in a second pass
        var (visited, _) = accessorFieldResultVisitor.VisitSlice([backingField, getter, setter]);
        return Factory().NewSyntaxList(visited);
    }

    internal Node transformPrivateFieldInitializer(PropertyDeclaration node)
    {
        if (shouldTransformClassElementToWeakMap(node.AsNode()))
        {
            // If we are transforming private elements into WeakMap/WeakSet, we should elide the node.
            var (info, _) = getPrivateIdentifier(getPrivateIdentifierEnvironment(), node.Name());
            Debug.Assert(info != null, "Undeclared private name for property declaration.");

            // Leave invalid code untransformed
            if (info.kind == PrivateIdentifierKind.Untransformed || !info.isValid)
            {
                return node.AsNode();
            }

            // If we encounter a valid private static field and we're not transforming
            // class static blocks, convert to a static block initializer.
            if (info.isStatic && !shouldTransformPrivateElementsOrClassStaticBlocks)
            {
                // TODO: fix
                var statement = transformPropertyOrClassStaticBlock(node.AsNode(), Factory().NewThisExpression());
                if (statement != null)
                {
                    return Factory().NewClassStaticBlockDeclaration(
                        null, /*modifiers*/
                        Factory().NewBlock(Factory().NewNodeList([statement]), true /*multiLine*/));
                }
            }

            return null;
        }

        if (shouldTransformInitializersUsingSet && !AstUtil.HasStaticModifier(node.AsNode()) &&
            lexicalEnvironment != null && lexicalEnvironment.data != null &&
            (lexicalEnvironment.data.facts & classFactsWillHoistInitializersToConstructor) != 0)
        {
            return Factory().UpdatePropertyDeclaration(
                node,
                Visitor().VisitModifiers(node.Modifiers()),
                node.Name(),
                null, /*postfixToken*/
                null, /*typeNode*/
                null /*initializer*/);
        }

        if (isNamedEvaluationAnd(EmitContext(), node.AsNode(), isAnonymousClassNeedingAssignedName))
        {
            node = transformNamedEvaluation(EmitContext(), node.AsNode(), false, "").AsPropertyDeclaration();
        }

        return Factory().UpdatePropertyDeclaration(
            node,
            modifierVisitor.VisitModifiers(node.Modifiers()),
            visitPropertyName(node.Name()),
            null, /*postfixToken*/
            null, /*typeNode*/
            Visitor().VisitNode(node.Initializer));
    }

    internal Node transformPublicFieldInitializer(PropertyDeclaration node)
    {
        if (shouldTransformInitializers && !AstUtil.IsAutoAccessorPropertyDeclaration(node.AsNode()))
        {
            // Elide the property declaration; the initializer will be moved to the constructor.
            // For computed property names, we still need to emit the expression.
            var expr = getPropertyNameExpressionIfNeeded(node.Name(), node.Initializer != null || compilerOptions.GetUseDefineForClassFields());
            if (expr != null)
            {
                flattenCommaList(expr, e =>
                {
                    addPendingExpressions(e);
                    return true;
                });
            }

            // When target >= ES2022 (i.e., !shouldTransformPrivateElementsOrClassStaticBlocks) and we
            // still need to transform initializers (useDefineForClassFields: false), static property
            // initializers must be converted into `static { this.x = ...; }` blocks so that `this`
            // refers to the class constructor inside the static block.
            if (AstUtil.IsStatic(node.AsNode()) && !shouldTransformPrivateElementsOrClassStaticBlocks)
            {
                var initializerStatement = transformPropertyOrClassStaticBlock(node.AsNode(), Factory().NewThisExpression());
                if (initializerStatement != null)
                {
                    var staticBlock = Factory().NewClassStaticBlockDeclaration(
                        null, /*modifiers*/
                        Factory().NewBlock(Factory().NewNodeList([initializerStatement]), false));

                    EmitContext().SetOriginal(staticBlock, node.AsNode());
                    EmitContext().SetCommentRange(staticBlock, node.Loc);

                    EmitContext().AddEmitFlags(initializerStatement, EFNoComments);
                    return staticBlock;
                }
            }

            return null;
        }

        return Factory().UpdatePropertyDeclaration(
            node,
            modifierVisitor.VisitModifiers(node.Modifiers()),
            visitPropertyName(node.Name()),
            null, /*postfixToken*/
            null, /*typeNode*/
            Visitor().VisitNode(node.Initializer));
    }

    internal Node transformFieldInitializer(PropertyDeclaration node)
    {
        Debug.Assert(!AstUtil.HasDecorators(node.AsNode()), "Decorators should already have been transformed and elided.");
        if (AstUtil.IsPrivateIdentifierClassElementDeclaration(node.AsNode()))
        {
            return transformPrivateFieldInitializer(node);
        }
        return transformPublicFieldInitializer(node);
    }

    internal bool shouldTransformAutoAccessorsInCurrentClass()
    {
        if (shouldTransformAutoAccessors)
        {
            return true;
        }
        // When targeting ESNext with useDefineForClassFields: false, auto-accessors are only
        // transformed if the current class will hoist initializers to the constructor.
        return lexicalEnvironment != null && lexicalEnvironment.data != null &&
            (lexicalEnvironment.data.facts & classFactsWillHoistInitializersToConstructor) != 0;
    }

    internal Node visitPropertyDeclaration(Node node)
    {
        // If this is an auto-accessor, we defer to `transformAutoAccessor`. That function
        // will in turn call `transformFieldInitializer` as needed.
        var propDecl = node.AsPropertyDeclaration();
        if (AstUtil.IsAutoAccessorPropertyDeclaration(node) && (shouldTransformAutoAccessorsInCurrentClass() ||
            AstUtil.HasStaticModifier(node) && shouldAlwaysTransformPrivateStaticElements(node)))
        {
            return transformAutoAccessor(propDecl);
        }
        return transformFieldInitializer(propDecl);
    }

    internal Node createPrivateIdentifierAccess(privateIdentifierInfo info, Node receiver)
    {
        receiver = Visitor().VisitNode(receiver);
        return createPrivateIdentifierAccessHelper(info, receiver);
    }

    internal Node createPrivateIdentifierAccessHelper(privateIdentifierInfo info, Node receiver)
    {
        EmitContext().SetCommentRange(receiver, CoreUtil.NewTextRange(-1, receiver.End()));

        switch (info.kind)
        {
            case PrivateIdentifierKind.Accessor:
                return Factory().NewClassPrivateFieldGetHelper(
                    receiver,
                    info.brandCheckIdentifier,
                    info.kind,
                    info.getterName);
            case PrivateIdentifierKind.Method:
                return Factory().NewClassPrivateFieldGetHelper(
                    receiver,
                    info.brandCheckIdentifier,
                    info.kind,
                    info.methodName);
            case PrivateIdentifierKind.Field:
                Node f = null;
                if (info.isStatic)
                {
                    f = info.variableName;
                }
                return Factory().NewClassPrivateFieldGetHelper(
                    receiver,
                    info.brandCheckIdentifier,
                    info.kind,
                    f);
            case PrivateIdentifierKind.Untransformed:
                Debug.Fail("Access helpers should not be created for untransformed private elements");
                return null;
        }
        Debug.AssertNever(info, "Unknown private element type");
        return null;
    }

    internal Node visitPropertyAccessExpression(PropertyAccessExpression node)
    {
        if (AstUtil.IsPrivateIdentifier(node.Name()))
        {
            var info = accessPrivateIdentifier(node.Name());
            if (info != null)
            {
                var result = createPrivateIdentifierAccess(info, node.Expression);
                EmitContext().SetOriginal(result, node.AsNode());
                result.Loc = node.Loc;
                return result;
            }
        }
        if (shouldTransformSuperInStaticInitializers && currentClassElement != null &&
            AstUtil.IsSuperProperty(node.AsNode()) && AstUtil.IsIdentifier(node.Name()) &&
            isStaticPropertyDeclarationOrClassStaticBlock(currentClassElement) &&
            lexicalEnvironment != null && lexicalEnvironment.data != null)
        {
            var data = lexicalEnvironment.data;
            if ((data.facts & classFactsClassWasDecorated) != 0)
            {
                return visitInvalidSuperProperty(node.AsNode());
            }
            if (data.classConstructor != null && data.superClassReference != null)
            {
                // converts `super.x` into `Reflect.get(_baseTemp, "x", _classTemp)`
                var superProperty = Factory().NewReflectGetCall(
                    data.superClassReference,
                    Factory().NewStringLiteralFromNode(node.Name()),
                    data.classConstructor);
                EmitContext().SetOriginal(superProperty, node.Expression);
                superProperty.Loc = node.Expression.Loc;
                return superProperty;
            }
        }
        // Visit only the expression, not the name (when it's a regular identifier), to prevent
        // substitution of property names. Strada's onSubstituteNode only fires for
        // EmitHint.Expression, which excludes the .name of PropertyAccessExpression.
        // Private identifier names are still visited through VisitEachChild so they can be
        // transformed by visitPrivateIdentifier.
        if (AstUtil.IsIdentifier(node.Name()))
        {
            return visitPropertyAccessExpressionForSubstitution(node, Visitor());
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    /// <summary>
    /// visitPropertyAccessExpressionForSubstitution visits only the expression of a PropertyAccessExpression,
    /// leaving the name unchanged. This prevents the name from being treated as a standalone identifier
    /// reference and incorrectly substituted with a class alias.
    /// </summary>
    internal Node visitPropertyAccessExpressionForSubstitution(PropertyAccessExpression node, NodeVisitor visitor)
    {
        var expression = visitor.VisitNode(node.Expression);
        if (expression != node.Expression)
        {
            return Factory().UpdatePropertyAccessExpression(node, expression, node.QuestionDotToken, node.Name(), node.Flags);
        }
        return node.AsNode();
    }

    internal Node visitElementAccessExpression(ElementAccessExpression node)
    {
        if (shouldTransformSuperInStaticInitializers && currentClassElement != null &&
            AstUtil.IsSuperProperty(node.AsNode()) &&
            isStaticPropertyDeclarationOrClassStaticBlock(currentClassElement) &&
            lexicalEnvironment != null && lexicalEnvironment.data != null)
        {
            var data = lexicalEnvironment.data;
            if ((data.facts & classFactsClassWasDecorated) != 0)
            {
                return visitInvalidSuperProperty(node.AsNode());
            }
            if (data.classConstructor != null && data.superClassReference != null)
            {
                // converts `super[x]` into `Reflect.get(_baseTemp, x, _classTemp)`
                var superProperty = Factory().NewReflectGetCall(
                    data.superClassReference,
                    Visitor().VisitNode(node.ArgumentExpression),
                    data.classConstructor);
                EmitContext().SetOriginal(superProperty, node.Expression);
                superProperty.Loc = node.Expression.Loc;
                return superProperty;
            }
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitPreOrPostfixUnaryExpression(Node node, bool discarded)
    {
        Kind @operator;
        Node operand;
        if (AstUtil.IsPrefixUnaryExpression(node))
        {
            @operator = node.AsPrefixUnaryExpression().Operator;
            operand = node.AsPrefixUnaryExpression().Operand;
        }
        else
        {
            @operator = node.AsPostfixUnaryExpression().Operator;
            operand = node.AsPostfixUnaryExpression().Operand;
        }

        if (@operator == Kind.PlusPlusToken || @operator == Kind.MinusMinusToken)
        {
            var operandSkipped = AstUtil.SkipParentheses(operand);

            // Private identifier property access
            if (AstUtil.IsPropertyAccessExpression(operandSkipped) && AstUtil.IsPrivateIdentifier(operandSkipped.Name()))
            {
                var info = accessPrivateIdentifier(operandSkipped.Name());
                if (info != null)
                {
                    var receiver = Visitor().VisitNode(operandSkipped.Expression());
                    var (readExpression, initializeExpression) = createCopiableReceiverExpr(receiver);

                    var expression = createPrivateIdentifierAccessHelper(info, readExpression);
                    Node temp = null;
                    if (!AstUtil.IsPrefixUnaryExpression(node) && !discarded)
                    {
                        temp = Factory().NewTempVariable();
                        EmitContext().AddVariableDeclaration(temp);
                    }
                    expression = expandPreOrPostfixIncrementOrDecrementExpression(Factory(), EmitContext(), node, expression, temp);
                    var assignReceiver = readExpression;
                    if (initializeExpression != null)
                    {
                        assignReceiver = initializeExpression;
                    }
                    expression = createPrivateIdentifierAssignment(info, assignReceiver, expression, Kind.EqualsToken, false);
                    EmitContext().SetOriginal(expression, node);
                    expression.Loc = node.Loc;
                    if (temp != null)
                    {
                        expression = Factory().NewCommaExpression(expression, temp);
                        expression.Loc = node.Loc;
                    }
                    return expression;
                }
            }
            else if (shouldTransformSuperInStaticInitializers && currentClassElement != null &&
                AstUtil.IsSuperProperty(operandSkipped) &&
                isStaticPropertyDeclarationOrClassStaticBlock(currentClassElement) &&
                lexicalEnvironment != null && lexicalEnvironment.data != null)
            {
                // converts `++super.a` into `(Reflect.set(_baseTemp, "a", (_a = Reflect.get(_baseTemp, "a", _classTemp), _b = ++_a), _classTemp), _b)`
                // converts `++super[f()]` into `(Reflect.set(_baseTemp, _a = f(), (_b = Reflect.get(_baseTemp, _a, _classTemp), _c = ++_b), _classTemp), _c)`
                // converts `--super.a` into `(Reflect.set(_baseTemp, "a", (_a = Reflect.get(_baseTemp, "a", _classTemp), _b = --_a), _classTemp), _b)`
                // converts `--super[f()]` into `(Reflect.set(_baseTemp, _a = f(), (_b = Reflect.get(_baseTemp, _a, _classTemp), _c = --_b), _classTemp), _c)`
                // converts `super.a++` into `(Reflect.set(_baseTemp, "a", (_a = Reflect.get(_baseTemp, "a", _classTemp), _b = _a++), _classTemp), _b)`
                // converts `super[f()]++` into `(Reflect.set(_baseTemp, _a = f(), (_b = Reflect.get(_baseTemp, _a, _classTemp), _c = _b++), _classTemp), _c)`
                // converts `super.a--` into `(Reflect.set(_baseTemp, "a", (_a = Reflect.get(_baseTemp, "a", _classTemp), _b = _a--), _classTemp), _b)`
                // converts `super[f()]--` into `(Reflect.set(_baseTemp, _a = f(), (_b = Reflect.get(_baseTemp, _a, _classTemp), _c = _b--), _classTemp), _c)`
                var data = lexicalEnvironment.data;
                if ((data.facts & classFactsClassWasDecorated) != 0)
                {
                    var visitedExpr = visitInvalidSuperProperty(operandSkipped);
                    if (AstUtil.IsPrefixUnaryExpression(node))
                    {
                        return Factory().UpdatePrefixUnaryExpression(node.AsPrefixUnaryExpression(), node.AsPrefixUnaryExpression().Operator, visitedExpr);
                    }
                    return Factory().UpdatePostfixUnaryExpression(node.AsPostfixUnaryExpression(), visitedExpr, node.AsPostfixUnaryExpression().Operator);
                }
                if (data.classConstructor != null && data.superClassReference != null)
                {
                    Node setterName = null;
                    Node getterName = null;
                    if (AstUtil.IsPropertyAccessExpression(operandSkipped))
                    {
                        if (AstUtil.IsIdentifier(operandSkipped.Name()))
                        {
                            getterName = Factory().NewStringLiteralFromNode(operandSkipped.Name());
                            setterName = getterName;
                        }
                    }
                    else if (AstUtil.IsElementAccessExpression(operandSkipped))
                    {
                        if (TransformersUtil.IsSimpleInlineableExpression(operandSkipped.AsElementAccessExpression().ArgumentExpression))
                        {
                            getterName = operandSkipped.AsElementAccessExpression().ArgumentExpression;
                            setterName = getterName;
                        }
                        else
                        {
                            getterName = Factory().NewTempVariable();
                            EmitContext().AddVariableDeclaration(getterName);
                            setterName = Factory().NewAssignmentExpression(getterName, Visitor().VisitNode(operandSkipped.AsElementAccessExpression().ArgumentExpression));
                        }
                    }
                    if (setterName != null && getterName != null)
                    {
                        var expression = Factory().NewReflectGetCall(data.superClassReference, getterName, data.classConstructor);
                        expression.Loc = operandSkipped.Loc;

                        Node temp = null;
                        if (!discarded)
                        {
                            temp = Factory().NewTempVariable();
                            EmitContext().AddVariableDeclaration(temp);
                        }
                        expression = expandPreOrPostfixIncrementOrDecrementExpression(Factory(), EmitContext(), node, expression, temp);
                        expression = Factory().NewReflectSetCall(data.superClassReference, setterName, expression, data.classConstructor);
                        EmitContext().SetOriginal(expression, node);
                        expression.Loc = node.Loc;
                        if (temp != null)
                        {
                            expression = Factory().NewCommaExpression(expression, temp);
                            expression.Loc = node.Loc;
                        }
                        return expression;
                    }
                }
            }
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitForStatement(ForStatement node)
    {
        var initializer = discardedValueVisitor.VisitNode(node.Initializer);
        var condition = Visitor().VisitNode(node.Condition);
        var incrementor = discardedValueVisitor.VisitNode(node.Incrementor);
        var saved = inIterationStatement;
        inIterationStatement = true;
        var body = EmitContext().VisitIterationBody(node.Statement, Visitor());
        inIterationStatement = saved;
        return Factory().UpdateForStatement(node, initializer, condition, incrementor, body);
    }

    internal Node visitExpressionStatement(ExpressionStatement node)
    {
        // Preserve private identifiers that appear directly as the expression of an
        // ExpressionStatement (e.g., `#;`). This is error-recovery output from the parser
        // for invalid syntax. Keeping it ensures the runtime throws a SyntaxError rather
        // than silently succeeding with an empty statement.
        if (AstUtil.IsPrivateIdentifier(node.Expression) && shouldTransformPrivateElementsOrClassStaticBlocks)
        {
            return node.AsNode();
        }
        return Factory().UpdateExpressionStatement(
            node,
            discardedValueVisitor.VisitNode(node.Expression));
    }

    internal (Node readExpression, Node initializeExpression) createCopiableReceiverExpr(Node receiver)
    {
        var clone = receiver;
        if (!AstUtil.NodeIsSynthesized(receiver))
        {
            clone = receiver.Clone(Factory());
        }
        if (TransformersUtil.IsSimpleInlineableExpression(receiver))
        {
            return (clone, null);
        }
        var readExpression = Factory().NewTempVariable();
        EmitContext().AddVariableDeclaration(readExpression);
        var initializeExpression = Factory().NewAssignmentExpression(readExpression, clone);
        return (readExpression, initializeExpression);
    }

    internal Node visitCallExpression(CallExpression node)
    {
        var expression = AstUtil.SkipOuterExpressions(node.Expression, OuterExpressionKinds.OEKAll);
        if (AstUtil.IsPropertyAccessExpression(expression) && AstUtil.IsPrivateIdentifier(expression.AsPropertyAccessExpression().Name()) &&
            accessPrivateIdentifier(expression.AsPropertyAccessExpression().Name()) != null)
        {
            // obj.#x()

            // Transform call expressions of private names to properly bind the `this` parameter.
            var (thisArg, target) = createCallBinding(expression);
            var visitedTarget = Factory().RestoreOuterExpressions(node.Expression, Visitor().VisitNode(target), OuterExpressionKinds.OEKAll);
            var visitedThisArg = Visitor().VisitNode(thisArg);
            var visitedArgs = Visitor().VisitNodes(node.Arguments);
            var allArgs = new List<Node>(1 + visitedArgs.Nodes.Length);
            allArgs.Add(visitedThisArg);
            allArgs.AddRange(visitedArgs.Nodes);
            if ((node.Flags & NodeFlags.OptionalChain) != 0)
            {
                return Factory().UpdateCallExpression(
                    node,
                    Factory().NewPropertyAccessExpression(visitedTarget, node.QuestionDotToken, Factory().NewIdentifier("call"), NodeFlags.OptionalChain),
                    null, /*questionDotToken*/
                    null, /*typeArguments*/
                    Factory().NewNodeList(allArgs.ToArray()),
                    node.Flags);
            }
            return Factory().UpdateCallExpression(
                node,
                Factory().NewPropertyAccessExpression(visitedTarget, null, Factory().NewIdentifier("call"), NodeFlags.None),
                null, /*questionDotToken*/
                null, /*typeArguments*/
                Factory().NewNodeList(allArgs.ToArray()),
                node.Flags);
        }

        if (shouldTransformSuperInStaticInitializers && currentClassElement != null &&
            AstUtil.IsSuperProperty(node.Expression) &&
            isStaticPropertyDeclarationOrClassStaticBlock(currentClassElement) &&
            lexicalEnvironment != null && lexicalEnvironment.data != null &&
            lexicalEnvironment.data.classConstructor != null)
        {
            // super.x()
            // super[x]()

            // converts `super.f(...)` into `Reflect.get(_baseTemp, "f", _classTemp).call(_classTemp, ...)`
            var invocation = Factory().NewFunctionCallCall(
                Visitor().VisitNode(node.Expression),
                lexicalEnvironment.data.classConstructor,
                Visitor().VisitNodes(node.Arguments).Nodes);
            EmitContext().SetOriginal(invocation, node.AsNode());
            invocation.Loc = node.Loc;
            return invocation;
        }

        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitTaggedTemplateExpression(TaggedTemplateExpression node)
    {
        var tag = AstUtil.SkipOuterExpressions(node.Tag, OuterExpressionKinds.OEKAll);
        if (AstUtil.IsPropertyAccessExpression(tag) && AstUtil.IsPrivateIdentifier(tag.AsPropertyAccessExpression().Name()) &&
            accessPrivateIdentifier(tag.AsPropertyAccessExpression().Name()) != null)
        {
            // Bind the `this` correctly for tagged template literals when the tag is a private identifier property access.
            var (thisArg, target) = createCallBinding(tag);
            var visitedTarget = Factory().RestoreOuterExpressions(node.Tag, Visitor().VisitNode(target), OuterExpressionKinds.OEKAll);
            var bindExpr = Factory().NewCallExpression(
                Factory().NewPropertyAccessExpression(visitedTarget, null, Factory().NewIdentifier("bind"), NodeFlags.None),
                null, /*questionDotToken*/
                null, /*typeArguments*/
                Factory().NewNodeList([Visitor().VisitNode(thisArg)]),
                NodeFlags.None);
            return Factory().UpdateTaggedTemplateExpression(
                node,
                bindExpr,
                null, /*questionDotToken*/
                null, /*typeArguments*/
                Visitor().VisitNode(node.Template),
                node.Flags);
        }

        if (shouldTransformSuperInStaticInitializers && currentClassElement != null &&
            AstUtil.IsSuperProperty(node.Tag) &&
            isStaticPropertyDeclarationOrClassStaticBlock(currentClassElement) &&
            lexicalEnvironment != null && lexicalEnvironment.data != null &&
            lexicalEnvironment.data.classConstructor != null)
        {
            // converts `` super.f`x` `` into `` Reflect.get(_baseTemp, "f", _classTemp).bind(_classTemp)`x` ``
            var invocation = Factory().NewFunctionBindCall(
                Visitor().VisitNode(node.Tag),
                lexicalEnvironment.data.classConstructor,
                null);
            EmitContext().SetOriginal(invocation, node.AsNode());
            invocation.Loc = node.Loc;
            return Factory().UpdateTaggedTemplateExpression(
                node,
                invocation,
                null, /*questionDotToken*/
                null, /*typeArguments*/
                Visitor().VisitNode(node.Template),
                node.Flags);
        }

        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node transformClassStaticBlockDeclaration(Node node)
    {
        if (shouldTransformPrivateElementsOrClassStaticBlocks)
        {
            if (isClassThisAssignmentBlock(EmitContext(), node))
            {
                var result = Visitor().VisitNode(node.AsClassStaticBlockDeclaration().Body.AsBlock().Statements.Nodes[0].Expression());
                // If the generated `_classThis` assignment is a noop (i.e., `_classThis = _classThis`), we can
                // eliminate the expression
                if (AstUtil.IsAssignmentExpression(result, true /*excludeCompoundAssignment*/))
                {
                    var binary = result.AsBinaryExpression();
                    if (binary.Left == binary.Right)
                    {
                        return null;
                    }
                }
                return result;
            }

            if (isClassNamedEvaluationHelperBlock(EmitContext(), node))
            {
                return Visitor().VisitNode(node.AsClassStaticBlockDeclaration().Body.AsBlock().Statements.Nodes[0].Expression());
            }

            EmitContext().StartVariableEnvironment();
            var statements = setCurrentClassElementAndVisitStatements(node, node.AsClassStaticBlockDeclaration().Body.AsBlock().Statements.Nodes);
            statements = EmitContext().EndAndMergeVariableEnvironment(statements);

            var iife = Factory().NewImmediatelyInvokedArrowFunction(statements);
            var arrowFunction = AstUtil.SkipParentheses(iife.Expression());
            EmitContext().SetOriginal(arrowFunction, node);
            EmitContext().AddEmitFlags(arrowFunction, EFNoLexicalArguments);
            // Preserve the statement list source range so the printer can emit detached comments
            // (e.g., `// do` inside an otherwise empty static block)
            arrowFunction.AsArrowFunction().Body.AsBlock().Statements.Loc = node.AsClassStaticBlockDeclaration().Body.AsBlock().Statements.Loc;
            EmitContext().SetOriginal(iife, node);
            EmitContext().AssignSourceMapRange(iife, node);
            EmitContext().AddEmitFlags(arrowFunction, EFNoLexicalThis);
            return iife;
        }
        return null;
    }

    internal Node[] setCurrentClassElementAndVisitStatements(Node classElement, NodeSlice statements)
    {
        var savedCurrentClassElement = currentClassElement;
        currentClassElement = classElement;
        var (result, _) = Visitor().VisitSlice(statements);
        currentClassElement = savedCurrentClassElement;
        return result;
    }

    internal bool isAnonymousClassNeedingAssignedNameWorker(Node node)
    {
        if (AstUtil.IsClassExpression(node) && node.Name() == null)
        {
            var staticPropertiesOrClassStaticBlocks = getStaticPropertiesAndClassStaticBlock(node);
            foreach (var n in staticPropertiesOrClassStaticBlocks)
            {
                if (isClassNamedEvaluationHelperBlock(EmitContext(), n))
                {
                    return false;
                }
            }
            var hasTransformableStatics = false;
            if (shouldTransformPrivateElementsOrClassStaticBlocks || nodeHasTransformPrivateStaticElementsFlag(node))
            {
                foreach (var n in staticPropertiesOrClassStaticBlocks)
                {
                    if (AstUtil.IsClassStaticBlockDeclaration(n) ||
                        AstUtil.IsPrivateIdentifierClassElementDeclaration(n) ||
                        shouldTransformInitializers && AstUtil.IsInitializedProperty(n))
                    {
                        hasTransformableStatics = true;
                        break;
                    }
                }
            }
            return hasTransformableStatics;
        }
        return false;
    }

    internal Node visitBinaryExpression(BinaryExpression node, bool discarded)
    {
        if (AstUtil.IsDestructuringAssignment(node.AsNode()))
        {
            // ({ x: obj.#x } = ...)
            // ({ x: super.x } = ...)
            // ({ x: super[x] } = ...)
            var savedPendingExpressions = pendingExpressions;
            pendingExpressions = null;
            var updated = Factory().UpdateBinaryExpression(
                node,
                null,
                assignmentTargetVisitor.VisitNode(node.Left),
                null,
                node.OperatorToken,
                Visitor().VisitNode(node.Right));
            Node result;
            if (pendingExpressions != null && pendingExpressions.Count > 0)
            {
                var exprs = new List<Node>(pendingExpressions);
                exprs.Add(updated);
                result = Factory().InlineExpressions(exprs.ToArray());
            }
            else
            {
                result = updated;
            }
            pendingExpressions = savedPendingExpressions;
            return result;
        }

        if (AstUtil.IsAssignmentExpression(node.AsNode(), false /*excludeCompound*/))
        {
            // 13.15.2 RS: Evaluation
            //   AssignmentExpression : LeftHandSideExpression `=` AssignmentExpression
            //     1. If |LeftHandSideExpression| is neither an |ObjectLiteral| nor an |ArrayLiteral|, then
            //        a. Let _lref_ be ? Evaluation of |LeftHandSideExpression|.
            //        b. If IsAnonymousFunctionDefinition(|AssignmentExpression|) and IsIdentifierRef of |LeftHandSideExpression| are both *true*, then
            //           i. Let _rval_ be ? NamedEvaluation of |AssignmentExpression| with argument _lref_.[[ReferencedName]].
            //     ...
            //
            //   AssignmentExpression : LeftHandSideExpression `&&=` AssignmentExpression
            //     ...
            //     5. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true* and IsIdentifierRef of |LeftHandSideExpression| is *true*, then
            //        a. Let _rval_ be ? NamedEvaluation of |AssignmentExpression| with argument _lref_.[[ReferencedName]].
            //     ...
            //
            //   AssignmentExpression : LeftHandSideExpression `||=` AssignmentExpression
            //     ...
            //     5. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true* and IsIdentifierRef of |LeftHandSideExpression| is *true*, then
            //        a. Let _rval_ be ? NamedEvaluation of |AssignmentExpression| with argument _lref_.[[ReferencedName]].
            //     ...
            //
            //   AssignmentExpression : LeftHandSideExpression `??=` AssignmentExpression
            //     ...
            //     4. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true* and IsIdentifierRef of |LeftHandSideExpression| is *true*, then
            //        a. Let _rval_ be ? NamedEvaluation of |AssignmentExpression| with argument _lref_.[[ReferencedName]].
            //     ...

            if (isNamedEvaluationAnd(EmitContext(), node.AsNode(), isAnonymousClassNeedingAssignedName))
            {
                node = transformNamedEvaluation(EmitContext(), node.AsNode(), false, "").AsBinaryExpression();
                Debug.Assert(node.AsNode() != null && AstUtil.IsAssignmentExpression(node.AsNode(), false));
            }

            var left = AstUtil.SkipOuterExpressions(node.Left, OuterExpressionKinds.OEKPartiallyEmittedExpressions | OuterExpressionKinds.OEKParentheses);
            if (AstUtil.IsPropertyAccessExpression(left) && AstUtil.IsPrivateIdentifier(left.Name()))
            {
                // obj.#x = ...
                var info = accessPrivateIdentifier(left.Name());
                if (info != null)
                {
                    var result = createPrivateIdentifierAssignment(info, left.Expression(), node.Right, node.OperatorToken.Kind, false);
                    EmitContext().SetOriginal(result, node.AsNode());
                    result.Loc = node.Loc;
                    return result;
                }
            }
            else if (shouldTransformSuperInStaticInitializers && currentClassElement != null &&
                AstUtil.IsSuperProperty(node.Left) &&
                isStaticPropertyDeclarationOrClassStaticBlock(currentClassElement) &&
                lexicalEnvironment != null && lexicalEnvironment.data != null)
            {
                // super.x = ...
                // super[x] = ...
                // super.x += ...
                // super.x -= ...
                var data = lexicalEnvironment.data;
                if ((data.facts & classFactsClassWasDecorated) != 0)
                {
                    return Factory().UpdateBinaryExpression(
                        node,
                        null,
                        visitInvalidSuperProperty(node.Left),
                        null,
                        node.OperatorToken,
                        Visitor().VisitNode(node.Right));
                }
                if (data.classConstructor != null && data.superClassReference != null)
                {
                    Node setterName = null;
                    if (AstUtil.IsElementAccessExpression(node.Left))
                    {
                        setterName = Visitor().VisitNode(node.Left.AsElementAccessExpression().ArgumentExpression);
                    }
                    else if (AstUtil.IsPropertyAccessExpression(node.Left) && AstUtil.IsIdentifier(node.Left.AsPropertyAccessExpression().Name()))
                    {
                        setterName = Factory().NewStringLiteralFromNode(node.Left.AsPropertyAccessExpression().Name());
                    }
                    if (setterName != null)
                    {
                        // converts `super.x = 1` into `(Reflect.set(_baseTemp, "x", _a = 1, _classTemp), _a)`
                        // converts `super[f()] = 1` into `(Reflect.set(_baseTemp, f(), _a = 1, _classTemp), _a)`
                        // converts `super.x += 1` into `(Reflect.set(_baseTemp, "x", _a = Reflect.get(_baseTemp, "x", _classtemp) + 1, _classTemp), _a)`
                        // converts `super[f()] += 1` into `(Reflect.set(_baseTemp, _a = f(), _b = Reflect.get(_baseTemp, _a, _classtemp) + 1, _classTemp), _b)`

                        var expression = Visitor().VisitNode(node.Right);
                        if (AstUtil.IsCompoundAssignment(node.OperatorToken.Kind))
                        {
                            var getterName = setterName;
                            if (!TransformersUtil.IsSimpleInlineableExpression(setterName))
                            {
                                getterName = Factory().NewTempVariable();
                                EmitContext().AddVariableDeclaration(getterName);
                                setterName = Factory().NewAssignmentExpression(getterName, setterName);
                            }
                            var superPropertyGet = Factory().NewReflectGetCall(
                                data.superClassReference,
                                getterName,
                                data.classConstructor);
                            EmitContext().SetOriginal(superPropertyGet, node.Left);
                            superPropertyGet.Loc = node.Left.Loc;
                            expression = Factory().NewBinaryExpression(
                                null,
                                superPropertyGet,
                                null,
                                Factory().NewToken(TransformersUtil.GetNonAssignmentOperatorForCompoundAssignment(node.OperatorToken.Kind)),
                                expression);
                            expression.Loc = node.Loc;
                        }

                        Node temp = null;
                        if (!discarded)
                        {
                            temp = Factory().NewTempVariable();
                            EmitContext().AddVariableDeclaration(temp);
                        }
                        if (temp != null)
                        {
                            expression = Factory().NewAssignmentExpression(temp, expression);
                            expression.Loc = node.Loc;
                        }

                        expression = Factory().NewReflectSetCall(
                            data.superClassReference,
                            setterName,
                            expression,
                            data.classConstructor);
                        EmitContext().SetOriginal(expression, node.AsNode());
                        expression.Loc = node.Loc;

                        if (temp != null)
                        {
                            expression = Factory().NewCommaExpression(expression, temp);
                            expression.Loc = node.Loc;
                        }
                        return expression;
                    }
                }
            }
        }

        if (node.OperatorToken.Kind == Kind.InKeyword && AstUtil.IsPrivateIdentifier(node.Left))
        {
            // #x in obj
            return transformPrivateIdentifierInInExpression(node);
        }

        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitParenthesizedExpression(ParenthesizedExpression node, bool discarded)
    {
        // 8.4.5 RS: NamedEvaluation
        //   ParenthesizedExpression : `(` Expression `)`
        //     ...
        //     2. Return ? NamedEvaluation of |Expression| with argument _name_.
        if (discarded)
        {
            var expression1 = discardedValueVisitor.VisitNode(node.Expression);
            return Factory().UpdateParenthesizedExpression(node, expression1);
        }
        var expression = Visitor().VisitNode(node.Expression);
        return Factory().UpdateParenthesizedExpression(node, expression);
    }

    internal Node createPrivateIdentifierAssignment(privateIdentifierInfo info, Node receiver, Node right, Kind @operator, bool suppressReceiverComments)
    {
        receiver = Visitor().VisitNode(receiver);
        if (AstUtil.IsLogicalOrCoalescingAssignmentOperator(@operator))
        {
            var (readExpression1, initializeExpression1) = createCopiableReceiverExpr(receiver);
            if (initializeExpression1 == null)
            {
                initializeExpression1 = readExpression1;
            }
            var setterReceiver = readExpression1.Clone(Factory());
            return Factory().NewBinaryExpression(
                null,
                createPrivateIdentifierAccessHelper(info, initializeExpression1),
                null,
                Factory().NewToken(TransformersUtil.GetNonAssignmentOperatorForCompoundAssignment(@operator)),
                createPrivateIdentifierAssignment(info, setterReceiver, right, Kind.EqualsToken, true));
        }
        right = Visitor().VisitNode(right);

        if (AstUtil.IsCompoundAssignment(@operator))
        {
            var (readExpression, initializeExpression) = createCopiableReceiverExpr(receiver);
            if (initializeExpression != null)
            {
                receiver = initializeExpression;
            }
            else
            {
                receiver = readExpression;
            }
            right = Factory().NewBinaryExpression(
                null,
                createPrivateIdentifierAccessHelper(info, readExpression),
                null,
                Factory().NewToken(TransformersUtil.GetNonAssignmentOperatorForCompoundAssignment(@operator)),
                right);
        }

        EmitContext().SetCommentRange(receiver, CoreUtil.NewTextRange(-1, receiver.End()));
        if (suppressReceiverComments)
        {
            EmitContext().AddEmitFlags(receiver, EFNoComments);
        }

        switch (info.kind)
        {
            case PrivateIdentifierKind.Accessor:
                return Factory().NewClassPrivateFieldSetHelper(
                    receiver,
                    info.brandCheckIdentifier,
                    right,
                    info.kind,
                    info.setterName);
            case PrivateIdentifierKind.Method:
                return Factory().NewClassPrivateFieldSetHelper(
                    receiver,
                    info.brandCheckIdentifier,
                    right,
                    info.kind,
                    null);
            case PrivateIdentifierKind.Field:
                Node f = null;
                if (info.isStatic)
                {
                    f = info.variableName;
                }
                return Factory().NewClassPrivateFieldSetHelper(
                    receiver,
                    info.brandCheckIdentifier,
                    right,
                    info.kind,
                    f);
            case PrivateIdentifierKind.Untransformed:
                Debug.Fail("Access helpers should not be created for untransformed private elements");
                return null;
        }
        Debug.AssertNever(info, "Unknown private element type");
        return null;
    }

    internal Node[] getPrivateInstanceMethodsAndAccessors(Node node) =>
        CoreUtil.Filter(node.Members(), isNonStaticMethodOrAccessorWithPrivateName);

    /// <summary>
    /// memberContainsConstructorReference checks if a class member's body contains an identifier
    /// that resolves to the class declaration. Replaces Strada's resolver.hasNodeCheckFlag(member,
    /// NodeCheckFlags.ContainsConstructorReference) by walking the AST with the EmitResolver.
    /// Only checks member bodies (not computed property names), since computed property names
    /// are evaluated during class definition when the binding is still correct.
    /// </summary>
    internal bool memberContainsConstructorReference(Node member, Node classDecl)
    {
        var classOriginal = EmitContext().MostOriginal(classDecl);
        var className = AstUtil.GetNameOfDeclaration(classDecl);
        Visitor check = null;
        check = n =>
        {
            if (AstUtil.IsIdentifier(n) && n != className)
            {
                var decl = resolver.GetReferencedValueDeclaration(n);
                if (decl == classOriginal)
                {
                    return true;
                }
            }
            // For PropertyAccessExpression, only check the expression, not the name.
            // The .Name() is a property access name, not a value reference to the class.
            if (AstUtil.IsPropertyAccessExpression(n))
            {
                return check(n.Expression());
            }
            return n.ForEachChild(check);
        };
        // Check only the body/initializer of the member, not the name (which may be
        // a computed property name that shouldn't trigger alias substitution).
        if (AstUtil.IsClassStaticBlockDeclaration(member))
        {
            var body = member.AsClassStaticBlockDeclaration().Body;
            if (body != null && check(body.AsNode()))
            {
                return true;
            }
        }
        else
        {
            var body = member.Body();
            if (body != null && check(body))
            {
                return true;
            }
        }
        if (AstUtil.IsPropertyDeclaration(member))
        {
            var init = member.Initializer();
            if (init != null && check(init))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// classContainsConstructorReference checks if any member of a class contains
    /// references to the class's own constructor. Replaces Strada's
    /// resolver.hasNodeCheckFlag(node, NodeCheckFlags.ContainsConstructorReference).
    /// </summary>
    internal bool classContainsConstructorReference(Node node)
    {
        foreach (var member in node.Members())
        {
            if (memberContainsConstructorReference(member, node))
            {
                return true;
            }
        }
        return false;
    }

    internal classFacts getClassFacts(Node node)
    {
        var facts = classFactsNone;

        var original = EmitContext().MostOriginal(node);
        if (AstUtil.IsClassLike(original) && AstUtil.ClassOrConstructorParameterIsDecorated(legacyDecorators /*useLegacyDecorators*/, original))
        {
            facts |= classFactsClassWasDecorated;
        }

        if (shouldTransformPrivateElementsOrClassStaticBlocks &&
            (classHasClassThisAssignment(EmitContext(), node) || classHasExplicitlyAssignedName(EmitContext(), node)))
        {
            facts |= classFactsNeedsClassConstructorReference;
        }

        var containsPublicInstanceFields = false;
        var containsInitializedPublicInstanceFields = false;
        var containsInstancePrivateElements = false;
        var containsInstanceAutoAccessors = false;

        foreach (var member in node.Members())
        {
            if (AstUtil.IsStatic(member))
            {
                if (member.Name() != null && (AstUtil.IsPrivateIdentifier(member.Name()) || AstUtil.IsAutoAccessorPropertyDeclaration(member)) &&
                    shouldTransformPrivateElementsOrClassStaticBlocks)
                {
                    facts |= classFactsNeedsClassConstructorReference;
                }
                else if (AstUtil.IsAutoAccessorPropertyDeclaration(member) && shouldTransformAutoAccessors &&
                    node.Name() == null && EmitContext().ClassThis(node) == null)
                {
                    facts |= classFactsNeedsClassConstructorReference;
                }
                if (AstUtil.IsPropertyDeclaration(member) || AstUtil.IsClassStaticBlockDeclaration(member))
                {
                    if (shouldTransformThisInStaticInitializers && (member.SubtreeFacts() & SubtreeContainsLexicalThis) != 0)
                    {
                        facts |= classFactsNeedsSubstitutionForThisInClassStaticField;
                        if ((facts & classFactsClassWasDecorated) == 0)
                        {
                            facts |= classFactsNeedsClassConstructorReference;
                        }
                    }
                    if (shouldTransformSuperInStaticInitializers && (member.SubtreeFacts() & SubtreeContainsLexicalSuper) != 0)
                    {
                        if ((facts & classFactsClassWasDecorated) == 0)
                        {
                            facts |= classFactsNeedsClassConstructorReference | classFactsNeedsClassSuperReference;
                        }
                    }
                }
            }
            else if (!AstUtil.HasAbstractModifier(EmitContext().MostOriginal(member)))
            {
                if (AstUtil.IsAutoAccessorPropertyDeclaration(member))
                {
                    containsInstanceAutoAccessors = true;
                    containsInstancePrivateElements = containsInstancePrivateElements || AstUtil.IsPrivateIdentifierClassElementDeclaration(member);
                }
                else if (AstUtil.IsPrivateIdentifierClassElementDeclaration(member))
                {
                    containsInstancePrivateElements = true;
                    if (memberContainsConstructorReference(member, node))
                    {
                        facts |= classFactsNeedsClassConstructorReference;
                    }
                }
                else if (AstUtil.IsPropertyDeclaration(member))
                {
                    containsPublicInstanceFields = true;
                    containsInitializedPublicInstanceFields = containsInitializedPublicInstanceFields || member.Initializer() != null;
                }
            }
        }

        var willHoistInitializersToConstructor = (shouldTransformInitializersUsingDefine && containsPublicInstanceFields) ||
            (shouldTransformInitializersUsingSet && containsInitializedPublicInstanceFields) ||
            (shouldTransformPrivateElementsOrClassStaticBlocks && containsInstancePrivateElements) ||
            (shouldTransformPrivateElementsOrClassStaticBlocks && containsInstanceAutoAccessors && shouldTransformAutoAccessors);

        if (willHoistInitializersToConstructor)
        {
            facts |= classFactsWillHoistInitializersToConstructor;
        }

        return facts;
    }

    internal Node visitExpressionWithTypeArgumentsInHeritageClause(ExpressionWithTypeArguments node)
    {
        var facts = classFactsNone;
        if (lexicalEnvironment != null && lexicalEnvironment.data != null)
        {
            facts = lexicalEnvironment.data.facts;
        }
        if ((facts & classFactsNeedsClassSuperReference) != 0)
        {
            var temp = Factory().NewTempVariableEx(new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.ReservedInNestedScopes,
            });
            EmitContext().AddVariableDeclaration(temp);
            getClassLexicalEnvironment().superClassReference = temp;
            return Factory().UpdateExpressionWithTypeArguments(
                node,
                Factory().NewAssignmentExpression(temp, Visitor().VisitNode(node.Expression)),
                null /*typeArguments*/);
        }
        return heritageClauseVisitor.VisitEachChild(node.AsNode());
    }

    internal Node visitInNewClassLexicalEnvironment(Node node, Func<classFieldsTransformer, Node, classFacts, Node> visitor)
    {
        var savedCurrentClassContainer = currentClassContainer;
        var savedPendingExpressions = pendingExpressions;
        var savedLexicalEnvironment = lexicalEnvironment;
        currentClassContainer = node;
        pendingExpressions = null;
        startClassLexicalEnvironment();
        var original = EmitContext().MostOriginal(node);
        enclosingClassDeclarations.Add(original);

        if (shouldTransformPrivateElementsOrClassStaticBlocks || nodeHasTransformPrivateStaticElementsFlag(node))
        {
            var name = AstUtil.GetNameOfDeclaration(node);
            if (name != null && AstUtil.IsIdentifier(name))
            {
                getPrivateIdentifierEnvironment().data.className = name;
            }
            else
            {
                var assignedName = EmitContext().AssignedName(node);
                if (assignedName != null)
                {
                    if (AstUtil.IsStringLiteral(assignedName))
                    {
                        // If the assigned name has a textSourceNode that is an identifier, use it directly.
                        var textSourceNode = EmitContext().TextSource(assignedName);
                        if (textSourceNode != null && AstUtil.IsIdentifier(textSourceNode))
                        {
                            getPrivateIdentifierEnvironment().data.className = textSourceNode;
                        }
                        else if (ScannerUtil.IsIdentifierText(assignedName.Text(), LanguageVariant.Standard))
                        {
                            // If the text is a valid identifier, create an identifier from it.
                            var prefixName = Factory().NewIdentifier(assignedName.Text());
                            getPrivateIdentifierEnvironment().data.className = prefixName;
                        }
                    }
                }
            }
        }

        if (shouldTransformPrivateElementsOrClassStaticBlocks)
        {
            var privateInstanceMethodsAndAccessors = getPrivateInstanceMethodsAndAccessors(node);
            if (privateInstanceMethodsAndAccessors.Length > 0)
            {
                getPrivateIdentifierEnvironment().data.weakSetName = createHoistedVariableForClass(
                    "instances",
                    privateInstanceMethodsAndAccessors[0].Name(),
                    "");
            }
        }

        var facts = getClassFacts(node);
        if (facts != classFactsNone)
        {
            getClassLexicalEnvironment().facts = facts;
        }

        var result = visitor(this, node, facts);
        enclosingClassDeclarations.Delete(original);
        endClassLexicalEnvironment();
        Debug.Assert(lexicalEnvironment == savedLexicalEnvironment);
        currentClassContainer = savedCurrentClassContainer;
        pendingExpressions = savedPendingExpressions;
        lexicalEnvironment = savedLexicalEnvironment;
        return result;
    }

    internal Node visitClassDeclaration(ClassDeclaration node) =>
        visitInNewClassLexicalEnvironment(node.AsNode(), static (tx, n, facts) => tx.visitClassDeclarationInNewClassLexicalEnvironment(n, facts));

    internal Node visitClassDeclarationInNewClassLexicalEnvironment(Node node, classFacts facts)
    {
        var classDecl = node.AsClassDeclaration();
        // If a class has private static fields, or a static field has a `this` or `super` reference,
        // then we need to allocate a temp variable to hold on to that reference.
        Node pendingClassReferenceAssignment = null;
        if ((facts & classFactsNeedsClassConstructorReference) != 0)
        {
            // If we aren't transforming class static blocks, then we can't reuse `_classThis` since in
            // `class C { ... static { _classThis = ... } }; _classThis = C` the outer assignment would occur *after*
            // class static blocks evaluate and would overwrite the replacement constructor produced by class
            // decorators.

            // If we are transforming class static blocks, then we can reuse `_classThis` since the assignment
            // will be evaluated *before* the transformed static blocks are evaluated and thus won't overwrite
            // the replacement constructor.

            if (shouldTransformPrivateElementsOrClassStaticBlocks && EmitContext().ClassThis(node) != null)
            {
                var classThis = EmitContext().ClassThis(node);
                getClassLexicalEnvironment().classConstructor = classThis;
                pendingClassReferenceAssignment = Factory().NewAssignmentExpression(
                    classThis,
                    Factory().GetLocalName(node));
            }
            else
            {
                var temp = Factory().NewTempVariableEx(new AutoGenerateOptions
                {
                    Flags = GeneratedIdentifierFlags.ReservedInNestedScopes,
                });
                EmitContext().AddVariableDeclaration(temp);
                getClassLexicalEnvironment().classConstructor = temp.Clone(Factory());
                pendingClassReferenceAssignment = Factory().NewAssignmentExpression(
                    temp,
                    Factory().GetLocalName(node));
            }
        }

        if (EmitContext().ClassThis(node) != null)
        {
            getClassLexicalEnvironment().classThis = EmitContext().ClassThis(node);
        }

        var isClassWithConstructorReference = classContainsConstructorReference(node);

        // Register class alias BEFORE visiting members (Strada registers after, since its
        // onSubstituteNode runs at emit time; we substitute eagerly during transformation).
        var alias = getClassLexicalEnvironment().classConstructor;
        if (isClassWithConstructorReference && alias != null)
        {
            classAliases[EmitContext().MostOriginal(node)] = alias;
        }

        var modifiers = modifierVisitor.VisitModifiers(classDecl.Modifiers());
        var heritageClauses = heritageClauseVisitor.VisitNodes(classDecl.HeritageClauses);
        var (members, membersPrologue) = transformClassMembers(node);

        var statements = new List<Node>();

        if (pendingClassReferenceAssignment != null)
        {
            pendingExpressions ??= new List<Node>();
            pendingExpressions.Insert(0, pendingClassReferenceAssignment);
        }

        // Write any pending expressions from elided or moved computed property names
        if (pendingExpressions != null && pendingExpressions.Count > 0)
        {
            statements.Add(Factory().NewExpressionStatement(Factory().InlineExpressions(pendingExpressions.ToArray())));
        }

        // A class declaration without a name needs a generated name if it has static
        // initialized properties, since those will be moved outside the class body and
        // need to reference the class by name.
        var name = classDecl.Name();

        if (shouldTransformInitializersUsingSet || shouldTransformPrivateElementsOrClassStaticBlocks)
        {
            // Emit static property assignment. Because classDeclaration is lexically evaluated,
            // it is safe to emit static property assignment after classDeclaration
            // From ES6 specification:
            //   HasLexicalDeclaration (N) : Determines if the argument identifier has a binding in this environment record that was created using
            //                               a lexical declaration such as a LexicalDeclaration or a ClassDeclaration.
            var staticProperties = getStaticPropertiesAndClassStaticBlock(node);
            if (staticProperties.Length > 0)
            {
                if (name == null)
                {
                    name = Factory().NewGeneratedNameForNode(node);
                }
                statements = addPropertyOrClassStaticBlockStatements(statements, staticProperties, Factory().GetLocalName(node));
            }
        }

        var isExport = AstUtil.HasSyntacticModifier(node, ModifierFlags.Export);
        var isDefault = AstUtil.HasSyntacticModifier(node, ModifierFlags.Default);

        if (statements.Count > 0 && isExport && isDefault)
        {
            modifiers = TransformersUtil.ExtractModifiers(EmitContext(), modifiers, ~ModifierFlags.ExportDefault);
            var exportAssignment = Factory().NewExportAssignment(null, false /*isExportEquals*/, null /*typeNode*/, Factory().GetLocalName(node));
            statements.Add(exportAssignment);
        }

        var updatedClass = Factory().UpdateClassDeclaration(
            classDecl,
            modifiers,
            name,
            null, /*typeParameters*/
            heritageClauses,
            members);

        var result = new List<Node>(1 + statements.Count + 1);
        if (membersPrologue != null)
        {
            result.Add(Factory().NewExpressionStatement(membersPrologue));
        }
        result.Add(updatedClass);
        result.AddRange(statements);
        return Factory().NewSyntaxList(result.ToArray());
    }

    internal Node visitClassExpression(ClassExpression node) =>
        visitInNewClassLexicalEnvironment(node.AsNode(), static (tx, n, facts) => tx.visitClassExpressionInNewClassLexicalEnvironment(n, facts));

    internal Node visitClassExpressionInNewClassLexicalEnvironment(Node node, classFacts facts)
    {
        var classExpr = node.AsClassExpression();

        // If this class expression is a transformation of a decorated class declaration,
        // then we want to output the pendingExpressions as statements, not as inlined
        // expressions with the class statement.
        //
        // In this case, we use pendingStatements to produce the same output as the
        // class declaration transformation. The VariableStatement visitor will insert
        // these statements after the class expression variable statement.
        var isDecoratedClassDeclaration = (facts & classFactsClassWasDecorated) != 0;

        if (EmitContext().ClassThis(node) != null)
        {
            getClassLexicalEnvironment().classThis = EmitContext().ClassThis(node);
        }

        Node temp = null;
        if ((facts & classFactsNeedsClassConstructorReference) != 0)
        {
            if ((shouldTransformPrivateElementsOrClassStaticBlocks || nodeHasTransformPrivateStaticElementsFlag(node)) && EmitContext().ClassThis(node) != null)
            {
                var classThis = EmitContext().ClassThis(node);
                getClassLexicalEnvironment().classConstructor = classThis;
                temp = classThis;
            }
            else
            {
                temp = Factory().NewTempVariableEx(new AutoGenerateOptions
                {
                    Flags = GeneratedIdentifierFlags.ReservedInNestedScopes,
                });
                if (classExpressionNeedsBlockScopedTemp())
                {
                    EmitContext().AddLexicalDeclaration(temp);
                }
                else
                {
                    EmitContext().AddVariableDeclaration(temp);
                }
                getClassLexicalEnvironment().classConstructor = temp.Clone(Factory());
            }
        }

        var staticPropertiesOrClassStaticBlocks = getStaticPropertiesAndClassStaticBlock(node);
        var hasTransformableStatics = false;
        if (shouldTransformPrivateElementsOrClassStaticBlocks || nodeHasTransformPrivateStaticElementsFlag(node))
        {
            foreach (var n in staticPropertiesOrClassStaticBlocks)
            {
                if (AstUtil.IsClassStaticBlockDeclaration(n) ||
                    AstUtil.IsPrivateIdentifierClassElementDeclaration(n) ||
                    (shouldTransformInitializers && AstUtil.IsInitializedProperty(n)))
                {
                    hasTransformableStatics = true;
                    break;
                }
            }
        }

        // Pre-compute whether the class expression will need a temp variable wrapper.
        // Strada registers class aliases AFTER transformClassMembers (since onSubstituteNode runs
        // at emit time), but we must predict this before visiting members since we substitute
        // eagerly. This requires pre-detecting willHavePrivatePendingExpressions.
        var isClassWithConstructorReference = false;
        var deferTempDeclaration = false;
        if (!isDecoratedClassDeclaration)
        {
            isClassWithConstructorReference = classContainsConstructorReference(node);

            // Private instance elements (fields, methods, accessors) transformed to
            // WeakMap/WeakSet will add initialization expressions to pendingExpressions
            // during transformClassMembers. Pre-detect this so we know whether the class
            // will be wrapped with a temp variable.
            var willHavePrivatePendingExpressions = false;
            if (shouldTransformPrivateElementsOrClassStaticBlocks)
            {
                foreach (var n in node.Members())
                {
                    if (AstUtil.IsPrivateIdentifierClassElementDeclaration(n) && !AstUtil.HasStaticModifier(n) && shouldTransformClassElementToWeakMap(n))
                    {
                        willHavePrivatePendingExpressions = true;
                        break;
                    }
                }
            }
            var willNeedTempWrapper = hasTransformableStatics || willHavePrivatePendingExpressions;

            // Register class alias BEFORE visiting members (Strada registers after, since its
            // onSubstituteNode runs at emit time). Only register when the class will be wrapped
            // with a temp, matching Strada's conditional registration.
            if (isClassWithConstructorReference && willNeedTempWrapper && getClassLexicalEnvironment().classConstructor == null)
            {
                // Create temp early so the alias is available during member visiting, even though in the Strada
                // reference the temp would be created later in the pendingExpressions branch.
                temp = Factory().NewTempVariableEx(new AutoGenerateOptions
                {
                    Flags = GeneratedIdentifierFlags.ReservedInNestedScopes,
                });
                // Defer AddVariableDeclaration to preserve Strada's variable declaration ordering.
                deferTempDeclaration = true;
                getClassLexicalEnvironment().classConstructor = temp.Clone(Factory());
            }
            var alias = getClassLexicalEnvironment().classConstructor;
            if (isClassWithConstructorReference && willNeedTempWrapper && alias != null)
            {
                classAliases[EmitContext().MostOriginal(node)] = alias;
            }
        }

        var modifiers = modifierVisitor.VisitModifiers(classExpr.Modifiers());
        var heritageClauses = heritageClauseVisitor.VisitNodes(classExpr.HeritageClauses);
        var (members, membersPrologue) = transformClassMembers(node);

        if (deferTempDeclaration)
        {
            if (classExpressionNeedsBlockScopedTemp())
            {
                EmitContext().AddLexicalDeclaration(temp);
            }
            else
            {
                EmitContext().AddVariableDeclaration(temp);
            }
        }

        var classExpression = Factory().UpdateClassExpression(
            classExpr,
            modifiers,
            classExpr.Name(),
            null, /*typeParameters*/
            heritageClauses,
            members);

        var expressions = new List<Node>();
        if (membersPrologue != null)
        {
            expressions.Add(membersPrologue);
        }

        var hasPendingExpressions = pendingExpressions != null && pendingExpressions.Count > 0;
        if (!isDecoratedClassDeclaration)
        {
            if (hasTransformableStatics || hasPendingExpressions)
            {
                if (temp == null)
                {
                    temp = Factory().NewTempVariableEx(new AutoGenerateOptions
                    {
                        Flags = GeneratedIdentifierFlags.ReservedInNestedScopes,
                    });
                    if (classExpressionNeedsBlockScopedTemp())
                    {
                        EmitContext().AddLexicalDeclaration(temp);
                    }
                    else
                    {
                        EmitContext().AddVariableDeclaration(temp);
                    }
                    getClassLexicalEnvironment().classConstructor = temp.Clone(Factory());
                    if (isClassWithConstructorReference)
                    {
                        classAliases[EmitContext().MostOriginal(node)] = getClassLexicalEnvironment().classConstructor;
                    }
                }

                expressions.Add(Factory().NewAssignmentExpression(temp, classExpression));

                // Add any pending expressions leftover from elided or relocated computed property names
                if (pendingExpressions != null)
                {
                    expressions.AddRange(pendingExpressions);
                }

                expressions.AddRange(generateInitializedPropertyExpressionsOrClassStaticBlock(staticPropertiesOrClassStaticBlocks, temp));
                expressions.Add(temp.Clone(Factory()));
            }
            else
            {
                expressions.Add(classExpression);
            }
        }
        else if (hasTransformableStatics || hasPendingExpressions)
        {
            // Decorated class declaration path: emit static properties as separate statements
            // via pendingStatements, matching the class declaration output structure.

            // Write any pending expressions from elided or moved computed property names
            if (hasPendingExpressions)
            {
                foreach (var expr in pendingExpressions)
                {
                    pendingStatements ??= new List<Node>();
                    pendingStatements.Add(Factory().NewExpressionStatement(expr));
                }
            }

            // Emit static properties as statements (via pendingStatements) using the class's
            // internal name as the receiver, matching the class declaration output structure.
            if (staticPropertiesOrClassStaticBlocks.Length > 0)
            {
                var classThisOrName = EmitContext().ClassThis(node);
                if (classThisOrName == null)
                {
                    classThisOrName = Factory().GetLocalName(node);
                }
                pendingStatements = addPropertyOrClassStaticBlockStatements(pendingStatements, staticPropertiesOrClassStaticBlocks, classThisOrName);
            }

            if (temp != null)
            {
                expressions.Add(Factory().NewAssignmentExpression(temp, classExpression));
            }
            else if (shouldTransformPrivateElementsOrClassStaticBlocks && EmitContext().ClassThis(node) != null)
            {
                expressions.Add(Factory().NewAssignmentExpression(EmitContext().ClassThis(node), classExpression));
            }
            else
            {
                expressions.Add(classExpression);
            }
        }
        else
        {
            expressions.Add(classExpression);
        }

        if (expressions.Count > 1)
        {
            EmitContext().AddEmitFlags(classExpression, EFIndented);
            foreach (var expr in expressions)
            {
                EmitContext().AddEmitFlags(expr, EFStartOnNewLine);
            }
        }
        return Factory().InlineExpressions(expressions.ToArray());
    }

    internal Node visitClassStaticBlockDeclaration(Node node)
    {
        if (!shouldTransformPrivateElementsOrClassStaticBlocks)
        {
            return Visitor().VisitEachChild(node);
        }
        // ClassStaticBlockDeclaration for classes are transformed in visitClassDeclaration/visitClassExpression.
        return null;
    }

    /// <summary>
    /// visitThisExpression replaces Strada's substituteThisExpression / onSubstituteNode.
    /// Strada substitutes `this` at emit time; we do it eagerly during transformation.
    ///
    /// The Strada noSubstitution set (ensureDynamicThisIfNeeded) is not needed because
    /// transformAutoAccessor() passes the receiver directly rather than emitting `this`.
    /// </summary>
    internal Node visitThisExpression(Node node)
    {
        if (insideComputedPropertyName && shouldTransformThisInStaticInitializers &&
            lexicalEnvironment != null && lexicalEnvironment.data != null)
        {
            // Don't replace `this` in computed property names for ES-decorated classes.
            // The esDecorator transformer wraps them in an arrow IIFE where `this` already
            // refers to the correct outer scope.
            if ((lexicalEnvironment.data.facts & classFactsClassWasDecorated) == 0 || legacyDecorators)
            {
                var classThis = tryGetClassThisNoContainer();
                if (classThis != null)
                {
                    return classThis;
                }
            }
        }
        if (shouldTransformThisInStaticInitializers && currentClassElement != null &&
            (AstUtil.IsClassStaticBlockDeclaration(currentClassElement) ||
                (AstUtil.IsPropertyDeclaration(currentClassElement) && AstUtil.HasStaticModifier(currentClassElement))) &&
            lexicalEnvironment != null && lexicalEnvironment.data != null)
        {
            var classThis = tryGetClassThisNoContainer();
            if (classThis != null)
            {
                return classThis;
            }
            // When the class was decorated with legacy decorators and no class constructor
            // reference is available, the decorator may replace the constructor, so `this`
            // cannot reliably point to the class. Use `(void 0)` instead.
            if ((lexicalEnvironment.data.facts & classFactsClassWasDecorated) != 0 && legacyDecorators)
            {
                return Factory().NewParenthesizedExpression(Factory().NewVoidZeroExpression());
            }
        }
        return node;
    }

    internal (NodeList members, Node prologue) transformClassMembers(Node node)
    {
        Node prologue = null;
        var shouldTransformPrivateStaticElementsInClass = (EmitContext().EmitFlags(node) & EFTransformPrivateStaticElements) != 0;

        // Declare private names
        if (shouldTransformPrivateElementsOrClassStaticBlocks || shouldTransformPrivateStaticElementsInFile)
        {
            foreach (var member in node.Members())
            {
                if (AstUtil.IsPrivateIdentifierClassElementDeclaration(member))
                {
                    if (shouldTransformClassElementToWeakMap(member))
                    {
                        addPrivateIdentifierToEnvironment(member);
                    }
                    else
                    {
                        var env = getPrivateIdentifierEnvironment();
                        setPrivateIdentifier(env, member.Name(), new privateIdentifierInfo
                        {
                            kind = PrivateIdentifierKind.Untransformed,
                        });
                    }
                }
            }

            if (shouldTransformPrivateElementsOrClassStaticBlocks)
            {
                if (getPrivateInstanceMethodsAndAccessors(node).Length > 0)
                {
                    createBrandCheckWeakSetForPrivateMethods();
                }
            }

            if (shouldTransformAutoAccessorsInCurrentClass())
            {
                foreach (var member in node.Members())
                {
                    if (AstUtil.IsAutoAccessorPropertyDeclaration(member))
                    {
                        var storageName = Factory().NewGeneratedPrivateNameForNodeEx(member.Name(), new AutoGenerateOptions { Suffix = "_accessor_storage" });
                        if (shouldTransformPrivateElementsOrClassStaticBlocks ||
                            shouldTransformPrivateStaticElementsInClass && AstUtil.HasStaticModifier(member))
                        {
                            addPrivateIdentifierPropertyDeclarationToEnvironment(member, storageName);
                        }
                        else
                        {
                            var env = getPrivateIdentifierEnvironment();
                            // Only register as untransformed if it hasn't already been registered
                            // by the first loop (e.g., if esDecorators expanded a private auto-accessor
                            // into a backing field with the same generated name).
                            var (_, ok) = getPrivateIdentifier(env, storageName);
                            if (!ok)
                            {
                                setPrivateIdentifier(env, storageName, new privateIdentifierInfo
                                {
                                    kind = PrivateIdentifierKind.Untransformed,
                                });
                            }
                        }
                    }
                }
            }
        }

        var members = classElementVisitor.VisitNodes(node.MemberList());

        // Create a synthetic constructor if necessary
        Node syntheticConstructor = null;
        if (!CoreUtil.Some(members.Nodes, AstUtil.IsConstructorDeclaration))
        {
            syntheticConstructor = transformConstructor(null, node);
        }

        // If there are pending expressions create a class static block in which to evaluate them, but only if
        // class static blocks are not also being transformed. This block will be injected at the top of the class
        // to ensure that expressions from computed property names are evaluated before any other static
        // initializers.
        Node syntheticStaticBlock = null;
        if (!shouldTransformPrivateElementsOrClassStaticBlocks && pendingExpressions != null && pendingExpressions.Count > 0)
        {
            var statement = Factory().NewExpressionStatement(Factory().InlineExpressions(pendingExpressions.ToArray()));
            if ((statement.SubtreeFacts() & SubtreeContainsLexicalThisOrSuper) != 0)
            {
                // If there are `this` or `super` references from computed property names, shift the expression
                // into an arrow function to be evaluated in the outer scope so that `this` and `super` are
                // properly captured.
                var temp = Factory().NewTempVariable();
                EmitContext().AddVariableDeclaration(temp);
                var arrow = Factory().NewArrowFunction(
                    null, /*modifiers*/
                    null, /*typeParameters*/
                    Factory().NewNodeList(null), /*parameters*/
                    null, /*returnType*/
                    null, /*fullSignature*/
                    Factory().NewToken(Kind.EqualsGreaterThanToken), /*equalsGreaterThanToken*/
                    Factory().NewBlock(Factory().NewNodeList([statement]), false /*multiline*/));
                prologue = Factory().NewAssignmentExpression(temp, arrow);
                statement = Factory().NewExpressionStatement(
                    Factory().NewCallExpression(temp, null /*questionDotToken*/, null /*typeArguments*/, Factory().NewNodeList(null), NodeFlags.None));
            }

            var block = Factory().NewBlock(Factory().NewNodeList([statement]), false /*multiline*/);
            syntheticStaticBlock = Factory().NewClassStaticBlockDeclaration(null /*modifiers*/, block);
            pendingExpressions = null;
        }

        // If we created a synthetic constructor or class static block, add them to the visited members
        if (syntheticConstructor != null || syntheticStaticBlock != null)
        {
            var membersArray = new List<Node>(members.Nodes.Length + 2);

            // Find and preserve classThis assignment block and named evaluation helper block at the top
            var classThisIdx = -1;
            for (var i = 0; i < members.Nodes.Length; i++)
            {
                if (isClassThisAssignmentBlock(EmitContext(), members.Nodes[i]))
                {
                    classThisIdx = i;
                    break;
                }
            }
            var namedEvalIdx = -1;
            for (var i = 0; i < members.Nodes.Length; i++)
            {
                if (isClassNamedEvaluationHelperBlock(EmitContext(), members.Nodes[i]))
                {
                    namedEvalIdx = i;
                    break;
                }
            }

            if (classThisIdx >= 0)
            {
                membersArray.Add(members.Nodes[classThisIdx]);
            }
            if (namedEvalIdx >= 0)
            {
                membersArray.Add(members.Nodes[namedEvalIdx]);
            }
            if (syntheticConstructor != null)
            {
                membersArray.Add(syntheticConstructor);
            }
            if (syntheticStaticBlock != null)
            {
                membersArray.Add(syntheticStaticBlock);
            }

            for (var i = 0; i < members.Nodes.Length; i++)
            {
                var member = members.Nodes[i];
                if (i != classThisIdx && i != namedEvalIdx)
                {
                    membersArray.Add(member);
                }
            }
            members = Factory().NewNodeList(membersArray.ToArray());
            members.Loc = node.MemberList().Loc;
        }

        return (members, prologue);
    }

    internal void createBrandCheckWeakSetForPrivateMethods()
    {
        var env = getPrivateIdentifierEnvironment();
        var weakSetName = env.data.weakSetName;
        Debug.Assert(weakSetName != null, "weakSetName should be set in private identifier environment");

        addPendingExpressions(
            Factory().NewAssignmentExpression(
                weakSetName,
                Factory().NewNewExpression(
                    Factory().NewIdentifier("WeakSet"),
                    null, /*typeArguments*/
                    Factory().NewNodeList(null))));
    }

    internal Node transformConstructor(ConstructorDeclaration constructor, Node container)
    {
        // NOTE: The Strada reference pre-visits the constructor via `visitNode(constructor, visitor)` before
        // checking WillHoistInitializersToConstructor. This is not done here because Go's variable environment
        // (StartVariableEnvironment/EndAndMergeVariableEnvironment) is scoped inside transformConstructorBody.
        // Pre-visiting would hoist variables outside that scope, causing them to appear after field initializers
        // instead of before. Instead, we visit parameters and body separately within the correct scopes.
        if (lexicalEnvironment == null || lexicalEnvironment.data == null ||
            (lexicalEnvironment.data.facts & classFactsWillHoistInitializersToConstructor) == 0)
        {
            if (constructor != null)
            {
                return Visitor().VisitEachChild(constructor.AsNode());
            }
            return null;
        }

        var extendsClauseElement = AstUtil.GetClassExtendsHeritageElement(container);
        var isDerivedClass = extendsClauseElement != null && AstUtil.SkipOuterExpressions(extendsClauseElement.Expression(), OuterExpressionKinds.OEKAll).Kind != Kind.NullKeyword;

        NodeList parameters = null;
        if (constructor != null)
        {
            parameters = Visitor().VisitNodes(constructor.Parameters);
        }

        var body = transformConstructorBody(container, constructor, isDerivedClass);
        if (body == null)
        {
            if (constructor != null)
            {
                return Visitor().VisitEachChild(constructor.AsNode());
            }
            return null;
        }

        if (constructor != null)
        {
            Debug.Assert(parameters != null);
            return Factory().UpdateConstructorDeclaration(
                constructor,
                null, /*modifiers*/
                null, /*typeParameters*/
                parameters,
                null, /*returnType*/
                null, /*fullSignature*/
                body);
        }

        if (parameters == null)
        {
            parameters = Factory().NewNodeList(null);
        }

        var result = Factory().NewConstructorDeclaration(
            null, /*modifiers*/
            null, /*typeParameters*/
            parameters,
            null, /*returnType*/
            null, /*fullSignature*/
            body);
        result.Loc = container.Loc;
        return result;
    }

    internal List<Node> transformConstructorBodyWorker(
        List<Node> statementsOut,
        Node[] statementsIn,
        int statementOffset,
        int[] superPath,
        int superPathDepth,
        List<Node> initializerStatements,
        ConstructorDeclaration constructor)
    {
        statementsOut ??= new List<Node>();
        var superStatementIndex = superPath[superPathDepth];
        var superStatement = statementsIn[superStatementIndex];

        // Visit statements before super
        var (visited, _) = Visitor().VisitSlice(statementsIn[statementOffset..superStatementIndex]);
        statementsOut.AddRange(visited);
        statementOffset = superStatementIndex + 1;

        if (AstUtil.IsTryStatement(superStatement))
        {
            var tryBlock = superStatement.AsTryStatement().TryBlock.AsBlock();
            var tryBlockStatements = transformConstructorBodyWorker(
                null,
                tryBlock.Statements.Nodes,
                0, /*statementOffset*/
                superPath,
                superPathDepth + 1,
                initializerStatements,
                constructor);
            var tryStatementList = Factory().NewNodeList(tryBlockStatements.ToArray());
            tryStatementList.Loc = tryBlock.Statements.Loc;

            var catchClause = Visitor().VisitNode(superStatement.AsTryStatement().CatchClause);
            var finallyBlock = Visitor().VisitNode(superStatement.AsTryStatement().FinallyBlock);

            var updated = Factory().UpdateTryStatement(
                superStatement.AsTryStatement(),
                Factory().UpdateBlock(tryBlock, tryStatementList, tryBlock.MultiLine),
                catchClause,
                finallyBlock);
            statementsOut.Add(updated);
        }
        else
        {
            var (visited1, _) = Visitor().VisitSlice(statementsIn[superStatementIndex..(superStatementIndex + 1)]);
            statementsOut.AddRange(visited1);

            // Add the property initializers. Transforms this:
            //
            //  public x = 1;
            //
            // Into this:
            //
            //  constructor() {
            //      this.x = 1;
            //  }
            //
            // If we do useDefineForClassFields, they'll be converted elsewhere.
            // We instead *remove* them from the transformed output at this stage.

            // parameter-property assignments should occur immediately after the prologue and `super()`,
            // so only count the statements that immediately follow.
            while (statementOffset < statementsIn.Length)
            {
                var stmt = statementsIn[statementOffset];
                var orig = EmitContext().MostOriginal(stmt);
                if (AstUtil.IsParameterPropertyDeclaration(orig, constructor.AsNode()))
                {
                    statementOffset++;
                }
                else
                {
                    break;
                }
            }

            if (initializerStatements != null)
            {
                statementsOut.AddRange(initializerStatements);
            }
        }

        // Visit remaining statements
        var (visited2, _) = Visitor().VisitSlice(statementsIn[statementOffset..]);
        statementsOut.AddRange(visited2);
        return statementsOut;
    }

    internal Node transformConstructorBody(Node container, ConstructorDeclaration constructor, bool isDerivedClass)
    {
        var instanceProperties = getProperties(container, false /*requireInitializer*/, false /*isStatic*/);
        var properties = instanceProperties;
        if (!compilerOptions.GetUseDefineForClassFields())
        {
            properties = CoreUtil.Filter(properties, static prop =>
                prop.Initializer() != null || AstUtil.IsPrivateIdentifier(prop.Name()) || AstUtil.HasAccessorModifier(prop));
        }

        var privateMethodsAndAccessors = getPrivateInstanceMethodsAndAccessors(container);
        var needsConstructorBody = properties.Length > 0 || privateMethodsAndAccessors.Length > 0;

        // Only generate synthetic constructor when there are property initializers to move.
        if (constructor == null && !needsConstructorBody)
        {
            return EmitContext().VisitFunctionBody(null, Visitor());
        }

        EmitContext().StartVariableEnvironment();

        var needsSyntheticConstructor = constructor == null && isDerivedClass;
        var statements = new List<Node>();

        // Add the property initializers. Transforms this:
        //
        //  public x = 1;
        //
        // Into this:
        //
        //  constructor() {
        //      this.x = 1;
        //  }
        //
        List<Node> initializerStatements = null;
        var receiver = Factory().NewThisExpression();

        // private methods can be called in property initializers, they should execute first
        initializerStatements = addInstanceMethodStatements(initializerStatements, privateMethodsAndAccessors, receiver);

        if (constructor != null)
        {
            var parameterProperties = CoreUtil.Filter(instanceProperties, prop =>
                AstUtil.IsParameterPropertyDeclaration(EmitContext().MostOriginal(prop), constructor.AsNode()));
            var nonParameterProperties = CoreUtil.Filter(properties, prop =>
                !AstUtil.IsParameterPropertyDeclaration(EmitContext().MostOriginal(prop), constructor.AsNode()));
            initializerStatements = addPropertyOrClassStaticBlockStatements(initializerStatements, parameterProperties, receiver);
            initializerStatements = addPropertyOrClassStaticBlockStatements(initializerStatements, nonParameterProperties, receiver);
        }
        else
        {
            initializerStatements = addPropertyOrClassStaticBlockStatements(initializerStatements, properties, receiver);
        }

        if (constructor != null && constructor.Body != null)
        {
            var body = constructor.Body.AsBlock();

            // Copy prologue
            foreach (var stmt in body.Statements.Nodes)
            {
                if (AstUtil.IsPrologueDirective(stmt))
                {
                    statements.Add(stmt);
                }
                else
                {
                    break;
                }
            }
            var statementOffset = statements.Count;

            var superPath = TransformersUtil.FindSuperStatementIndexPath(body.Statements.Nodes, statementOffset);
            if (superPath != null && superPath.Length > 0)
            {
                statements = transformConstructorBodyWorker(statements, body.Statements.Nodes, statementOffset, superPath, 0, initializerStatements, constructor);
            }
            else
            {
                // parameter-property assignments should occur immediately after the prologue and `super()`,
                // so only count the statements that immediately follow.
                while (statementOffset < body.Statements.Nodes.Length)
                {
                    var stmt = body.Statements.Nodes[statementOffset];
                    var orig = EmitContext().MostOriginal(stmt);
                    if (AstUtil.IsParameterPropertyDeclaration(orig, constructor.AsNode()))
                    {
                        statementOffset++;
                    }
                    else
                    {
                        break;
                    }
                }
                if (initializerStatements != null)
                {
                    statements.AddRange(initializerStatements);
                }
                var (visited, _) = Visitor().VisitSlice(body.Statements.Nodes[statementOffset..]);
                statements.AddRange(visited);
            }
        }
        else
        {
            if (needsSyntheticConstructor)
            {
                // Add a synthetic `super` call:
                //
                //  super(...arguments);
                //
                var superCall = Factory().NewExpressionStatement(
                    Factory().NewCallExpression(
                        Factory().NewKeywordExpression(Kind.SuperKeyword),
                        null, /*typeArguments*/
                        null, /*questionDotToken*/
                        Factory().NewNodeList([
                            Factory().NewSpreadElement(Factory().NewIdentifier("arguments")),
                        ]),
                        NodeFlags.None));
                statements.Add(superCall);
            }
            if (initializerStatements != null)
            {
                statements.AddRange(initializerStatements);
            }
        }

        var mergedStatements = EmitContext().EndAndMergeVariableEnvironment(statements.ToArray());

        if (mergedStatements.Length == 0 && constructor == null)
        {
            return null;
        }

        bool multiLine;
        if (constructor != null && constructor.Body != null &&
            constructor.Body.AsBlock().Statements.Nodes.Length >= mergedStatements.Length)
        {
            multiLine = constructor.Body.AsBlock().MultiLine;
        }
        else
        {
            multiLine = mergedStatements.Length > 0;
        }

        var statementList = Factory().NewNodeList(mergedStatements);
        if (constructor != null && constructor.Body != null)
        {
            statementList.Loc = constructor.Body.AsBlock().Statements.Loc;
        }
        else
        {
            statementList.Loc = CoreUtil.NewTextRange(container.MemberList().Loc.Pos, container.MemberList().Loc.End);
        }

        var block = Factory().NewBlock(statementList, multiLine);
        if (constructor != null && constructor.Body != null)
        {
            block.Loc = constructor.Body.Loc;
        }
        return block;
    }

    /// <summary>addPropertyOrClassStaticBlockStatements generates assignment statements for property initializers.</summary>
    internal List<Node> addPropertyOrClassStaticBlockStatements(List<Node> statements, NodeSlice properties, Node receiver)
    {
        foreach (var property in properties)
        {
            if (AstUtil.IsStatic(property) && !shouldTransformPrivateElementsOrClassStaticBlocks)
            {
                continue;
            }
            var statement = transformPropertyOrClassStaticBlock(property, receiver);
            if (statement != null)
            {
                statements ??= new List<Node>();
                statements.Add(statement);
            }
        }
        return statements;
    }

    internal Node transformPropertyOrClassStaticBlock(Node property, Node receiver)
    {
        Node expression;
        if (AstUtil.IsClassStaticBlockDeclaration(property))
        {
            expression = setCurrentClassElementAnd(property, static (tx, n) => tx.transformClassStaticBlockDeclaration(n), property);
        }
        else
        {
            expression = transformProperty(property.AsPropertyDeclaration(), receiver);
        }
        if (expression == null)
        {
            return null;
        }

        var statement = Factory().NewExpressionStatement(expression);
        EmitContext().SetOriginal(statement, property);
        EmitContext().AddEmitFlags(statement, EmitContext().EmitFlags(property) & EFNoComments);
        EmitContext().SetCommentRange(statement, property.Loc);

        var propertyOriginalNode = EmitContext().MostOriginal(property);
        if (AstUtil.IsParameterDeclaration(propertyOriginalNode))
        {
            EmitContext().SetSourceMapRange(statement, propertyOriginalNode.Loc);
            EmitContext().AddEmitFlags(statement, EFNoComments);
        }
        else
        {
            EmitContext().SetSourceMapRange(statement, TransformersUtil.MoveRangePastModifiers(property));
        }

        // `setOriginalNode` *copies* the `emitNode` from `property`, so now both
        // `statement` and `expression` have a copy of the synthesized comments.
        // Drop the comments from expression to avoid printing them twice.
        EmitContext().SetSyntheticLeadingComments(expression, null);
        EmitContext().SetSyntheticTrailingComments(expression, null);

        // If the property was originally an auto-accessor, don't emit comments here since they will be attached to
        // the synthesized getter.
        if (AstUtil.HasAccessorModifier(propertyOriginalNode))
        {
            EmitContext().AddEmitFlags(statement, EFNoComments);
        }

        return statement;
    }

    /// <summary>generateInitializedPropertyExpressionsOrClassStaticBlock generates assignment expressions for property initializers.</summary>
    internal List<Node> generateInitializedPropertyExpressionsOrClassStaticBlock(
        Node[] propertiesOrClassStaticBlocks,
        Node receiver)
    {
        var expressions = new List<Node>();
        foreach (var property in propertiesOrClassStaticBlocks)
        {
            Node expression;
            if (AstUtil.IsClassStaticBlockDeclaration(property))
            {
                expression = setCurrentClassElementAnd(property, static (tx, n) => tx.transformClassStaticBlockDeclaration(n), property);
            }
            else
            {
                expression = transformProperty(property.AsPropertyDeclaration(), receiver);
            }
            if (expression == null)
            {
                continue;
            }
            EmitContext().SetOriginalEx(expression, property, true /*allowOverwrite*/);
            EmitContext().AssignCommentAndSourceMapRanges(expression, property);
            expressions.Add(expression);
        }
        return expressions;
    }

    /// <summary>transformProperty transforms a property initializer into an assignment expression.</summary>
    internal Node transformProperty(PropertyDeclaration property, Node receiver)
    {
        var savedCurrentClassElement = currentClassElement;
        var transformed = transformPropertyWorker(property, receiver);
        if (transformed != null && AstUtil.HasStaticModifier(property.AsNode()))
        {
            EmitContext().AddEmitFlags(transformed, EFNoLexicalThis);
        }
        if (transformed != null && AstUtil.HasStaticModifier(property.AsNode()) &&
            lexicalEnvironment != null && lexicalEnvironment.data != null && lexicalEnvironment.data.facts != 0)
        {
            // capture the lexical environment for the member
            EmitContext().SetOriginal(transformed, property.AsNode());
            EmitContext().SetSourceMapRange(transformed, EmitContext().SourceMapRange(property.Name()));
        }
        currentClassElement = savedCurrentClassElement;
        return transformed;
    }

    internal Node transformPropertyWorker(PropertyDeclaration property, Node receiver)
    {
        // We generate a name here in order to reuse the value cached by the relocated computed name expression (which uses the same generated name)
        var emitAssignment = !compilerOptions.GetUseDefineForClassFields();

        if (isNamedEvaluationAnd(EmitContext(), property.AsNode(), isAnonymousClassNeedingAssignedName))
        {
            property = transformNamedEvaluation(EmitContext(), property.AsNode(), false, "").AsPropertyDeclaration();
        }

        var propertyName = property.Name();
        if (AstUtil.HasAccessorModifier(property.AsNode()))
        {
            propertyName = Factory().NewGeneratedPrivateNameForNodeEx(property.Name(), new AutoGenerateOptions { Suffix = "_accessor_storage" });
        }
        else if (AstUtil.IsComputedPropertyName(propertyName) && !TransformersUtil.IsSimpleInlineableExpression(propertyName.Expression()))
        {
            propertyName = Factory().UpdateComputedPropertyName(
                propertyName.AsComputedPropertyName(),
                Factory().NewGeneratedNameForNode(propertyName));
        }

        if (AstUtil.HasStaticModifier(property.AsNode()))
        {
            currentClassElement = property.AsNode();
        }

        if (AstUtil.IsPrivateIdentifier(propertyName) && shouldTransformClassElementToWeakMap(property.AsNode()))
        {
            var info = accessPrivateIdentifier(propertyName);
            if (info != null)
            {
                if (info.kind == PrivateIdentifierKind.Field)
                {
                    if (!info.isStatic)
                    {
                        return createPrivateInstanceFieldInitializer(
                            Factory(),
                            receiver,
                            Visitor().VisitNode(property.Initializer),
                            info.brandCheckIdentifier);
                    }
                    return createPrivateStaticFieldInitializer(
                        Factory(),
                        info.variableName,
                        Visitor().VisitNode(property.Initializer));
                }
                return null;
            }
            else
            {
                Debug.Fail("Undeclared private name for property declaration.");
            }
        }

        if ((AstUtil.IsPrivateIdentifier(propertyName) || AstUtil.HasStaticModifier(property.AsNode())) && property.Initializer == null)
        {
            return null;
        }

        // TODO: can we get rid of this original checking and better coordinate with runtimesyntax?
        if (AstUtil.HasAbstractModifier(EmitContext().MostOriginal(property.AsNode())))
        {
            return null;
        }

        var initializer = Visitor().VisitNode(property.Initializer);
        var propertyOriginalNode = EmitContext().MostOriginal(property.AsNode());
        if (AstUtil.IsParameterPropertyDeclaration(propertyOriginalNode, propertyOriginalNode.Parent) && AstUtil.IsIdentifier(propertyName))
        {
            // A parameter-property declaration always overrides the initializer. The only time a parameter-property
            // declaration *should* have an initializer is when decorators have added initializers that need to run before
            // any other initializer
            var localName = propertyName.Clone(Factory());
            if (initializer != null)
            {
                // unwrap `(__runInitializers(this, _instanceExtraInitializers), void 0)`
                if (AstUtil.IsParenthesizedExpression(initializer) &&
                    AstUtil.IsCommaExpression(initializer.Expression()) &&
                    EmitContext().IsCallToHelper(initializer.Expression().AsBinaryExpression().Left, "__runInitializers") &&
                    AstUtil.IsVoidExpression(initializer.Expression().AsBinaryExpression().Right) &&
                    AstUtil.IsNumericLiteral(initializer.Expression().AsBinaryExpression().Right.Expression()))
                {
                    initializer = initializer.Expression().AsBinaryExpression().Left;
                }
                initializer = Factory().InlineExpressions([initializer, localName]);
            }
            else
            {
                initializer = localName;
            }
            EmitContext().AddEmitFlags(propertyName, EFNoComments | EFNoSourceMap);
            EmitContext().SetSourceMapRange(localName, propertyOriginalNode.Name().Loc);
            EmitContext().AddEmitFlags(localName, EFNoComments);
        }
        else if (initializer == null)
        {
            initializer = Factory().NewVoidZeroExpression();
        }

        if (emitAssignment || AstUtil.IsPrivateIdentifier(propertyName))
        {
            var memberAccess = createMemberAccessForPropertyName(Factory(), EmitContext(), receiver, propertyName, propertyName);
            EmitContext().AddEmitFlags(memberAccess, EFNoLeadingComments);
            return Factory().NewAssignmentExpression(memberAccess, initializer);
        }

        // useDefineForClassFields: Object.defineProperty
        Node name;
        if (AstUtil.IsComputedPropertyName(propertyName))
        {
            name = propertyName.Expression();
        }
        else if (AstUtil.IsIdentifier(propertyName))
        {
            name = Factory().NewStringLiteral(propertyName.Text(), TokenFlags.None);
        }
        else
        {
            name = propertyName;
        }
        var descriptor = Factory().NewObjectLiteralExpression(Factory().NewNodeList([
            Factory().NewPropertyAssignment(null, Factory().NewIdentifier("enumerable"), null, null, Factory().NewTrueExpression()),
            Factory().NewPropertyAssignment(null, Factory().NewIdentifier("configurable"), null, null, Factory().NewTrueExpression()),
            Factory().NewPropertyAssignment(null, Factory().NewIdentifier("writable"), null, null, Factory().NewTrueExpression()),
            Factory().NewPropertyAssignment(null, Factory().NewIdentifier("value"), null, null, initializer),
        ]), true);
        return Factory().NewObjectDefinePropertyCall(receiver, name, descriptor);
    }

    /// <summary>addInstanceMethodStatements generates brand-check initializer for private methods.</summary>
    internal List<Node> addInstanceMethodStatements(List<Node> statements, NodeSlice methods, Node receiver)
    {
        if (!shouldTransformPrivateElementsOrClassStaticBlocks || methods.Length == 0)
        {
            return statements;
        }

        var env = getPrivateIdentifierEnvironment();
        var weakSetName = env.data.weakSetName;
        Debug.Assert(weakSetName != null, "weakSetName should be set in private identifier environment");

        statements ??= new List<Node>();
        statements.Add(
            Factory().NewExpressionStatement(
                createPrivateInstanceMethodInitializer(Factory(), receiver, weakSetName)));
        return statements;
    }

    internal Node visitInvalidSuperProperty(Node node)
    {
        if (AstUtil.IsPropertyAccessExpression(node))
        {
            return Factory().UpdatePropertyAccessExpression(
                node.AsPropertyAccessExpression(),
                Factory().NewVoidZeroExpression(),
                null,
                node.Name(),
                node.Flags);
        }
        return Factory().UpdateElementAccessExpression(
            node.AsElementAccessExpression(),
            Factory().NewVoidZeroExpression(),
            null,
            Visitor().VisitNode(node.AsElementAccessExpression().ArgumentExpression),
            node.Flags);
    }

    /// <summary>
    /// getPropertyNameExpressionIfNeeded transforms a computed property name, then either returns an expression
    /// which caches the value of the result or the expression itself if the value is either unused or safe to
    /// inline into multiple locations.
    /// shouldHoist indicates whether the expression needs to be reused (i.e., for an initializer or a decorator).
    /// </summary>
    internal Node getPropertyNameExpressionIfNeeded(Node name, bool shouldHoist)
    {
        if (!AstUtil.IsComputedPropertyName(name))
        {
            return null;
        }
        var cacheAssignment = findComputedPropertyNameCacheAssignment(EmitContext(), name);
        // Switch to outer lex env for computed property name expressions, matching
        // Strada reference's onEmitNode behavior for ComputedPropertyName.
        var savedLexicalEnvironment = lexicalEnvironment;
        var savedInsideComputedPropertyName = insideComputedPropertyName;
        insideComputedPropertyName = true;
        if (lexicalEnvironment != null && lexicalEnvironment.previous != null)
        {
            lexicalEnvironment = lexicalEnvironment.previous;
        }
        var expression = Visitor().VisitNode(name.Expression());
        lexicalEnvironment = savedLexicalEnvironment;
        insideComputedPropertyName = savedInsideComputedPropertyName;
        var innerExpression = AstUtil.SkipPartiallyEmittedExpressions(expression);
        var inlinable = TransformersUtil.IsSimpleInlineableExpression(innerExpression);
        var alreadyTransformed = cacheAssignment != null || (AstUtil.IsAssignmentExpression(innerExpression, true /*excludeCompoundAssignment*/) && AstUtil.IsIdentifier(innerExpression.AsBinaryExpression().Left) && TransformersUtil.IsGeneratedIdentifier(EmitContext(), innerExpression.AsBinaryExpression().Left));
        if (!alreadyTransformed && !inlinable && shouldHoist)
        {
            var generatedName = Factory().NewGeneratedNameForNode(name);
            if (requiresBlockScopedVar())
            {
                EmitContext().AddLexicalDeclaration(generatedName);
            }
            else
            {
                EmitContext().AddVariableDeclaration(generatedName);
            }
            return Factory().NewAssignmentExpression(generatedName, expression);
        }
        if (inlinable || AstUtil.IsIdentifier(innerExpression))
        {
            return null;
        }
        return expression;
    }

    internal void startClassLexicalEnvironment() =>
        lexicalEnvironment = new classLexicalEnv { previous = lexicalEnvironment };

    internal void endClassLexicalEnvironment() => lexicalEnvironment = lexicalEnvironment.previous;

    internal classLexicalEnvironment getClassLexicalEnvironment()
    {
        Debug.Assert(lexicalEnvironment != null);
        if (lexicalEnvironment.data == null)
        {
            lexicalEnvironment.data = new classLexicalEnvironment();
        }
        return lexicalEnvironment.data;
    }

    internal privateEnvironment getPrivateIdentifierEnvironment()
    {
        Debug.Assert(lexicalEnvironment != null);
        if (lexicalEnvironment.privateEnv == null)
        {
            lexicalEnvironment.privateEnv = new privateEnvironment
            {
                members = new Dictionary<string, privateIdentifierInfo>(),
            };
        }
        return lexicalEnvironment.privateEnv;
    }

    internal void addPendingExpressions(params ReadOnlySpan<Node> exprs)
    {
        pendingExpressions ??= new List<Node>();
        foreach (var e in exprs)
        {
            pendingExpressions.Add(e);
        }
    }

    internal void addPrivateIdentifierPropertyDeclarationToEnvironment(Node node, Node name)
    {
        var lex = getClassLexicalEnvironment();
        var env = getPrivateIdentifierEnvironment();
        var isStatic = AstUtil.HasStaticModifier(node);
        var (previousInfo, _) = getPrivateIdentifier(env, name);
        var isValid = !isReservedPrivateName(name) && previousInfo == null;

        if (isStatic)
        {
            var brandCheckIdentifier = lex.classThis;
            if (brandCheckIdentifier == null)
            {
                brandCheckIdentifier = lex.classConstructor;
            }
            var variableName = createHoistedVariableForPrivateName(name, "");
            setPrivateIdentifier(env, name, new privateIdentifierInfo
            {
                kind = PrivateIdentifierKind.Field,
                isStatic = true,
                brandCheckIdentifier = brandCheckIdentifier,
                variableName = variableName,
                isValid = isValid,
            });
        }
        else
        {
            var weakMapName = createHoistedVariableForPrivateName(name, "");
            setPrivateIdentifier(env, name, new privateIdentifierInfo
            {
                kind = PrivateIdentifierKind.Field,
                isStatic = false,
                brandCheckIdentifier = weakMapName,
                isValid = isValid,
            });
            addPendingExpressions(
                Factory().NewAssignmentExpression(
                    weakMapName,
                    Factory().NewNewExpression(
                        Factory().NewIdentifier("WeakMap"),
                        null, /*typeArguments*/
                        Factory().NewNodeList(null))));
        }
    }

    internal void addPrivateIdentifierMethodToEnvironment(Node name, classLexicalEnvironment lex, privateEnvironment env, bool isStatic, bool isValid)
    {
        var methodName = createHoistedVariableForPrivateName(name, "");
        Node brandCheckIdentifier;
        if (isStatic)
        {
            brandCheckIdentifier = lex.classThis;
            if (brandCheckIdentifier == null)
            {
                brandCheckIdentifier = lex.classConstructor;
            }
            Debug.Assert(brandCheckIdentifier != null, "classConstructor should be set in private identifier environment");
        }
        else
        {
            brandCheckIdentifier = env.data.weakSetName;
        }
        setPrivateIdentifier(env, name, new privateIdentifierInfo
        {
            kind = PrivateIdentifierKind.Method,
            methodName = methodName,
            brandCheckIdentifier = brandCheckIdentifier,
            isStatic = isStatic,
            isValid = isValid,
        });
    }

    internal void addPrivateIdentifierGetAccessorToEnvironment(Node name, classLexicalEnvironment lex, privateEnvironment env, bool isStatic, bool isValid, privateIdentifierInfo previousInfo)
    {
        var getterName = createHoistedVariableForPrivateName(name, "_get");
        Node brandCheckIdentifier;
        if (isStatic)
        {
            brandCheckIdentifier = lex.classThis;
            if (brandCheckIdentifier == null)
            {
                brandCheckIdentifier = lex.classConstructor;
            }
            Debug.Assert(brandCheckIdentifier != null, "classConstructor should be set in private identifier environment");
        }
        else
        {
            brandCheckIdentifier = env.data.weakSetName;
            Debug.Assert(brandCheckIdentifier != null, "weakSetName should be set in private identifier environment");
        }

        if (previousInfo != null && previousInfo.kind == PrivateIdentifierKind.Accessor && previousInfo.isStatic == isStatic && previousInfo.getterName == null)
        {
            previousInfo.getterName = getterName;
        }
        else
        {
            setPrivateIdentifier(env, name, new privateIdentifierInfo
            {
                kind = PrivateIdentifierKind.Accessor,
                getterName = getterName,
                brandCheckIdentifier = brandCheckIdentifier,
                isStatic = isStatic,
                isValid = isValid,
            });
        }
    }

    internal void addPrivateIdentifierSetAccessorToEnvironment(Node name, classLexicalEnvironment lex, privateEnvironment env, bool isStatic, bool isValid, privateIdentifierInfo previousInfo)
    {
        var setterName = createHoistedVariableForPrivateName(name, "_set");
        Node brandCheckIdentifier;
        if (isStatic)
        {
            brandCheckIdentifier = lex.classThis;
            if (brandCheckIdentifier == null)
            {
                brandCheckIdentifier = lex.classConstructor;
            }
            Debug.Assert(brandCheckIdentifier != null, "classConstructor should be set in private identifier environment");
        }
        else
        {
            brandCheckIdentifier = env.data.weakSetName;
            Debug.Assert(brandCheckIdentifier != null, "weakSetName should be set in private identifier environment");
        }

        if (previousInfo != null && previousInfo.kind == PrivateIdentifierKind.Accessor && previousInfo.isStatic == isStatic && previousInfo.setterName == null)
        {
            previousInfo.setterName = setterName;
        }
        else
        {
            setPrivateIdentifier(env, name, new privateIdentifierInfo
            {
                kind = PrivateIdentifierKind.Accessor,
                setterName = setterName,
                brandCheckIdentifier = brandCheckIdentifier,
                isStatic = isStatic,
                isValid = isValid,
            });
        }
    }

    internal void addPrivateIdentifierAutoAccessorToEnvironment(Node node, Node name, classLexicalEnvironment lex, privateEnvironment env, bool isStatic, bool isValid)
    {
        var getterName = createHoistedVariableForPrivateName(name, "_get");
        var setterName = createHoistedVariableForPrivateName(name, "_set");
        Node brandCheckIdentifier;
        if (isStatic)
        {
            brandCheckIdentifier = lex.classThis;
            if (brandCheckIdentifier == null)
            {
                brandCheckIdentifier = lex.classConstructor;
            }
            Debug.Assert(brandCheckIdentifier != null, "classConstructor should be set in private identifier environment");
        }
        else
        {
            brandCheckIdentifier = env.data.weakSetName;
            Debug.Assert(brandCheckIdentifier != null, "weakSetName should be set in private identifier environment");
        }

        setPrivateIdentifier(env, name, new privateIdentifierInfo
        {
            kind = PrivateIdentifierKind.Accessor,
            getterName = getterName,
            setterName = setterName,
            brandCheckIdentifier = brandCheckIdentifier,
            isStatic = isStatic,
            isValid = isValid,
        });
    }

    internal void addPrivateIdentifierToEnvironment(Node node)
    {
        var lex = getClassLexicalEnvironment();
        var env = getPrivateIdentifierEnvironment();
        var name = node.Name();
        var isStatic = AstUtil.HasStaticModifier(node);
        var (previousInfo, _) = getPrivateIdentifier(env, name);
        var isValid = !isReservedPrivateName(name) && previousInfo == null;

        if (AstUtil.IsAutoAccessorPropertyDeclaration(node))
        {
            addPrivateIdentifierAutoAccessorToEnvironment(node, name, lex, env, isStatic, isValid);
        }
        else if (AstUtil.IsPropertyDeclaration(node))
        {
            addPrivateIdentifierPropertyDeclarationToEnvironment(node, name);
        }
        else if (AstUtil.IsMethodDeclaration(node))
        {
            addPrivateIdentifierMethodToEnvironment(name, lex, env, isStatic, isValid);
        }
        else if (AstUtil.IsGetAccessorDeclaration(node))
        {
            addPrivateIdentifierGetAccessorToEnvironment(name, lex, env, isStatic, isValid, previousInfo);
        }
        else if (AstUtil.IsSetAccessorDeclaration(node))
        {
            addPrivateIdentifierSetAccessorToEnvironment(name, lex, env, isStatic, isValid, previousInfo);
        }
    }

    internal void setPrivateIdentifier(privateEnvironment env, Node name, privateIdentifierInfo info)
    {
        if (EmitContext().HasAutoGenerateInfo(name))
        {
            if (env.generatedIdentifiers == null)
            {
                env.generatedIdentifiers = new Dictionary<Node, privateIdentifierInfo>();
            }
            env.generatedIdentifiers[EmitContext().GetNodeForGeneratedName(name)] = info;
        }
        else
        {
            env.members[name.Text()] = info;
        }
    }

    internal (privateIdentifierInfo info, bool ok) getPrivateIdentifier(privateEnvironment env, Node name)
    {
        if (EmitContext().HasAutoGenerateInfo(name))
        {
            if (env.generatedIdentifiers == null)
            {
                return (null, false);
            }
            var ok1 = env.generatedIdentifiers.TryGetValue(EmitContext().GetNodeForGeneratedName(name), out var info1);
            return (info1, ok1);
        }
        var ok = env.members.TryGetValue(name.Text(), out var info);
        return (info, ok);
    }

    internal Node createHoistedVariableForClass(string nameText, Node node, string suffix)
    {
        var env = getPrivateIdentifierEnvironment();
        Node identifier;
        if (env.data.className != null)
        {
            var prefix = "_" + env.data.className.Text() + "_";
            identifier = Factory().NewUniqueNameEx(prefix + nameText, new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.ReservedInNestedScopes,
                Suffix = suffix,
            });
        }
        else
        {
            identifier = Factory().NewUniqueNameEx("_" + nameText, new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.ReservedInNestedScopes,
                Suffix = suffix,
            });
        }
        if (requiresBlockScopedVar())
        {
            EmitContext().AddLexicalDeclaration(identifier);
        }
        else
        {
            EmitContext().AddVariableDeclaration(identifier);
        }
        return identifier;
    }

    internal Node createHoistedVariableForClassFromNode(Node name, string suffix)
    {
        var env = getPrivateIdentifierEnvironment();
        string prefix;
        if (env.data.className != null)
        {
            prefix = "_" + env.data.className.Text() + "_";
        }
        else
        {
            prefix = "_";
        }
        var identifier = Factory().NewGeneratedNameForNodeEx(name, new AutoGenerateOptions
        {
            Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.ReservedInNestedScopes,
            Prefix = prefix,
            Suffix = suffix,
        });
        if (requiresBlockScopedVar())
        {
            EmitContext().AddLexicalDeclaration(identifier);
        }
        else
        {
            EmitContext().AddVariableDeclaration(identifier);
        }
        return identifier;
    }

    internal Node createHoistedVariableForPrivateName(Node name, string suffix)
    {
        // If the name is a generated identifier (e.g., auto-accessor backing field),
        // use node-based name generation so the emitter can resolve the name properly.
        if (EmitContext().HasAutoGenerateInfo(name))
        {
            return createHoistedVariableForClassFromNode(name, suffix);
        }
        var text = name.Text();
        if (text.Length >= 1 && text[0] == '#')
        {
            text = text[1..]; // strip leading '#'
        }
        return createHoistedVariableForClass(text, name, suffix);
    }

    /// <summary>
    /// accessPrivateIdentifier accesses an already defined PrivateIdentifier in the current
    /// PrivateIdentifierEnvironment.
    /// </summary>
    internal privateIdentifierInfo accessPrivateIdentifier(Node name)
    {
        for (var env = lexicalEnvironment; env != null; env = env.previous)
        {
            if (env.privateEnv != null)
            {
                var (info, ok) = getPrivateIdentifier(env.privateEnv, name);
                if (ok)
                {
                    if (info.kind == PrivateIdentifierKind.Untransformed)
                    {
                        return null;
                    }
                    return info;
                }
            }
        }
        return null;
    }

    internal Node wrapPrivateIdentifierForDestructuringTarget(Node node)
    {
        var prop = node.AsPropertyAccessExpression();
        var parameter = Factory().NewGeneratedNameForNode(node);
        var info = accessPrivateIdentifier(prop.Name());
        if (info == null)
        {
            return Visitor().VisitEachChild(node);
        }
        var receiver = prop.Expression;
        // We cannot copy `this` or `super` into the function because they will be bound
        // differently inside the function.
        var isThisOrSuperProperty = prop.Expression.Kind == Kind.ThisKeyword || prop.Expression.Kind == Kind.SuperKeyword;
        if (isThisOrSuperProperty || !TransformersUtil.IsSimpleCopiableExpression(prop.Expression))
        {
            receiver = Factory().NewTempVariableEx(new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.ReservedInNestedScopes,
            });
            EmitContext().AddVariableDeclaration(receiver);
            pendingExpressions ??= new List<Node>();
            pendingExpressions.Add(Factory().NewAssignmentExpression(receiver, Visitor().VisitNode(prop.Expression)));
        }
        var assignExpr = createPrivateIdentifierAssignment(info, receiver, parameter, Kind.EqualsToken, false);
        return Factory().NewAssignmentTargetWrapper(parameter, assignExpr);
    }

    internal Node visitAssignmentElement(Node node)
    {
        // 13.15.5.5 RS: IteratorDestructuringAssignmentEvaluation
        //   AssignmentElement : DestructuringAssignmentTarget Initializer?
        //     ...
        //     4. If |Initializer| is present and _value_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) and IsIdentifierRef of |DestructuringAssignmentTarget| are both *true*, then
        //           i. Let _v_ be ? NamedEvaluation of |Initializer| with argument _lref_.[[ReferencedName]].
        //     ...

        if (isNamedEvaluationAnd(EmitContext(), node, isAnonymousClassNeedingAssignedName))
        {
            node = transformNamedEvaluation(EmitContext(), node, false /*ignoreEmptyStringLiteral*/, "" /*assignedName*/);
        }
        if (AstUtil.IsAssignmentExpression(node, true /*excludeCompoundAssignment*/))
        {
            var left = visitDestructuringAssignmentTarget(node.AsBinaryExpression().Left);
            var right = Visitor().VisitNode(node.AsBinaryExpression().Right);
            return Factory().UpdateBinaryExpression(
                node.AsBinaryExpression(),
                null,
                left,
                null,
                node.AsBinaryExpression().OperatorToken,
                right);
        }
        return visitDestructuringAssignmentTarget(node);
    }

    internal Node visitAssignmentRestElement(Node node)
    {
        var spread = node.AsSpreadElement();
        if (AstUtil.IsLeftHandSideExpression(spread.Expression))
        {
            var expr = visitDestructuringAssignmentTarget(spread.Expression);
            return Factory().UpdateSpreadElement(spread, expr);
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitArrayAssignmentElement(Node node)
    {
        if (AstUtil.IsArrayBindingOrAssignmentElement(node))
        {
            if (AstUtil.IsSpreadElement(node))
            {
                return visitAssignmentRestElement(node);
            }
            if (node.Kind != Kind.OmittedExpression)
            {
                return visitAssignmentElement(node);
            }
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitAssignmentProperty(Node node)
    {
        // AssignmentProperty : PropertyName `:` AssignmentElement
        // AssignmentElement : DestructuringAssignmentTarget Initializer?

        // 13.15.5.6 RS: KeyedDestructuringAssignmentEvaluation
        //   AssignmentElement : DestructuringAssignmentTarget Initializer?
        //     ...
        //     3. If |Initializer| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousfunctionDefinition(|Initializer|) and IsIdentifierRef of |DestructuringAssignmentTarget| are both *true*, then
        //           i. Let _rhsValue_ be ? NamedEvaluation of |Initializer| with argument _lref_.[[ReferencedName]].
        //     ...

        var prop = node.AsPropertyAssignment();
        var name = Visitor().VisitNode(prop.Name());
        var init = prop.Initializer;
        if (AstUtil.IsAssignmentExpression(init, true /*excludeCompoundAssignment*/))
        {
            var assignElem = visitAssignmentElement(init);
            return Factory().UpdatePropertyAssignment(prop, null, name, null, null, assignElem);
        }
        if (AstUtil.IsLeftHandSideExpression(init))
        {
            var target = visitDestructuringAssignmentTarget(init);
            return Factory().UpdatePropertyAssignment(prop, null, name, null, null, target);
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitShorthandAssignmentProperty(Node node)
    {
        // AssignmentProperty : IdentifierReference Initializer?

        // 13.15.5.3 RS: PropertyDestructuringAssignmentEvaluation
        //   AssignmentProperty : IdentifierReference Initializer?
        //     ...
        //     4. If |Initializer?| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _P_.
        //     ...

        if (isNamedEvaluationAnd(EmitContext(), node, isAnonymousClassNeedingAssignedName))
        {
            node = transformNamedEvaluation(EmitContext(), node, false /*ignoreEmptyStringLiteral*/, "" /*assignedName*/);
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitAssignmentRestProperty(Node node)
    {
        var spread = node.AsSpreadAssignment();
        if (AstUtil.IsLeftHandSideExpression(spread.Expression))
        {
            var expr = visitDestructuringAssignmentTarget(spread.Expression);
            return Factory().UpdateSpreadAssignment(spread, expr);
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitObjectAssignmentElement(Node node)
    {
        Debug.Assert(node != null && AstUtil.IsObjectLiteralElement(node));
        if (AstUtil.IsSpreadAssignment(node))
        {
            return visitAssignmentRestProperty(node);
        }
        if (AstUtil.IsShorthandPropertyAssignment(node))
        {
            return visitShorthandAssignmentProperty(node);
        }
        if (AstUtil.IsPropertyAssignment(node))
        {
            return visitAssignmentProperty(node);
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitAssignmentPattern(Node node)
    {
        if (AstUtil.IsArrayLiteralExpression(node))
        {
            // Transforms private names in destructuring assignment array bindings.
            // Transforms SuperProperty assignments in destructuring assignment array bindings in static initializers.
            //
            // Source:
            // ([ this.#myProp ] = [ "hello" ]);
            //
            // Transformation:
            // [ { set value(x) { this.#myProp = x; } }.value ] = [ "hello" ];
            return Factory().UpdateArrayLiteralExpression(
                node.AsArrayLiteralExpression(),
                arrayAssignmentElementVisitor.VisitNodes(node.AsArrayLiteralExpression().Elements),
                node.AsArrayLiteralExpression().MultiLine);
        }
        // Transforms private names in destructuring assignment object bindings.
        // Transforms SuperProperty assignments in destructuring assignment object bindings in static initializers.
        //
        // Source:
        // ({ stringProperty: this.#myProp } = { stringProperty: "hello" });
        //
        // Transformation:
        // ({ stringProperty: { set value(x) { this.#myProp = x; } }.value }) = { stringProperty: "hello" };
        return Factory().UpdateObjectLiteralExpression(
            node.AsObjectLiteralExpression(),
            objectAssignmentElementVisitor.VisitNodes(node.AsObjectLiteralExpression().Properties),
            node.AsObjectLiteralExpression().MultiLine);
    }
}

public static partial class EsTransformsUtil
{
    internal static Node createPrivateStaticFieldInitializer(NodeFactory factory, Node variableName, Node initializer)
    {
        if (initializer == null)
        {
            initializer = factory.NewVoidZeroExpression();
        }
        return factory.NewAssignmentExpression(
            variableName,
            factory.NewObjectLiteralExpression(
                factory.NewNodeList([
                    factory.NewPropertyAssignment(null, factory.NewIdentifier("value"), null, null, initializer),
                ]),
                false));
    }

    internal static Node createPrivateInstanceFieldInitializer(NodeFactory factory, Node receiver, Node initializer, Node weakMapName)
    {
        if (initializer == null)
        {
            initializer = factory.NewVoidZeroExpression();
        }
        return factory.NewMethodCall(weakMapName, factory.NewIdentifier("set"), [receiver, initializer]);
    }

    internal static Node createPrivateInstanceMethodInitializer(NodeFactory factory, Node receiver, Node weakSetName) =>
        factory.NewMethodCall(weakSetName, factory.NewIdentifier("add"), [receiver]);
}

internal sealed partial class classFieldsTransformer
{
    internal bool isReservedPrivateName(Node node) =>
        !(AstUtil.IsPrivateIdentifier(node) && EmitContext().HasAutoGenerateInfo(node)) && node.Text() == "#constructor";
}

public static partial class EsTransformsUtil
{
    internal static bool isStaticPropertyDeclarationOrClassStaticBlock(Node node) =>
        AstUtil.IsClassStaticBlockDeclaration(node) ||
        (AstUtil.IsPropertyDeclaration(node) && AstUtil.HasStaticModifier(node));
}

internal sealed partial class classFieldsTransformer
{
    internal Node[] getProperties(Node node, bool requireInitializer, bool isStatic)
    {
        var result = new List<Node>();
        foreach (var member in node.Members())
        {
            if (AstUtil.IsPropertyDeclaration(member) &&
                (!requireInitializer || member.Initializer() != null) &&
                AstUtil.HasStaticModifier(member) == isStatic)
            {
                result.Add(member);
            }
        }
        return result.ToArray();
    }

    internal Node[] getStaticPropertiesAndClassStaticBlock(Node node)
    {
        var result = new List<Node>();
        foreach (var member in node.Members())
        {
            if (AstUtil.IsClassStaticBlockDeclaration(member) || (AstUtil.IsPropertyDeclaration(member) && AstUtil.HasStaticModifier(member)))
            {
                result.Add(member);
            }
        }
        return result.ToArray();
    }
}

public static partial class EsTransformsUtil
{
    /// <summary>classHasClassThisAssignment checks if a class has a static block that is a class-this assignment.</summary>
    internal static bool classHasClassThisAssignment(EmitContext emitContext, Node node)
    {
        foreach (var member in node.Members())
        {
            if (isClassThisAssignmentBlock(emitContext, member))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool isNonStaticMethodOrAccessorWithPrivateName(Node member) =>
        !AstUtil.IsStatic(member) &&
        (AstUtil.IsMethodOrAccessor(member) || AstUtil.IsAutoAccessorPropertyDeclaration(member)) &&
        AstUtil.IsPrivateIdentifier(member.Name());

    internal static Node createMemberAccessForPropertyName(NodeFactory factory, EmitContext emitContext, Node receiver, Node name, Node location)
    {
        if (AstUtil.IsComputedPropertyName(name))
        {
            var expression1 = factory.NewElementAccessExpression(receiver, null, name.Expression(), NodeFlags.None);
            expression1.Loc = location.Loc;
            return expression1;
        }
        Node expression;
        if (AstUtil.IsIdentifier(name) || AstUtil.IsPrivateIdentifier(name))
        {
            expression = factory.NewPropertyAccessExpression(receiver, null, name, NodeFlags.None);
        }
        else
        {
            // string or numeric literal
            expression = factory.NewElementAccessExpression(receiver, null, name, NodeFlags.None);
        }
        emitContext.SetCommentRange(expression, name.Loc);
        emitContext.SetSourceMapRange(expression, name.Loc);
        emitContext.AddEmitFlags(expression, EFNoNestedSourceMaps);
        return expression;
    }
}

internal sealed partial class classFieldsTransformer
{
    internal (Node thisArg, Node target) createCallBinding(Node node)
    {
        if (AstUtil.IsSuperProperty(node))
        {
            return (Factory().NewThisExpression(), node);
        }
        Node thisArg;
        Node target;
        if (AstUtil.IsPropertyAccessExpression(node))
        {
            var expr = node.AsPropertyAccessExpression();
            if (shouldBeCapturedInTempVariable(expr.Expression))
            {
                thisArg = Factory().NewTempVariable();
                EmitContext().AddVariableDeclaration(thisArg);
                target = Factory().NewPropertyAccessExpression(
                    Factory().NewParenthesizedExpression( // TODO: do we even need these?
                        Factory().NewAssignmentExpression(thisArg, expr.Expression)),
                    null,
                    expr.Name(),
                    NodeFlags.None);
                return (thisArg, target);
            }
            return (expr.Expression, node);
        }
        thisArg = Factory().NewVoidZeroExpression();
        target = node;
        return (thisArg, target);
    }
}

public static partial class EsTransformsUtil
{
    internal static bool shouldBeCapturedInTempVariable(Node node)
    {
        var target = AstUtil.SkipParentheses(node);
        switch (target.Kind)
        {
            case Kind.Identifier:
            case Kind.ThisKeyword:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.StringLiteral:
                return false;
            default:
                return true;
        }
    }
}

internal sealed partial class classFieldsTransformer
{
    internal Node createAccessorPropertyGetRedirector(PropertyDeclaration node, ModifierList modifiers, Node name, Node receiver)
    {
        var backingFieldName = Factory().NewGeneratedPrivateNameForNodeEx(node.Name(), new AutoGenerateOptions { Suffix = "_accessor_storage" });
        var returnExpr = Factory().NewPropertyAccessExpression(
            receiver,
            null,
            backingFieldName,
            NodeFlags.None);
        var returnStmt = Factory().NewReturnStatement(returnExpr);
        var body = Factory().NewBlock(Factory().NewNodeList([returnStmt]), false);
        return Factory().NewGetAccessorDeclaration(
            modifiers,
            name,
            null, /*typeParameters*/
            Factory().NewNodeList([]),
            null, /*returnType*/
            null, /*fullSignature*/
            body);
    }

    internal Node createAccessorPropertySetRedirector(PropertyDeclaration node, ModifierList modifiers, Node name, Node receiver)
    {
        var backingFieldName = Factory().NewGeneratedPrivateNameForNodeEx(node.Name(), new AutoGenerateOptions { Suffix = "_accessor_storage" });
        var valueParam = Factory().NewParameterDeclaration(
            null, /*modifiers*/
            null, /*dotDotDotToken*/
            Factory().NewIdentifier("value"),
            null, /*questionToken*/
            null, /*typeNode*/
            null /*initializer*/);
        var assignExpr = Factory().NewAssignmentExpression(
            Factory().NewPropertyAccessExpression(
                receiver,
                null,
                backingFieldName,
                NodeFlags.None),
            Factory().NewIdentifier("value"));
        var exprStmt = Factory().NewExpressionStatement(assignExpr);
        var body = Factory().NewBlock(Factory().NewNodeList([exprStmt]), false);
        return Factory().NewSetAccessorDeclaration(
            modifiers,
            name,
            null, /*typeParameters*/
            Factory().NewNodeList([valueParam]),
            null, /*returnType*/
            null, /*fullSignature*/
            body);
    }
}

public static partial class EsTransformsUtil
{
    /// <summary>
    /// flattenCommaList decomposes a comma expression tree into a sequence of expressions.
    /// Go returns an iter.Seq; here the sequence is passed to <paramref name="yield"/> (return false to stop).
    /// </summary>
    internal static void flattenCommaList(Node node, Func<Node, bool> yield) => flattenCommaListWorker(node, yield);

    internal static bool flattenCommaListWorker(Node node, Func<Node, bool> yield)
    {
        if (AstUtil.IsParenthesizedExpression(node) && AstUtil.NodeIsSynthesized(node))
        {
            return flattenCommaListWorker(node.Expression(), yield);
        }
        else if (AstUtil.IsCommaExpression(node.AsNode()))
        {
            return flattenCommaListWorker(node.AsBinaryExpression().Left, yield) &&
                flattenCommaListWorker(node.AsBinaryExpression().Right, yield);
        }
        else
        {
            return yield(node);
        }
    }

    internal static BinaryExpression findComputedPropertyNameCacheAssignment(EmitContext emitContext, Node name)
    {
        var node = name.Expression();
        while (true)
        {
            node = AstUtil.SkipOuterExpressions(node, 0);
            if (AstUtil.IsBinaryExpression(node) && node.AsBinaryExpression().OperatorToken.Kind == Kind.CommaToken)
            {
                node = node.AsBinaryExpression().Right;
                continue;
            }
            if (AstUtil.IsAssignmentExpression(node, true /*excludeCompoundAssignment*/) && AstUtil.IsIdentifier(node.AsBinaryExpression().Left))
            {
                return node.AsBinaryExpression();
            }
            break;
        }
        return null;
    }

    internal static Node expandPreOrPostfixIncrementOrDecrementExpression(NodeFactory factory, EmitContext emitContext, Node node, Node expression, Node resultVariable)
    {
        Kind @operator;
        Node operand;
        if (AstUtil.IsPrefixUnaryExpression(node))
        {
            @operator = node.AsPrefixUnaryExpression().Operator;
            operand = node.AsPrefixUnaryExpression().Operand;
        }
        else
        {
            @operator = node.AsPostfixUnaryExpression().Operator;
            operand = node.AsPostfixUnaryExpression().Operand;
        }

        var temp = factory.NewTempVariable();
        emitContext.AddVariableDeclaration(temp);
        expression = factory.NewAssignmentExpression(temp, expression);
        expression.Loc = operand.Loc;

        Node operation;
        if (AstUtil.IsPrefixUnaryExpression(node))
        {
            operation = factory.NewPrefixUnaryExpression(@operator, temp);
        }
        else
        {
            operation = factory.NewPostfixUnaryExpression(temp, @operator);
        }
        operation.Loc = node.Loc;

        if (resultVariable != null)
        {
            operation = factory.NewAssignmentExpression(resultVariable, operation);
            operation.Loc = node.Loc;
        }

        expression = factory.NewCommaExpression(expression, operation);
        expression.Loc = node.Loc;

        if (AstUtil.IsPostfixUnaryExpression(node))
        {
            expression = factory.NewCommaExpression(expression, temp);
            expression.Loc = node.Loc;
        }

        return expression;
    }
}
