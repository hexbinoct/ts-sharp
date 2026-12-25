// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/esdecorator.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Scanning;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Transformers.EsTransforms.EsTransformsUtil;
using static TsSharp.Transformers.EsTransforms.lexicalEntryKind;
using Debug = TsSharp.Core.Debug;

namespace TsSharp.Transformers.EsTransforms;

// Class/Decorator evaluation order, as it pertains to this transformer:
//
// 1. Class decorators are evaluated outside of the private name scope of the class.
//    - 15.8.20 RS: BindingClassDeclarationEvaluation
//    - 15.8.21 RS: Evaluation
//    - 8.3.5 RS: NamedEvaluation
// 2. ClassHeritage clause is evaluated outside of the private name scope of the class.
//    - 15.8.19 RS: ClassDefinitionEvaluation, Step 8.c.
// 3. The name of the class is assigned.
// 4. For each member:
//    a. Member Decorators are evaluated.
//       - 15.8.19 RS: ClassDefinitionEvaluation, Step 23.
//       - Probably 15.7.13 RS: ClassElementEvaluation, but it's missing from spec text.
//    b. Computed Property name is evaluated
//       - 15.8.19 RS: ClassDefinitionEvaluation, Step 23.
//       - 15.8.15 RS: ClassFieldDefinitionEvaluation, Step 1.
//       - 15.4.5 RS: MethodDefinitionEvaluation, Step 1.
// 5. Static non-field (method/getter/setter/auto-accessor) element decorators are applied
// 6. Non-static non-field (method/getter/setter/auto-accessor) element decorators are applied
// 7. Static field (excl. auto-accessor) element decorators are applied
// 8. Non-static field (excl. auto-accessor) element decorators are applied
// 9. Class decorators are applied
// 10. Class binding is initialized
// 11. Static method extra initializers are evaluated
// 12. Static fields are initialized (incl. extra initializers) and static blocks are evaluated
// 13. Class extra initializers are evaluated
//
// Class constructor evaluation order, as it pertains to this transformer:
//
// 1. Instance method extra initializers are evaluated
// 2. For each instance field/auto-accessor:
//    a. The field is initialized and defined on the instance.
//    b. Extra initializers for the field are evaluated.

/// <summary>lexicalEntryKind discriminates the kind of lexical scope entry.</summary>
internal enum lexicalEntryKind
{
    lexicalEntryKindClass = 0,
    lexicalEntryKindClassElement = 1,
    lexicalEntryKindName = 2,
    lexicalEntryKindOther = 3,
}

/// <summary>
/// lexicalEntry represents a single entry in the lexical scope stack used to track
/// nested class declarations and their state during transformation.
/// </summary>
internal sealed class lexicalEntry
{
    internal lexicalEntryKind kind;
    internal lexicalEntry next;
    internal classInfo classInfoData;
    internal List<Node> savedPendingExpressions;
    internal Node classThisData;
    internal Node classSuperData;
    internal int depth;
}

/// <summary>memberInfo stores decoration-related data for a single class element.</summary>
internal sealed class memberInfo
{
    internal Node memberDecoratorsName; // used in class definition step 4.a
    internal Node memberInitializersName; // used in class definition step 12 and constructor evaluation step 2.a
    internal Node memberExtraInitializersName; // used in class definition step 12 and constructor evaluation step 2.b
    internal Node memberDescriptorName;
}

/// <summary>classInfo stores all transformation data for a single decorated class.</summary>
internal sealed class classInfo
{
    internal Node @class;
    internal Node classDecoratorsName; // used in class definition step 2
    internal Node classDescriptorName; // used in class definition step 10
    internal Node classExtraInitializersName; // used in class definition step 13
    internal Node classThis; // `_classThis`, if needed.
    internal Node classSuper; // `_classSuper`, if needed.
    internal Node metadataReference;
    internal readonly OrderedMap<Node, memberInfo> memberInfos = new(); // used in class definition step 4.a, 12, and constructor evaluation
    internal Node instanceMethodExtraInitializersName; // used in constructor evaluation step 1
    internal Node staticMethodExtraInitializersName; // used in class definition step 11
    internal List<Node> staticNonFieldDecorationStatements;
    internal List<Node> nonStaticNonFieldDecorationStatements;
    internal List<Node> staticFieldDecorationStatements;
    internal List<Node> nonStaticFieldDecorationStatements;
    internal bool hasStaticInitializers;
    internal bool hasNonAmbientInstanceFields;
    internal bool hasStaticPrivateClassElements;
    internal List<Node> pendingStaticInitializers;
    internal List<Node> pendingInstanceInitializers;
}

internal sealed partial class esDecoratorTransformer : Transformer
{
    internal CompilerOptions compilerOptions;
    internal lexicalEntry top;
    internal classInfo classInfoStack;
    internal Node classThis;
    internal Node classSuper;
    internal List<Node> pendingExpressions;
    internal Node outerThis;
    internal bool shouldTransformPrivateStaticElementsInFile;
    internal NodeVisitor outerThisVisitor;
    internal NodeVisitor discardedVisitor;
    internal NodeVisitor modifierVisitor;
    internal NodeVisitor exportStrippingModifierVisitor;
    internal NodeVisitor classElementVisitor;
    internal NodeVisitor nonConstructorClassElementVisitor;
    internal NodeVisitor constructorClassElementVisitor;
    internal NodeVisitor arrayAssignmentVisitor;
    internal NodeVisitor objectAssignmentVisitor;
    internal NodeVisitor staticOnlyModifierVisitor;
    internal NodeVisitor asyncOnlyModifierVisitor;
    internal NodeVisitor accessorStrippingModifierVisitor;
}

public static partial class EsTransformsUtil
{
    internal static Transformer newESDecoratorTransformer(TransformOptions opts)
    {
        // When experimentalDecorators is set, the legacy decorator transformer handles all
        // decorators. When targeting ESNext with useDefineForClassFields, there's nothing to
        // transform. In either case every node would be returned unchanged, so skip entirely.
        if (opts.CompilerOptions.ExperimentalDecorators.IsTrue() ||
            (opts.CompilerOptions.GetEmitScriptTarget() >= ScriptTarget.ESNext && opts.CompilerOptions.GetUseDefineForClassFields()))
        {
            return null;
        }
        var tx = new esDecoratorTransformer { compilerOptions = opts.CompilerOptions };
        var result = tx.NewTransformer(tx.visit, opts.Context);
        var ec = tx.EmitContext();
        tx.outerThisVisitor = ec.NewNodeVisitor(tx.outerThisVisit);
        tx.discardedVisitor = ec.NewNodeVisitor(tx.discardedValueVisit);
        tx.modifierVisitor = ec.NewNodeVisitor(tx.modifierVisitorVisit);
        tx.exportStrippingModifierVisitor = ec.NewNodeVisitor(tx.exportStrippingModifierVisit);
        tx.classElementVisitor = ec.NewNodeVisitor(tx.classElementVisitorVisit);
        tx.nonConstructorClassElementVisitor = ec.NewNodeVisitor(tx.nonConstructorClassElementVisit);
        tx.constructorClassElementVisitor = ec.NewNodeVisitor(tx.constructorClassElementVisit);
        tx.arrayAssignmentVisitor = ec.NewNodeVisitor(tx.visitArrayAssignmentElement);
        tx.objectAssignmentVisitor = ec.NewNodeVisitor(tx.visitObjectAssignmentElement);
        tx.staticOnlyModifierVisitor = ec.NewNodeVisitor(static node =>
        {
            if (node.Kind == Kind.StaticKeyword)
            {
                return node;
            }
            return null;
        });
        tx.asyncOnlyModifierVisitor = ec.NewNodeVisitor(static node =>
        {
            if (node.Kind == Kind.AsyncKeyword)
            {
                return node;
            }
            return null;
        });
        tx.accessorStrippingModifierVisitor = ec.NewNodeVisitor(static node =>
        {
            if (node.Kind == Kind.AccessorKeyword)
            {
                return null;
            }
            return node;
        });
        return result;
    }
}

internal sealed partial class esDecoratorTransformer
{
    internal void updateState()
    {
        classInfoStack = null;
        classThis = null;
        classSuper = null;
        if (top == null)
        {
            return;
        }
        switch (top.kind)
        {
            case lexicalEntryKindClass:
                classInfoStack = top.classInfoData;
                break;
            case lexicalEntryKindClassElement:
                classInfoStack = top.next.classInfoData;
                classThis = top.classThisData;
                classSuper = top.classSuperData;
                break;
            case lexicalEntryKindName:
                var grandparent = top.next.next.next;
                if (grandparent != null && grandparent.kind == lexicalEntryKindClassElement)
                {
                    classInfoStack = grandparent.next.classInfoData;
                    classThis = grandparent.classThisData;
                    classSuper = grandparent.classSuperData;
                }
                break;
        }
    }

    // Go formats these assertion messages with fmt.Sprint, which prints the kind as its integer value.
    private static string kindMismatch(string what, string expected, lexicalEntryKind kind) =>
        "Incorrect value for " + what + ". Expected " + what + " to be '" + expected + "' but got '" + (int)kind + "' instead.";

    internal void enterClass(classInfo ci)
    {
        top = new lexicalEntry
        {
            kind = lexicalEntryKindClass,
            next = top,
            classInfoData = ci,
            savedPendingExpressions = pendingExpressions,
        };
        pendingExpressions = null;
        updateState();
    }

    internal void exitClass()
    {
        Debug.Assert(top != null && top.kind == lexicalEntryKindClass, kindMismatch("top.kind", "class", top.kind));
        pendingExpressions = top.savedPendingExpressions;
        top = top.next;
        updateState();
    }

    internal void enterClassElement(Node node)
    {
        Debug.Assert(top != null && top.kind == lexicalEntryKindClass, kindMismatch("top.kind", "class", top.kind));
        top = new lexicalEntry
        {
            kind = lexicalEntryKindClassElement,
            next = top,
        };
        if (AstUtil.IsClassStaticBlockDeclaration(node) || AstUtil.IsPropertyDeclaration(node) && AstUtil.HasStaticModifier(node))
        {
            if (top.next.classInfoData != null)
            {
                top.classThisData = top.next.classInfoData.classThis;
                top.classSuperData = top.next.classInfoData.classSuper;
            }
        }
        updateState();
    }

    internal void exitClassElement()
    {
        Debug.Assert(top != null && top.kind == lexicalEntryKindClassElement, kindMismatch("top.kind", "class-element", top.kind));
        Debug.Assert(top.next != null && top.next.kind == lexicalEntryKindClass, kindMismatch("top.next.kind", "class", top.next.kind));
        top = top.next;
        updateState();
    }

    internal void enterName()
    {
        Debug.Assert(top != null && top.kind == lexicalEntryKindClassElement, kindMismatch("top.kind", "class-element", top.kind));
        top = new lexicalEntry
        {
            kind = lexicalEntryKindName,
            next = top,
        };
        updateState();
    }

    internal void exitName()
    {
        Debug.Assert(top != null && top.kind == lexicalEntryKindName, kindMismatch("top.kind", "name", top.kind));
        top = top.next;
        updateState();
    }

    internal void enterOther()
    {
        if (top != null && top.kind == lexicalEntryKindOther)
        {
            Debug.Assert(pendingExpressions == null || pendingExpressions.Count == 0);
            top.depth++;
        }
        else
        {
            top = new lexicalEntry
            {
                kind = lexicalEntryKindOther,
                next = top,
                savedPendingExpressions = pendingExpressions,
            };
            pendingExpressions = null;
            updateState();
        }
    }

    internal void exitOther()
    {
        Debug.Assert(top != null && top.kind == lexicalEntryKindOther, kindMismatch("top.kind", "other", top.kind));
        if (top.depth > 0)
        {
            Debug.Assert(pendingExpressions == null || pendingExpressions.Count == 0);
            top.depth--;
        }
        else
        {
            pendingExpressions = top.savedPendingExpressions;
            top = top.next;
            updateState();
        }
    }

    internal Node visitSourceFile(SourceFile node)
    {
        top = null;
        shouldTransformPrivateStaticElementsInFile = false;
        var visited = Visitor().VisitEachChild(node.AsNode());
        EmitContext().AddEmitHelper(visited, EmitContext().ReadEmitHelpers());
        if (shouldTransformPrivateStaticElementsInFile)
        {
            EmitContext().AddEmitFlags(visited, EFTransformPrivateStaticElements);
            shouldTransformPrivateStaticElementsInFile = false;
        }
        return visited;
    }

    internal Node outerThisVisit(Node n)
    {
        if ((n.SubtreeFacts() & SubtreeContainsLexicalThis) == 0 && n.Kind != Kind.ThisKeyword)
        {
            return n;
        }
        if (n.Kind == Kind.ThisKeyword)
        {
            if (outerThis == null)
            {
                outerThis = Factory().NewUniqueNameEx("_outerThis", new AutoGenerateOptions
                {
                    Flags = GeneratedIdentifierFlags.Optimistic,
                });
            }
            return outerThis;
        }
        return outerThisVisitor.VisitEachChild(n);
    }

    internal bool shouldVisitNode(Node node) =>
        (node.SubtreeFacts() & SubtreeContainsDecorators) != 0 ||
        (classThis != null && (node.SubtreeFacts() & SubtreeContainsLexicalThis) != 0) ||
        (classThis != null && classSuper != null && (node.SubtreeFacts() & SubtreeContainsLexicalSuper) != 0);

    internal Node visit(Node node)
    {
        if (node.Kind == Kind.SourceFile)
        {
            return visitSourceFile(node.AsSourceFile());
        }
        if (!shouldVisitNode(node))
        {
            return node;
        }
        switch (node.Kind)
        {
            case Kind.Decorator:
                // Decorators are elided. In Strada, a separate `modifierVisitor` drops decorators
                // before they reach `visitor` via visitEachChild. Here, `visit` serves as both
                // visitors, so decorators from modifier lists reach it directly.
                return null;
            case Kind.ClassDeclaration:
                return visitClassDeclaration(node.AsClassDeclaration());
            case Kind.ClassExpression:
                return visitClassExpression(node.AsClassExpression());
            case Kind.Constructor:
            case Kind.PropertyDeclaration:
            case Kind.ClassStaticBlockDeclaration:
                Debug.Fail("Not supported outside of a class. Use 'classElementVisitor' instead.");
                return null;
            case Kind.Parameter:
                return visitParameterDeclaration(node.AsParameterDeclaration());
            // Support NamedEvaluation to ensure the correct class name for class expressions.
            case Kind.BinaryExpression:
                return visitBinaryExpression(node, false /*discarded*/);
            case Kind.PropertyAssignment:
            case Kind.VariableDeclaration:
            case Kind.BindingElement:
                return visitNamedEvaluationSite(node, node.Initializer());
            case Kind.ExportAssignment:
                return visitExportAssignment(node);
            case Kind.ThisKeyword:
                return visitThisExpression(node);
            case Kind.ForStatement:
                return visitForStatement(node);
            case Kind.ExpressionStatement:
                return visitExpressionStatement(node);
            case Kind.ParenthesizedExpression:
                return visitParenthesizedExpression(node, false /*discarded*/);
            case Kind.PartiallyEmittedExpression:
                return visitPartiallyEmittedExpression(node, false /*discarded*/);
            case Kind.CallExpression:
                return visitCallExpression(node);
            case Kind.TaggedTemplateExpression:
                return visitTaggedTemplateExpression(node);
            case Kind.PrefixUnaryExpression:
            case Kind.PostfixUnaryExpression:
                return visitPreOrPostfixUnaryExpression(node, false /*discarded*/);
            case Kind.PropertyAccessExpression:
                return visitPropertyAccessExpression(node);
            case Kind.ElementAccessExpression:
                return visitElementAccessExpression(node);
            case Kind.ComputedPropertyName:
                return visitComputedPropertyName(node);
            case Kind.MethodDeclaration:
            case Kind.SetAccessor:
            case Kind.GetAccessor:
            case Kind.FunctionExpression:
            case Kind.FunctionDeclaration:
                enterOther();
                var result = Visitor().VisitEachChild(node);
                exitOther();
                return result;
            default:
                return Visitor().VisitEachChild(node);
        }
    }

