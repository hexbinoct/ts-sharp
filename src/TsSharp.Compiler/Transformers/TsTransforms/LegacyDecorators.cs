// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/legacydecorators.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Transformers.TsTransforms;

public sealed partial class LegacyDecoratorsTransformer : Transformer
{
    internal ScriptTarget languageVersion;
    internal ReferenceResolver referenceResolver;

    /// <summary>
    /// A map that keeps track of aliases created for classes with decorators to avoid issues
    /// with the double-binding behavior of classes.
    /// </summary>
    internal Dictionary<Node, Node> classAliases;
    internal List<ClassDeclaration> enclosingClasses;
}

public static partial class TsTransformsUtil
{
    public static Transformer NewLegacyDecoratorsTransformer(TransformOptions opt)
    {
        var tx = new LegacyDecoratorsTransformer { languageVersion = opt.CompilerOptions.GetEmitScriptTarget(), referenceResolver = opt.Resolver };
        return tx.NewTransformer(tx.visit, opt.Context);
    }
}

public sealed partial class LegacyDecoratorsTransformer
{
    internal Node visit(Node node)
    {
        // we have to visit all identifiers in classes, just in case they require substitution
        if ((node.SubtreeFacts() & SubtreeContainsDecorators) == 0 && (enclosingClasses == null || enclosingClasses.Count == 0))
        {
            return node;
        }

        switch (node.Kind)
        {
            case Kind.Identifier:
                return visitIdentifier(node.AsIdentifier());
            case Kind.PropertyAccessExpression:
                return visitPropertyAccessExpression(node.AsPropertyAccessExpression());
            case Kind.Decorator:
                // Decorators are elided. They will be emitted as part of `visitClassDeclaration`.
                return null;
            case Kind.ClassDeclaration:
                return visitClassDeclaration(node.AsClassDeclaration());
            case Kind.ClassExpression:
                return visitClassExpression(node.AsClassExpression());
            case Kind.Constructor:
                return visitConstructorDeclaration(node.AsConstructorDeclaration());
            case Kind.MethodDeclaration:
                return visitMethodDeclaration(node.AsMethodDeclaration());
            case Kind.SetAccessor:
                return visitSetAccessorDeclaration(node.AsSetAccessorDeclaration());
            case Kind.GetAccessor:
                return visitGetAccessorDeclaration(node.AsGetAccessorDeclaration());
            case Kind.PropertyDeclaration:
                return visitPropertyDeclaration(node.AsPropertyDeclaration());
            case Kind.Parameter:
                return visitParamerDeclaration(node.AsParameterDeclaration());
            case Kind.SourceFile:
            {
                classAliases = new Dictionary<Node, Node>();
                enclosingClasses = null;
                var result = Visitor().VisitEachChild(node);
                EmitContext().AddEmitHelper(result, EmitContext().ReadEmitHelpers());
                classAliases = null;
                enclosingClasses = null;
                return result;
            }
            default:
                return Visitor().VisitEachChild(node);
        }
    }

    internal Node visitIdentifier(Identifier node)
    {
        // takes the place of `substituteIdentifier` in the strada transform
        if (enclosingClasses != null)
        {
            foreach (var d in enclosingClasses)
            {
                if (classAliases.ContainsKey(d.AsNode()) && referenceResolver.GetReferencedValueDeclaration(EmitContext().MostOriginal(node.AsNode())) == EmitContext().MostOriginal(d.AsNode()))
                {
                    return classAliases[d.AsNode()];
                }
            }
        }
        return node.AsNode();
    }

    internal Node visitPropertyAccessExpression(PropertyAccessExpression node)
    {
        // Visit the expression but not the name, since property access names should not be substituted.
        // Strada's onSubstituteNode only fires for EmitHint.Expression, which excludes the
        // .name of PropertyAccessExpression.
        var expression = Visitor().VisitNode(node.Expression);
        if (expression != node.Expression)
        {
            return Factory().UpdatePropertyAccessExpression(node, expression, node.QuestionDotToken, node.Name(), node.Flags);
        }
        return node.AsNode();
    }
}

public static partial class TsTransformsUtil
{
    internal static NodeList elideNodes(NodeFactory f, NodeList nodes)
    {
        if (nodes == null)
        {
            return null;
        }
        if (nodes.Nodes.Length == 0)
        {
            return nodes;
        }
        var replacement = f.NewNodeList([]);
        replacement.Loc = nodes.Loc;
        return replacement;
    }

    internal static ModifierList elideModifiers(NodeFactory f, ModifierList nodes)
    {
        if (nodes == null)
        {
            return null;
        }
        if (nodes.Nodes.Length == 0)
        {
            return nodes;
        }
        var replacement = f.NewModifierList([]);
        replacement.Loc = nodes.Loc;
        return replacement;
    }
}

public sealed partial class LegacyDecoratorsTransformer
{
    internal Node finishClassElement(Node updated, Node original)
    {
        if (updated != original)
        {
            // While we emit the source map for the node after skipping decorators and modifiers,
            // we need to emit the comments for the original range.
            EmitContext().SetCommentRange(updated, original.Loc);
            EmitContext().SetSourceMapRange(updated, TransformersUtil.MoveRangePastModifiers(original));
        }
        return updated;
    }

