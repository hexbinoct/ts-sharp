// Ported from TypeScript v7.1.2: tsc/internal/transformers/declarations/transform.go (transformTopLevelDeclaration onward)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.Scanning;
using static TsSharp.Transformers.Declarations.DeclarationsUtil;

namespace TsSharp.Transformers.Declarations;

public sealed partial class DeclarationTransformer
{
    // Transforms the direct child of a source file into zero or more replacement statements
    internal Node transformTopLevelDeclaration(Node input)
    {
        if (state.lateMarkedStatements.Count > 0)
        {
            // Remove duplicates of the current statement from the deferred work queue (this was done via orderedRemoveItem in strada - why? to ensure the same backing array? microop?)
            state.lateMarkedStatements = CoreUtil.Filter(state.lateMarkedStatements, node => node != input);
        }
        if (shouldStripInternal(input))
        {
            return null;
        }
        if (input.Kind == Kind.ImportEqualsDeclaration)
        {
            return transformImportEqualsDeclaration(input.AsImportEqualsDeclaration());
        }
        if (input.Kind == Kind.ImportDeclaration || input.Kind == Kind.JSImportDeclaration)
        {
            var res = transformImportDeclaration(input.AsImportDeclaration());
            if (res != null && res.Kind != Kind.ImportDeclaration)
            {
                var decl = res.AsImportDeclaration();
                var replacement = Factory().NewImportDeclaration(decl.Modifiers(), decl.ImportClause, decl.ModuleSpecifier, decl.Attributes);
                replacement.Flags = res.Flags;
                replacement.Loc = res.Loc;
                EmitContext().SetOriginal(replacement, res);
                return replacement;
            }
            return res;
        }
        if (AstUtil.IsDeclaration(input) && isDeclarationAndNotVisible(EmitContext(), resolver, input))
        {
            return null;
        }

        // !!! TODO: JSDoc support
        // if (isJSDocImportTag(input)) return;

        // Elide implementation signatures from overload sets
        if (AstUtil.IsFunctionLike(input) && resolver.IsImplementationOfOverload(input))
        {
            return null;
        }
        var original = EmitContext().MostOriginal(input);
        var id = AstUtil.GetNodeId(original);
        var isExpandoHost = expandoHosts.ContainsKey(id);
        var hasDeferredExpandoAssignments = deferredExpandoAssignments.ContainsKey(id);
        if (isExpandoHost || hasDeferredExpandoAssignments)
        {
            return createFullExpandoBlock(id);
        }

        var previousEnclosingDeclaration = enclosingDeclaration;
        if (isEnclosingDeclaration(input))
        {
            enclosingDeclaration = input;
        }

        var canProduceDiagnostic = canProduceDiagnostics(input);
        var oldDiag = state.diagnosticContext;
        var oldName = state.errorNameNode;
        if (canProduceDiagnostic)
        {
            state.diagnosticContext = diagnosticContextForNode(input);
        }
        var saveNeedsDeclare = needsDeclare;

        Node result;
        switch (input.Kind)
        {
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                result = transformTypeAliasDeclaration(input.AsTypeAliasDeclaration());
                break;
            case Kind.InterfaceDeclaration:
                result = transformInterfaceDeclaration(input.AsInterfaceDeclaration());
                break;
            case Kind.FunctionDeclaration:
                result = transformFunctionDeclaration(input.AsFunctionDeclaration());
                break;
            case Kind.ModuleDeclaration:
                result = transformModuleDeclaration(input.AsModuleDeclaration());
                break;
            case Kind.ClassDeclaration:
                result = transformClassDeclaration(input.AsClassDeclaration());
                break;
            case Kind.VariableStatement:
                result = transformVariableStatement(input.AsVariableStatement());
                break;
            case Kind.EnumDeclaration:
                result = transformEnumDeclaration(input.AsEnumDeclaration());
                break;
            default:
                // Anything left unhandled is an error, so this should be unreachable
                throw new InvalidOperationException($"Unhandled top-level node in declaration emit: \"{input.Kind}\"");
        }

        enclosingDeclaration = previousEnclosingDeclaration;
        state.diagnosticContext = oldDiag;
        needsDeclare = saveNeedsDeclare;
        state.errorNameNode = oldName;
        return result;
    }