    internal Node modifierVisitorVisit(Node node)
    {
        if (node.Kind == Kind.Decorator)
        {
            return null;
        }
        return node;
    }

    internal Node classElementVisitorVisit(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Constructor:
                return visitConstructorDeclaration(node);
            case Kind.MethodDeclaration:
                return visitMethodDeclaration(node);
            case Kind.GetAccessor:
                return visitGetAccessorDeclaration(node);
            case Kind.SetAccessor:
                return visitSetAccessorDeclaration(node);
            case Kind.PropertyDeclaration:
                return visitPropertyDeclaration(node);
            case Kind.ClassStaticBlockDeclaration:
                return visitClassStaticBlockDeclaration(node);
            default:
                return visit(node);
        }
    }

    internal Node discardedValueVisit(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PrefixUnaryExpression:
            case Kind.PostfixUnaryExpression:
                return visitPreOrPostfixUnaryExpression(node, true /*discarded*/);
            case Kind.BinaryExpression:
                return visitBinaryExpression(node, true /*discarded*/);
            case Kind.ParenthesizedExpression:
                return visitParenthesizedExpression(node, true /*discarded*/);
            case Kind.PartiallyEmittedExpression:
                return visitPartiallyEmittedExpression(node, true /*discarded*/);
            default:
                return visit(node);
        }
    }

    internal Node nonConstructorClassElementVisit(Node node)
    {
        if (AstUtil.IsConstructorDeclaration(node))
        {
            return node; // skip constructors in pass 1
        }
        return classElementVisitorVisit(node);
    }

    internal Node constructorClassElementVisit(Node node)
    {
        if (AstUtil.IsConstructorDeclaration(node))
        {
            return classElementVisitorVisit(node);
        }
        return node;
    }

    internal Node exportStrippingModifierVisit(Node node)
    {
        if (node.Kind == Kind.ExportKeyword)
        {
            return null;
        }
        return modifierVisitorVisit(node);
    }
}

public static partial class EsTransformsUtil
{
    internal static string getHelperVariableName(EmitContext ec, Node node)
    {
        var name = node.Name();
        var declarationName = "";
        if (name != null && AstUtil.IsIdentifier(name) && !TransformersUtil.IsGeneratedIdentifier(ec, name))
        {
            declarationName = name.Text();
        }
        else if (name != null && AstUtil.IsPrivateIdentifier(name) && !ec.HasAutoGenerateInfo(name))
        {
            var text = name.Text();
            if (text.Length > 1)
            {
                declarationName = text[1..];
            }
        }
        else if (name != null && AstUtil.IsStringLiteral(name) && ScannerUtil.IsIdentifierText(name.Text(), LanguageVariant.Standard))
        {
            declarationName = name.Text();
        }
        else if (AstUtil.IsClassLike(node))
        {
            declarationName = "class";
        }
        else
        {
            declarationName = "member";
        }

        if (AstUtil.IsGetAccessorDeclaration(node))
        {
            declarationName = "get_" + declarationName;
        }
        if (AstUtil.IsSetAccessorDeclaration(node))
        {
            declarationName = "set_" + declarationName;
        }
        if (name != null && AstUtil.IsPrivateIdentifier(name))
        {
            declarationName = "private_" + declarationName;
        }
        if (AstUtil.IsStatic(node))
        {
            declarationName = "static_" + declarationName;
        }
        return "_" + declarationName;
    }
}