    internal Node visitParamerDeclaration(ParameterDeclaration node)
    {
        var updated = Factory().UpdateParameterDeclaration(
            node,
            TsTransformsUtil.elideModifiers(Factory(), node.Modifiers()),
            node.DotDotDotToken,
            Visitor().VisitNode(node.Name()),
            null,
            null,
            Visitor().VisitNode(node.Initializer));
        if (updated != node.AsNode())
        {
            // While we emit the source map for the node after skipping decorators and modifiers,
            // we need to emit the comments for the original range.
            EmitContext().SetCommentRange(updated, node.Loc);
            var newLoc = TransformersUtil.MoveRangePastModifiers(node.AsNode());
            updated.Loc = newLoc;
            EmitContext().SetSourceMapRange(updated, newLoc);
            EmitContext().SetEmitFlags(updated.Name(), EFNoTrailingSourceMap);
        }
        return updated;
    }

    /// <summary>
    /// visitPropertyNameOfClassElement visits the property name of a class element,
    /// for use when emitting property initializers. For a computed property on a node
    /// with decorators, a temporary value is stored for later use.
    /// </summary>
    internal Node visitPropertyNameOfClassElement(Node member)
    {
        var name = member.Name();
        if (AstUtil.IsComputedPropertyName(name) && AstUtil.HasDecorators(member))
        {
            var expression = Visitor().VisitNode(name.AsComputedPropertyName().Expression);
            var innerExpression = AstUtil.SkipPartiallyEmittedExpressions(expression);
            if (!TransformersUtil.IsSimpleInlineableExpression(innerExpression))
            {
                var generatedName = Factory().NewGeneratedNameForNode(name);
                EmitContext().AddVariableDeclaration(generatedName);
                return Factory().UpdateComputedPropertyName(name.AsComputedPropertyName(), Factory().NewAssignmentExpression(generatedName.AsNode(), expression));
            }
        }
        return Visitor().VisitNode(name);
    }

    internal Node visitPropertyDeclaration(PropertyDeclaration node)
    {
        if ((node.Flags & NodeFlags.Ambient) != 0)
        {
            return null;
        }
        if (AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Ambient | ModifierFlags.Abstract))
        {
            return null;
        }