    internal Node transformTypeAliasDeclaration(TypeAliasDeclaration input)
    {
        needsDeclare = false;
        var t = Visitor().Visit(input.Type);
        if (t == null)
        {
            // stripInternal can elide an @internal type RHS; fall back like index signatures
            t = Factory().NewKeywordTypeNode(Kind.AnyKeyword);
        }
        return Factory().UpdateTypeAliasDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            input.Name(),
            Visitor().VisitNodes(input.TypeParameters),
            t);
    }

    internal Node transformInterfaceDeclaration(InterfaceDeclaration input)
    {
        return Factory().UpdateInterfaceDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            input.Name(),
            Visitor().VisitNodes(input.TypeParameters),
            Visitor().VisitNodes(input.HeritageClauses),
            Visitor().VisitNodes(input.Members));
    }

    internal Node transformFunctionDeclaration(FunctionDeclaration input)
    {
        if (resolver.IsExpandoFunctionDeclaration(input.AsNode()))
        {
            state.reportExpandoFunctionErrors(input.AsNode());
        }
        return Factory().UpdateFunctionDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            null,
            input.Name(),
            ensureTypeParams(input.AsNode(), input.TypeParameters),
            updateParamList(input.AsNode(), input.Parameters),
            ensureType(input.AsNode(), false),
            null, /*fullSignature*/
            null);
    }

    internal Node transformModuleDeclaration(ModuleDeclaration input)
    {
        // !!! TODO: module declarations are now parsed into nested module objects with export modifiers
        // It'd be good to collapse those back in the declaration output, but the AST can't represent the
        // `namespace a.b.c` shape for the printer (without using invalid identifier names).
        var mods = ensureModifiers(input.AsNode());
        var saveNeedsDeclare = needsDeclare;
        needsDeclare = false;
        var inner = input.Body;
        var keyword = input.Keyword;
        if (keyword != Kind.GlobalKeyword && (input.Name() == null || !AstUtil.IsStringLiteral(input.Name())))
        {
            keyword = Kind.NamespaceKeyword;
        }
        var attributes = Visitor().Visit(input.Attributes);

        if (inner != null && inner.Kind == Kind.ModuleBlock)
        {
            var oldNeedsScopeFix = needsScopeFixMarker;
            var oldHasScopeFix = resultHasScopeMarker;
            resultHasScopeMarker = false;
            needsScopeFixMarker = false;
            var statements = Visitor().VisitNodes(inner.StatementList());
            var lateStatements = transformAndReplaceLatePaintedStatements(statements);
            if ((input.Flags & NodeFlags.Ambient) != 0)
            {
                needsScopeFixMarker = false; // If it was `declare`'d everything is implicitly exported already, ignore late printed "privates"
            }
            // With the final list of statements, there are 3 possibilities:
            // 1. There's an export assignment or export declaration in the namespace - do nothing
            // 2. Everything is exported and there are no export assignments or export declarations - strip all export modifiers
            // 3. Some things are exported, some are not, and there's no marker - add an empty marker
            if (!AstUtil.IsGlobalScopeAugmentation(input.AsNode()) && !resultHasScopeMarker && !hasScopeMarker(lateStatements))
            {
                if (needsScopeFixMarker)
                {
                    var withMarker = new Node[lateStatements.Nodes.Length + 1];
                    lateStatements.Nodes.CopyTo(withMarker, 0);
                    withMarker[^1] = createEmptyExports(Factory().AsNodeFactory());
                    lateStatements = Factory().NewNodeList(withMarker);
                }
                else
                {
                    lateStatements = exportStrippingVisitor.VisitNodes(lateStatements);
                }
            }

            var body = Factory().UpdateModuleBlock(inner.AsModuleBlock(), lateStatements);
            needsDeclare = saveNeedsDeclare;
            needsScopeFixMarker = oldNeedsScopeFix;
            resultHasScopeMarker = oldHasScopeFix;

            return Factory().UpdateModuleDeclaration(
                input,
                mods,
                keyword,
                input.Name(),
                attributes,
                body);
        }
        if (inner != null)
        {
            // trigger visit. ignore result (is deferred, so is just inner unless elided)
            Visitor().Visit(inner);
            // eagerly transform nested namespaces (the nesting doesn't need any elision or painting done)
            var original = EmitContext().MostOriginal(inner);
            var id = AstUtil.GetNodeId(original);
            lateStatementReplacementMap.TryGetValue(id, out var body);
            lateStatementReplacementMap.Remove(id);
            return Factory().UpdateModuleDeclaration(
                input,
                mods,
                keyword,
                input.Name(),
                attributes,
                body);
        }
        return Factory().UpdateModuleDeclaration(
            input,
            mods,
            keyword,
            input.Name(),
            attributes,
            null);
    }

    internal Node stripExportModifiers(Node statement)
    {
        if (statement == null)
        {
            return null;
        }
        var parseNode = EmitContext().ParseNode(statement);
        if (AstUtil.IsImportEqualsDeclaration(statement) || (parseNode != null && resolver.GetEffectiveDeclarationFlags(parseNode, ModifierFlags.Default) != 0) || !AstUtil.CanHaveModifiers(statement))
        {
            // `export import` statements should remain as-is, as imports are _not_ implicitly exported in an ambient namespace
            // Likewise, `export default` classes and the like and just be `default`, so we preserve their `export` modifiers, too
            return statement;
        }

        var oldFlags = AstUtil.GetCombinedModifierFlags(statement);
        if ((oldFlags & ModifierFlags.Export) == 0)
        {
            return statement;
        }
        var newFlags = oldFlags & (ModifierFlags.All ^ ModifierFlags.Export);
        var modifiers = AstUtil.CreateModifiersFromModifierFlags(newFlags, Factory().NewModifier);
        return AstUtil.ReplaceModifiers(Factory().AsNodeFactory(), statement, Factory().NewModifierList(modifiers));
    }

    /// <summary>
    /// buildClassMembers builds the member list for a class-like node (ClassDeclaration or ClassExpression).
    /// It handles parameter properties, private identifiers, late-bound index signatures, and visited members.
    /// Extra members (e.g., this-property assignments from JS files) can be passed via extraMembers.
    /// </summary>
    internal NodeList buildClassMembers(Node classNode, NodeSlice extraMembers)
    {
        var ctor = AstUtil.GetFirstConstructorWithBody(classNode);
        var parameterProperties = new List<Node>();
        if (ctor != null)
        {
            var oldDiag = state.diagnosticContext;
            foreach (var param in ctor.AsConstructorDeclaration().Parameters.Nodes)
            {
                if (!AstUtil.HasSyntacticModifier(param, ModifierFlags.ParameterPropertyModifier) || shouldStripInternal(param))
                {
                    continue;
                }
                state.diagnosticContext = diagnosticContextForNode(param);
                if (param.Name().Kind == Kind.Identifier)
                {
                    var updated = Factory().NewPropertyDeclaration(
                        ensureModifiers(param),
                        param.Name(),
                        param.QuestionToken(),
                        ensureType(param, false),
                        ensureNoInitializer(param));
                    preserveJsDoc(updated, param);
                    parameterProperties.Add(updated);
                }
                else
                {
                    // Pattern - this is currently an error, but we emit declarations for it somewhat correctly
                    parameterProperties.AddRange(walkBindingPattern(param.Name().AsBindingPattern(), param));
                }
            }
            state.diagnosticContext = oldDiag;
        }

        // When the class has at least one private identifier, create a unique constant identifier to retain the nominal typing behavior
        // Prevents other classes with the same public members from being used in place of the current class
        Node privateIdentifier = null;
        if (CoreUtil.Some<Node>(classNode.ClassLikeData().Members.Nodes, member => member.Name() != null && AstUtil.IsPrivateIdentifier(member.Name())))
        {
            privateIdentifier = Factory().NewPropertyDeclaration(null, Factory().NewPrivateIdentifier("#private"), null, null, null);
        }

        var lateIndexes = resolver.CreateLateBoundIndexSignatures(
            classNode,
            enclosingDeclaration,
            declarationEmitNodeBuilderFlags,
            declarationEmitInternalNodeBuilderFlags,
            tracker);

        var memberNodes = new List<Node>(classNode.ClassLikeData().Members.Nodes.Length);
        if (privateIdentifier != null)
        {
            memberNodes.Add(privateIdentifier);
        }
        memberNodes.AddRange(lateIndexes ?? []);
        memberNodes.AddRange(parameterProperties);
        memberNodes.AddRange(extraMembers);
        var visitResult = Visitor().VisitNodes(classNode.ClassLikeData().Members);
        if (visitResult != null && visitResult.Nodes.Length > 0)
        {
            memberNodes.AddRange(visitResult.Nodes);
        }
        return Factory().NewNodeList(memberNodes.ToArray());
    }

    internal Node transformClassDeclaration(ClassDeclaration input)
    {
        var previousEnclosingDeclaration = enclosingDeclaration;
        enclosingDeclaration = input.AsNode();
        try
        {
            state.errorNameNode = input.Name();
            tracker.PushErrorFallbackNode(input.AsNode());
            try
            {
                var modifiers = ensureModifiers(input.AsNode());
                var typeParameters = ensureTypeParams(input.AsNode(), input.TypeParameters);

                // Collect this.x property assignments from constructors and static blocks in JS files
                Node[] extraMembers = null;
                if (AstUtil.IsInJSFile(input.AsNode()))
                {
                    extraMembers = collectThisPropertyAssignments(input.AsNode());
                }

                var members = buildClassMembers(input.AsNode(), extraMembers);

                var extendsClause = AstUtil.GetClassExtendsHeritageElement(input.AsNode());

                if (extendsClause != null && !AstUtil.IsEntityNameExpression(extendsClause.AsExpressionWithTypeArguments().Expression) && extendsClause.AsExpressionWithTypeArguments().Expression.Kind != Kind.NullKeyword)
                {
                    tracker.ReportInferenceFallback(extendsClause.AsExpressionWithTypeArguments().Expression); // Add an isolated declarations error on this extends clause
                    var oldId = "default";
                    if (AstUtil.NodeIsPresent(input.Name()) && AstUtil.IsIdentifier(input.Name()) && input.Name().Text().Length > 0)
                    {
                        oldId = input.Name().Text();
                    }
                    var newId = Factory().NewUniqueNameEx(oldId + "_base", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });
                    state.diagnosticContext = customDiagnosticContext(_ => new SymbolAccessibilityDiagnostic
                    {
                        diagnosticMessage = Diagnostics.X_extends_clause_of_exported_class_0_has_or_is_using_private_name_1,
                        errorNode = extendsClause,
                        typeName = input.Name(),
                    });

                    var varDecl = Factory().NewVariableDeclaration(
                        newId,
                        null,
                        resolver.CreateTypeOfExpression(extendsClause.Expression(), input.AsNode(), declarationEmitNodeBuilderFlags, declarationEmitInternalNodeBuilderFlags, tracker),
                        null);
                    ModifierList mods = null;
                    if (needsDeclare)
                    {
                        mods = Factory().NewModifierList([Factory().NewModifier(Kind.DeclareKeyword)]);
                    }
                    var statement = Factory().NewVariableStatement(
                        mods,
                        Factory().NewVariableDeclarationList(Factory().NewNodeList([varDecl]), NodeFlags.Const));
                    var newHeritageClause = Factory().UpdateHeritageClause(
                        extendsClause.Parent.AsHeritageClause(),
                        extendsClause.Parent.AsHeritageClause().Token,
                        Factory().NewNodeList([
                            Factory().UpdateExpressionWithTypeArguments(
                                extendsClause.AsExpressionWithTypeArguments(),
                                newId,
                                Visitor().VisitNodes(extendsClause.AsExpressionWithTypeArguments().TypeArguments)),
                        ]));
                    var retainedHeritageClauses = Visitor().VisitNodes(input.HeritageClauses); // should just be `implements`
                    var heritageList = new List<Node> { newHeritageClause };
                    if (retainedHeritageClauses != null && retainedHeritageClauses.Nodes.Length > 0)
                    {
                        heritageList.AddRange(retainedHeritageClauses.Nodes);
                    }
                    var heritageClauses = Factory().NewNodeList(heritageList.ToArray());

                    return Factory().NewSyntaxList([
                        statement,
                        Factory().UpdateClassDeclaration(
                            input,
                            modifiers,
                            input.Name(),
                            typeParameters,
                            heritageClauses,
                            members),
                    ]);
                }

                return Factory().UpdateClassDeclaration(
                    input,
                    modifiers,
                    input.Name(),
                    typeParameters,
                    Visitor().VisitNodes(input.HeritageClauses),
                    members);
            }
            finally
            {
                tracker.PopErrorFallbackNode();
            }
        }
        finally
        {
            enclosingDeclaration = previousEnclosingDeclaration;
        }
    }

    internal Node visitThisPropertyAssignments(Node node)
    {
        Node thisTarget;
        var isStatic = false;
        var thisContainer = AstUtil.GetThisContainer(node, false, false);
        thisTarget = thisContainer.Parent;
        if (thisTarget == null)
        {
            return node; // thisContainer was source file, can't have expando-this
        }
        if (AstUtil.HasStaticModifier(thisContainer) || AstUtil.IsClassStaticBlockDeclaration(thisContainer))
        {
            isStatic = true;
        }
        if (thisTarget != enclosingDeclaration)
        {
            return node; // stop searching within new `this` contexts
        }
        switch (AstUtil.GetAssignmentDeclarationKind(node))
        {
            case JSDeclarationKind.ThisProperty:
            {
                var name = AstUtil.GetNameOfDeclaration(node);
                var @base = resolver.GetReferencedMemberValueDeclaration(node);
                var key = getThisPropertyAssignmentKey(name, node, isStatic);
                if (@base == null || seenProperties.Contains(key))
                {
                    break;
                }
                seenProperties.Add(key);

                // problem: this prop might be overriding a prop from a base type. The checker has special bails for override compat comparisons for binary expression properties,
                // but what we transform to won't - so we either need to match the base type (for example, if it's a getter/setter) or emit nothing
                // See `checkKindsOfPropertyMemberOverrides` in the checker for what we're trying to satisfy here
                if (thisTarget.ClassLikeData().HeritageClauses != null && thisTarget.ClassLikeData().HeritageClauses.Nodes.Length > 0 && !isClassExtendingNull(thisTarget))
                {
                    // there is a base type any assignments might be "from"
                    tracker.ReportInferenceFallback(thisTarget); // Add an isolated declarations error on this class - we can't know how to transform this prop into an assignment without referring to type information
                    if (resolver.IsThisPropertyAssignmentDeclarationRedundant(node))
                    {
                        break; // skip assignments whose member is already provided by an `extends` base type (an inherited accessor/method, or an identical inherited property)
                        // TODO: If the property has an explicit `@type` annotation, we should probably emit it (maybe with an `override` modifier) instead of skipping it
                    }
                }

                var modifierFlags = ensureModifierFlags(node);
                if (isStatic)
                {
                    modifierFlags |= ModifierFlags.Static;
                }
                ModifierList mods = null;
                if (modifierFlags != ModifierFlags.None)
                {
                    mods = Factory().NewModifierList(AstUtil.CreateModifiersFromModifierFlags(modifierFlags, Factory().NewModifier));
                }
                if (AstUtil.HasDynamicName(node))
                {
                    if (!TransformersUtil.IsSimpleInlineableExpression(name))
                    {
                        break; // Member either becomes an index signature or is a reassignment
                    }
                    checkName(node);
                    name = Factory().NewComputedPropertyName(name); // Convert `this[foo] = expr` to `[foo]: Type`
                }
                if (AstUtil.GetTextOfPropertyName(name) == "constructor")
                {
                    break; // `constructor` is a builtin class member, not allowed to redeclare it
                }
                if (AstUtil.IsIdentifier(name) && !ScannerUtil.IsIdentifierText(name.Text(), LanguageVariant.Standard))
                {
                    name = Factory().NewStringLiteralFromNode(name);
                }
                var prop = Factory().NewPropertyDeclaration(
                    mods,
                    name,
                    null,
                    ensureType(node, false),
                    null);
                if (AstUtil.IsExpressionStatement(node.Parent))
                {
                    preserveJsDoc(prop, node.Parent);
                }
                thisPropertyAssignmentsCollected.Add(prop);
                break;
            }
        }
        return thisPropertyVisitor.VisitEachChild(node);
    }
}