internal sealed partial class esDecoratorTransformer
{
    internal Node createHelperVariable(Node node, string suffix) =>
        Factory().NewUniqueNameEx(
            getHelperVariableName(EmitContext(), node) + "_" + suffix,
            new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.ReservedInNestedScopes });

    internal Node createLet(Node name, Node initializer) =>
        Factory().NewVariableStatement(
            null,
            Factory().NewVariableDeclarationList(
                Factory().NewNodeList([
                    Factory().NewVariableDeclaration(name, null, null, initializer),
                ]),
                NodeFlags.Let));

    internal classInfo createClassInfo(Node node)
    {
        var f = Factory();
        var ci = new classInfo
        {
            @class = node,
            metadataReference = f.NewUniqueNameEx("_metadata", new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel,
            }),
        };

        // Before visiting we perform a first pass to collect information we'll need
        // as we descend.

        // If the class itself is decorated, create a _classThis binding
        if (AstUtil.NodeIsDecorated(false, node, null, null))
        {
            var needsUniqueClassThis = false;
            foreach (var member in node.Members())
            {
                if ((AstUtil.IsPrivateIdentifierClassElementDeclaration(member) || AstUtil.IsAutoAccessorPropertyDeclaration(member)) && AstUtil.HasStaticModifier(member))
                {
                    needsUniqueClassThis = true;
                    break;
                }
            }
            // We do not mark _classThis as FileLevel if it may be reused by class private fields, which requires the
            // ability access the captured `_classThis` of outer scopes.
            var flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel;
            if (needsUniqueClassThis)
            {
                flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.ReservedInNestedScopes;
            }
            ci.classThis = f.NewUniqueNameEx("_classThis", new AutoGenerateOptions { Flags = flags });
        }

        foreach (var member in node.Members())
        {
            if (AstUtil.IsMethodOrAccessor(member) && AstUtil.NodeOrChildIsDecorated(false, member, node, null))
            {
                if (AstUtil.HasStaticModifier(member))
                {
                    if (ci.staticMethodExtraInitializersName == null)
                    {
                        ci.staticMethodExtraInitializersName = f.NewUniqueNameEx("_staticExtraInitializers", new AutoGenerateOptions
                        {
                            Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel,
                        });
                        Node renamedClassThis;
                        if (ci.classThis != null)
                        {
                            renamedClassThis = ci.classThis;
                        }
                        else
                        {
                            renamedClassThis = f.NewThisExpression();
                        }
                        var initializer = f.NewRunInitializersHelper(renamedClassThis, ci.staticMethodExtraInitializersName, null);
                        var nameRange = node.Name();
                        if (nameRange != null)
                        {
                            EmitContext().SetSourceMapRange(initializer, nameRange.Loc);
                        }
                        else
                        {
                            EmitContext().SetSourceMapRange(initializer, TransformersUtil.MoveRangePastDecorators(node));
                        }
                        ci.pendingStaticInitializers ??= new List<Node>();
                        ci.pendingStaticInitializers.Add(initializer);
                    }
                }
                else
                {
                    if (ci.instanceMethodExtraInitializersName == null)
                    {
                        ci.instanceMethodExtraInitializersName = f.NewUniqueNameEx("_instanceExtraInitializers", new AutoGenerateOptions
                        {
                            Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel,
                        });
                        var initializer = f.NewRunInitializersHelper(f.NewThisExpression(), ci.instanceMethodExtraInitializersName, null);
                        var nameRange = node.Name();
                        if (nameRange != null)
                        {
                            EmitContext().SetSourceMapRange(initializer, nameRange.Loc);
                        }
                        else
                        {
                            EmitContext().SetSourceMapRange(initializer, TransformersUtil.MoveRangePastDecorators(node));
                        }
                        ci.pendingInstanceInitializers ??= new List<Node>();
                        ci.pendingInstanceInitializers.Add(initializer);
                    }
                }
            }

            if (AstUtil.IsClassStaticBlockDeclaration(member))
            {
                if (!isClassNamedEvaluationHelperBlock(EmitContext(), member))
                {
                    ci.hasStaticInitializers = true;
                }
            }
            else if (AstUtil.IsPropertyDeclaration(member))
            {
                if (AstUtil.HasStaticModifier(member))
                {
                    ci.hasStaticInitializers = ci.hasStaticInitializers || member.Initializer() != null || AstUtil.HasDecorators(member);
                }
                else
                {
                    ci.hasNonAmbientInstanceFields = ci.hasNonAmbientInstanceFields || !AstUtil.HasSyntacticModifier(member, ModifierFlags.Ambient);
                }
            }

            if ((AstUtil.IsPrivateIdentifierClassElementDeclaration(member) || AstUtil.IsAutoAccessorPropertyDeclaration(member)) && AstUtil.HasStaticModifier(member))
            {
                ci.hasStaticPrivateClassElements = true;
            }

            // exit early if possible
            if (ci.staticMethodExtraInitializersName != null &&
                ci.instanceMethodExtraInitializersName != null &&
                ci.hasStaticInitializers &&
                ci.hasNonAmbientInstanceFields &&
                ci.hasStaticPrivateClassElements)
            {
                break;
            }
        }

        return ci;
    }

    internal Node transformClassLike(Node node)
    {
        var f = Factory();
        var ec = EmitContext();

        ec.StartVariableEnvironment();

        // When a class has class decorators we end up transforming it into a statement that would otherwise give it an
        // assigned name. If the class doesn't have an assigned name, we'll give it an assigned name of `""`.
        if (!classHasDeclaredOrExplicitlyAssignedName(ec, node) && AstUtil.ClassOrConstructorParameterIsDecorated(false, node))
        {
            node = injectClassNamedEvaluationHelperBlockIfMissing(ec, node, f.NewStringLiteral("", 0), null);
        }

        var classReference = f.GetLocalNameEx(node, new AssignedNameOptions());
        var ci = createClassInfo(node);
        var classDefinitionStatements = new List<Node>();
        var leadingBlockStatements = new List<Node>();
        var trailingBlockStatements = new List<Node>();
        Node syntheticConstructor = null;
        NodeList heritageClauses = null;
        var shouldTransformPrivateStaticElementsInClass = false;

        // 1. Class decorators are evaluated outside the private name scope of the class.
        //
        // - Since class decorators don't have privileged access to private names defined inside the class,
        //   they must be evaluated outside of the class body.
        // - Since a class decorator can replace the class constructor, we must define a variable to keep track
        //   of the mutated class.
        // - Since a class decorator can add extra initializers, we must define a variable to keep track of
        //   extra initializers.
        var classDecorators = transformAllDecoratorsOfDeclaration(node.Decorators());
        if (classDecorators != null && classDecorators.Length > 0)
        {
            Debug.Assert(ci.classThis != null);

            ci.classDecoratorsName = f.NewUniqueNameEx("_classDecorators", new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel,
            });
            ci.classDescriptorName = f.NewUniqueNameEx("_classDescriptor", new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel,
            });
            ci.classExtraInitializersName = f.NewUniqueNameEx("_classExtraInitializers", new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel,
            });

            var decoratorsArray = f.NewArrayLiteralExpression(
                f.NewNodeList(classDecorators),
                false);
            classDefinitionStatements.Add(createLet(ci.classDecoratorsName, decoratorsArray));
            classDefinitionStatements.Add(createLet(ci.classDescriptorName, null));
            classDefinitionStatements.Add(createLet(ci.classExtraInitializersName, f.NewArrayLiteralExpression(f.NewNodeList(null), false)));
            classDefinitionStatements.Add(createLet(ci.classThis, null));

            if (classDecorators.Length > 0 && ci.hasStaticPrivateClassElements)
            {
                shouldTransformPrivateStaticElementsInClass = true;
                shouldTransformPrivateStaticElementsInFile = true;
            }
        }

        // 2. ClassHeritage clause is evaluated outside of the private name scope of the class.
        var extendsClause = AstUtil.GetHeritageClause(node, Kind.ExtendsKeyword);
        Node extendsElement = null;
        if (extendsClause != null)
        {
            var hc = extendsClause.AsHeritageClause();
            if (hc.Types != null && hc.Types.Nodes.Length > 0)
            {
                extendsElement = hc.Types.Nodes[0];
            }
        }
        Node extendsExpression = null;
        if (extendsElement != null)
        {
            extendsExpression = Visitor().VisitNode(extendsElement.AsExpressionWithTypeArguments().Expression);
        }

        if (extendsExpression != null)
        {
            // Rewrite `super` in static initializers so that we can use the correct `this`.
            ci.classSuper = f.NewUniqueNameEx("_classSuper", new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel,
            });

            // Ensure we do not give the class or function an assigned name due to the variable by prefixing it
            // with `0, `.
            var unwrapped = AstUtil.SkipOuterExpressions(extendsExpression, OuterExpressionKinds.OEKAll);
            var safeExtendsExpression = extendsExpression;
            if ((AstUtil.IsClassExpression(unwrapped) && unwrapped.Name() == null) ||
                (AstUtil.IsFunctionExpression(unwrapped) && unwrapped.Name() == null) ||
                AstUtil.IsArrowFunction(unwrapped))
            {
                safeExtendsExpression = f.NewCommaExpression(
                    f.NewNumericLiteral("0", 0),
                    extendsExpression);
            }
            classDefinitionStatements.Add(createLet(ci.classSuper, safeExtendsExpression));

            var updatedExtendsElement = f.UpdateExpressionWithTypeArguments(extendsElement.AsExpressionWithTypeArguments(), ci.classSuper, null);
            var hc = extendsClause.AsHeritageClause();
            var updatedExtendsClause = f.UpdateHeritageClause(hc, hc.Token, f.NewNodeList([updatedExtendsElement]));
            heritageClauses = f.NewNodeList([updatedExtendsClause]);
        }

        Node renamedClassThis;
        if (ci.classThis != null)
        {
            renamedClassThis = ci.classThis;
        }
        else
        {
            renamedClassThis = f.NewThisExpression();
        }

        // 3. The name of the class is assigned.
        //
        // If the class did not have a name, the caller should have performed injectClassNamedEvaluationHelperBlockIfMissing
        // prior to calling this function if a name was needed.

        // 4. For each member:
        //    a. Member Decorators are evaluated
        //    b. Computed Property Name is evaluated, if present
        //
        // We visit members in two passes:
        // - The first pass visits methods, accessors, and fields to collect decorators and computed property names.
        // - The second pass visits the constructor to add instance initializers.
        //
        // NOTE: If there are no constructors, but there are instance initializers, a synthetic constructor is added.
        enterClass(ci);

        leadingBlockStatements.Add(createMetadata(ci.metadataReference, ci.classSuper));

        // Since the constructor can appear anywhere in the class body and its transform depends on other class elements,
        // we must first visit all non-constructor members, then visit the constructor, all while maintaining document order.
        var members = nonConstructorClassElementVisitor.VisitNodes(node.MemberList());
        members = constructorClassElementVisitor.VisitNodes(members);

        // Handle pending expressions (computed property names and decorator evaluations)
        if (pendingExpressions != null && pendingExpressions.Count > 0)
        {
            // If a pending expression contains a lexical `this`, we'll need to capture the lexical `this` of the
            // container and transform it in the expression. This ensures we use the correct `this` in the resulting
            // class `static` block. We don't use substitution here because the size of the tree we are visiting
            // is likely to be small and doesn't justify the complexity of introducing substitution.
            outerThis = null;
            foreach (var expr0 in pendingExpressions)
            {
                var expr = expr0;
                // If a pending expression contains lexical `this`, capture it
                if ((expr.SubtreeFacts() & SubtreeContainsLexicalThis) != 0)
                {
                    expr = outerThisVisitor.VisitNode(expr);
                }
                var statement = f.NewExpressionStatement(expr);
                leadingBlockStatements.Add(statement);
            }
            if (outerThis != null)
            {
                classDefinitionStatements.Insert(0, createLet(outerThis, f.NewThisExpression()));
            }
            pendingExpressions = null;
        }
        exitClass();

        // If there are instance initializers but no constructor, synthesize one
        if (ci.pendingInstanceInitializers != null && ci.pendingInstanceInitializers.Count > 0 && AstUtil.GetFirstConstructorWithBody(node) == null)
        {
            var initializerStatements = prepareConstructor(ci);
            if (initializerStatements != null && initializerStatements.Count > 0)
            {
                var isDerivedClass = extendsElement != null && AstUtil.SkipOuterExpressions(extendsElement.AsExpressionWithTypeArguments().Expression, OuterExpressionKinds.OEKAll).Kind != Kind.NullKeyword;
                var constructorStatements = new List<Node>();
                if (isDerivedClass)
                {
                    var spreadArguments = f.NewSpreadElement(f.NewIdentifier("arguments"));
                    var superCall = f.NewCallExpression(f.NewKeywordExpression(Kind.SuperKeyword), null, null, f.NewNodeList([spreadArguments]), NodeFlags.None);
                    constructorStatements.Add(f.NewExpressionStatement(superCall));
                }
                constructorStatements.AddRange(initializerStatements);
                var constructorBody = f.NewBlock(f.NewNodeList(constructorStatements.ToArray()), true);
                syntheticConstructor = f.NewConstructorDeclaration(null, null, f.NewNodeList(null), null, null, constructorBody);
            }
        }

        // Used in class definition steps 5,7,11
        if (ci.staticMethodExtraInitializersName != null)
        {
            classDefinitionStatements.Add(createLet(ci.staticMethodExtraInitializersName, f.NewArrayLiteralExpression(f.NewNodeList(null), false)));
        }

        // Used in class definition steps 6,8, and construction
        if (ci.instanceMethodExtraInitializersName != null)
        {
            classDefinitionStatements.Add(createLet(ci.instanceMethodExtraInitializersName, f.NewArrayLiteralExpression(f.NewNodeList(null), false)));
        }

        // Used in class definition steps 7, 8, 12, and construction.
        // Emit member info variable declarations; the reference implementation emits static member vars first, then non-static.
        if (ci.memberInfos.Size() > 0)
        {
            classDefinitionStatements.AddRange(emitMemberInfoDeclarations(ci, true /*isStatic*/));
            classDefinitionStatements.AddRange(emitMemberInfoDeclarations(ci, false /*isStatic*/));
        }

        // 5. Static non-field element decorators are applied
        if (ci.staticNonFieldDecorationStatements != null)
        {
            leadingBlockStatements.AddRange(ci.staticNonFieldDecorationStatements);
        }

        // 6. Non-static non-field element decorators are applied
        if (ci.nonStaticNonFieldDecorationStatements != null)
        {
            leadingBlockStatements.AddRange(ci.nonStaticNonFieldDecorationStatements);
        }

        // 7. Static field element decorators are applied
        if (ci.staticFieldDecorationStatements != null)
        {
            leadingBlockStatements.AddRange(ci.staticFieldDecorationStatements);
        }

        // 8. Non-static field element decorators are applied
        if (ci.nonStaticFieldDecorationStatements != null)
        {
            leadingBlockStatements.AddRange(ci.nonStaticFieldDecorationStatements);
        }

        // 9. Class decorators are applied
        // 10. Class binding is initialized
        //
        // produces:
        //   __esDecorate(null, _classDescriptor = { value: this }, _classDecorators, { kind: "class", name: this.name, metadata }, null, _classExtraInitializers);
        if (ci.classDescriptorName != null && ci.classDecoratorsName != null && ci.classExtraInitializersName != null && ci.classThis != null)
        {
            var valueProperty = f.NewPropertyAssignment(null, f.NewIdentifier("value"), null, null, renamedClassThis);
            var classDescriptor = f.NewObjectLiteralExpression(f.NewNodeList([valueProperty]), false);
            var classDescriptorAssignment = f.NewAssignmentExpression(ci.classDescriptorName, classDescriptor);
            var classNameReference = f.NewPropertyAccessExpression(renamedClassThis, null, f.NewIdentifier("name"), NodeFlags.None);

            var contextObj = f.NewESDecorateClassContextObject(classNameReference, ci.metadataReference);

            var esDecorateHelper = f.NewESDecorateHelper(
                f.NewToken(Kind.NullKeyword),
                classDescriptorAssignment,
                ci.classDecoratorsName,
                contextObj,
                f.NewToken(Kind.NullKeyword),
                ci.classExtraInitializersName);
            var esDecorateStatement = f.NewExpressionStatement(esDecorateHelper);
            ec.SetSourceMapRange(esDecorateStatement, TransformersUtil.MoveRangePastDecorators(node));
            leadingBlockStatements.Add(esDecorateStatement);

            // produces:
            //   C = _classThis = _classDescriptor.value;
            var classDescriptorValueRef = f.NewPropertyAccessExpression(ci.classDescriptorName, null, f.NewIdentifier("value"), NodeFlags.None);
            var classThisAssignment = f.NewAssignmentExpression(ci.classThis, classDescriptorValueRef);
            var classReferenceAssignment = f.NewAssignmentExpression(classReference, classThisAssignment);
            leadingBlockStatements.Add(f.NewExpressionStatement(classReferenceAssignment));
        }

        // produces:
        //   if (metadata) Object.defineProperty(C, Symbol.metadata, { configurable: true, writable: true, value: metadata });
        leadingBlockStatements.Add(createSymbolMetadata(renamedClassThis, ci.metadataReference));

        // 11. Static extra initializers
        // 12. Static fields are initialized
        if (ci.pendingStaticInitializers != null && ci.pendingStaticInitializers.Count > 0)
        {
            foreach (var initializer in ci.pendingStaticInitializers)
            {
                var initializerStatement = f.NewExpressionStatement(initializer);
                ec.SetSourceMapRange(initializerStatement, ec.SourceMapRange(initializer));
                trailingBlockStatements.Add(initializerStatement);
            }
            ci.pendingStaticInitializers = null;
        }

        // 13. Class extra initializers
        if (ci.classExtraInitializersName != null)
        {
            var runClassInitializersHelper = f.NewRunInitializersHelper(renamedClassThis, ci.classExtraInitializersName, null);
            var runClassInitializersStatement = f.NewExpressionStatement(runClassInitializersHelper);
            if (node.Name() != null)
            {
                ec.SetSourceMapRange(runClassInitializersStatement, node.Name().Loc);
            }
            else
            {
                ec.SetSourceMapRange(runClassInitializersStatement, TransformersUtil.MoveRangePastDecorators(node));
            }
            trailingBlockStatements.Add(runClassInitializersStatement);
        }

        // If there are no other static initializers to run, combine the leading and trailing block statements
        if (leadingBlockStatements.Count > 0 && trailingBlockStatements.Count > 0 && !ci.hasStaticInitializers)
        {
            leadingBlockStatements.AddRange(trailingBlockStatements);
            trailingBlockStatements.Clear();
        }

        // prepare a leading `static {}` block, if necessary
        //
        // produces:
        //   class C {
        //       static { ... }
        //       ...
        //   }
        Node leadingStaticBlock = null;
        if (leadingBlockStatements.Count > 0)
        {
            leadingStaticBlock = f.NewClassStaticBlockDeclaration(
                null,
                f.NewBlock(f.NewNodeList(leadingBlockStatements.ToArray()), true));
        }

        if (leadingStaticBlock != null && shouldTransformPrivateStaticElementsInClass)
        {
            // We use EFTransformPrivateStaticElements as a marker on a class static block
            // to inform the classFields transform that it shouldn't rename `this` to `_classThis` in the
            // transformed class static block.
            ec.SetEmitFlags(leadingStaticBlock, EFTransformPrivateStaticElements);
        }

        // prepare a trailing `static {}` block, if necessary
        //
        // produces:
        //   class C {
        //       ...
        //       static { ... }
        //   }
        Node trailingStaticBlock = null;
        if (trailingBlockStatements.Count > 0)
        {
            trailingStaticBlock = f.NewClassStaticBlockDeclaration(
                null,
                f.NewBlock(f.NewNodeList(trailingBlockStatements.ToArray()), true));
        }

        // Assemble new members list
        if (leadingStaticBlock != null || syntheticConstructor != null || trailingStaticBlock != null)
        {
            var newMembers = new List<Node>(members.Nodes.Length + 3);

            // Find the existing NamedEvaluation helper block index
            var existingNamedEvaluationHelperBlockIndex = -1;
            for (var i = 0; i < members.Nodes.Length; i++)
            {
                if (isClassNamedEvaluationHelperBlock(ec, members.Nodes[i]))
                {
                    existingNamedEvaluationHelperBlockIndex = i;
                    break;
                }
            }

            // add the leading `static {}` block
            if (leadingStaticBlock != null)
            {
                // add the `static {}` block after any existing NamedEvaluation helper block, if one exists.
                newMembers.AddRange(members.Nodes.AsSpan().Slice(0, existingNamedEvaluationHelperBlockIndex + 1));
                newMembers.Add(leadingStaticBlock);
                newMembers.AddRange(members.Nodes.AsSpan().Slice(existingNamedEvaluationHelperBlockIndex + 1));
            }
            else
            {
                newMembers.AddRange(members.Nodes);
            }

            // append the synthetic constructor, if necessary
            if (syntheticConstructor != null)
            {
                newMembers.Add(syntheticConstructor);
            }

            // append a trailing `static {}` block, if necessary
            if (trailingStaticBlock != null)
            {
                newMembers.Add(trailingStaticBlock);
            }

            var membersList = f.NewNodeList(newMembers.ToArray());
            membersList.Loc = members.Loc;
            members = membersList;
        }

        var lexicalEnvironment = ec.EndVariableEnvironment();

        Node classExpression;
        if (classDecorators != null && classDecorators.Length > 0)
        {
            classExpression = f.NewClassExpression(null, null, null, heritageClauses, members);
            ec.SetOriginal(classExpression, node);
            if (ci.classThis != null)
            {
                classExpression = injectClassThisAssignmentIfMissing(ec, f, classExpression, ci.classThis);
            }

            // We use `var` instead of `let` so we can leverage NamedEvaluation to define the class name
            // and still be able to ensure it is initialized prior to any use in `static {}`.

            // produces:
            //   (() => {
            //       let _classDecorators = [...];
            //       let _classDescriptor;
            //       let _classExtraInitializers = [];
            //       let _classThis;
            //       ...
            //       var C = class {
            //           static {
            //               __esDecorate(null, _classDescriptor = { value: this }, _classDecorators, ...);
            //               C = _classThis = _classDescriptor.value;
            //           }
            //           static x = 1;
            //           static y = C.x; // `C` will already be defined here.
            //           static { ... }
            //       };
            //       return C;
            //   })();

            var classReferenceDeclaration = f.NewVariableDeclaration(classReference, null, null, classExpression);
            var classReferenceVarDeclList = f.NewVariableDeclarationList(f.NewNodeList([classReferenceDeclaration]), NodeFlags.None);
            Node returnExpr;
            if (ci.classThis != null)
            {
                returnExpr = f.NewAssignmentExpression(classReference, ci.classThis);
            }
            else
            {
                returnExpr = classReference;
            }
            classDefinitionStatements.Add(f.NewVariableStatement(null, classReferenceVarDeclList));
            classDefinitionStatements.Add(f.NewReturnStatement(returnExpr));
        }
        else
        {
            // produces:
            //   return <classExpression>;
            classExpression = f.NewClassExpression(null, node.Name(), null, heritageClauses, members);
            ec.SetOriginal(classExpression, node);
            classDefinitionStatements.Add(f.NewReturnStatement(classExpression));
        }

        if (shouldTransformPrivateStaticElementsInClass)
        {
            ec.AddEmitFlags(classExpression, EFTransformPrivateStaticElements);
            foreach (var member in classExpression.Members())
            {
                if ((AstUtil.IsPrivateIdentifierClassElementDeclaration(member) || AstUtil.IsAutoAccessorPropertyDeclaration(member)) && AstUtil.HasStaticModifier(member))
                {
                    ec.AddEmitFlags(member, EFTransformPrivateStaticElements);
                }
            }
        }

        var mergedStatements = ec.MergeEnvironment(classDefinitionStatements.ToArray(), lexicalEnvironment);
        return f.NewImmediatelyInvokedArrowFunction(mergedStatements);
    }

    /// <summary>Generates let declarations for member decorator info variables, filtered by static/non-static.</summary>
    internal List<Node> emitMemberInfoDeclarations(classInfo ci, bool isStatic)
    {
        var f = Factory();
        var stmts = new List<Node>();
        foreach (var (member, mi) in ci.memberInfos.Entries())
        {
            if (AstUtil.IsStatic(member) != isStatic)
            {
                continue;
            }
            stmts.Add(createLet(mi.memberDecoratorsName, null));
            if (mi.memberInitializersName != null)
            {
                stmts.Add(createLet(mi.memberInitializersName, f.NewArrayLiteralExpression(f.NewNodeList(null), false)));
            }
            if (mi.memberExtraInitializersName != null)
            {
                stmts.Add(createLet(mi.memberExtraInitializersName, f.NewArrayLiteralExpression(f.NewNodeList(null), false)));
            }
            if (mi.memberDescriptorName != null)
            {
                stmts.Add(createLet(mi.memberDescriptorName, null));
            }
        }
        return stmts;
    }
}