        return finishClassElement(
            Factory().UpdatePropertyDeclaration(
                node,
                Visitor().VisitModifiers(node.Modifiers()),
                visitPropertyNameOfClassElement(node.AsNode()),
                null,
                null,
                Visitor().VisitNode(node.Initializer)),
            node.AsNode());
    }

    internal Node visitGetAccessorDeclaration(GetAccessorDeclaration node)
    {
        return finishClassElement(
            Factory().UpdateGetAccessorDeclaration(
                node,
                Visitor().VisitModifiers(node.Modifiers()),
                visitPropertyNameOfClassElement(node.AsNode()),
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                Visitor().VisitNode(node.Body)),
            node.AsNode());
    }

    internal Node visitSetAccessorDeclaration(SetAccessorDeclaration node)
    {
        return finishClassElement(
            Factory().UpdateSetAccessorDeclaration(
                node,
                Visitor().VisitModifiers(node.Modifiers()),
                visitPropertyNameOfClassElement(node.AsNode()),
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                Visitor().VisitNode(node.Body)),
            node.AsNode());
    }

    internal Node visitMethodDeclaration(MethodDeclaration node)
    {
        return finishClassElement(
            Factory().UpdateMethodDeclaration(
                node,
                Visitor().VisitModifiers(node.Modifiers()),
                node.AsteriskToken,
                visitPropertyNameOfClassElement(node.AsNode()),
                null,
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                Visitor().VisitNode(node.Body)),
            node.AsNode());
    }

    internal Node visitConstructorDeclaration(ConstructorDeclaration node)
    {
        return Factory().UpdateConstructorDeclaration(
            node,
            Visitor().VisitModifiers(node.Modifiers()),
            null,
            Visitor().VisitNodes(node.Parameters),
            null,
            null,
            Visitor().VisitNode(node.Body));
    }

    internal Node visitClassExpression(ClassExpression node)
    {
        // Legacy decorators were not supported on class expressions
        return Factory().UpdateClassExpression(
            node,
            Visitor().VisitModifiers(node.Modifiers()),
            node.Name(),
            null,
            Visitor().VisitNodes(node.HeritageClauses),
            Visitor().VisitNodes(node.Members));
    }

    internal Node visitClassDeclaration(ClassDeclaration node)
    {
        var decorated = AstUtil.ClassOrConstructorParameterIsDecorated(true, node.AsNode());
        if (!(decorated || AstUtil.ChildIsDecorated(true, node.AsNode(), null)))
        {
            return Visitor().VisitEachChild(node.AsNode());
        }

        if (decorated)
        {
            return transformClassDeclarationWithClassDecorators(node, node.Name());
        }
        return transformClassDeclarationWithoutClassDecorators(node, node.Name());
    }

    /// <summary>
    /// Transforms a non-decorated class declaration.
    ///
    /// @param node A ClassDeclaration node.
    /// @param name The name of the class.
    /// </summary>
    internal Node transformClassDeclarationWithoutClassDecorators(ClassDeclaration node, Node name)
    {
        //  ${modifiers} class ${name} ${heritageClauses} {
        //      ${members}
        //  }
        var modifiers = Visitor().VisitModifiers(node.Modifiers());
        var heritageClauses = Visitor().VisitNodes(node.HeritageClauses);
        var initialMembers = Visitor().VisitNodes(node.Members);
        var (members, decorationStatements) = transformDecoratorsOfClassElements(node, initialMembers);

        if (name == null && decorationStatements != null && decorationStatements.Count > 0)
        {
            name = Factory().NewGeneratedNameForNode(node.AsNode());
        }

        var updated = Factory().UpdateClassDeclaration(
            node,
            modifiers,
            name,
            null,
            heritageClauses,
            members);

        if (decorationStatements == null || decorationStatements.Count == 0)
        {
            return updated;
        }
        return Factory().NewSyntaxList([updated, .. decorationStatements]);
    }

    internal void popEnclosingClass()
    {
        enclosingClasses.RemoveAt(enclosingClasses.Count - 1);
    }

    internal void pushEnclosingClass(ClassDeclaration cls)
    {
        enclosingClasses ??= new List<ClassDeclaration>();
        enclosingClasses.Add(cls);
    }

    /// <summary>
    /// Transforms a decorated class declaration and appends the resulting statements. If
    /// the class requires an alias to avoid issues with double-binding, the alias is returned.
    /// </summary>
    internal Node transformClassDeclarationWithClassDecorators(ClassDeclaration node, Node name)
    {
        // When we emit an ES6 class that has a class decorator, we must tailor the
        // emit to certain specific cases.
        //
        // In the simplest case, we emit the class declaration as a let declaration, and
        // evaluate decorators after the close of the class body:
        //
        //  [Example 1]
        //  ---------------------------------------------------------------------
        //  TypeScript                      | Javascript
        //  ---------------------------------------------------------------------
        //  @dec                            | let C = class C {
        //  class C {                       | }
        //  }                               | C = __decorate([dec], C);
        //  ---------------------------------------------------------------------
        //  @dec                            | let C = class C {
        //  export class C {                | }
        //  }                               | C = __decorate([dec], C);
        //                                  | export { C };
        //  ---------------------------------------------------------------------
        //
        // If a class declaration contains a reference to itself *inside* of the class body,
        // this introduces two bindings to the class: One outside of the class body, and one
        // inside of the class body. If we apply decorators as in [Example 1] above, there
        // is the possibility that the decorator `dec` will return a new value for the
        // constructor, which would result in the binding inside of the class no longer
        // pointing to the same reference as the binding outside of the class.
        //
        // As a result, we must instead rewrite all references to the class *inside* of the
        // class body to instead point to a local temporary alias for the class:
        //
        //  [Example 2]
        //  ---------------------------------------------------------------------
        //  TypeScript                      | Javascript
        //  ---------------------------------------------------------------------
        //  @dec                            | let C = C_1 = class C {
        //  class C {                       |   static x() { return C_1.y; }
        //    static x() { return C.y; }    | }
        //    static y = 1;                 | C.y = 1;
        //  }                               | C = C_1 = __decorate([dec], C);
        //                                  | var C_1;
        //  ---------------------------------------------------------------------
        //  @dec                            | let C = class C {
        //  export class C {                |   static x() { return C_1.y; }
        //    static x() { return C.y; }    | }
        //    static y = 1;                 | C.y = 1;
        //  }                               | C = C_1 = __decorate([dec], C);
        //                                  | export { C };
        //                                  | var C_1;
        //  ---------------------------------------------------------------------
        //
        // If a class declaration is the default export of a module, we instead emit
        // the export after the decorated declaration:
        //
        //  [Example 3]
        //  ---------------------------------------------------------------------
        //  TypeScript                      | Javascript
        //  ---------------------------------------------------------------------
        //  @dec                            | let default_1 = class {
        //  export default class {          | }
        //  }                               | default_1 = __decorate([dec], default_1);
        //                                  | export default default_1;
        //  ---------------------------------------------------------------------
        //  @dec                            | let C = class C {
        //  export default class C {        | }
        //  }                               | C = __decorate([dec], C);
        //                                  | export default C;
        //  ---------------------------------------------------------------------
        //
        // If the class declaration is the default export and a reference to itself
        // inside of the class body, we must emit both an alias for the class *and*
        // move the export after the declaration:
        //
        //  [Example 4]
        //  ---------------------------------------------------------------------
        //  TypeScript                      | Javascript
        //  ---------------------------------------------------------------------
        //  @dec                            | let C = class C {
        //  export default class C {        |   static x() { return C_1.y; }
        //    static x() { return C.y; }    | }
        //    static y = 1;                 | C.y = 1;
        //  }                               | C = C_1 = __decorate([dec], C);
        //                                  | export default C;
        //                                  | var C_1;
        //  ---------------------------------------------------------------------
        //

        var isExport = AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export);
        var isDefault = AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Default);
        ModifierList modifiers = null;
        if (node.Modifiers() != null && node.Modifiers().Nodes.Length > 0)
        {
            var modifierNodes = CoreUtil.Filter(node.Modifiers().Nodes, TsTransformsUtil.isNotExportOrDefaultOrDecorator);
            if (modifierNodes.Length != node.Modifiers().Nodes.Length)
            {
                modifiers = Factory().NewModifierList(modifierNodes);
                modifiers.Loc = node.Modifiers().Loc;
            }
            else
            {
                modifiers = node.Modifiers();
            }
        }

        var location = TransformersUtil.MoveRangePastModifiers(node.AsNode());
        var classAlias = getClassAliasIfNeeded(node);
        if (classAlias != null)
        {
            pushEnclosingClass(node);
        }
        try
        {
            // When we used to transform to ES5/3 this would be moved inside an IIFE and should reference the name
            // without any block-scoped variable collision handling - but we don't support that anymore, so we always
            // use the local name for the class
            var declName = Factory().GetLocalNameEx(node.AsNode(), new AssignedNameOptions { AllowComments = false, AllowSourceMaps = true });

            var heritageClauses = Visitor().VisitNodes(node.HeritageClauses);
            var members = Visitor().VisitNodes(node.Members);

            List<Node> decorationStatements;
            (members, decorationStatements) = transformDecoratorsOfClassElements(node, members);

            // If we're emitting to ES2022 or later then we need to reassign the class alias before
            // static initializers are evaluated.
            var assignClassAliasInStaticBlock = languageVersion >= ScriptTarget.ES2022 && classAlias != null && members != null && members.Nodes.Length > 0 && CoreUtil.Some<Node>(members.Nodes, TsTransformsUtil.isClassStaticBlockDeclarationOrStaticProperty);
            if (assignClassAliasInStaticBlock)
            {
                var memberList = new List<Node>();
                memberList.Add(Factory().NewClassStaticBlockDeclaration(null, Factory().NewBlock(
                    Factory().NewNodeList([Factory().NewExpressionStatement(
                        Factory().NewAssignmentExpression(classAlias, Factory().NewKeywordExpression(Kind.ThisKeyword)))]),
                    false)));
                memberList.AddRange(members.Nodes);
                var newList = Factory().NewNodeList(memberList.ToArray());
                newList.Loc = members.Loc;
                members = newList;
            }

            var exprName = name;
            if (name != null && TransformersUtil.IsGeneratedIdentifier(EmitContext(), name))
            {
                exprName = null;
            }
            var classExpression = Factory().NewClassExpression(
                modifiers,
                exprName,
                null,
                heritageClauses,
                members);

            EmitContext().SetOriginal(classExpression, node.AsNode());
            classExpression.Loc = location;

            var varInitializer = classExpression;
            if (classAlias != null && !assignClassAliasInStaticBlock)
            {
                varInitializer = Factory().NewAssignmentExpression(classAlias, classExpression);
            }
            var varDecl = Factory().NewVariableDeclaration(
                declName,
                null,
                null,
                varInitializer);
            EmitContext().SetOriginal(varDecl, node.AsNode());

            var varDeclList = Factory().NewVariableDeclarationList(Factory().NewNodeList([varDecl]), NodeFlags.Let);
            var varStatement = Factory().NewVariableStatement(null, varDeclList);
            EmitContext().SetOriginal(varStatement, node.AsNode());
            varStatement.Loc = location;
            EmitContext().SetCommentRange(varStatement, node.Loc);

            var statements = new List<Node> { varStatement };
            if (decorationStatements != null)
            {
                statements.AddRange(decorationStatements);
            }
            statements.Add(getConstructorDecorationStatement(node));

            if (isExport)
            {
                Node exportStatement;
                if (isDefault)
                {
                    exportStatement = Factory().NewExportDefault(declName);
                }
                else
                {
                    exportStatement = Factory().NewExternalModuleExport(Factory().GetDeclarationName(node.AsNode()));
                }
                statements.Add(exportStatement);
            }

            if (statements.Count == 1)
            {
                return statements[0];
            }
            return Factory().NewSyntaxList(statements.ToArray());
        }
        finally
        {
            if (classAlias != null)
            {
                popEnclosingClass();
            }
        }
    }

    internal bool hasInternalStaticReference(ClassDeclaration node)
    {
        var classNode = EmitContext().MostOriginal(node.AsNode());
        Visitor isOrContainsStaticSelfReference = null;
        isOrContainsStaticSelfReference = n =>
        {
            if (AstUtil.IsIdentifier(n) && referenceResolver.GetReferencedValueDeclaration(EmitContext().MostOriginal(n)) == classNode)
            {
                return true;
            }
            // For PropertyAccessExpression, only check the expression, not the name.
            // The .Name() is a property access name, not a value reference to the class.
            if (AstUtil.IsPropertyAccessExpression(n))
            {
                return isOrContainsStaticSelfReference(n.Expression());
            }
            return n.ForEachChild(isOrContainsStaticSelfReference);
        };
        foreach (var member in node.Members.Nodes)
        {
            if (member.ForEachChild(isOrContainsStaticSelfReference))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Gets a local alias for a class declaration if it is a decorated class with an internal
    /// reference to the static side of the class. This is necessary to avoid issues with
    /// double-binding semantics for the class name.
    /// </summary>
    internal Node getClassAliasIfNeeded(ClassDeclaration node)
    {
        if (!hasInternalStaticReference(node))
        {
            return null;
        }
        var nameText = "default";
        if (node.Name() != null && !TransformersUtil.IsGeneratedIdentifier(EmitContext(), node.Name()))
        {
            nameText = node.Name().Text();
        }

        var classAlias = Factory().NewUniqueName(nameText);
        EmitContext().AddVariableDeclaration(classAlias);
        classAliases[node.AsNode()] = classAlias;

        return classAlias;
    }

    /// <summary>
    /// Generates a __decorate helper call for a class constructor.
    ///
    /// @param node The class node.
    /// </summary>
    internal Node getConstructorDecorationStatement(ClassDeclaration node)
    {
        var expression = generateConstructorDecorationExpression(node);
        if (expression != null)
        {
            var result = Factory().NewExpressionStatement(expression);
            EmitContext().SetOriginal(result, node.AsNode());
            return result;
        }
        return null;
    }

    /// <summary>
    /// Generates a __decorate helper call for a class constructor.
    ///
    /// @param node The class node.
    /// </summary>
    internal Node generateConstructorDecorationExpression(ClassDeclaration node)
    {
        var allDecorators = TsTransformsUtil.getAllDecoratorsOfClass(node, true);
        // Decorator expressions are evaluated outside the class body, so references to the
        // class name should use the original binding, not the class alias. In Strada, this is
        // handled by NodeCheckFlags.ConstructorReference which is only set for identifiers
        // inside the class body. Since Corsa lacks per-node flags, we temporarily pop the
        // enclosing class to prevent alias substitution during decorator expression visiting.
        var hasAlias = enclosingClasses != null && enclosingClasses.Count > 0 && enclosingClasses[^1] == node;
        if (hasAlias)
        {
            popEnclosingClass();
        }
        var decoratorExpressions = transformAllDecoratorsOfDeclaration(allDecorators);
        if (hasAlias)
        {
            pushEnclosingClass(node);
        }
        if (decoratorExpressions == null || decoratorExpressions.Count == 0)
        {
            return null;
        }

        Node classAlias = null;
        if (classAliases != null)
        {
            classAliases.TryGetValue(node.AsNode(), out classAlias);
        }

        // When we used to transform to ES5/3 this would be moved inside an IIFE and should reference the name
        // without any block-scoped variable collision handling - but we don't support that anymore, so we always
        // use the local name for the class
        var localName = Factory().GetDeclarationNameEx(node.AsNode(), new NameOptions { AllowComments = false, AllowSourceMaps = true });
        var decorate = Factory().NewDecorateHelper(decoratorExpressions.ToArray(), localName, null, null);
        var assignmentTarget = decorate;
        if (classAlias != null)
        {
            assignmentTarget = Factory().NewAssignmentExpression(classAlias, decorate);
        }
        var expression = Factory().NewAssignmentExpression(localName, assignmentTarget);
        EmitContext().SetEmitFlags(expression, EFNoComments);
        EmitContext().SetSourceMapRange(expression, TransformersUtil.MoveRangePastModifiers(node.AsNode()));
        return expression;
    }
}

public static partial class TsTransformsUtil
{
    internal static bool isClassStaticBlockDeclarationOrStaticProperty(Node node)
    {
        return AstUtil.IsClassStaticBlockDeclaration(node) || (AstUtil.IsPropertyDeclaration(node) && AstUtil.HasStaticModifier(node));
    }

    internal static bool isNotExportOrDefaultOrDecorator(Node node)
    {
        return !(AstUtil.IsDecorator(node) || node.Kind == Kind.ExportKeyword || node.Kind == Kind.DefaultKeyword);
    }

    internal static bool decoratorContainsPrivateIdentifierInExpression(Node decorator)
    {
        return (decorator.SubtreeFacts() & SubtreeContainsPrivateIdentifierInExpression) != 0;
    }

    internal static bool parameterDecoratorsContainPrivateIdentifierInExpression(NodeSlice parameterDecorators)
    {
        return CoreUtil.Some<Node>(parameterDecorators, decoratorContainsPrivateIdentifierInExpression);
    }

    internal static bool hasClassElementWithDecoratorContainingPrivateIdentifierInExpression(ClassDeclaration node)
    {
        if (node.Members == null || node.Members.Nodes.Length == 0)
        {
            return false;
        }
        foreach (var member in node.Members.Nodes)
        {
            if (!AstUtil.CanHaveDecorators(member))
            {
                continue;
            }
            var allDecorators = getAllDecoratorsOfClassElement(member, node, true);
            if (allDecorators == null)
            {
                continue;
            }
            if (CoreUtil.Some<Node>(allDecorators.decorators, decoratorContainsPrivateIdentifierInExpression))
            {
                return true;
            }
            if (CoreUtil.Some<Node[]>(allDecorators.parameters, static decorators => parameterDecoratorsContainPrivateIdentifierInExpression(decorators)))
            {
                return true;
            }
        }
        return false;
    }
}

internal sealed class allDecorators
{
    internal Node[] decorators;
    internal Node[][] parameters;
}

public static partial class TsTransformsUtil
{
    /// <summary>
    /// Gets an allDecorators object containing the decorators for the class and the decorators for the
    /// parameters of the constructor of the class.
    ///
    /// @param node The class node.
    /// </summary>
    internal static allDecorators getAllDecoratorsOfClass(ClassDeclaration node, bool useLegacyDecorators)
    {
        var decorators = node.Decorators();
        Node[][] parameters = null;
        if (useLegacyDecorators)
        {
            parameters = getDecoratorsOfParameters(AstUtil.GetFirstConstructorWithBody(node.AsNode()));
        }
        if (decorators.Length == 0 && (parameters?.Length ?? 0) == 0)
        {
            return null;
        }
        return new allDecorators { decorators = decorators, parameters = parameters };
    }

    /// <summary>
    /// Gets an allDecorators object containing the decorators for the member and its parameters.
    ///
    /// @param parent The class node that contains the member.
    /// @param member The class member.
    /// </summary>
    internal static allDecorators getAllDecoratorsOfClassElement(Node member, ClassDeclaration parent, bool useLegacyDecorators)
    {
        switch (member.Kind)
        {
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                if (!useLegacyDecorators)
                {
                    return getAllDecoratorsOfMethod(member, false);
                }
                return getAllDecoratorsOfAccessors(member, parent, true);
            case Kind.MethodDeclaration:
                return getAllDecoratorsOfMethod(member, useLegacyDecorators);
            case Kind.PropertyDeclaration:
                return getAllDecoratorsOfProperty(member);
            default:
                return null;
        }
    }

    /// <summary>
    /// Gets an allDecorators object containing the decorators for the accessor and its parameters.
    ///
    /// @param parent The class node that contains the accessor.
    /// @param accessor The class accessor member.
    /// </summary>
    internal static allDecorators getAllDecoratorsOfAccessors(Node accessor, ClassDeclaration parent, bool useLegacyDecorators)
    {
        if (accessor.Body() == null)
        {
            return null;
        }
        var decls = AstUtil.GetAllAccessorDeclarations(parent.Members.Nodes, accessor);
        Node firstAccessorWithDecorators = null;
        if (AstUtil.HasDecorators(decls.FirstAccessor))
        {
            firstAccessorWithDecorators = decls.FirstAccessor;
        }
        else if (decls.SecondAccessor != null && AstUtil.HasDecorators(decls.SecondAccessor))
        {
            firstAccessorWithDecorators = decls.SecondAccessor;
        }

        if (firstAccessorWithDecorators == null || accessor != firstAccessorWithDecorators)
        {
            return null;
        }

        var decorators = firstAccessorWithDecorators.Decorators();
        Node[][] parameters = null;
        if (useLegacyDecorators && decls.SetAccessor != null)
        {
            parameters = getDecoratorsOfParameters(decls.SetAccessor.AsNode());
        }

        if (decorators.Length == 0 && (parameters?.Length ?? 0) == 0)
        {
            return null;
        }

        return new allDecorators
        {
            decorators = decorators,
            parameters = parameters,
        };
    }

    internal static allDecorators getAllDecoratorsOfProperty(Node property)
    {
        var decorators = property.Decorators();
        if (decorators.Length == 0)
        {
            return null;
        }
        return new allDecorators { decorators = decorators };
    }

    internal static allDecorators getAllDecoratorsOfMethod(Node method, bool useLegacyDecorators)
    {
        if (method.Body() == null)
        {
            return null;
        }
        var decorators = method.Decorators();
        Node[][] parameters = null;
        if (useLegacyDecorators)
        {
            parameters = getDecoratorsOfParameters(method);
        }
        if (decorators.Length == 0 && (parameters?.Length ?? 0) == 0)
        {
            return null;
        }
        return new allDecorators { decorators = decorators, parameters = parameters };
    }

    /// <summary>
    /// Gets an array of arrays of decorators for the parameters of a function-like node.
    /// The offset into the result array should correspond to the offset of the parameter.
    ///
    /// @param node The function-like node.
    /// </summary>
    internal static Node[][] getDecoratorsOfParameters(Node node)
    {
        Node[][] decorators = null;
        if (node != null)
        {
            var parameters = node.Parameters();
            var firstParameterIsThis = parameters.Length > 0 && AstUtil.IsThisParameter(parameters[0]);
            var firstParameterOffset = 0;
            var numParameters = parameters.Length;
            if (firstParameterIsThis)
            {
                firstParameterOffset = 1;
                numParameters = numParameters - 1;
            }
            for (var i = 0; i < numParameters; i++)
            {
                var p = parameters[i + firstParameterOffset];
                if ((decorators != null && decorators.Length > 0) || AstUtil.HasDecorators(p))
                {
                    if (decorators == null || decorators.Length == 0)
                    {
                        decorators = new Node[numParameters][];
                    }
                    decorators[i] = p.Decorators();
                }
            }
        }
        return decorators;
    }
}

public sealed partial class LegacyDecoratorsTransformer
{
    internal (NodeList members, List<Node> decorationStatements) transformDecoratorsOfClassElements(ClassDeclaration node, NodeList members)
    {
        List<Node> decorationStatements = null;
        var instanceElementStatements = getClassElementDecorationStatements(node, false);
        var staticElementStatements = getClassElementDecorationStatements(node, true);
        if (instanceElementStatements != null || staticElementStatements != null)
        {
            decorationStatements = new List<Node>();
            if (instanceElementStatements != null)
            {
                decorationStatements.AddRange(instanceElementStatements);
            }
            if (staticElementStatements != null)
            {
                decorationStatements.AddRange(staticElementStatements);
            }
        }
        if (TsTransformsUtil.hasClassElementWithDecoratorContainingPrivateIdentifierInExpression(node))
        {
            Node[] memberNodes = null;
            if (members != null && members.Nodes.Length > 0)
            {
                memberNodes = members.Nodes;
            }
            members = Factory().NewNodeList(
                [
                    .. memberNodes ?? [],
                    Factory().NewClassStaticBlockDeclaration(null, Factory().NewBlock(Factory().NewNodeList(decorationStatements?.ToArray()), true)),
                ]);
            decorationStatements = null;
        }

        return (members, decorationStatements);
    }

    /// <summary>
    /// Generates statements used to apply decorators to either the static or instance members
    /// of a class.
    ///
    /// @param node The class node.
    /// @param isStatic A value indicating whether to generate statements for static or
    ///                 instance members.
    /// </summary>
    internal List<Node> getClassElementDecorationStatements(ClassDeclaration node, bool isStatic)
    {
        var exprs = generateClassElementDecorationExpressions(node, isStatic);
        List<Node> statements = null;
        if (exprs != null)
        {
            foreach (var e in exprs)
            {
                statements ??= new List<Node>();
                statements.Add(Factory().NewExpressionStatement(e));
            }
        }
        return statements;
    }
}

public static partial class TsTransformsUtil
{
    /// <summary>
    /// Determines whether a class member is either a static or an instance member of a class
    /// that is decorated, or has parameters that are decorated.
    ///
    /// @param member The class member.
    /// </summary>
    internal static bool isDecoratedClassElement(Node member, bool isStaticElement, ClassDeclaration parent)
    {
        return isStaticElement == AstUtil.IsStatic(member) && AstUtil.NodeOrChildIsDecorated(true, member, parent.AsNode(), null);
    }

    /// <summary>
    /// Gets either the static or instance members of a class that are decorated, or have
    /// parameters that are decorated.
    ///
    /// @param node The class containing the member.
    /// @param isStatic A value indicating whether to retrieve static or instance members of
    ///                 the class.
    /// </summary>
    internal static List<Node> getDecoratedClassElements(ClassDeclaration node, bool isStatic)
    {
        if (node.Members == null || node.Members.Nodes.Length == 0)
        {
            return null;
        }
        List<Node> members = null;
        foreach (var member in node.Members.Nodes)
        {
            if (isDecoratedClassElement(member, isStatic, node))
            {
                members ??= new List<Node>();
                members.Add(member);
            }
        }
        return members;
    }
}

public sealed partial class LegacyDecoratorsTransformer
{
    /// <summary>
    /// Generates expressions used to apply decorators to either the static or instance members
    /// of a class.
    ///
    /// @param node The class node.
    /// @param isStatic A value indicating whether to generate expressions for static or
    ///                 instance members.
    /// </summary>
    internal List<Node> generateClassElementDecorationExpressions(ClassDeclaration node, bool isStatic)
    {
        var members = TsTransformsUtil.getDecoratedClassElements(node, isStatic);
        List<Node> expressions = null;
        if (members != null)
        {
            foreach (var member in members)
            {
                var expr = generateClassElementDecorationExpression(node, member);
                if (expr != null)
                {
                    expressions ??= new List<Node>();
                    expressions.Add(expr);
                }
            }
        }
        return expressions;
    }

    /// <summary>
    /// Generates an expression used to evaluate class element decorators at runtime.
    ///
    /// @param node The class node that contains the member.
    /// @param member The class member.
    /// </summary>
    internal Node generateClassElementDecorationExpression(ClassDeclaration node, Node member)
    {
        var allDecorators = TsTransformsUtil.getAllDecoratorsOfClassElement(member, node, true);
        var decoratorExpressions = transformAllDecoratorsOfDeclaration(allDecorators);
        if (decoratorExpressions == null || decoratorExpressions.Count == 0)
        {
            return null;
        }

        // Emit the call to __decorate. Given the following:
        //
        //   class C {
        //     @dec method(@dec2 x) {}
        //     @dec get accessor() {}
        //     @dec prop;
        //   }
        //
        // The emit for a method is:
        //
        //   __decorate([
        //       dec,
        //       __param(0, dec2),
        //       __metadata("design:type", Function),
        //       __metadata("design:paramtypes", [Object]),
        //       __metadata("design:returntype", void 0)
        //   ], C.prototype, "method", null);
        //
        // The emit for an accessor is:
        //
        //   __decorate([
        //       dec
        //   ], C.prototype, "accessor", null);
        //
        // The emit for a property is:
        //
        //   __decorate([
        //       dec
        //   ], C.prototype, "prop");
        //

        var prefix = getClassMemberPrefix(node, member);
        var memberName = getExpressionForPropertyName(member, (member.Flags & NodeFlags.Ambient) == 0);
        Node descriptor;
        if (AstUtil.IsPropertyDeclaration(member) && !AstUtil.HasAccessorModifier(member))
        {
            // We emit `void 0` here to indicate to `__decorate` that it can invoke `Object.defineProperty` directly, but that it
            // should not invoke `Object.getOwnPropertyDescriptor`.
            descriptor = Factory().NewVoidZeroExpression();
        }
        else
        {
            // We emit `null` here to indicate to `__decorate` that it can invoke `Object.getOwnPropertyDescriptor` directly.
            // We have this extra argument here so that we can inject an explicit property descriptor at a later date.
            descriptor = Factory().NewKeywordExpression(Kind.NullKeyword);
        }

        var helper = Factory().NewDecorateHelper(
            decoratorExpressions.ToArray(),
            prefix,
            memberName,
            descriptor);

        EmitContext().SetEmitFlags(helper, EFNoComments);
        EmitContext().SetSourceMapRange(helper, TransformersUtil.MoveRangePastModifiers(member));
        return helper;
    }

    internal bool isSyntheticMetadataDecorator(Node node)
    {
        return EmitContext().IsCallToHelper(node.Expression(), "__metadata");
    }

    /// <summary>
    /// Transforms all of the decorators for a declaration into an array of expressions.
    ///
    /// @param allDecorators An object containing all of the decorators for the declaration.
    /// </summary>
    internal List<Node> transformAllDecoratorsOfDeclaration(allDecorators allDecorators)
    {
        if (allDecorators == null)
        {
            return null;
        }

        // ensure that metadata decorators are last
        var mm = CollectionsUtil.GroupBy<bool, Node>(allDecorators.decorators, isSyntheticMetadataDecorator);
        var metadata = mm.Get(true);
        var decorators = mm.Get(false);

        List<Node> decoratorExpressions = null;
        void append(List<Node> items)
        {
            if (items != null && items.Count > 0)
            {
                decoratorExpressions ??= new List<Node>();
                decoratorExpressions.AddRange(items);
            }
        }
        append(transformDecorators(decorators));
        append(transformDecoratorsOfParameters(allDecorators.parameters));
        append(transformDecorators(metadata));
        return decoratorExpressions;
    }

    internal List<Node> transformDecoratorsOfParameters(Node[][] parameters)
    {
        List<Node> results = null;
        if (parameters != null)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                var decorators = parameters[i];
                if (decorators != null && decorators.Length > 0)
                {
                    foreach (var decorator in decorators)
                    {
                        var helper = Factory().NewParamHelper(
                            Visitor().VisitNode(decorator.Expression()),
                            i,
                            decorator.Expression().Loc);
                        EmitContext().SetEmitFlags(helper, EFNoComments);
                        results ??= new List<Node>();
                        results.Add(helper);
                    }
                }
            }
        }
        return results;
    }

    /// <summary>
    /// Transforms a list of decorators into an expression.
    ///
    /// @param decorator The decorator node.
    /// </summary>
    internal List<Node> transformDecorators(IReadOnlyList<Node> decorators)
    {
        List<Node> results = null;
        if (decorators != null)
        {
            foreach (var d in decorators)
            {
                results ??= new List<Node>();
                results.Add(Visitor().VisitNode(d.Expression()));
            }
        }
        return results;
    }

    internal Node getClassMemberPrefix(ClassDeclaration node, Node member)
    {
        if (AstUtil.IsStatic(member))
        {
            return Factory().GetDeclarationName(node.AsNode());
        }
        return getClassPrototype(node);
    }

    internal Node getClassPrototype(ClassDeclaration node)
    {
        return Factory().NewPropertyAccessExpression(
            Factory().GetDeclarationName(node.AsNode()),
            null,
            Factory().NewIdentifier("prototype"),
            NodeFlags.None);
    }

    internal Node getExpressionForPropertyName(Node member, bool generateNameForComputedPropertyName)
    {
        var name = member.Name();
        if (AstUtil.IsPrivateIdentifier(name))
        {
            return Factory().NewIdentifier("");
        }
        else if (AstUtil.IsComputedPropertyName(name))
        {
            if (generateNameForComputedPropertyName && !TransformersUtil.IsSimpleInlineableExpression(name.AsComputedPropertyName().Expression))
            {
                return Factory().NewGeneratedNameForNode(name);
            }
            return name.AsComputedPropertyName().Expression;
        }
        else if (AstUtil.IsIdentifier(name))
        {
            return Factory().NewStringLiteral(name.Text(), TokenFlags.None);
        }
        else
        {
            return Factory().DeepCloneNode(name);
        }
    }
}