public static partial class DeclarationsUtil
{
    internal static bool isClassExtendingNull(Node node)
    {
        if (node == null)
        {
            return false;
        }
        var extendsClause = AstUtil.GetHeritageClause(node, Kind.ExtendsKeyword);
        if (extendsClause == null)
        {
            return false;
        }
        var types = extendsClause.AsHeritageClause().Types;
        if (types == null || types.Nodes.Length != 1)
        {
            return false;
        }
        var expr = types.Nodes[0].AsExpressionWithTypeArguments().Expression;
        return expr != null && expr.Kind == Kind.NullKeyword;
    }
}

public sealed partial class DeclarationTransformer
{
    /// <summary>
    /// collectThisPropertyAssignments finds `this.x = expr` assignments in constructors, methods, and static blocks
    /// of JS classes and synthesizes PropertyDeclaration nodes for each unique property name.
    /// </summary>
    internal Node[] collectThisPropertyAssignments(Node classNode)
    {
        var members = classNode.ClassLikeData().Members;
        var seen = new HashSet<thisPropertyAssignmentKey>();
        // Pre-populate seen with existing direct member nodes to avoid duplicates
        foreach (var member in members.Nodes)
        {
            if (member.Name() != null)
            {
                var isStatic = AstUtil.IsStatic(member);
                seen.Add(getThisPropertyAssignmentKey(member.Name(), member, isStatic));
            }
        }
        seenProperties = seen;
        thisPropertyAssignmentsCollected = new List<Node>();
        try
        {
            foreach (var n in members.Nodes)
            {
                thisPropertyVisitor.VisitEachChild(n);
            }
            return thisPropertyAssignmentsCollected.ToArray();
        }
        finally
        {
            thisPropertyAssignmentsCollected = null;
            seenProperties.Clear();
        }
    }