public static partial class EsTransformsUtil
{
    internal static bool isDecoratedClassLike(Node node) =>
        AstUtil.ClassOrConstructorParameterIsDecorated(false, node) ||
        AstUtil.ChildIsDecorated(false, node, null);
}

internal sealed partial class esDecoratorTransformer
{
    internal Node visitClassDeclaration(ClassDeclaration node)
    {
        if (isDecoratedClassLike(node.AsNode()))
        {
            var f = Factory();
            var ec = EmitContext();
            var statements = new List<Node>();

            var originalClass = ec.MostOriginal(node.AsNode());
            if (!AstUtil.IsClassLike(originalClass))
            {
                originalClass = node.AsNode();
            }
            Node className;
            if (originalClass.Name() != null)
            {
                className = f.NewStringLiteralFromNode(originalClass.Name());
            }
            else
            {
                className = f.NewStringLiteral("default", 0);
            }

            var isExport = AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export);
            var isDefault = AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Default);

            var classNode = node.AsNode();
            if (node.Name() == null)
            {
                classNode = injectClassNamedEvaluationHelperBlockIfMissing(ec, classNode, className, null);
            }

            if (isExport && isDefault)
            {
                var iife = transformClassLike(classNode);
                if (classNode.Name() != null)
                {
                    // produces:
                    //   let C = (() => { ... })();
                    //   export default C;
                    var varDecl = f.NewVariableDeclaration(f.GetLocalName(classNode), null, null, iife);
                    ec.SetOriginal(varDecl, classNode);
                    var varDecls = f.NewVariableDeclarationList(f.NewNodeList([varDecl]), NodeFlags.Let);
                    var varStatement = f.NewVariableStatement(null, varDecls);
                    statements.Add(varStatement);

                    var exportStatement = f.NewExportDefault(f.GetDeclarationName(classNode));
                    ec.SetOriginal(exportStatement, classNode);
                    ec.AssignCommentRange(exportStatement, classNode);
                    ec.SetSourceMapRange(exportStatement, TransformersUtil.MoveRangePastDecorators(classNode));
                    statements.Add(exportStatement);
                }
                else
                {
                    // produces:
                    //   export default (() => { ... })();
                    var exportStatement = f.NewExportDefault(iife);
                    ec.SetOriginal(exportStatement, classNode);
                    ec.AssignCommentRange(exportStatement, classNode);
                    ec.SetSourceMapRange(exportStatement, TransformersUtil.MoveRangePastDecorators(classNode));
                    statements.Add(exportStatement);
                }
            }
            else
            {
                Debug.Assert(classNode.Name() != null, "A class declaration that is not a default export must have a name.");
                // produces:
                //   let C = (() => { ... })();
                var iife = transformClassLike(classNode);
                var modifiers1 = exportStrippingModifierVisitor.VisitModifiers(classNode.Modifiers());

                var declName = f.GetLocalNameEx(classNode, new AssignedNameOptions { AllowSourceMaps = true });
                var varDecl = f.NewVariableDeclaration(declName, null, null, iife);
                ec.SetOriginal(varDecl, classNode);
                var varDecls = f.NewVariableDeclarationList(f.NewNodeList([varDecl]), NodeFlags.Let);
                var varStatement = f.NewVariableStatement(modifiers1, varDecls);
                ec.SetOriginal(varStatement, classNode);
                ec.AssignCommentRange(varStatement, classNode);
                statements.Add(varStatement);

                if (isExport)
                {
                    // produces:
                    //   export { C };
                    var exportStatement = f.NewExternalModuleExport(declName);
                    ec.SetOriginal(exportStatement, classNode);
                    statements.Add(exportStatement);
                }
            }

            return TransformersUtil.SingleOrMany(statements.ToArray(), f);
        }

        // Non-decorated class
        var modifiers = modifierVisitor.VisitModifiers(node.Modifiers());
        var heritageClauses = Visitor().VisitNodes(node.HeritageClauses);
        enterClass(null);
        var members = classElementVisitor.VisitNodes(node.Members);
        exitClass();
        return Factory().UpdateClassDeclaration(node, modifiers, node.Name(), null, heritageClauses, members);
    }

    internal Node visitClassExpression(ClassExpression node)
    {
        if (isDecoratedClassLike(node.AsNode()))
        {
            var iife = transformClassLike(node.AsNode());
            EmitContext().SetOriginal(iife, node.AsNode());
            return iife;
        }

        var modifiers = modifierVisitor.VisitModifiers(node.Modifiers());
        var heritageClauses = Visitor().VisitNodes(node.HeritageClauses);
        enterClass(null);
        var members = classElementVisitor.VisitNodes(node.Members);
        exitClass();
        return Factory().UpdateClassExpression(node, modifiers, node.Name(), null, heritageClauses, members);
    }

    internal List<Node> prepareConstructor(classInfo ci)
    {
        // Decorated instance members can add "extra" initializers to the instance. If a class contains any instance
        // fields, we'll inject the `__runInitializers()` call for these extra initializers into the initializer of
        // the first class member that will be initialized. However, if the class does not contain any fields that
        // we can piggyback on, we need to synthesize a `__runInitializers()` call in the constructor instead.
        if (ci.pendingInstanceInitializers == null || ci.pendingInstanceInitializers.Count == 0)
        {
            return null;
        }
        var f = Factory();
        var statements = new List<Node>
        {
            f.NewExpressionStatement(f.InlineExpressions(ci.pendingInstanceInitializers.ToArray())),
        };
        ci.pendingInstanceInitializers = null;
        return statements;
    }

    internal List<Node> transformConstructorBodyWorker(List<Node> statementsOut, NodeSlice statementsIn, int statementOffset, int[] superPath, int superPathDepth, List<Node> initializerStatements)
    {
        statementsOut ??= new List<Node>();
        var superStatementIndex = superPath[superPathDepth];
        // Visit statements before super
        if (superStatementIndex > statementOffset)
        {
            foreach (var s in statementsIn.AsSpan().Slice(statementOffset, superStatementIndex - statementOffset))
            {
                statementsOut.Add(Visitor().VisitNode(s));
            }
        }

        var superStatement = statementsIn[superStatementIndex];
        if (AstUtil.IsTryStatement(superStatement))
        {
            // Recurse into try block
            var tryBlockNode = superStatement.AsTryStatement().TryBlock;
            var tryBlock = tryBlockNode.AsBlock();
            var tryBlockStatements = transformConstructorBodyWorker(null, tryBlock.Statements.Nodes, 0, superPath, superPathDepth + 1, initializerStatements);

            var newTryBlock = Factory().NewBlock(Factory().NewNodeList(tryBlockStatements.ToArray()), true);
            // Use the original try block's range even though the statements may differ due to
            // injected initializer statements. This preserves source map fidelity for the enclosing
            // try statement.
            newTryBlock.Loc = tryBlockNode.Loc;

            Node catchClause = null;
            if (superStatement.AsTryStatement().CatchClause != null)
            {
                catchClause = Visitor().VisitNode(superStatement.AsTryStatement().CatchClause);
            }
            Node finallyBlock = null;
            if (superStatement.AsTryStatement().FinallyBlock != null)
            {
                finallyBlock = Visitor().VisitNode(superStatement.AsTryStatement().FinallyBlock);
            }
            var updated = Factory().UpdateTryStatement(superStatement.AsTryStatement(), newTryBlock, catchClause, finallyBlock);
            statementsOut.Add(updated);
        }
        else
        {
            statementsOut.Add(Visitor().VisitNode(superStatement));
            statementsOut.AddRange(initializerStatements);
        }

        // Visit statements after super
        if (superStatementIndex + 1 < statementsIn.Length)
        {
            foreach (var s in statementsIn.AsSpan().Slice(superStatementIndex + 1))
            {
                statementsOut.Add(Visitor().VisitNode(s));
            }
        }
        return statementsOut;
    }

    internal Node visitConstructorDeclaration(Node node)
    {
        enterClassElement(node);
        var modifiers = modifierVisitor.VisitModifiers(node.Modifiers());
        var parameters = Visitor().VisitNodes(node.ParameterList());

        Node body = null;
        var ctor = node.AsConstructorDeclaration();
        if (ctor.Body != null && classInfoStack != null)
        {
            // If there are instance extra initializers we need to add them to the body along with any
            // field initializers
            var initializerStatements = prepareConstructor(classInfoStack);
            if (initializerStatements != null && initializerStatements.Count > 0)
            {
                var stmts = new List<Node>();
                var (prologue, rest) = Factory().SplitStandardPrologue(ctor.Body.AsBlock().Statements.Nodes);
                stmts.AddRange(prologue);

                var superStatementIndices = TransformersUtil.FindSuperStatementIndexPath(rest, 0);
                if (superStatementIndices != null && superStatementIndices.Length > 0)
                {
                    stmts = transformConstructorBodyWorker(stmts, rest, 0, superStatementIndices, 0, initializerStatements);
                }
                else
                {
                    stmts.AddRange(initializerStatements);
                    var (visited, _) = Visitor().VisitSlice(rest);
                    if (visited != null) // Go: `rest` is nil when the body holds only prologue directives
                    {
                        stmts.AddRange(visited);
                    }
                }

                body = Factory().NewBlock(Factory().NewNodeList(stmts.ToArray()), true);
                EmitContext().SetOriginal(body, ctor.Body.AsNode());
                body.Loc = ctor.Body.Loc;
            }
        }

        if (body == null)
        {
            body = Visitor().VisitNode(ctor.Body);
        }
        exitClassElement();
        return Factory().UpdateConstructorDeclaration(ctor, modifiers, null, parameters, null, null, body);
    }

    internal Node finishClassElement(Node updated, Node original)
    {
        if (updated != original)
        {
            // While we emit the source map for the node after skipping decorators and modifiers,
            // we need to emit the comments for the original range.
            EmitContext().AssignCommentRange(updated, original);
            EmitContext().SetSourceMapRange(updated, TransformersUtil.MoveRangePastDecorators(original));
        }
        return updated;
    }
}

internal struct partialResult
{
    internal ModifierList modifiers;
    internal Node referencedName;
    internal Node name;
    internal Node initializersName;
    internal Node extraInitializersName;
    internal Node descriptorName;
    internal Node thisArg;
}

/// <summary>Go: <c>type createDescriptorFunc func(member *ast.Node, modifiers *ast.ModifierList) *ast.Expression</c>.</summary>
internal delegate Node createDescriptorFunc(Node member, ModifierList modifiers);