    internal List<Node> walkBindingPattern(BindingPattern pattern, Node param)
    {
        var elems = new List<Node>();
        foreach (var elem in pattern.Elements.Nodes)
        {
            if (AstUtil.IsOmittedExpression(elem))
            {
                continue;
            }
            if (AstUtil.IsBindingPattern(elem.Name()))
            {
                elems.AddRange(walkBindingPattern(elem.Name().AsBindingPattern(), param));
                continue;
            }
            elems.Add(Factory().NewPropertyDeclaration(
                ensureModifiers(param),
                elem.Name(),
                null, /*questionOrExclamationToken*/
                ensureType(elem, false),
                null)); /*initializer*/
        }
        return elems;
    }

    internal Node transformVariableStatement(VariableStatement input)
    {
        var visible = false;
        foreach (var decl in input.DeclarationList.AsVariableDeclarationList().Declarations.Nodes)
        {
            visible = getBindingNameVisible(resolver, decl);
            if (visible)
            {
                break;
            }
        }
        if (!visible)
        {
            return null;
        }

        Node[] inputNodes = input.DeclarationList.AsVariableDeclarationList().Declarations.Nodes;
        List<Node> extraImports = null;
        if (state.currentSourceFile.CommonJSModuleIndicator != null)
        {
            var normalDeclarations = new List<Node>();
            var imports = new List<Node>();
            var partialImports = new List<Node>();
            foreach (var n in inputNodes)
            {
                if (!AstUtil.IsVariableDeclarationInitializedToRequire(n))
                {
                    normalDeclarations.Add(n);
                }
                else if (canTransformCjsRequireToImport(n))
                {
                    imports.Add(n);
                }
                else
                {
                    // dynamic, nested and rest bindings are declared as variables, and static identifier bindings are imported
                    normalDeclarations.Add(n);
                    partialImports.Add(n);
                }
            }
            inputNodes = normalDeclarations.ToArray();
            var (visitedImports, _) = Visitor().VisitSlice(imports.ToArray());
            extraImports = new List<Node>(visitedImports.ToArray());
            foreach (var n in partialImports)
            {
                // match visitDeclarationSubtree's @internal and visibility checks
                if (shouldStripInternal(n) || isDeclarationAndNotVisible(EmitContext(), resolver, n))
                {
                    continue;
                }
                var imp = transformCjsRequireVariableDeclaration(n.AsVariableDeclaration());
                if (imp != null)
                {
                    extraImports.Add(imp);
                }
            }
        }

        var (nodes, _) = Visitor().VisitSlice(inputNodes);
        if (nodes == null || nodes.Length == 0)
        {
            if (extraImports != null && extraImports.Count > 0)
            {
                return Factory().NewSyntaxList(extraImports.ToArray());
            }
            return null;
        }
        var nodeList = Factory().NewNodeList(nodes);

        var modifiers = ensureModifiers(input.AsNode());

        Node declList;
        if (AstUtil.IsVarUsing(input.DeclarationList) || AstUtil.IsVarAwaitUsing(input.DeclarationList))
        {
            declList = Factory().NewVariableDeclarationList(nodeList, NodeFlags.Const);
            EmitContext().SetOriginal(declList, input.DeclarationList);
            EmitContext().SetCommentRange(declList, input.DeclarationList.Loc);
            declList.Loc = input.DeclarationList.Loc;
        }
        else
        {
            declList = Factory().UpdateVariableDeclarationList(input.DeclarationList.AsVariableDeclarationList(), nodeList, input.DeclarationList.Flags);
        }
        var res = Factory().UpdateVariableStatement(input, modifiers, declList);
        if (extraImports != null && extraImports.Count > 0)
        {
            extraImports.Add(res);
            return Factory().NewSyntaxList(extraImports.ToArray());
        }
        return res;
    }