internal sealed partial class esDecoratorTransformer
{
    internal partialResult partialTransformClassElement(Node member, classInfo ci, createDescriptorFunc createDescriptor)
    {
        var f = Factory();
        var ec = EmitContext();

        if (ci == null)
        {
            var modifiers1 = modifierVisitor.VisitModifiers(member.Modifiers());
            enterName();
            var name = visitPropertyName(member.Name());
            exitName();
            return new partialResult { modifiers = modifiers1, name = name };
        }

        // Member decorators require privileged access to private names. However, computed property
        // evaluation occurs interspersed with decorator evaluation. This means that if we encounter
        // a computed property name we must inline decorator evaluation.

        // Collect decorators for this member. Decorator expressions evaluate outside the class body,
        // so `this` should NOT be replaced with `_classThis`.
        var savedClassThis = classThis;
        classThis = null;
        var memberDecorators = transformAllDecoratorsOfDeclaration(member.Decorators());
        classThis = savedClassThis;
        var modifiers = modifierVisitor.VisitModifiers(member.Modifiers());

        var result = new partialResult();
        result.modifiers = modifiers;

        if (memberDecorators != null && memberDecorators.Length > 0)
        {
            var memberDecoratorsName = createHelperVariable(member, "decorators");
            var memberDecoratorsArray = f.NewArrayLiteralExpression(
                f.NewNodeList(memberDecorators),
                false);
            var memberDecoratorsAssignment = f.NewAssignmentExpression(memberDecoratorsName, memberDecoratorsArray);
            var mi = new memberInfo { memberDecoratorsName = memberDecoratorsName };
            ci.memberInfos.Set(member, mi);
            pendingExpressions ??= new List<Node>();
            pendingExpressions.Add(memberDecoratorsAssignment);

            // 5. Static non-field (method/getter/setter/auto-accessor) element decorators are applied
            // 6. Non-static non-field (method/getter/setter/auto-accessor) element decorators are applied
            // 7. Static field (excl. auto-accessor) element decorators are applied
            // 8. Non-static field (excl. auto-accessor) element decorators are applied

            // Determine decorator kind
            string kind = null;
            if (AstUtil.IsGetAccessorDeclaration(member))
            {
                kind = "getter";
            }
            else if (AstUtil.IsSetAccessorDeclaration(member))
            {
                kind = "setter";
            }
            else if (AstUtil.IsMethodDeclaration(member))
            {
                kind = "method";
            }
            else if (AstUtil.IsAutoAccessorPropertyDeclaration(member))
            {
                kind = "accessor";
            }
            else if (AstUtil.IsPropertyDeclaration(member))
            {
                kind = "field";
            }
            else
            {
                Debug.Fail("Unexpected class element kind.");
            }

            // Determine the property name for the context
            var propertyNameComputed = false;
            Node propertyNameExpr = null;
            if (member.Name() != null && (AstUtil.IsIdentifier(member.Name()) || AstUtil.IsPrivateIdentifier(member.Name())))
            {
                propertyNameComputed = false;
                propertyNameExpr = member.Name();
            }
            else if (member.Name() != null && AstUtil.IsPropertyNameLiteral(member.Name()))
            {
                propertyNameComputed = true;
                propertyNameExpr = f.NewStringLiteralFromNode(member.Name());
            }
            else if (member.Name() != null && AstUtil.IsComputedPropertyName(member.Name()))
            {
                var cpn = member.Name().AsComputedPropertyName();
                if (AstUtil.IsPropertyNameLiteral(cpn.Expression) && !AstUtil.IsIdentifier(cpn.Expression))
                {
                    propertyNameComputed = true;
                    propertyNameExpr = f.NewStringLiteralFromNode(cpn.Expression);
                }
                else
                {
                    enterName();
                    (result.referencedName, result.name) = visitReferencedPropertyName(member.Name());
                    exitName();
                    propertyNameComputed = true;
                    propertyNameExpr = result.referencedName;
                }
            }

            var contextObj = f.NewESDecorateClassElementContextObject(
                kind,
                propertyNameComputed,
                propertyNameExpr,
                AstUtil.IsStatic(member),
                member.Name() != null && AstUtil.IsPrivateIdentifier(member.Name()),
                // 15.7.3 CreateDecoratorAccessObject (kind, name)
                // 2. If _kind_ is ~field~, ~method~, ~accessor~, or ~getter~, then ...
                AstUtil.IsPropertyDeclaration(member) || AstUtil.IsGetAccessorDeclaration(member) || AstUtil.IsMethodDeclaration(member),
                // 3. If _kind_ is ~field~, ~accessor~, or ~setter~, then ...
                AstUtil.IsPropertyDeclaration(member) || AstUtil.IsSetAccessorDeclaration(member),
                ci.metadataReference);

            if (AstUtil.IsMethodOrAccessor(member))
            {
                // produces (public elements):
                //   __esDecorate(this, null, _static_member_decorators, { kind: "method", name: "...", static: true, private: false, access: { ... } }, _staticExtraInitializers);
                //   __esDecorate(this, null, _member_decorators, { kind: "method", name: "...", static: false, private: false, access: { ... } }, _instanceExtraInitializers);
                //   __esDecorate(this, null, _static_member_decorators, { kind: "getter", name: "...", static: true, private: false, access: { ... } }, _staticExtraInitializers);
                //   __esDecorate(this, null, _member_decorators, { kind: "getter", name: "...", static: false, private: false, access: { ... } }, _instanceExtraInitializers);
                //   __esDecorate(this, null, _static_member_decorators, { kind: "setter", name: "...", static: true, private: false, access: { ... } }, _staticExtraInitializers);
                //   __esDecorate(this, null, _member_decorators, { kind: "setter", name: "...", static: false, private: false, access: { ... } }, _instanceExtraInitializers);
                //
                // produces (private elements):
                //   __esDecorate(this, _static_member_descriptor = { value() { ... } }, _static_member_decorators, { kind: "method", name: "...", static: true, private: true, access: { ... } }, _staticExtraInitializers);
                //   __esDecorate(this, _member_descriptor = { value() { ... } }, _member_decorators, { kind: "method", name: "...", static: false, private: true, access: { ... } }, _instanceExtraInitializers);
                //   __esDecorate(this, _static_member_descriptor = { get() { ... } }, _static_member_decorators, { kind: "getter", name: "...", static: true, private: true, access: { ... } }, _staticExtraInitializers);
                //   __esDecorate(this, _member_descriptor = { get() { ... } }, _member_decorators, { kind: "getter", name: "...", static: false, private: true, access: { ... } }, _instanceExtraInitializers);
                //   __esDecorate(this, _static_member_descriptor = { set() { ... } }, _static_member_decorators, { kind: "setter", name: "...", static: true, private: true, access: { ... } }, _staticExtraInitializers);
                //   __esDecorate(this, _member_descriptor = { set() { ... } }, _member_decorators, { kind: "setter", name: "...", static: false, private: true, access: { ... } }, _instanceExtraInitializers);
                var methodExtraInitializersName = ci.instanceMethodExtraInitializersName;
                if (AstUtil.IsStatic(member))
                {
                    methodExtraInitializersName = ci.staticMethodExtraInitializersName;
                }
                Debug.Assert(methodExtraInitializersName != null, "methodExtraInitializersName should be defined");

                Node descriptorArg;
                if (AstUtil.IsPrivateIdentifierClassElementDeclaration(member) && createDescriptor != null)
                {
                    // For private members, extract the method/accessor body into a descriptor object.
                    // Filter modifiers to only keep async.
                    var asyncMods = asyncOnlyModifierVisitor.VisitModifiers(modifiers);
                    var descriptor = createDescriptor(member, asyncMods);
                    mi.memberDescriptorName = createHelperVariable(member, "descriptor");
                    result.descriptorName = mi.memberDescriptorName;
                    descriptorArg = f.NewAssignmentExpression(mi.memberDescriptorName, descriptor);
                }
                else
                {
                    descriptorArg = f.NewToken(Kind.NullKeyword);
                }

                var esDecorateExpr = f.NewESDecorateHelper(
                    f.NewThisExpression(),
                    descriptorArg,
                    memberDecoratorsName,
                    contextObj,
                    f.NewToken(Kind.NullKeyword),
                    methodExtraInitializersName);
                var esDecorateStatement = f.NewExpressionStatement(esDecorateExpr);
                ec.SetSourceMapRange(esDecorateStatement, TransformersUtil.MoveRangePastDecorators(member));
                appendDecorationStatement(ci, member, esDecorateStatement);
            }
            else if (AstUtil.IsPropertyDeclaration(member))
            {
                mi.memberInitializersName = createHelperVariable(member, "initializers");
                mi.memberExtraInitializersName = createHelperVariable(member, "extraInitializers");
                result.initializersName = mi.memberInitializersName;
                result.extraInitializersName = mi.memberExtraInitializersName;
                if (AstUtil.IsStatic(member))
                {
                    result.thisArg = ci.classThis;
                }

                Node ctorArg;
                if (AstUtil.IsAutoAccessorPropertyDeclaration(member))
                {
                    ctorArg = f.NewThisExpression();
                }
                else
                {
                    ctorArg = f.NewToken(Kind.NullKeyword);
                }

                Node descriptorArg;
                if (AstUtil.IsPrivateIdentifierClassElementDeclaration(member) && AstUtil.HasAccessorModifier(member) && createDescriptor != null)
                {
                    var descriptor = createDescriptor(member, null);
                    mi.memberDescriptorName = createHelperVariable(member, "descriptor");
                    result.descriptorName = mi.memberDescriptorName;
                    descriptorArg = f.NewAssignmentExpression(mi.memberDescriptorName, descriptor);
                }
                else
                {
                    descriptorArg = f.NewToken(Kind.NullKeyword);
                }

                // produces:
                //   __esDecorate(null, null, _static_member_decorators, { kind: "field", name: "...", static: true, private: ..., access: { ... } }, _staticExtraInitializers);
                //   __esDecorate(null, null, _member_decorators, { kind: "field", name: "...", static: false, private: ..., access: { ... } }, _instanceExtraInitializers);
                var esDecorateExpr = f.NewESDecorateHelper(
                    ctorArg,
                    descriptorArg,
                    memberDecoratorsName,
                    contextObj,
                    mi.memberInitializersName,
                    mi.memberExtraInitializersName);
                var esDecorateStatement = f.NewExpressionStatement(esDecorateExpr);
                ec.SetSourceMapRange(esDecorateStatement, TransformersUtil.MoveRangePastDecorators(member));
                appendDecorationStatement(ci, member, esDecorateStatement);
            }
        }

        if (result.name == null)
        {
            enterName();
            result.name = visitPropertyName(member.Name());
            exitName();
        }

        if ((modifiers == null || modifiers.Nodes.Length == 0) && (AstUtil.IsMethodDeclaration(member) || AstUtil.IsPropertyDeclaration(member)))
        {
            // Don't emit leading comments on the name for methods and properties without modifiers, otherwise we
            // will end up printing duplicate comments.
            ec.SetEmitFlags(result.name, EFNoLeadingComments);
        }

        return result;
    }

    /// <summary>
    /// appendDecorationStatement appends an __esDecorate statement to the appropriate
    /// decoration statement list on classInfo based on the member's kind and static-ness.
    /// </summary>
    internal void appendDecorationStatement(classInfo ci, Node member, Node stmt)
    {
        if (AstUtil.IsMethodOrAccessor(member) || AstUtil.IsAutoAccessorPropertyDeclaration(member))
        {
            if (AstUtil.IsStatic(member))
            {
                (ci.staticNonFieldDecorationStatements ??= new List<Node>()).Add(stmt);
            }
            else
            {
                (ci.nonStaticNonFieldDecorationStatements ??= new List<Node>()).Add(stmt);
            }
        }
        else if (AstUtil.IsPropertyDeclaration(member) && !AstUtil.IsAutoAccessorPropertyDeclaration(member))
        {
            if (AstUtil.IsStatic(member))
            {
                (ci.staticFieldDecorationStatements ??= new List<Node>()).Add(stmt);
            }
            else
            {
                (ci.nonStaticFieldDecorationStatements ??= new List<Node>()).Add(stmt);
            }
        }
        else
        {
            Debug.Fail("Unexpected class element kind.");
        }
    }

    internal Node visitMethodDeclaration(Node node)
    {
        enterClassElement(node);
        var result = partialTransformClassElement(node, classInfoStack, createMethodDescriptorObject);
        if (result.descriptorName != null)
        {
            exitClassElement();
            return finishClassElement(createMethodDescriptorForwarder(result.modifiers, result.name, result.descriptorName), node);
        }
        var parameters = Visitor().VisitNodes(node.ParameterList());
        var body = Visitor().VisitNode(node.Body());
        exitClassElement();
        var method = node.AsMethodDeclaration();
        return finishClassElement(
            Factory().UpdateMethodDeclaration(method, result.modifiers, method.AsteriskToken, result.name, null, null, parameters, null, null, body),
            node);
    }

    internal Node visitGetAccessorDeclaration(Node node)
    {
        enterClassElement(node);
        var result = partialTransformClassElement(node, classInfoStack, createGetAccessorDescriptorObject);
        if (result.descriptorName != null)
        {
            exitClassElement();
            return finishClassElement(createGetAccessorDescriptorForwarder(result.modifiers, result.name, result.descriptorName), node);
        }
        var parameters = Visitor().VisitNodes(node.ParameterList());
        var body = Visitor().VisitNode(node.Body());
        exitClassElement();
        var accessor = node.AsGetAccessorDeclaration();
        return finishClassElement(
            Factory().UpdateGetAccessorDeclaration(accessor, result.modifiers, result.name, null, parameters, null, null, body),
            node);
    }

    internal Node visitSetAccessorDeclaration(Node node)
    {
        enterClassElement(node);
        var result = partialTransformClassElement(node, classInfoStack, createSetAccessorDescriptorObject);
        if (result.descriptorName != null)
        {
            exitClassElement();
            return finishClassElement(createSetAccessorDescriptorForwarder(result.modifiers, result.name, result.descriptorName), node);
        }
        var parameters = Visitor().VisitNodes(node.ParameterList());
        var body = Visitor().VisitNode(node.Body());
        exitClassElement();
        var accessor = node.AsSetAccessorDeclaration();
        return finishClassElement(
            Factory().UpdateSetAccessorDeclaration(accessor, result.modifiers, result.name, null, parameters, null, null, body),
            node);
    }

    internal Node visitClassStaticBlockDeclaration(Node node)
    {
        enterClassElement(node);
        var f = Factory();

        Node result;
        if (isClassNamedEvaluationHelperBlock(EmitContext(), node))
        {
            result = Visitor().VisitEachChild(node);
            // Transfer AssignedName metadata to the new node so isClassNamedEvaluationHelperBlock
            // can still find it after visiting (visiting may create a new node when this->_classThis)
            var assignedName = EmitContext().AssignedName(node);
            if (assignedName != null && result != node)
            {
                EmitContext().SetAssignedName(result, assignedName);
            }
        }
        else if (isClassThisAssignmentBlock(EmitContext(), node))
        {
            var savedClassThis = classThis;
            classThis = null;
            result = Visitor().VisitEachChild(node);
            classThis = savedClassThis;
        }
        else
        {
            // Use a nested variable environment so temp vars generated during static block
            // content transformation (e.g., super access temps) stay scoped to the static block.
            var ec = EmitContext();
            ec.StartVariableEnvironment();
            result = Visitor().VisitEachChild(node);
            var varStatements = ec.EndVariableEnvironment();
            if (varStatements != null && varStatements.Length > 0)
            {
                // Inject var declarations at the start of the static block's body
                var blockBody = result.AsClassStaticBlockDeclaration().Body.AsBlock();
                var newStmts = new List<Node>(varStatements.Length + blockBody.Statements.Nodes.Length);
                newStmts.AddRange(varStatements);
                newStmts.AddRange(blockBody.Statements.Nodes);
                result = f.NewClassStaticBlockDeclaration(null, f.NewBlock(f.NewNodeList(newStmts.ToArray()), blockBody.MultiLine));
            }
            if (classInfoStack != null)
            {
                classInfoStack.hasStaticInitializers = true;
                if (classInfoStack.pendingStaticInitializers != null && classInfoStack.pendingStaticInitializers.Count > 0)
                {
                    // If we tried to inject the pending initializers into the current block, we might run into
                    // variable name collisions due to sharing this blocks scope. To avoid this, we inject a new
                    // static block that contains the pending initializers that precedes this block.
                    var stmts = new List<Node>();
                    foreach (var init in classInfoStack.pendingStaticInitializers)
                    {
                        var initStmt = f.NewExpressionStatement(init);
                        EmitContext().SetSourceMapRange(initStmt, EmitContext().SourceMapRange(init));
                        stmts.Add(initStmt);
                    }
                    var body = f.NewBlock(f.NewNodeList(stmts.ToArray()), true);
                    var staticBlock = f.NewClassStaticBlockDeclaration(null, body);
                    classInfoStack.pendingStaticInitializers = null;
                    // Return both the new static block and the original
                    exitClassElement();
                    return TransformersUtil.SingleOrMany([staticBlock, result], Factory());
                }
            }
        }

        exitClassElement();
        return result;
    }

    internal Node visitPropertyDeclaration(Node node)
    {
        if (isNamedEvaluationAnd(EmitContext(), node, isAnonymousClassNeedingAssignedName))
        {
            node = transformNamedEvaluation(EmitContext(), node, canIgnoreEmptyStringLiteralInAssignedName(node.Initializer()), "");
        }

        enterClassElement(node);

        // TODO(rbuckton): We support decorating `declare x` fields with legacyDecorators, but we currently don't
        //                 support them with esDecorators. We need to consider whether we will support them in the
        //                 future, and how. For now, these should be elided by the `ts` transform.
        Debug.Assert(!AstUtil.HasSyntacticModifier(node, ModifierFlags.Ambient), "Not yet implemented.");

        // 10.2.1.3 RS: EvaluateBody
        //   Initializer : `=` AssignmentExpression
        //     ...
        //     3. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true*, then
        //        a. Let _value_ be ? NamedEvaluation of |Initializer| with argument _functionObject_.[[ClassFieldInitializerName]].
        //     ...

        var f = Factory();
        var ec = EmitContext();

        createDescriptorFunc createDescriptor = null;
        if (AstUtil.HasAccessorModifier(node))
        {
            createDescriptor = createAccessorPropertyDescriptorObject;
        }
        var result = partialTransformClassElement(node, classInfoStack, createDescriptor);

        ec.StartVariableEnvironment();

        var initializer = Visitor().VisitNode(node.Initializer());
        if (result.initializersName != null)
        {
            Node thisArg;
            if (result.thisArg != null)
            {
                thisArg = result.thisArg;
            }
            else
            {
                thisArg = f.NewThisExpression();
            }
            if (initializer == null)
            {
                initializer = f.NewVoidZeroExpression();
            }
            initializer = f.NewRunInitializersHelper(thisArg, result.initializersName, initializer);
        }

        if (AstUtil.IsStatic(node) && classInfoStack != null && initializer != null)
        {
            classInfoStack.hasStaticInitializers = true;
        }

        var declarations = ec.EndVariableEnvironment();
        if (declarations != null && declarations.Length > 0)
        {
            var stmts = new Node[declarations.Length + 1];
            Array.Copy(declarations, stmts, declarations.Length);
            stmts[declarations.Length] = f.NewReturnStatement(initializer);
            initializer = f.NewImmediatelyInvokedArrowFunction(stmts);
        }

        if (classInfoStack != null)
        {
            if (AstUtil.IsStatic(node))
            {
                initializer = injectPendingInitializers(classInfoStack, true, initializer);
                if (result.extraInitializersName != null)
                {
                    Node thisArg;
                    if (classInfoStack.classThis != null)
                    {
                        thisArg = classInfoStack.classThis;
                    }
                    else
                    {
                        thisArg = f.NewThisExpression();
                    }
                    (classInfoStack.pendingStaticInitializers ??= new List<Node>()).Add(
                        f.NewRunInitializersHelper(thisArg, result.extraInitializersName, null));
                }
            }
            else
            {
                initializer = injectPendingInitializers(classInfoStack, false, initializer);
                if (result.extraInitializersName != null)
                {
                    (classInfoStack.pendingInstanceInitializers ??= new List<Node>()).Add(
                        f.NewRunInitializersHelper(f.NewThisExpression(), result.extraInitializersName, null));
                }
            }
        }

        exitClassElement();

        if (AstUtil.HasAccessorModifier(node) && result.descriptorName != null)
        {
            // given:
            //  accessor #x = 1;
            //
            // emits:
            //  static {
            //      _esDecorate(null, _private_x_descriptor = { get() { return this.#x_1; }, set(value) { this.#x_1 = value; } }, ...)
            //  }
            //  ...
            //  #x_1 = 1;
            //  get #x() { return _private_x_descriptor.get.call(this); }
            //  set #x(value) { _private_x_descriptor.set.call(this, value); }

            var commentRange = ec.CommentRange(node);
            var sourceMapRange = ec.SourceMapRange(node);

            // Since we're creating two declarations where there was previously one, cache
            // the expression for any computed property names.
            var propName = node.Name();
            var getterName = result.name;
            var setterName = result.name;
            if (AstUtil.IsComputedPropertyName(propName) && !TransformersUtil.IsSimpleInlineableExpression(propName.Expression()))
            {
                var cacheAssignment = findComputedPropertyNameCacheAssignment(ec, propName);
                if (cacheAssignment != null)
                {
                    getterName = f.UpdateComputedPropertyName(propName.AsComputedPropertyName(), Visitor().VisitNode(propName.Expression()));
                    setterName = f.UpdateComputedPropertyName(propName.AsComputedPropertyName(), cacheAssignment.Left);
                }
                else
                {
                    var temp = f.NewTempVariable();
                    ec.SetSourceMapRange(temp, propName.Expression().Loc);
                    ec.AddVariableDeclaration(temp);
                    var expression = Visitor().VisitNode(propName.Expression());
                    var assignment = f.NewAssignmentExpression(temp, expression);
                    ec.SetSourceMapRange(assignment, propName.Expression().Loc);
                    getterName = f.UpdateComputedPropertyName(propName.AsComputedPropertyName(), assignment);
                    setterName = f.UpdateComputedPropertyName(propName.AsComputedPropertyName(), temp);
                }
            }

            var modifiersWithoutAccessor = accessorStrippingModifierVisitor.VisitModifiers(result.modifiers);

            var backingField = createAccessorPropertyBackingField(f, node.AsPropertyDeclaration(), modifiersWithoutAccessor, initializer);
            ec.SetOriginal(backingField, node);
            ec.SetEmitFlags(backingField, EFNoComments);
            ec.SetSourceMapRange(backingField, sourceMapRange);
            ec.SetSourceMapRange(backingField.AsPropertyDeclaration().Name(), ec.SourceMapRange(node.Name()));

            var getter = createGetAccessorDescriptorForwarder(modifiersWithoutAccessor, getterName, result.descriptorName);
            ec.SetOriginal(getter, node);
            ec.SetCommentRange(getter, commentRange);
            ec.SetSourceMapRange(getter, sourceMapRange);

            var setter = createSetAccessorDescriptorForwarder(modifiersWithoutAccessor, setterName, result.descriptorName);
            ec.SetOriginal(setter, node);
            ec.SetEmitFlags(setter, EFNoComments);
            ec.SetSourceMapRange(setter, sourceMapRange);

            return TransformersUtil.SingleOrMany([backingField, getter, setter], f);
        }

        var prop = node.AsPropertyDeclaration();
        return finishClassElement(
            f.UpdatePropertyDeclaration(prop, result.modifiers, result.name, null, null, initializer),
            node);
    }

    internal Node visitThisExpression(Node node)
    {
        if (classThis != null)
        {
            return classThis;
        }
        return node;
    }