    internal Node transformEnumDeclaration(EnumDeclaration input)
    {
        return Factory().UpdateEnumDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            input.Name(),
            Factory().NewNodeList((CoreUtil.MapNonNil<Node, Node>(input.Members.Nodes, m =>
            {
                if (shouldStripInternal(m))
                {
                    return null;
                }

                // Rewrite enum values to their constants, if available
                var enumValue = resolver.GetEnumMemberValue(m);

                if (state.isolatedDeclarations && m.Initializer() != null && enumValue.HasExternalReferences &&
                    // This will be its own compiler error instead, so don't report.
                    !AstUtil.IsComputedPropertyName(m.Name()))
                {
                    state.addDiagnostic(createDiagnosticForNode(m, Diagnostics.Enum_member_initializers_must_be_computable_without_references_to_external_symbols_with_isolatedDeclarations));
                }

                Node newInitializer;
                switch (enumValue.Value)
                {
                    case Number value:
                        if (value.IsInf())
                        {
                            if ((double)value > 0)
                            {
                                newInitializer = Factory().NewIdentifier("Infinity");
                            }
                            else
                            {
                                newInitializer = Factory().NewPrefixUnaryExpression(Kind.MinusToken, Factory().NewIdentifier("Infinity"));
                            }
                        }
                        else if (value.IsNaN())
                        {
                            newInitializer = Factory().NewIdentifier("NaN");
                        }
                        else if ((double)value >= 0)
                        {
                            newInitializer = Factory().NewNumericLiteral(value.String(), TokenFlags.None);
                        }
                        else
                        {
                            newInitializer = Factory().NewPrefixUnaryExpression(
                                Kind.MinusToken,
                                Factory().NewNumericLiteral((-value).String(), TokenFlags.None));
                        }
                        break;
                    case string value:
                        newInitializer = Factory().NewStringLiteral(value, TokenFlags.None);
                        break;
                    default:
                        // nil
                        newInitializer = null;
                        break;
                }
                var result = Factory().UpdateEnumMember(m.AsEnumMember(), m.Name(), newInitializer);
                preserveJsDoc(result, m);
                return result;
            }) ?? []).ToArray()));
    }

    internal ModifierList ensureModifiers(Node node)
    {
        var currentFlags = AstUtil.GetCombinedModifierFlags(EmitContext().ParseNode(node)) & ModifierFlags.All;
        var newFlags = ensureModifierFlags(node);
        if (currentFlags == newFlags)
        {
            // Elide decorators
            var mods = node.Modifiers();
            if (mods == null)
            {
                return mods;
            }
            if (canReuseModifierNodes(mods.Nodes))
            {
                return Factory().NewModifierList(CoreUtil.Filter(mods.Nodes, AstUtil.IsModifier));
            }
        }
        var result = AstUtil.CreateModifiersFromModifierFlags(newFlags, Factory().NewModifier);
        if (result == null || result.Length == 0)
        {
            return null;
        }
        return Factory().NewModifierList(result);
    }

    internal ModifierFlags ensureModifierFlags(Node node)
    {
        var mask = ModifierFlags.All ^ (ModifierFlags.Public | ModifierFlags.Async | ModifierFlags.Override); // No async and override modifiers in declaration files
        var additions = ModifierFlags.None;
        if (needsDeclare && !isAlwaysType(node))
        {
            additions = ModifierFlags.Ambient;
        }
        var parentIsFile = node.Parent.Kind == Kind.SourceFile;
        if (!parentIsFile)
        {
            mask ^= ModifierFlags.Ambient;
            additions = ModifierFlags.None;
        }
        if (AstUtil.IsImplicitlyExportedJSDocDeclaration(node))
        {
            additions |= ModifierFlags.Export;
        }
        return maskModifierFlags(node, mask, additions);
    }

    internal NodeList ensureTypeParams(Node node, NodeList @params)
    {
        if (resolver.GetEffectiveDeclarationFlags(EmitContext().ParseNode(node), ModifierFlags.Private) != 0)
        {
            return null;
        }
        NodeList typeParameters;
        if ((typeParameters = Visitor().VisitNodes(@params)) != null)
        {
            return typeParameters;
        }
        var oldErrorNameNode = state.errorNameNode;
        state.errorNameNode = node.Name();
        symbolAccessibilityDiagnosticContext oldDiag = default;
        if (!suppressNewDiagnosticContexts)
        {
            oldDiag = state.diagnosticContext;
            if (canProduceDiagnostics(node))
            {
                state.diagnosticContext = diagnosticContextForNode(node);
            }
        }

        var data = node.FunctionLikeData();
        if (data != null && data.FullSignature != null)
        {
            var nodes = resolver.CreateTypeParametersOfSignatureDeclaration(node, enclosingDeclaration, declarationEmitNodeBuilderFlags, declarationEmitInternalNodeBuilderFlags, tracker);
            if (nodes != null)
            {
                typeParameters = new NodeList
                {
                    Loc = node.Loc,
                    Nodes = nodes,
                };
            }
        }

        state.errorNameNode = oldErrorNameNode;
        if (!suppressNewDiagnosticContexts)
        {
            state.diagnosticContext = oldDiag;
        }
        return typeParameters;
    }

    internal NodeList updateParamList(Node node, NodeList @params)
    {
        if (resolver.GetEffectiveDeclarationFlags(EmitContext().ParseNode(node), ModifierFlags.Private) != 0 || @params.Nodes.Length == 0)
        {
            return Factory().NewNodeList([]);
        }
        var results = new Node[@params.Nodes.Length];
        for (var i = 0; i < @params.Nodes.Length; i++)
        {
            results[i] = ensureParameter(@params.Nodes[i].AsParameterDeclaration());
        }
        return Factory().NewNodeList(results);
    }

    internal Node ensureParameter(ParameterDeclaration p)
    {
        var oldDiag = state.diagnosticContext;
        if (!suppressNewDiagnosticContexts)
        {
            state.diagnosticContext = diagnosticContextForNode(p.AsNode());
        }
        Node questionToken = null;
        if (resolver.IsOptionalParameter(p.AsNode()))
        {
            if (p.QuestionToken != null)
            {
                questionToken = p.QuestionToken;
            }
            else
            {
                questionToken = Factory().NewToken(Kind.QuestionToken);
            }
        }
        var result = Factory().UpdateParameterDeclaration(
            p,
            null,
            p.DotDotDotToken,
            bindingNameVisitor.VisitNode(p.Name()),
            questionToken,
            ensureType(p.AsNode(), true),
            ensureNoInitializer(p.AsNode()));
        state.diagnosticContext = oldDiag;
        return result;
    }

    internal Node ensureNoInitializer(Node node)
    {
        if (shouldPrintWithInitializer(node))
        {
            var unwrappedInitializer = unwrapParenthesizedExpression(node.Initializer());
            if (!AstUtil.IsPrimitiveLiteralValue(unwrappedInitializer, true))
            {
                tracker.ReportInferenceFallback(node);
            }
            return resolver.CreateLiteralConstValue(EmitContext().ParseNode(node), tracker);
        }
        return null;
    }

    internal Node visitBindingName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.OmittedExpression:
                return node;
            case Kind.ArrayBindingPattern:
            case Kind.ObjectBindingPattern:
                return bindingNameVisitor.VisitEachChild(node);
            case Kind.BindingElement:
                if (node.PropertyName() != null && AstUtil.IsComputedPropertyName(node.PropertyName()) && AstUtil.IsEntityNameExpression(node.PropertyName().Expression()))
                {
                    checkEntityNameVisibility(node.PropertyName().Expression(), enclosingDeclaration);
                }
                return Factory().UpdateBindingElement(node.AsBindingElement(), node.AsBindingElement().DotDotDotToken, node.PropertyName(), bindingNameVisitor.VisitNode(node.Name()), null /*initializer*/);
            default:
                return node;
        }
    }

    internal Node transformImportEqualsDeclaration(ImportEqualsDeclaration decl)
    {
        if (!resolver.IsDeclarationVisible(decl.AsNode()))
        {
            return null;
        }
        if (decl.ModuleReference.Kind == Kind.ExternalModuleReference)
        {
            // Rewrite external module names if necessary
            var specifier = AstUtil.GetExternalModuleImportEqualsDeclarationExpression(decl.AsNode());
            return Factory().UpdateImportEqualsDeclaration(
                decl,
                decl.Modifiers(),
                decl.IsTypeOnly,
                decl.Name(),
                Factory().UpdateExternalModuleReference(decl.ModuleReference.AsExternalModuleReference(), rewriteModuleSpecifier(decl.AsNode(), specifier)));
        }
        else
        {
            var oldDiag = state.diagnosticContext;
            state.diagnosticContext = diagnosticContextForNode(decl.AsNode());
            checkEntityNameVisibility(decl.ModuleReference, enclosingDeclaration);
            state.diagnosticContext = oldDiag;
            return decl.AsNode();
        }
    }

    internal Node transformImportDeclaration(ImportDeclaration decl)
    {
        if (decl.ImportClause == null)
        {
            // import "mod" - possibly needed for side effects? (global interface patches, module augmentations, etc)
            return Factory().UpdateImportDeclaration(
                decl,
                decl.Modifiers(),
                decl.ImportClause,
                rewriteModuleSpecifier(decl.AsNode(), decl.ModuleSpecifier),
                decl.Attributes);
        }
        var phaseModifier = decl.ImportClause.AsImportClause().PhaseModifier;
        if (phaseModifier == Kind.DeferKeyword)
        {
            phaseModifier = Kind.Unknown;
        }
        // The `importClause` visibility corresponds to the default's visibility.
        Node visibleDefaultBinding = null;
        if (decl.ImportClause != null && decl.ImportClause.Name() != null && resolver.IsDeclarationVisible(decl.ImportClause))
        {
            visibleDefaultBinding = decl.ImportClause.Name();
        }
        if (decl.ImportClause.AsImportClause().NamedBindings == null)
        {
            // No named bindings (either namespace or list), meaning the import is just default or should be elided
            if (visibleDefaultBinding == null)
            {
                return null;
            }
            return Factory().UpdateImportDeclaration(
                decl,
                decl.Modifiers(),
                Factory().UpdateImportClause(
                    decl.ImportClause.AsImportClause(),
                    phaseModifier,
                    visibleDefaultBinding,
                    null /*namedBindings*/),
                rewriteModuleSpecifier(decl.AsNode(), decl.ModuleSpecifier),
                decl.Attributes);
        }
        if (decl.ImportClause.AsImportClause().NamedBindings.Kind == Kind.NamespaceImport)
        {
            // Namespace import (optionally with visible default)
            Node namedBindings = null;
            if (resolver.IsDeclarationVisible(decl.ImportClause.AsImportClause().NamedBindings))
            {
                namedBindings = decl.ImportClause.AsImportClause().NamedBindings;
            }
            if (visibleDefaultBinding == null && namedBindings == null)
            {
                return null;
            }
            return Factory().UpdateImportDeclaration(
                decl,
                decl.Modifiers(),
                Factory().UpdateImportClause(
                    decl.ImportClause.AsImportClause(),
                    phaseModifier,
                    visibleDefaultBinding,
                    namedBindings),
                rewriteModuleSpecifier(decl.AsNode(), decl.ModuleSpecifier),
                decl.Attributes);
        }
        // Named imports (optionally with visible default)
        var bindingList = CoreUtil.Filter(
            decl.ImportClause.AsImportClause().NamedBindings.Elements(),
            b => resolver.IsDeclarationVisible(b));
        if ((bindingList != null && bindingList.Length > 0) || visibleDefaultBinding != null)
        {
            Node namedImports = null;
            if (bindingList != null && bindingList.Length > 0)
            {
                namedImports = Factory().UpdateNamedImports(
                    decl.ImportClause.AsImportClause().NamedBindings.AsNamedImports(),
                    Factory().NewNodeList(bindingList));
            }
            return Factory().UpdateImportDeclaration(
                decl,
                decl.Modifiers(),
                Factory().UpdateImportClause(
                    decl.ImportClause.AsImportClause(),
                    phaseModifier,
                    visibleDefaultBinding,
                    namedImports),
                rewriteModuleSpecifier(decl.AsNode(), decl.ModuleSpecifier),
                decl.Attributes);
        }
        // Augmentation of export depends on import
        if (resolver.IsImportRequiredByAugmentation(decl))
        {
            if (state.isolatedDeclarations)
            {
                state.addDiagnostic(createDiagnosticForNode(decl.AsNode(), Diagnostics.Declaration_emit_for_this_file_requires_preserving_this_import_for_augmentations_This_is_not_supported_with_isolatedDeclarations));
            }
            return Factory().UpdateImportDeclaration(
                decl,
                decl.Modifiers(),
                null /*importClause*/,
                rewriteModuleSpecifier(decl.AsNode(), decl.ModuleSpecifier),
                decl.Attributes);
        }
        // Nothing visible
        return null;
    }

    internal Node transformJSDocTypeExpression(JSDocTypeExpression input)
    {
        return Visitor().Visit(input.Type);
    }

    internal Node transformJSDocTypeLiteral(JSDocTypeLiteral input)
    {
        var (members, _) = Visitor().VisitSlice(input.JSDocPropertyTags);
        var replacement = Factory().NewTypeLiteralNode(Factory().NewNodeList(members));
        EmitContext().SetOriginal(replacement, input.AsNode());
        return replacement;
    }

    internal Node transformJSDocPropertyTag(JSDocParameterOrPropertyTag input)
    {
        var replacement = Factory().NewPropertySignatureDeclaration(
            null,
            Visitor().Visit(input.TagName),
            null,
            Visitor().Visit(input.TypeExpression),
            null);
        EmitContext().SetOriginal(replacement, input.AsNode());
        return replacement;
    }

    internal Node transformJSDocAllType(JSDocAllType input)
    {
        var replacement = Factory().NewKeywordTypeNode(Kind.AnyKeyword);
        EmitContext().SetOriginal(replacement, input.AsNode());
        return replacement;
    }

    internal Node transformJSDocNullableType(JSDocNullableType input)
    {
        var replacement = Factory().NewUnionTypeNode(Factory().NewNodeList([
            Visitor().Visit(input.Type),
            Factory().NewLiteralTypeNode(Factory().NewKeywordExpression(Kind.NullKeyword)),
        ]));
        EmitContext().SetOriginal(replacement, input.AsNode());
        return replacement;
    }

    internal Node transformJSDocNonNullableType(JSDocNonNullableType input)
    {
        return Visitor().Visit(input.Type);
    }

    internal Node transformJSDocVariadicType(JSDocVariadicType input)
    {
        var replacement = Factory().NewArrayTypeNode(Visitor().Visit(input.Type));
        EmitContext().SetOriginal(replacement, input.AsNode());
        return replacement;
    }

    internal Node transformJSDocOptionalType(JSDocOptionalType input)
    {
        var replacement = Factory().NewUnionTypeNode(Factory().NewNodeList([
            Visitor().Visit(input.Type),
            Factory().NewKeywordTypeNode(Kind.UndefinedKeyword),
        ]));
        EmitContext().SetOriginal(replacement, input.AsNode());
        return replacement;
    }

    internal Node getNameExpressionPreferringIdentifier(Node nameExpr)
    {
        if (AstUtil.IsNumericLiteral(nameExpr))
        {
            // Numeric property names are string properties in JS; convert to string literal
            nameExpr = Factory().NewStringLiteral(nameExpr.Text(), TokenFlags.None);
        }
        if (AstUtil.IsStringLiteralLike(nameExpr) && ScannerUtil.IsIdentifierText(nameExpr.Text(), LanguageVariant.Standard))
        {
            var result = Factory().NewIdentifier(nameExpr.Text()); // prefer non-string literal names where possible
            var kwKind = ScannerUtil.IdentifierToKeywordKind(result.AsIdentifier());
            // keep keywords as strings, except `default`, which has special reformulations in the transformer
            if (kwKind == Kind.Unknown || kwKind == Kind.DefaultKeyword)
            {
                // fake this into a parse tree node so the reference resolver resolves the node via `resolveName`
                result.Parent = nameExpr.Parent;
                result.Flags &= ~NodeFlags.Synthesized;
                // intentionally leave Loc unset so the string isn't used as the text source of the identifier
                return result;
            }
        }
        if (AstUtil.IsNoSubstitutionTemplateLiteral(nameExpr))
        {
            // template literals aren't valid module export names
            return Factory().NewStringLiteral(nameExpr.Text(), TokenFlags.None);
        }
        return nameExpr;
    }
}

public static partial class DeclarationsUtil
{
    internal static bool isNotDeclareModifier(Node mod)
    {
        return mod.Kind != Kind.DeclareKeyword;
    }
}

public sealed partial class DeclarationTransformer
{
    internal Node stripDeclareModifiers(Node node)
    {
        if (node == null)
        {
            return null;
        }
        var mods = node.Modifiers();
        if (mods != null)
        {
            var flags = node.ModifierFlags();
            if ((flags & ModifierFlags.Ambient) != 0)
            {
                var filtered = CoreUtil.Filter(mods.Nodes, isNotDeclareModifier);
                node.AsMutable().SetModifiers(Factory().NewModifierList(filtered));
            }
        }
        return node; // no need to recur into children, only strip at top-level
    }

    internal Node visitCJSExportAssignments(Node expression)
    {
        if (expression != null)
        {
            var (_, savedDiag) = setupDiagnosticContext(expression);
            try
            {
                switch (AstUtil.GetAssignmentDeclarationKind(expression))
                {
                    case JSDeclarationKind.ModuleExports:
                        if (state.currentSourceFile.CommonJSModuleIndicator != null)
                        {
                            var result = transformExportAssignment(expression.Parent, expression, expression.AsBinaryExpression().Right, true /*isExportEquals*/);
                            if (result != null)
                            {
                                cjsExportAssignment = result;
                                resultHasScopeMarker = true;
                                resultHasExternalModuleIndicator = true;
                            }
                        }
                        break;
                }
                return cjsExportAssignmentVisitor.VisitEachChild(expression); // recur through the whole tree, looking for module.exports=
            }
            finally
            {
                restoreDiagnosticContext(savedDiag);
            }
        }
        return null;
    }