    internal Node visitCallExpression(Node node)
    {
        var call = node.AsCallExpression();
        if (AstUtil.IsSuperProperty(call.Expression) && classThis != null)
        {
            var expression = Visitor().VisitNode(call.Expression);
            var argumentsList = Visitor().VisitNodes(call.Arguments);
            var invocation = Factory().NewFunctionCallCall(expression, classThis, argumentsList.Nodes);
            EmitContext().SetOriginal(invocation, node);
            invocation.Loc = node.Loc;
            return invocation;
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitTaggedTemplateExpression(Node node)
    {
        var tte = node.AsTaggedTemplateExpression();
        if (AstUtil.IsSuperProperty(tte.Tag) && classThis != null)
        {
            var tag = Visitor().VisitNode(tte.Tag);
            var boundTag = Factory().NewFunctionBindCall(tag, classThis, []);
            EmitContext().SetOriginal(boundTag, node);
            boundTag.Loc = node.Loc;
            var template = Visitor().VisitNode(tte.Template);
            return Factory().UpdateTaggedTemplateExpression(tte, boundTag, null, null, template, tte.Flags);
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitPropertyAccessExpression(Node node)
    {
        var pa = node.AsPropertyAccessExpression();
        if (AstUtil.IsSuperProperty(node) && AstUtil.IsIdentifier(pa.Name()) && classThis != null && classSuper != null)
        {
            var propertyName = Factory().NewStringLiteralFromNode(pa.Name());
            var superProperty = Factory().NewReflectGetCall(classSuper, propertyName, classThis);
            EmitContext().SetOriginal(superProperty, pa.Expression);
            superProperty.Loc = pa.Expression.Loc;
            return superProperty;
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitElementAccessExpression(Node node)
    {
        var ea = node.AsElementAccessExpression();
        if (AstUtil.IsSuperProperty(node) && classThis != null && classSuper != null)
        {
            var propertyName = Visitor().VisitNode(ea.ArgumentExpression);
            var superProperty = Factory().NewReflectGetCall(classSuper, propertyName, classThis);
            EmitContext().SetOriginal(superProperty, ea.Expression);
            superProperty.Loc = ea.Expression.Loc;
            return superProperty;
        }
        return Visitor().VisitEachChild(node);
    }

    /// <summary>
    /// 8.6.3 RS: IteratorBindingInitialization
    ///
    ///	SingleNameBinding : BindingIdentifier Initializer?
    ///	  ...
    ///	  5. If |Initializer| is present and _v_ is *undefined*, then
    ///	     a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
    ///	        i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
    ///	  ...
    ///
    /// 14.3.3.3 RS: KeyedBindingInitialization
    ///
    ///	SingleNameBinding : BindingIdentifier Initializer?
    ///	  ...
    ///	  4. If |Initializer| is present and _v_ is *undefined*, then
    ///	     a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
    ///	        i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
    ///	  ...
    /// </summary>
    internal Node visitParameterDeclaration(ParameterDeclaration node)
    {
        var paramNode = node.AsNode();
        if (isNamedEvaluationAnd(EmitContext(), paramNode, isAnonymousClassNeedingAssignedName))
        {
            paramNode = transformNamedEvaluation(EmitContext(), paramNode, canIgnoreEmptyStringLiteralInAssignedName(paramNode.Initializer()), "");
            node = paramNode.AsParameterDeclaration();
        }

        var updated = Factory().UpdateParameterDeclaration(
            node,
            null, // modifiers - strip all modifiers (including decorators)
            node.DotDotDotToken,
            Visitor().VisitNode(node.Name()),
            null, // questionToken
            null, // type
            Visitor().VisitNode(node.Initializer));
        if (updated != paramNode)
        {
            // While we emit the source map for the node after skipping decorators and modifiers,
            // we need to emit the comments for the original range.
            EmitContext().SetCommentRange(updated, paramNode.Loc);
            var newLoc = TransformersUtil.MoveRangePastModifiers(paramNode);
            updated.Loc = newLoc;
            EmitContext().SetSourceMapRange(updated, newLoc);
            EmitContext().SetEmitFlags(updated.Name(), EFNoTrailingSourceMap);
        }
        return updated;
    }

    /// <summary>
    /// visitNamedEvaluationSite replaces Strada's visitPropertyAssignment, visitVariableDeclaration,
    /// and visitBindingElement, which all share the same logic.
    ///
    /// 13.2.5.5 RS: PropertyDefinitionEvaluation (PropertyAssignment)
    ///
    ///	PropertyAssignment : PropertyName `:` AssignmentExpression
    ///	  ...
    ///	  5. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true* and _isProtoSetter_ is *false*, then
    ///	     a. Let _popValue_ be ? NamedEvaluation of |AssignmentExpression| with argument _propKey_.
    ///	  ...
    ///
    /// 14.3.1.2 RS: Evaluation (VariableDeclaration)
    ///
    ///	LexicalBinding : BindingIdentifier Initializer
    ///	  ...
    ///	  3. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
    ///	     a. Let _value_ be ? NamedEvaluation of |Initializer| with argument _bindingId_.
    ///	  ...
    ///
    /// 14.3.2.1 RS: Evaluation (VariableDeclaration)
    ///
    ///	VariableDeclaration : BindingIdentifier Initializer
    ///	  ...
    ///	  3. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
    ///	     a. Let _value_ be ? NamedEvaluation of |Initializer| with argument _bindingId_.
    ///	  ...
    ///
    /// 8.6.3 RS: IteratorBindingInitialization (BindingElement)
    ///
    ///	SingleNameBinding : BindingIdentifier Initializer?
    ///	  ...
    ///	  5. If |Initializer| is present and _v_ is *undefined*, then
    ///	     a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
    ///	        i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
    ///	  ...
    ///
    /// 14.3.3.3 RS: KeyedBindingInitialization (BindingElement)
    ///
    ///	SingleNameBinding : BindingIdentifier Initializer?
    ///	  ...
    ///	  4. If |Initializer| is present and _v_ is *undefined*, then
    ///	     a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
    ///	        i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
    ///	  ...
    /// </summary>
    internal Node visitNamedEvaluationSite(Node node, Node classExpr)
    {
        if (isNamedEvaluationAnd(EmitContext(), node, isAnonymousClassNeedingAssignedName))
        {
            node = transformNamedEvaluation(EmitContext(), node, canIgnoreEmptyStringLiteralInAssignedName(classExpr), "");
        }
        return Visitor().VisitEachChild(node);
    }
}

public static partial class EsTransformsUtil
{
    internal static bool isAnonymousClassNeedingAssignedName(Node node) =>
        AstUtil.IsClassExpression(node) && node.Name() == null && isDecoratedClassLike(node);

    /// <summary>
    /// The IIFE produced for `(@dec class {})` will result in an assigned name of the form
    /// `var class_1 = class { };`, and thus the empty string cannot be ignored. However, The IIFE
    /// produced for `(class { @dec x; })` will not result in an assigned name since it
    /// transforms to `return class { };`, and thus the empty string *can* be ignored.
    /// </summary>
    internal static bool canIgnoreEmptyStringLiteralInAssignedName(Node node)
    {
        if (node == null)
        {
            return false;
        }
        var innerExpression = AstUtil.SkipOuterExpressions(node, OuterExpressionKinds.OEKAll);
        return AstUtil.IsClassExpression(innerExpression) && innerExpression.Name() == null && !AstUtil.ClassOrConstructorParameterIsDecorated(false, innerExpression);
    }
}

internal sealed partial class esDecoratorTransformer
{
    internal Node visitForStatement(Node node)
    {
        var f = Factory();
        var forStmt = node.AsForStatement();
        return f.UpdateForStatement(
            forStmt,
            discardedVisitor.VisitNode(forStmt.Initializer),
            Visitor().VisitNode(forStmt.Condition),
            discardedVisitor.VisitNode(forStmt.Incrementor),
            EmitContext().VisitIterationBody(forStmt.Statement, Visitor()));
    }

    internal Node visitExpressionStatement(Node node) => discardedVisitor.VisitEachChild(node);

    internal Node visitBinaryExpression(Node node, bool discarded)
    {
        var f = Factory();
        var ec = EmitContext();
        var bin = node.AsBinaryExpression();

        if (AstUtil.IsDestructuringAssignment(node))
        {
            var left = visitAssignmentPattern(bin.Left);
            var right = Visitor().VisitNode(bin.Right);
            return f.UpdateBinaryExpression(bin, null, left, null, bin.OperatorToken, right);
        }

        if (AstUtil.IsAssignmentExpression(node, false))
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

            if (isNamedEvaluationAnd(ec, node, isAnonymousClassNeedingAssignedName))
            {
                node = transformNamedEvaluation(ec, node, canIgnoreEmptyStringLiteralInAssignedName(bin.Right), "");
                return Visitor().VisitEachChild(node);
            }

            if (AstUtil.IsSuperProperty(bin.Left) && classThis != null && classSuper != null)
            {
                Node setterName = null;
                if (AstUtil.IsElementAccessExpression(bin.Left))
                {
                    setterName = Visitor().VisitNode(bin.Left.AsElementAccessExpression().ArgumentExpression);
                }
                else if (AstUtil.IsPropertyAccessExpression(bin.Left) && AstUtil.IsIdentifier(bin.Left.AsPropertyAccessExpression().Name()))
                {
                    setterName = f.NewStringLiteralFromNode(bin.Left.AsPropertyAccessExpression().Name());
                }
                if (setterName != null)
                {
                    // super.x = ...
                    // super.x += ...
                    // super[x] = ...
                    // super[x] += ...
                    var expression = Visitor().VisitNode(bin.Right);
                    if (AstUtil.IsCompoundAssignment(bin.OperatorToken.Kind))
                    {
                        var getterName = setterName;
                        if (!TransformersUtil.IsSimpleInlineableExpression(setterName))
                        {
                            getterName = f.NewTempVariable();
                            ec.AddVariableDeclaration(getterName);
                            setterName = f.NewAssignmentExpression(getterName, setterName);
                        }
                        var superPropertyGet = f.NewReflectGetCall(classSuper, getterName, classThis);
                        ec.SetOriginal(superPropertyGet, bin.Left);
                        superPropertyGet.Loc = bin.Left.Loc;
                        expression = f.AsNodeFactory().NewBinaryExpression(
                            null,
                            superPropertyGet,
                            null,
                            f.NewToken(TransformersUtil.GetNonAssignmentOperatorForCompoundAssignment(bin.OperatorToken.Kind)),
                            expression);
                        expression.Loc = node.Loc;
                    }
                    Node temp = null;
                    if (!discarded)
                    {
                        temp = f.NewTempVariable();
                        ec.AddVariableDeclaration(temp);
                    }
                    if (temp != null)
                    {
                        expression = f.NewAssignmentExpression(temp, expression);
                        expression.Loc = node.Loc;
                    }
                    expression = f.NewReflectSetCall(classSuper, setterName, expression, classThis);
                    ec.SetOriginal(expression, node);
                    expression.Loc = node.Loc;
                    if (temp != null)
                    {
                        expression = f.NewCommaExpression(expression, temp);
                        expression.Loc = node.Loc;
                    }
                    return expression;
                }
            }
        }

        if (bin.OperatorToken.Kind == Kind.CommaToken)
        {
            var left = discardedVisitor.VisitNode(bin.Left);
            Node right;
            if (discarded)
            {
                right = discardedVisitor.VisitNode(bin.Right);
            }
            else
            {
                right = Visitor().VisitNode(bin.Right);
            }
            return f.UpdateBinaryExpression(bin, null, left, null, bin.OperatorToken, right);
        }

        return Visitor().VisitEachChild(node);
    }

    internal Node visitPreOrPostfixUnaryExpression(Node node, bool discarded)
    {
        var f = Factory();
        var ec = EmitContext();

        Kind @operator;
        Node operandNode;
        if (AstUtil.IsPrefixUnaryExpression(node))
        {
            @operator = node.AsPrefixUnaryExpression().Operator;
            operandNode = node.AsPrefixUnaryExpression().Operand;
        }
        else
        {
            @operator = node.AsPostfixUnaryExpression().Operator;
            operandNode = node.AsPostfixUnaryExpression().Operand;
        }

        if (@operator == Kind.PlusPlusToken || @operator == Kind.MinusMinusToken)
        {
            var operand = AstUtil.SkipParentheses(operandNode);
            if (AstUtil.IsSuperProperty(operand) && classThis != null && classSuper != null)
            {
                Node setterName = null;
                if (AstUtil.IsElementAccessExpression(operand))
                {
                    setterName = Visitor().VisitNode(operand.AsElementAccessExpression().ArgumentExpression);
                }
                else if (AstUtil.IsPropertyAccessExpression(operand) && AstUtil.IsIdentifier(operand.AsPropertyAccessExpression().Name()))
                {
                    setterName = f.NewStringLiteralFromNode(operand.AsPropertyAccessExpression().Name());
                }
                if (setterName != null)
                {
                    var getterName = setterName;
                    if (!TransformersUtil.IsSimpleInlineableExpression(setterName))
                    {
                        getterName = f.NewTempVariable();
                        ec.AddVariableDeclaration(getterName);
                        setterName = f.NewAssignmentExpression(getterName, setterName);
                    }

                    var expression = f.NewReflectGetCall(classSuper, getterName, classThis);
                    ec.SetOriginal(expression, node);
                    expression.Loc = node.Loc;

                    // If the result of this expression is discarded (i.e., it's in a position where the result
                    // will be otherwise unused, such as in an expression statement or the left side of a comma), we
                    // don't need to create an extra temp variable to hold the result:
                    //
                    //  source (discarded):
                    //    super.x++;
                    //  generated:
                    //    _a = Reflect.get(_super, "x"), _a++, Reflect.set(_super, "x", _a);
                    //
                    // Above, the temp variable `_a` is used to perform the correct coercion (i.e., number or
                    // bigint). Since the result of the postfix unary is discarded, we don't need to capture the
                    // result of the expression.
                    //
                    //  source (not discarded):
                    //    y = super.x++;
                    //  generated:
                    //    y = (_a = Reflect.get(_super, "x"), _b = _a++, Reflect.set(_super, "x", _a), _b);
                    //
                    // When the result isn't discarded, we introduce a new temp variable (`_b`) to capture the
                    // result of the operation so that we can provide it to `y` when the assignment is complete.
                    Node temp = null;
                    if (!discarded)
                    {
                        temp = f.NewTempVariable();
                        ec.AddVariableDeclaration(temp);
                    }

                    expression = expandPreOrPostfixIncrementOrDecrementExpression(f, ec, node, expression, temp);

                    expression = f.NewReflectSetCall(classSuper, setterName, expression, classThis);
                    ec.SetOriginal(expression, node);
                    expression.Loc = node.Loc;

                    if (temp != null)
                    {
                        expression = f.NewCommaExpression(expression, temp);
                        expression.Loc = node.Loc;
                    }

                    return expression;
                }
            }
        }

        return Visitor().VisitEachChild(node);
    }

    internal (Node, Node) visitReferencedPropertyName(Node node)
    {
        if (AstUtil.IsPropertyNameLiteral(node) || AstUtil.IsPrivateIdentifier(node))
        {
            return (Factory().NewStringLiteralFromNode(node), Visitor().VisitNode(node));
        }

        var cpn = node.AsComputedPropertyName();
        if (AstUtil.IsPropertyNameLiteral(cpn.Expression) && !AstUtil.IsIdentifier(cpn.Expression))
        {
            return (Factory().NewStringLiteralFromNode(cpn.Expression), Visitor().VisitNode(node));
        }

        var referencedName = Factory().NewGeneratedNameForNode(node);
        EmitContext().AddVariableDeclaration(referencedName);

        var key = Factory().NewPropKeyHelper(Visitor().VisitNode(cpn.Expression));
        var assignment = Factory().NewAssignmentExpression(referencedName, key);
        var updatedName = Factory().UpdateComputedPropertyName(cpn, injectPendingExpressions(assignment));
        return (referencedName, updatedName);
    }

    internal Node visitPropertyName(Node node)
    {
        if (AstUtil.IsComputedPropertyName(node))
        {
            return visitComputedPropertyName(node);
        }
        return Visitor().VisitNode(node);
    }

    internal Node visitComputedPropertyName(Node node)
    {
        var cpn = node.AsComputedPropertyName();
        var expression = Visitor().VisitNode(cpn.Expression);
        if (!TransformersUtil.IsSimpleInlineableExpression(expression))
        {
            expression = injectPendingExpressions(expression);
        }
        return Factory().UpdateComputedPropertyName(cpn, expression);
    }

    internal Node visitDestructuringAssignmentTarget(Node node)
    {
        if (AstUtil.IsObjectLiteralExpression(node) || AstUtil.IsArrayLiteralExpression(node))
        {
            return visitAssignmentPattern(node);
        }

        if (AstUtil.IsSuperProperty(node) && classThis != null && classSuper != null)
        {
            var f = Factory();
            var ec = EmitContext();
            Node propertyName = null;
            if (AstUtil.IsElementAccessExpression(node))
            {
                propertyName = Visitor().VisitNode(node.AsElementAccessExpression().ArgumentExpression);
            }
            else if (AstUtil.IsPropertyAccessExpression(node) && AstUtil.IsIdentifier(node.AsPropertyAccessExpression().Name()))
            {
                propertyName = f.NewStringLiteralFromNode(node.AsPropertyAccessExpression().Name());
            }
            if (propertyName != null)
            {
                var paramName = f.NewTempVariable();
                var expression = f.NewAssignmentTargetWrapper(
                    paramName,
                    f.NewReflectSetCall(
                        classSuper,
                        propertyName,
                        paramName,
                        classThis));
                ec.SetOriginal(expression, node);
                expression.Loc = node.Loc;
                return expression;
            }
        }

        return Visitor().VisitEachChild(node);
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
        if (AstUtil.IsAssignmentExpression(node, true /*excludeCompoundAssignment*/))
        {
            var f = Factory();
            var bin = node.AsBinaryExpression();
            if (isNamedEvaluationAnd(EmitContext(), node, isAnonymousClassNeedingAssignedName))
            {
                node = transformNamedEvaluation(EmitContext(), node, canIgnoreEmptyStringLiteralInAssignedName(bin.Right), "");
                bin = node.AsBinaryExpression();
            }
            var assignmentTarget = visitDestructuringAssignmentTarget(bin.Left);
            var initializer = Visitor().VisitNode(bin.Right);
            return f.UpdateBinaryExpression(bin, null, assignmentTarget, null, bin.OperatorToken, initializer);
        }
        return visitDestructuringAssignmentTarget(node);
    }

    internal Node visitAssignmentRestElement(Node node)
    {
        var se = node.AsSpreadElement();
        if (AstUtil.IsLeftHandSideExpression(se.Expression))
        {
            var f = Factory();
            var expression = visitDestructuringAssignmentTarget(se.Expression);
            return f.UpdateSpreadElement(se, expression);
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitArrayAssignmentElement(Node node)
    {
        Debug.Assert(node != null && AstUtil.IsExpression(node));
        if (AstUtil.IsSpreadElement(node))
        {
            return visitAssignmentRestElement(node);
        }
        if (!AstUtil.IsOmittedExpression(node))
        {
            return visitAssignmentElement(node);
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitAssignmentPropertyNode(Node node)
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

        var f = Factory();
        var pa = node.AsPropertyAssignment();
        var name = Visitor().VisitNode(pa.Name());
        if (AstUtil.IsAssignmentExpression(pa.Initializer, true /*excludeCompoundAssignment*/))
        {
            var assignmentElement = visitAssignmentElement(pa.Initializer);
            return f.UpdatePropertyAssignment(pa, null, name, null, null, assignmentElement);
        }
        if (AstUtil.IsLeftHandSideExpression(pa.Initializer))
        {
            var assignmentElement = visitDestructuringAssignmentTarget(pa.Initializer);
            return f.UpdatePropertyAssignment(pa, null, name, null, null, assignmentElement);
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
            node = transformNamedEvaluation(EmitContext(), node, canIgnoreEmptyStringLiteralInAssignedName(node.AsShorthandPropertyAssignment().ObjectAssignmentInitializer), "");
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitAssignmentRestProperty(Node node)
    {
        var sa = node.AsSpreadAssignment();
        if (AstUtil.IsLeftHandSideExpression(sa.Expression))
        {
            var f = Factory();
            var expression = visitDestructuringAssignmentTarget(sa.Expression);
            return f.UpdateSpreadAssignment(sa, expression);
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
            return visitAssignmentPropertyNode(node);
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitAssignmentPattern(Node node)
    {
        var f = Factory();
        if (AstUtil.IsArrayLiteralExpression(node))
        {
            var ale = node.AsArrayLiteralExpression();
            var elements = arrayAssignmentVisitor.VisitNodes(ale.Elements);
            return f.UpdateArrayLiteralExpression(ale, elements, ale.MultiLine);
        }
        var ole = node.AsObjectLiteralExpression();
        var properties = objectAssignmentVisitor.VisitNodes(ole.Properties);
        return f.UpdateObjectLiteralExpression(ole, properties, ole.MultiLine);
    }

    internal Node visitExportAssignment(Node node)
    {
        // 16.2.3.7 RS: Evaluation
        //   ExportDeclaration : `export` `default` AssignmentExpression `;`
        //     1. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true*, then
        //        a. Let _value_ be ? NamedEvaluation of |AssignmentExpression| with argument `"default"`.
        //     ...
        return visitNamedEvaluationSite(node, node.Expression());
    }

    internal Node visitParenthesizedExpression(Node node, bool discarded)
    {
        // 8.4.5 RS: NamedEvaluation
        //   ParenthesizedExpression : `(` Expression `)`
        //     ...
        //     2. Return ? NamedEvaluation of |Expression| with argument _name_.

        var f = Factory();
        var pe = node.AsParenthesizedExpression();
        Node expression;
        if (discarded)
        {
            expression = discardedVisitor.VisitNode(pe.Expression);
        }
        else
        {
            expression = Visitor().VisitNode(pe.Expression);
        }
        return f.UpdateParenthesizedExpression(pe, expression);
    }

    internal Node visitPartiallyEmittedExpression(Node node, bool discarded)
    {
        // Emulates 8.4.5 RS: NamedEvaluation
        var pe = node.AsPartiallyEmittedExpression();
        Node expression;
        if (discarded)
        {
            expression = discardedVisitor.VisitNode(pe.Expression);
        }
        else
        {
            expression = Visitor().VisitNode(pe.Expression);
        }
        return Factory().UpdatePartiallyEmittedExpression(pe, expression);
    }

    /// <summary>
    /// prependExpressions prepends a list of expressions before a target expression, preserving
    /// parenthesization. If expression is nil, the pending expressions are inlined alone.
    /// </summary>
    internal Node prependExpressions(List<Node> pending, Node expression)
    {
        var f = Factory();
        if (pending == null || pending.Count == 0)
        {
            return expression;
        }
        if (expression == null)
        {
            return f.InlineExpressions(pending.ToArray());
        }
        if (AstUtil.IsParenthesizedExpression(expression))
        {
            var pe = expression.AsParenthesizedExpression();
            var exprs1 = new Node[pending.Count + 1];
            pending.CopyTo(exprs1);
            exprs1[pending.Count] = pe.Expression;
            return f.UpdateParenthesizedExpression(pe, f.InlineExpressions(exprs1));
        }
        var exprs = new Node[pending.Count + 1];
        pending.CopyTo(exprs);
        exprs[pending.Count] = expression;
        return f.InlineExpressions(exprs);
    }

    internal Node injectPendingExpressions(Node expression)
    {
        var result = prependExpressions(pendingExpressions, expression);
        Debug.Assert(result != null);
        if (result != expression)
        {
            pendingExpressions = null;
        }
        return result;
    }

    internal Node injectPendingInitializers(classInfo ci, bool isStatic, Node expression)
    {
        ref var pending = ref (isStatic ? ref ci.pendingStaticInitializers : ref ci.pendingInstanceInitializers);
        var result = prependExpressions(pending, expression);
        if (result != expression)
        {
            pending = null;
        }
        return result;
    }

    /// <summary>Transforms all of the decorators for a declaration into an array of expressions.</summary>
    internal Node[] transformAllDecoratorsOfDeclaration(NodeSlice decorators)
    {
        if (decorators == null || decorators.Length == 0)
        {
            return null;
        }
        var result = new List<Node>(decorators.Length);
        foreach (var d in decorators)
        {
            result.Add(transformDecorator(d));
        }
        return result.ToArray();
    }

    /// <summary>Transforms a decorator into an expression.</summary>
    internal Node transformDecorator(Node decorator)
    {
        var expression = Visitor().VisitNode(decorator.AsDecorator().Expression);
        EmitContext().SetEmitFlags(expression, EFNoComments);

        // preserve the 'this' binding for an access expression
        var innerExpression = AstUtil.SkipOuterExpressions(expression, OuterExpressionKinds.OEKAll);
        if (AstUtil.IsAccessExpression(innerExpression))
        {
            var (target, thisArg) = createCallBinding(expression);
            var bindCall = Factory().NewFunctionBindCall(target, thisArg, null);
            return Factory().RestoreOuterExpressions(expression, bindCall, OuterExpressionKinds.OEKAll);
        }
        return expression;
    }

    internal (Node, Node) createCallBinding(Node expression)
    {
        var f = Factory();
        var callee = AstUtil.SkipOuterExpressions(expression, OuterExpressionKinds.OEKAll);
        if (AstUtil.IsSuperProperty(callee))
        {
            return (callee, f.NewThisExpression());
        }
        if (callee.Kind == Kind.SuperKeyword)
        {
            return (callee, f.NewThisExpression());
        }
        if ((EmitContext().EmitFlags(callee) & EFHelperName) != 0)
        {
            return (callee, f.NewVoidZeroExpression());
        }
        if (AstUtil.IsPropertyAccessExpression(callee))
        {
            var pa = callee.AsPropertyAccessExpression();
            if (shouldBeCapturedInTempVariable(pa.Expression))
            {
                var thisArg = f.NewTempVariable();
                EmitContext().AddVariableDeclaration(thisArg);
                var assign = f.NewAssignmentExpression(thisArg, pa.Expression);
                assign.Loc = pa.Expression.Loc;
                var target = f.NewPropertyAccessExpression(assign, null, pa.Name(), NodeFlags.None);
                target.Loc = callee.Loc;
                return (target, thisArg);
            }
            return (callee, pa.Expression);
        }
        if (AstUtil.IsElementAccessExpression(callee))
        {
            var ea = callee.AsElementAccessExpression();
            if (shouldBeCapturedInTempVariable(ea.Expression))
            {
                var thisArg = f.NewTempVariable();
                EmitContext().AddVariableDeclaration(thisArg);
                var assign = f.NewAssignmentExpression(thisArg, ea.Expression);
                assign.Loc = ea.Expression.Loc;
                var target = f.NewElementAccessExpression(assign, null, ea.ArgumentExpression, NodeFlags.None);
                target.Loc = callee.Loc;
                return (target, thisArg);
            }
            return (callee, ea.Expression);
        }
        return (expression, f.NewVoidZeroExpression());
    }

    internal bool shouldBeCapturedInTempVariable(Node node)
    {
        // This is a simplified version of the general shouldBeCapturedInTempVariable from
        // nodeFactory with cacheIdentifiers=true, since createCallBinding in this transform
        // always caches identifiers.
        var target = AstUtil.SkipParentheses(node);
        switch (target.Kind)
        {
            case Kind.Identifier:
                // cacheIdentifiers is always true for this transform's createCallBinding
                return true;
            case Kind.ThisKeyword:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.StringLiteral:
                return false;
            default:
                return true;
        }
    }

    /// <summary>
    /// Creates a "value", "get", or "set" method for a pseudo-PropertyDescriptor object created for
    /// a private element.
    /// </summary>
    internal Node createDescriptorMethod(
        Node original,
        Node name, // PrivateIdentifier
        ModifierList modifiers,
        Node asteriskToken,
        string kind,
        NodeList parameters,
        Node body)
    {
        var f = Factory();
        var ec = EmitContext();

        if (body == null)
        {
            body = f.NewBlock(f.NewNodeList([]), false);
        }

        var funcExpr = f.NewFunctionExpression(
            modifiers,
            asteriskToken,
            null, // name
            null, // typeParameters
            parameters,
            null, // type
            null, // fullSignature
            body);
        ec.SetOriginal(funcExpr, original);
        ec.SetSourceMapRange(funcExpr, TransformersUtil.MoveRangePastDecorators(original));
        ec.SetEmitFlags(funcExpr, EFNoComments);

        var prefix = "";
        if (kind == "get" || kind == "set")
        {
            prefix = kind;
        }
        var functionName = f.NewStringLiteralFromNode(name);
        var namedFunction = f.NewSetFunctionNameHelper(funcExpr, functionName, prefix);

        var method = f.NewPropertyAssignment(null, f.NewIdentifier(kind), null, null, namedFunction);
        ec.SetOriginal(method, original);
        ec.SetSourceMapRange(method, TransformersUtil.MoveRangePastDecorators(original));
        ec.SetEmitFlags(method, EFNoComments);
        return method;
    }

    /// <summary>Creates a pseudo-PropertyDescriptor object used when decorating a private MethodDeclaration.</summary>
    internal Node createMethodDescriptorObject(Node member, ModifierList modifiers)
    {
        var f = Factory();
        var parameters = Visitor().VisitNodes(member.ParameterList());
        var body = Visitor().VisitNode(member.Body());
        var method = member.AsMethodDeclaration();
        return f.NewObjectLiteralExpression(
            f.NewNodeList([
                createDescriptorMethod(member, member.Name(), modifiers, method.AsteriskToken, "value", parameters, body),
            ]),
            false);
    }

    /// <summary>Creates a pseudo-PropertyDescriptor object used when decorating a private GetAccessor.</summary>
    internal Node createGetAccessorDescriptorObject(Node member, ModifierList modifiers)
    {
        var f = Factory();
        var body = Visitor().VisitNode(member.Body());
        return f.NewObjectLiteralExpression(
            f.NewNodeList([
                createDescriptorMethod(member, member.Name(), modifiers, null, "get", f.NewNodeList([]), body),
            ]),
            false);
    }

    /// <summary>Creates a pseudo-PropertyDescriptor object used when decorating a private SetAccessor.</summary>
    internal Node createSetAccessorDescriptorObject(Node member, ModifierList modifiers)
    {
        var f = Factory();
        var parameters = Visitor().VisitNodes(member.ParameterList());
        var body = Visitor().VisitNode(member.Body());
        return f.NewObjectLiteralExpression(
            f.NewNodeList([
                createDescriptorMethod(member, member.Name(), modifiers, null, "set", parameters, body),
            ]),
            false);
    }

    /// <summary>
    /// Creates a pseudo-PropertyDescriptor object used when decorating a private auto-accessor PropertyDeclaration.
    /// The descriptor contains get/set methods that access the generated backing field.
    /// </summary>
    internal Node createAccessorPropertyDescriptorObject(Node member, ModifierList _)
    {
        //  {
        //      get() { return this.${privateName}; },
        //      set(value) { this.${privateName} = value; },
        //  }
        var f = Factory();
        var backingFieldName = f.NewGeneratedPrivateNameForNodeEx(member.Name(), new AutoGenerateOptions { Suffix = "_accessor_storage" });
        return f.NewObjectLiteralExpression(
            f.NewNodeList([
                createDescriptorMethod(
                    member, member.Name(), null, null, "get",
                    f.NewNodeList([]),
                    f.NewBlock(f.NewNodeList([
                        f.NewReturnStatement(
                            f.NewPropertyAccessExpression(f.NewThisExpression(), null, backingFieldName, NodeFlags.None)),
                    ]), false)),
                createDescriptorMethod(
                    member, member.Name(), null, null, "set",
                    f.NewNodeList([
                        f.NewParameterDeclaration(null, null, f.NewIdentifier("value"), null, null, null),
                    ]),
                    f.NewBlock(f.NewNodeList([
                        f.NewExpressionStatement(
                            f.NewAssignmentExpression(
                                f.NewPropertyAccessExpression(f.NewThisExpression(), null, backingFieldName, NodeFlags.None),
                                f.NewIdentifier("value"))),
                    ]), false)),
            ]),
            false);
    }

    /// <summary>Creates a MethodDeclaration that forwards its invocation to a PropertyDescriptor object.</summary>
    internal Node createMethodDescriptorForwarder(ModifierList modifiers, Node name, Node descriptorName)
    {
        var f = Factory();
        var staticOnly = staticOnlyModifierVisitor.VisitModifiers(modifiers);
        return f.NewGetAccessorDeclaration(
            staticOnly,
            name,
            null, // typeParameters
            f.NewNodeList([]),
            null, // type
            null, // fullSignature
            f.NewBlock(f.NewNodeList([
                f.NewReturnStatement(
                    f.NewPropertyAccessExpression(descriptorName, null, f.NewIdentifier("value"), NodeFlags.None)),
            ]), false));
    }

    /// <summary>Creates a GetAccessor that forwards its invocation to a PropertyDescriptor object.</summary>
    internal Node createGetAccessorDescriptorForwarder(ModifierList modifiers, Node name, Node descriptorName)
    {
        var f = Factory();
        var staticOnly = staticOnlyModifierVisitor.VisitModifiers(modifiers);
        return f.NewGetAccessorDeclaration(
            staticOnly,
            name,
            null, // typeParameters
            f.NewNodeList([]),
            null, // type
            null, // fullSignature
            f.NewBlock(f.NewNodeList([
                f.NewReturnStatement(
                    f.NewFunctionCallCall(
                        f.NewPropertyAccessExpression(descriptorName, null, f.NewIdentifier("get"), NodeFlags.None),
                        f.NewThisExpression(),
                        null)),
            ]), false));
    }

    /// <summary>Creates a SetAccessor that forwards its invocation to a PropertyDescriptor object.</summary>
    internal Node createSetAccessorDescriptorForwarder(ModifierList modifiers, Node name, Node descriptorName)
    {
        var f = Factory();
        var staticOnly = staticOnlyModifierVisitor.VisitModifiers(modifiers);
        return f.NewSetAccessorDeclaration(
            staticOnly,
            name,
            null, // typeParameters
            f.NewNodeList([
                f.NewParameterDeclaration(null, null, f.NewIdentifier("value"), null, null, null),
            ]),
            null, // type
            null, // fullSignature
            f.NewBlock(f.NewNodeList([
                f.NewReturnStatement(
                    f.NewFunctionCallCall(
                        f.NewPropertyAccessExpression(descriptorName, null, f.NewIdentifier("set"), NodeFlags.None),
                        f.NewThisExpression(),
                        [f.NewIdentifier("value")])),
            ]), false));
    }

    internal Node createMetadata(Node name, Node classSuper)
    {
        var f = Factory();

        Node superMetadata;
        if (classSuper != null)
        {
            superMetadata = createSymbolMetadataReference(classSuper);
        }
        else
        {
            superMetadata = f.NewToken(Kind.NullKeyword);
        }

        var objectCreate = f.NewCallExpression(
            f.NewPropertyAccessExpression(f.NewIdentifier("Object"), null, f.NewIdentifier("create"), NodeFlags.None),
            null, null,
            f.NewNodeList([superMetadata]),
            NodeFlags.None);

        var symbolCheck = f.NewLogicalANDExpression(
            f.NewTypeCheck(f.NewIdentifier("Symbol"), "function"),
            f.NewPropertyAccessExpression(f.NewIdentifier("Symbol"), null, f.NewIdentifier("metadata"), NodeFlags.None));

        var conditional = f.NewConditionalExpression(
            symbolCheck,
            f.NewToken(Kind.QuestionToken),
            objectCreate,
            f.NewToken(Kind.ColonToken),
            f.NewVoidZeroExpression());

        var varDecl = f.NewVariableDeclaration(name, null, null, conditional);
        var varDeclList = f.NewVariableDeclarationList(f.NewNodeList([varDecl]), NodeFlags.Const);
        return f.NewVariableStatement(null, varDeclList);
    }

    internal Node createSymbolMetadata(Node target, Node value)
    {
        var f = Factory();

        // Object.defineProperty(target, Symbol.metadata, { configurable: true, writable: true, enumerable: true, value })
        var symbolMetadata = f.NewPropertyAccessExpression(f.NewIdentifier("Symbol"), null, f.NewIdentifier("metadata"), NodeFlags.None);

        Node[] descriptorProps =
        [
            f.NewPropertyAssignment(null, f.NewIdentifier("enumerable"), null, null, f.NewTrueExpression()),
            f.NewPropertyAssignment(null, f.NewIdentifier("configurable"), null, null, f.NewTrueExpression()),
            f.NewPropertyAssignment(null, f.NewIdentifier("writable"), null, null, f.NewTrueExpression()),
            f.NewPropertyAssignment(null, f.NewIdentifier("value"), null, null, value),
        ];
        var descriptor = f.NewObjectLiteralExpression(f.NewNodeList(descriptorProps), false);

        var defineProperty = f.NewCallExpression(
            f.NewPropertyAccessExpression(f.NewIdentifier("Object"), null, f.NewIdentifier("defineProperty"), NodeFlags.None),
            null, null,
            f.NewNodeList([target, symbolMetadata, descriptor]),
            NodeFlags.None);

        var ifStatement = f.NewIfStatement(value, f.NewExpressionStatement(defineProperty), null);
        EmitContext().SetEmitFlags(ifStatement, EFSingleLine);
        return ifStatement;
    }

    internal Node createSymbolMetadataReference(Node classSuper)
    {
        var f = Factory();
        var symbolMetadata = f.NewPropertyAccessExpression(f.NewIdentifier("Symbol"), null, f.NewIdentifier("metadata"), NodeFlags.None);
        var elementAccess = f.NewElementAccessExpression(classSuper, null, symbolMetadata, NodeFlags.None);
        return f.NewBinaryExpression(null, elementAccess, null, f.NewToken(Kind.QuestionQuestionToken), f.NewToken(Kind.NullKeyword));
    }
}

public static partial class EsTransformsUtil
{
    internal static Node injectClassThisAssignmentIfMissing(EmitContext ec, NodeFactory f, Node node, Node classThis)
    {
        if (classHasClassThisAssignment(ec, node))
        {
            return node;
        }

        // Create: static { _classThis = this; }
        var expression = f.NewAssignmentExpression(classThis, f.NewThisExpression());
        var statement = f.NewExpressionStatement(expression);
        var body = f.NewBlock(f.NewNodeList([statement]), false);
        var staticBlock = f.NewClassStaticBlockDeclaration(null, body);
        ec.SetClassThis(staticBlock, classThis);

        if (node.Name() != null)
        {
            ec.SetSourceMapRange(statement, node.Name().Loc);
        }

        var newMembers = new List<Node>(1 + node.Members().Length);
        newMembers.Add(staticBlock);
        newMembers.AddRange(node.Members());
        var membersList = f.NewNodeList(newMembers.ToArray());
        membersList.Loc = node.MemberList().Loc;

        Node updatedNode;
        if (AstUtil.IsClassDeclaration(node))
        {
            var cd = node.AsClassDeclaration();
            updatedNode = f.UpdateClassDeclaration(cd, cd.Modifiers(), cd.Name(), null, cd.HeritageClauses, membersList);
        }
        else
        {
            var ce = node.AsClassExpression();
            updatedNode = f.UpdateClassExpression(ce, ce.Modifiers(), ce.Name(), null, ce.HeritageClauses, membersList);
        }
        ec.SetClassThis(updatedNode, classThis);
        return updatedNode;
    }
}