    internal Node visitNestedExpression(Node expression)
    {
        if (expression != null)
        {
            var (_, savedDiag) = setupDiagnosticContext(expression);
            try
            {
                switch (AstUtil.GetAssignmentDeclarationKind(expression))
                {
                    case JSDeclarationKind.Property:
                        transformExpandoAssignment(expression.AsBinaryExpression());
                        break;
                    case JSDeclarationKind.ExportsProperty:
                        if (state.currentSourceFile.CommonJSModuleIndicator != null)
                        {
                            var result = transformCommonJSExport(expression, getNameExpressionPreferringIdentifier(AstUtil.GetElementOrPropertyAccessName(expression.AsBinaryExpression().Left)));
                            if (result != null)
                            {
                                cjsExportMembers ??= new List<Node>();
                                cjsExportMembers.Add(result);
                            }
                        }
                        break;
                    case JSDeclarationKind.ObjectDefinePropertyExports:
                        if (state.currentSourceFile.CommonJSModuleIndicator != null)
                        {
                            var result = transformCommonJSExport(expression, getNameExpressionPreferringIdentifier(expression.Arguments()[1]));
                            if (result != null)
                            {
                                cjsExportMembers ??= new List<Node>();
                                cjsExportMembers.Add(result);
                            }
                        }
                        break;
                }
                return expressionVisitor.VisitEachChild(expression); // recur through the whole tree, looking for special assignments
            }
            finally
            {
                restoreDiagnosticContext(savedDiag);
            }
        }
        return null;
    }

    internal void transformExpandoAssignment(BinaryExpression node)
    {
        var left = node.Left;

        var symbol = node.Symbol();
        if (symbol == null || (symbol.Flags() & SymbolFlags.Assignment) == 0)
        {
            return;
        }

        var ns = AstUtil.GetLeftmostAccessExpression(left);
        if (ns == null || ns.Kind != Kind.Identifier)
        {
            return;
        }

        var declaration = resolver.GetReferencedValueDeclaration(ns);
        if (declaration == null)
        {
            return;
        }

        if (shouldStripInternal(declaration))
        {
            return;
        }

        if (AstUtil.IsVariableDeclaration(declaration) && declaration.Type() != null)
        {
            return;
        }

        if (AstUtil.IsFunctionDeclaration(declaration) && declaration.FunctionLikeData().FullSignature != null)
        {
            return;
        }

        if (AstUtil.IsVariableDeclaration(declaration) && !AstUtil.IsFunctionLike(declaration.Initializer()))
        {
            return; // We're going to add a type, no need to dupe members with a namespace
        }

        var host = declaration.Symbol();
        if (host == null)
        {
            return;
        }

        var name = Factory().NewIdentifier(ns.Text());
        var property = tryGetPropertyName(left);
        if (string.IsNullOrEmpty(property) || !ScannerUtil.IsIdentifierText(property, LanguageVariant.Standard))
        {
            return;
        }

        var hostId = getExpandoHostId(declaration);

        if (AstUtil.IsDeclaration(declaration) && isDeclarationAndNotVisible(EmitContext(), resolver, declaration))
        {
            // The host isn't visible (yet) - printing the type of a visible declaration may still
            // late-mark it as visible (e.g. an exported variable whose type prints as `typeof host`),
            // so defer the assignment to be processed if and when that happens.
            if (!deferredExpandoAssignments.TryGetValue(hostId, out var list))
            {
                list = new List<BinaryExpression>();
                deferredExpandoAssignments[hostId] = list;
            }
            list.Add(node);
            return;
        }

        if (AstUtil.IsFunctionDeclaration(declaration) && !shouldEmitFunctionProperties(declaration.AsFunctionDeclaration()))
        {
            return;
        }

        transformExpandoHost(name, declaration);

        var exportName = Factory().NewIdentifier(property);
        var localName = tryGetNameOfAssignedExpression(node.AsNode());
        if (localName == null && !resolver.IsNameResolvable(enclosingDeclaration, property) && !AstUtil.IsNonContextualKeyword(ScannerUtil.StringToToken(exportName.Text())))
        {
            // use exportName as localName if there won't be any conflicts or keyword issues
            localName = exportName;
        }
        if (localName == null || AstUtil.IsNonContextualKeyword(ScannerUtil.StringToToken(localName.Text())))
        {
            // fallback to a generated name if the localName doesn't exist or is a keyword
            localName = Factory().NewGeneratedNameForNode(node.AsNode());
        }

        var (_, savedDiag) = setupDiagnosticContext(node.AsNode());
        try
        {
            expandoMembers.TryGetValue(hostId, out var existingMembers);
            var preexistingExpandoHasExport = CoreUtil.Some(existingMembers, AstUtil.IsExportDeclaration);

            if (AstUtil.IsIdentifier(node.Right))
            {
                if (!preexistingExpandoHasExport)
                {
                    addExportModifierToExpandoMembers(hostId);
                }
                // alias-like, emit an `export {name}` or `export {name as alias}`
                var result = transformBinaryExpressionToExportDeclaration(node.AsNode(), exportName);
                appendExpandoMembers(hostId, result);
                return;
            }

            ModifierList varModifiers = null;

            if (preexistingExpandoHasExport)
            {
                varModifiers = Factory().NewModifierList(AstUtil.CreateModifiersFromModifierFlags(ModifierFlags.Export, Factory().NewModifier));
            }

            var synthesizedNamespace = Factory().NewModuleDeclaration(null /*modifiers*/, Kind.NamespaceKeyword, name, null, Factory().NewModuleBlock(Factory().NewNodeList([])));
            synthesizedNamespace.Parent = enclosingDeclaration;
            var declarationData = synthesizedNamespace.DeclarationData();
            declarationData.Symbol = host;
            var containerData = synthesizedNamespace.LocalsContainerData();
            containerData.Locals = AstUtil.NewSymbolTable();
            containerData.Locals.Set(localName.Text(), symbol);

            var oldEnclosing = enclosingDeclaration;
            enclosingDeclaration = synthesizedNamespace;
            try
            {
                var statements = new List<Node>
                {
                    Factory().NewVariableStatement(
                        varModifiers,
                        Factory().NewVariableDeclarationList(
                            Factory().NewNodeList([
                                Factory().NewVariableDeclaration(localName, null /*exclamationToken*/, ensureType(node.AsNode(), false), null /*initializer*/),
                            ]),
                            NodeFlags.None)),
                };

                if (localName.Text() != exportName.Text())
                {
                    var namedExports = Factory().NewNamedExports(Factory().NewNodeList([
                        Factory().NewExportSpecifier(false /*isTypeOnly*/, localName, exportName),
                    ]));
                    statements.Add(Factory().NewExportDeclaration(null /*modifiers*/, false /*isTypeOnly*/, namedExports, null /*moduleSpecifier*/, null /*attributes*/));
                    if (!preexistingExpandoHasExport)
                    {
                        // Done before adding statements to expando members to keep the initial variable statement, before we rename anything, private
                        addExportModifierToExpandoMembers(hostId);
                    }
                }

                foreach (var s in statements)
                {
                    appendExpandoMembers(hostId, s);
                }
            }
            finally
            {
                enclosingDeclaration = oldEnclosing;
            }
        }
        finally
        {
            restoreDiagnosticContext(savedDiag);
        }
    }

    // Go: tx.expandoMembers[hostId] = append(tx.expandoMembers[hostId], ...)
    private void appendExpandoMembers(NodeId hostId, Node member)
    {
        if (!expandoMembers.TryGetValue(hostId, out var list))
        {
            list = new List<Node>();
            expandoMembers[hostId] = list;
        }
        list.Add(member);
    }

    internal void addExportModifierToExpandoMembers(NodeId hostId)
    {
        // Add an `export` modifier to all existing expando members so they remain exported after the `export {}` is added
        if (!expandoMembers.TryGetValue(hostId, out var members))
        {
            return;
        }
        foreach (var decl in members)
        {
            // only invoked when `tx.expandoMembers` does not *yet* contain an `export` declaration, so no need to skip one here to prevent `export export {}`
            var modifierFlags = ModifierFlags.Export | AstUtil.GetCombinedModifierFlags(decl);
            decl.AsMutable().SetModifiers(Factory().NewModifierList(AstUtil.CreateModifiersFromModifierFlags(modifierFlags, Factory().NewModifier)));
        }
    }

    internal NodeId getExpandoHostId(Node declaration)
    {
        var root = CoreUtil.IfElse(AstUtil.IsVariableDeclaration(declaration), declaration.Parent.Parent, declaration);
        var id = AstUtil.GetNodeId(EmitContext().MostOriginal(root));
        return id;
    }

    internal void transformExpandoHost(Node name, Node declaration)
    {
        var root = CoreUtil.IfElse(AstUtil.IsVariableDeclaration(declaration), declaration.Parent.Parent, declaration);
        var id = getExpandoHostId(declaration);

        if (expandoHosts.ContainsKey(id))
        {
            return;
        }

        var saveNeedsDeclare = needsDeclare;
        needsDeclare = true;

        var modifierFlags = ensureModifierFlags(root);
        var defaultExport = (modifierFlags & ModifierFlags.Export) != 0 && (modifierFlags & ModifierFlags.Default) != 0;

        needsDeclare = saveNeedsDeclare;

        if (defaultExport)
        {
            modifierFlags |= ModifierFlags.Ambient;
            modifierFlags ^= ModifierFlags.Default;
            modifierFlags ^= ModifierFlags.Export;
        }

        var (_, savedDiag) = setupDiagnosticContext(declaration);
        try
        {
            var modifiers = Factory().NewModifierList(AstUtil.CreateModifiersFromModifierFlags(modifierFlags, Factory().NewModifier));
            var replacement = new List<Node>();

            if (AstUtil.IsFunctionDeclaration(declaration))
            {
                var (typeParameters, parameters, asteriskToken) = extractExpandoHostParams(declaration);
                replacement.Add(Factory().UpdateFunctionDeclaration(declaration.AsFunctionDeclaration(), modifiers, asteriskToken, declaration.Name(), ensureTypeParams(declaration, typeParameters), updateParamList(declaration, parameters), ensureType(declaration, false), null /*fullSignature*/, null /*body*/));
            }
            else if (AstUtil.IsVariableDeclaration(declaration) && AstUtil.IsFunctionExpressionOrArrowFunction(declaration.Initializer()))
            {
                var fn = declaration.Initializer();
                var (typeParameters, parameters, asteriskToken) = extractExpandoHostParams(fn);
                replacement.Add(Factory().NewFunctionDeclaration(modifiers, asteriskToken, Factory().NewIdentifier(name.Text()), ensureTypeParams(fn, typeParameters), updateParamList(fn, parameters), ensureType(fn, false), null /*fullSignature*/, null /*body*/));
            }
            else
            {
                expandoHosts[id] = transformTopLevelDeclaration(declaration);
                return;
            }

            state.reportExpandoFunctionErrors(declaration);

            if (defaultExport)
            {
                if (AstUtil.IsSourceFile(declaration.Parent))
                {
                    resultHasExternalModuleIndicator = true;
                }
                resultHasScopeMarker = true;
                replacement.Add(Factory().NewExportAssignment(null /*modifiers*/, false /*isExportEquals*/, null /*typeNode*/, name));
            }

            // store host result to be added to the output when it's actually visited
            expandoHosts[id] = Factory().NewSyntaxList(replacement.ToArray());
            if (lateStatementReplacementMap.ContainsKey(id))
            {
                lateStatementReplacementMap[id] = createFullExpandoBlock(id);
            }
        }
        finally
        {
            restoreDiagnosticContext(savedDiag);
        }
    }

    internal Node createFullExpandoBlock(NodeId id)
    {
        // Process any expando assignments on this host that were skipped because it wasn't
        // visible when they were collected - if it's still not visible, they simply get
        // re-deferred, and are dropped if the host is never late-marked visible.
        if (deferredExpandoAssignments.TryGetValue(id, out var deferred))
        {
            deferredExpandoAssignments.Remove(id);
            foreach (var assignment in deferred)
            {
                transformExpandoAssignment(assignment);
            }
        }
        expandoHosts.TryGetValue(id, out var n);
        if (expandoMembers.TryGetValue(id, out var addOns))
        {
            ModifierList modifiers = null;
            Node name = null;
            Node[] host = null;
            if (n != null && n.Kind == Kind.SyntaxList)
            {
                // find the first named syntax list element and use its' name & modifiers
                foreach (var c in n.AsSyntaxList().Children)
                {
                    if (c.Name() != null)
                    {
                        name = c.Name().Clone(Factory());
                        if (c.Modifiers() != null)
                        {
                            modifiers = c.Modifiers().Clone(Factory().AsNodeFactory());
                        }
                        break;
                    }
                }
                host = n.AsSyntaxList().Children;
            }
            else if (n != null)
            {
                name = n.Name().Clone(Factory());
                if (n.Modifiers() != null)
                {
                    modifiers = n.Modifiers().Clone(Factory().AsNodeFactory());
                }
                host = [n];
            }
            if (name != null)
            {
                var moduleDecl = Factory().NewModuleDeclaration(
                    modifiers,
                    Kind.NamespaceKeyword,
                    name,
                    null,
                    Factory().NewModuleBlock(Factory().NewNodeList(addOns.ToArray())));
                var members = new Node[(host?.Length ?? 0) + 1];
                host?.CopyTo(members, 0);
                members[^1] = moduleDecl;
                return Factory().NewSyntaxList(members);
            }
        }
        return n;
    }
}

public static partial class DeclarationsUtil
{
    internal static (NodeList typeParameters, NodeList parameters, Node asteriskToken) extractExpandoHostParams(Node node)
    {
        switch (node.Kind)
        {
            case Kind.FunctionExpression:
            {
                var fn = node.AsFunctionExpression();
                return (fn.TypeParameters, fn.Parameters, fn.AsteriskToken);
            }
            case Kind.ArrowFunction:
            {
                var fn = node.AsArrowFunction();
                return (fn.TypeParameters, fn.Parameters, fn.AsteriskToken);
            }
            default:
            {
                var fn = node.AsFunctionDeclaration();
                return (fn.TypeParameters, fn.Parameters, fn.AsteriskToken);
            }
        }
    }
}

public sealed partial class DeclarationTransformer
{
    internal string tryGetPropertyName(Node node)
    {
        if (AstUtil.IsElementAccessExpression(node))
        {
            return resolver.GetElementAccessExpressionName(node.AsElementAccessExpression());
        }
        if (AstUtil.IsPropertyAccessExpression(node))
        {
            return node.Name().Text();
        }
        return "";
    }
}
