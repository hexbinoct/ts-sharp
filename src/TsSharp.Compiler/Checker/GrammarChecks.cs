// Ported from TypeScript v7.1.2: tsc/internal/checker/grammarchecks.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal bool grammarErrorOnFirstToken(Node node, Message message, params ReadOnlySpan<object> args)
    {
        var sourceFile = AstUtil.GetSourceFileOfNode(node);
        if (!hasParseDiagnostics(sourceFile))
        {
            var span = ScannerUtil.GetRangeOfTokenAtPosition(sourceFile, node.Pos());
            addDiagnostic(AstUtil.NewDiagnostic(sourceFile, span, message, args));
            return true;
        }
        return false;
    }

    internal bool grammarErrorAtPos(Node nodeForSourceFile, int start, int length, Message message, params ReadOnlySpan<object> args)
    {
        var sourceFile = AstUtil.GetSourceFileOfNode(nodeForSourceFile);
        if (!hasParseDiagnostics(sourceFile))
        {
            addDiagnostic(AstUtil.NewDiagnostic(sourceFile, CoreUtil.NewTextRange(start, start + length), message, args));
            return true;
        }
        return false;
    }

    internal bool grammarErrorOnNode(Node node, Message message, params ReadOnlySpan<object> args)
    {
        var sourceFile = AstUtil.GetSourceFileOfNode(node);
        if (!hasParseDiagnostics(sourceFile))
        {
            error(node, message, args);
            return true;
        }
        return false;
    }

    internal bool grammarErrorOnNodeSkippedOnNoEmit(Node node, Message message, params ReadOnlySpan<object> args)
    {
        var sourceFile = AstUtil.GetSourceFileOfNode(node);
        if (!hasParseDiagnostics(sourceFile))
        {
            var d = NewDiagnosticForNode(node, message, args);
            d.SetSkippedOnNoEmit();
            addDiagnostic(d);
            return true;
        }
        return false;
    }

    internal bool checkGrammarRegularExpressionLiteral(RegularExpressionLiteral node)
    {
        var sourceFile = AstUtil.GetSourceFileOfNode(node.AsNode());
        if (!hasParseDiagnostics(sourceFile))
        {
            Diagnostic lastError = null;
            if (regExpScanner == null)
            {
                regExpScanner = Scanner.NewScanner();
            }
            regExpScanner.SetScriptTarget(languageVersion);
            regExpScanner.SetLanguageVariant(sourceFile.LanguageVariant);
            regExpScanner.SetOnError((Message message, int start, int length, ReadOnlySpan<object> args) =>
            {
                if (message.Category() == Category.Message && lastError != null && start == lastError.Pos() && length == lastError.Len())
                {
                    // For providing spelling suggestions.
                    var err = AstUtil.NewDiagnostic(null, CoreUtil.NewTextRange(start, start + length), message, args);
                    lastError.AddRelatedInfo(err);
                }
                else if (lastError == null || start != lastError.Pos())
                {
                    lastError = AstUtil.NewDiagnostic(sourceFile, CoreUtil.NewTextRange(start, start + length), message, args);
                    lastError = addDiagnostic(lastError);
                }
            });
            regExpScanner.SetText(sourceFile.Text());
            regExpScanner.ResetTokenState(node.AsNode().Pos());
            regExpScanner.Scan();
            var tokenIsRegularExpressionLiteral = regExpScanner.ReScanSlashToken(true) == Kind.RegularExpressionLiteral;
            regExpScanner.SetText("");
            regExpScanner.SetOnError(null);
            Debug.Assert(tokenIsRegularExpressionLiteral);
            return lastError != null;
        }
        return false;
    }

    internal bool checkGrammarPrivateIdentifierExpression(PrivateIdentifier privId)
    {
        var privIdAsNode = privId.AsNode();
        if (AstUtil.GetContainingClass(privId.AsNode()) == null)
        {
            return grammarErrorOnNode(privId.AsNode(), Diagnostics.Private_identifiers_are_not_allowed_outside_class_bodies);
        }

        if (!AstUtil.IsForInStatement(privId.Parent))
        {
            if (!AstUtil.IsExpressionNode(privIdAsNode))
            {
                return grammarErrorOnNode(privIdAsNode, Diagnostics.Private_identifiers_are_only_allowed_in_class_bodies_and_may_only_be_used_as_part_of_a_class_member_declaration_property_access_or_on_the_left_hand_side_of_an_in_expression);
            }

            var isInOperation = AstUtil.IsBinaryExpression(privId.Parent) && privId.Parent.AsBinaryExpression().OperatorToken.Kind == Kind.InKeyword;
            if (getSymbolForPrivateIdentifierExpression(privIdAsNode) == null && !isInOperation)
            {
                return grammarErrorOnNode(privIdAsNode, Diagnostics.Cannot_find_name_0, privId.Text);
            }
        }

        return false;
    }

    internal bool checkGrammarMappedType(MappedTypeNode node)
    {
        if (len(node.Members?.Nodes) > 0)
        {
            return grammarErrorOnNode(node.Members.Nodes[0], Diagnostics.A_mapped_type_may_not_declare_properties_or_methods);
        }
        return false;
    }

    internal bool checkGrammarDecorator(Decorator decorator)
    {
        var sourceFile = AstUtil.GetSourceFileOfNode(decorator.AsNode());
        if (!hasParseDiagnostics(sourceFile))
        {
            var node = decorator.Expression;

            // DecoratorParenthesizedExpression :
            //   `(` Expression `)`

            if (AstUtil.IsParenthesizedExpression(node))
            {
                return false;
            }

            var canHaveCallExpression = true;
            Node errorNode = null;
            while (true)
            {
                // Allow TS syntax such as non-null assertions and instantiation expressions
                if (AstUtil.IsExpressionWithTypeArguments(node) || AstUtil.IsNonNullExpression(node))
                {
                    node = node.Expression();
                    continue;
                }

                // DecoratorCallExpression :
                //   DecoratorMemberExpression Arguments

                if (AstUtil.IsCallExpression(node))
                {
                    var callExpr = node.AsCallExpression();
                    if (!canHaveCallExpression)
                    {
                        errorNode = node;
                    }
                    if (callExpr.QuestionDotToken != null)
                    {
                        // Even if we already have an error node, error at the `?.` token since it appears earlier.
                        errorNode = callExpr.QuestionDotToken;
                    }
                    node = callExpr.Expression;
                    canHaveCallExpression = false;
                    continue;
                }

                // DecoratorMemberExpression :
                //   IdentifierReference
                //   DecoratorMemberExpression `.` IdentifierName
                //   DecoratorMemberExpression `.` PrivateIdentifier

                if (AstUtil.IsPropertyAccessExpression(node))
                {
                    var propertyAccessExpr = node.AsPropertyAccessExpression();
                    if (propertyAccessExpr.QuestionDotToken != null)
                    {
                        // Even if we already have an error node, error at the `?.` token since it appears earlier.
                        errorNode = propertyAccessExpr.QuestionDotToken;
                    }
                    node = propertyAccessExpr.Expression;
                    canHaveCallExpression = false;
                    continue;
                }

                if (!AstUtil.IsIdentifier(node))
                {
                    // Even if we already have an error node, error at this node since it appears earlier.
                    errorNode = node;
                }

                break;
            }

            if (errorNode != null)
            {
                var err = error(decorator.Expression, Diagnostics.Expression_must_be_enclosed_in_parentheses_to_be_used_as_a_decorator);
                err.AddRelatedInfo(createDiagnosticForNode(errorNode, Diagnostics.Invalid_syntax_in_decorator));
                return true;
            }
        }

        return false;
    }

    internal bool checkGrammarExportDeclaration(ExportDeclaration node)
    {
        if (node.IsTypeOnly && node.ExportClause != null && node.ExportClause.Kind == Kind.NamedExports)
        {
            return checkGrammarTypeOnlyNamedImportsOrExports(node.ExportClause);
        }
        return false;
    }

    internal bool checkGrammarModuleElementContext(Node node, Message errorMessage)
    {
        var isInAppropriateContext = node.Parent.Kind == Kind.SourceFile || node.Parent.Kind == Kind.ModuleBlock || node.Parent.Kind == Kind.ModuleDeclaration;
        if (!isInAppropriateContext)
        {
            grammarErrorOnFirstToken(node, errorMessage);
        }
        return !isInAppropriateContext;
    }

    internal bool checkGrammarModifiers(Node node /*Union[HasModifiers, HasDecorators, HasIllegalModifiers, HasIllegalDecorators]*/)
    {
        if (node.Modifiers() == null)
        {
            return false;
        }
        if (reportObviousDecoratorErrors(node) || reportObviousModifierErrors(node))
        {
            return true;
        }
        if (AstUtil.IsThisParameter(node))
        {
            return grammarErrorOnFirstToken(node, Diagnostics.Neither_decorators_nor_modifiers_may_be_applied_to_this_parameters);
        }
        var blockScopeKind = NodeFlags.None;
        if (AstUtil.IsVariableStatement(node))
        {
            blockScopeKind = node.AsVariableStatement().DeclarationList.Flags & NodeFlags.BlockScoped;
        }
        Node lastStatic = null;
        Node lastDeclare = null;
        Node lastAsync = null;
        Node lastOverride = null;
        Node firstDecorator = null;
        var flags = ModifierFlags.None;
        var sawExportBeforeDecorators = false;
        // We parse decorators and modifiers in four contiguous chunks:
        // [...leadingDecorators, ...leadingModifiers, ...trailingDecorators, ...trailingModifiers]. It is an error to
        // have both leading and trailing decorators.
        var hasLeadingDecorators = false;
        var modifiers = node.ModifierNodes();
        foreach (var modifier in modifiers)
        {
            if (AstUtil.IsDecorator(modifier))
            {
                if (!AstUtil.NodeCanBeDecorated(legacyDecorators, node, node.Parent, node.Parent.Parent))
                {
                    if (node.Kind == Kind.MethodDeclaration && !AstUtil.NodeIsPresent(node.Body()))
                    {
                        return grammarErrorOnFirstToken(node, Diagnostics.A_decorator_can_only_decorate_a_method_implementation_not_an_overload);
                    }
                    else
                    {
                        return grammarErrorOnFirstToken(node, Diagnostics.Decorators_are_not_valid_here);
                    }
                }
                else if (legacyDecorators && (node.Kind == Kind.GetAccessor || node.Kind == Kind.SetAccessor))
                {
                    var accessors = AstUtil.GetAllAccessorDeclarationsForDeclaration(node, getSymbolOfDeclaration(node).Declarations());
                    if (AstUtil.HasDecorators(accessors.FirstAccessor) && node == accessors.SecondAccessor)
                    {
                        return grammarErrorOnFirstToken(node, Diagnostics.Decorators_cannot_be_applied_to_multiple_get_Slashset_accessors_of_the_same_name);
                    }
                }

                // if we've seen any modifiers aside from `export`, `default`, or another decorator, then this is an invalid position
                if ((flags & ~(ModifierFlags.ExportDefault | ModifierFlags.Decorator)) != 0)
                {
                    return grammarErrorOnNode(modifier, Diagnostics.Decorators_are_not_valid_here);
                }

                // if we've already seen leading decorators and leading modifiers, then trailing decorators are an invalid position
                if (hasLeadingDecorators && (flags & ModifierFlags.Modifier) != 0)
                {
                    if (firstDecorator == null)
                    {
                        throw new InvalidOperationException("Expected firstDecorator to be set");
                    }
                    var sourceFile = AstUtil.GetSourceFileOfNode(modifier);
                    if (!hasParseDiagnostics(sourceFile))
                    {
                        var err = error(modifier, Diagnostics.Decorators_may_not_appear_after_export_or_export_default_if_they_also_appear_before_export);
                        err.AddRelatedInfo(createDiagnosticForNode(firstDecorator, Diagnostics.Decorator_used_before_export_here));
                        return true;
                    }
                    return false;
                }

                flags |= ModifierFlags.Decorator;

                // if we have not yet seen a modifier, then these are leading decorators
                if ((flags & ModifierFlags.Modifier) == 0)
                {
                    hasLeadingDecorators = true;
                }
                else if ((flags & ModifierFlags.Export) != 0)
                {
                    sawExportBeforeDecorators = true;
                }

                if (firstDecorator == null)
                {
                    firstDecorator = modifier;
                }
            }
            else
            {
                if (modifier.Kind != Kind.ReadonlyKeyword)
                {
                    if (node.Kind == Kind.PropertySignature || node.Kind == Kind.MethodSignature)
                    {
                        return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_type_member, ScannerUtil.TokenToString(modifier.Kind));
                    }
                    if (node.Kind == Kind.IndexSignature && (modifier.Kind != Kind.StaticKeyword || !AstUtil.IsClassLike(node.Parent)))
                    {
                        return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_an_index_signature, ScannerUtil.TokenToString(modifier.Kind));
                    }
                }
                if (modifier.Kind != Kind.InKeyword && modifier.Kind != Kind.OutKeyword && modifier.Kind != Kind.ConstKeyword)
                {
                    if (node.Kind == Kind.TypeParameter)
                    {
                        return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_type_parameter, ScannerUtil.TokenToString(modifier.Kind));
                    }
                }
                switch (modifier.Kind)
                {
                    case Kind.ConstKeyword:
                    {
                        if (node.Kind != Kind.EnumDeclaration && node.Kind != Kind.TypeParameter)
                        {
                            return grammarErrorOnNode(node, Diagnostics.A_class_member_cannot_have_the_0_keyword, ScannerUtil.TokenToString(Kind.ConstKeyword));
                        }
                        var parent = node.Parent;
                        if (node.Kind == Kind.TypeParameter)
                        {
                            if (!(AstUtil.IsFunctionLikeDeclaration(parent) || AstUtil.IsClassLike(parent) ||
                                AstUtil.IsFunctionTypeNode(parent) || AstUtil.IsConstructorTypeNode(parent) ||
                                AstUtil.IsCallSignatureDeclaration(parent) || AstUtil.IsConstructSignatureDeclaration(parent) ||
                                AstUtil.IsMethodSignatureDeclaration(parent)))
                            {
                                return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_can_only_appear_on_a_type_parameter_of_a_function_method_or_class, ScannerUtil.TokenToString(modifier.Kind));
                            }
                        }
                        break;
                    }
                    case Kind.OverrideKeyword:
                        // If node.kind === SyntaxKind.Parameter, checkParameter reports an error if it's not a parameter property.
                        if ((flags & ModifierFlags.Override) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_already_seen, "override");
                        }
                        else if ((flags & ModifierFlags.Ambient) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "override", "declare");
                        }
                        else if ((flags & ModifierFlags.Readonly) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "override", "readonly");
                        }
                        else if ((flags & ModifierFlags.Accessor) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "override", "accessor");
                        }
                        else if ((flags & ModifierFlags.Async) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "override", "async");
                        }
                        flags |= ModifierFlags.Override;
                        lastOverride = modifier;
                        break;

                    case Kind.PublicKeyword:
                    case Kind.ProtectedKeyword:
                    case Kind.PrivateKeyword:
                    {
                        var text = visibilityToString(AstUtil.ModifierToFlag(modifier.Kind));

                        if ((flags & ModifierFlags.AccessibilityModifier) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.Accessibility_modifier_already_seen);
                        }
                        else if ((flags & ModifierFlags.Override) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, text, "override");
                        }
                        else if ((flags & ModifierFlags.Static) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, text, "static");
                        }
                        else if ((flags & ModifierFlags.Accessor) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, text, "accessor");
                        }
                        else if ((flags & ModifierFlags.Readonly) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, text, "readonly");
                        }
                        else if ((flags & ModifierFlags.Async) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, text, "async");
                        }
                        else if (node.Parent.Kind == Kind.ModuleBlock || node.Parent.Kind == Kind.SourceFile)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_module_or_namespace_element, text);
                        }
                        else if ((flags & ModifierFlags.Abstract) != 0)
                        {
                            if (modifier.Kind == Kind.PrivateKeyword)
                            {
                                return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, text, "abstract");
                            }
                            else if ((modifier.Flags & NodeFlags.Reparsed) == 0)
                            {
                                return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, text, "abstract");
                            }
                        }
                        else if (AstUtil.IsPrivateIdentifierClassElementDeclaration(node))
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.An_accessibility_modifier_cannot_be_used_with_a_private_identifier);
                        }
                        flags |= AstUtil.ModifierToFlag(modifier.Kind);
                        break;
                    }
                    case Kind.StaticKeyword:
                        if ((flags & ModifierFlags.Static) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_already_seen, "static");
                        }
                        else if ((flags & ModifierFlags.Readonly) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "static", "readonly");
                        }
                        else if ((flags & ModifierFlags.Async) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "static", "async");
                        }
                        else if ((flags & ModifierFlags.Accessor) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "static", "accessor");
                        }
                        else if (node.Parent.Kind == Kind.ModuleBlock || node.Parent.Kind == Kind.SourceFile)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_module_or_namespace_element, "static");
                        }
                        else if (node.Kind == Kind.Parameter)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_parameter, "static");
                        }
                        else if ((flags & ModifierFlags.Abstract) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "static", "abstract");
                        }
                        else if ((flags & ModifierFlags.Override) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "static", "override");
                        }
                        flags |= ModifierFlags.Static;
                        lastStatic = modifier;
                        break;
                    case Kind.AccessorKeyword:
                        if ((flags & ModifierFlags.Accessor) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_already_seen, "accessor");
                        }
                        else if ((flags & ModifierFlags.Readonly) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "accessor", "readonly");
                        }
                        else if ((flags & ModifierFlags.Ambient) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "accessor", "declare");
                        }
                        else if (node.Kind != Kind.PropertyDeclaration)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_accessor_modifier_can_only_appear_on_a_property_declaration);
                        }

                        flags |= ModifierFlags.Accessor;
                        break;
                    case Kind.ReadonlyKeyword:
                        if ((flags & ModifierFlags.Readonly) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_already_seen, "readonly");
                        }
                        else if (node.Kind != Kind.PropertyDeclaration && node.Kind != Kind.PropertySignature && node.Kind != Kind.IndexSignature && node.Kind != Kind.Parameter)
                        {
                            // If node.kind === SyntaxKind.Parameter, checkParameter reports an error if it's not a parameter property.
                            return grammarErrorOnNode(modifier, Diagnostics.X_readonly_modifier_can_only_appear_on_a_property_declaration_or_index_signature);
                        }
                        else if ((flags & ModifierFlags.Accessor) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "readonly", "accessor");
                        }
                        flags |= ModifierFlags.Readonly;
                        break;
                    case Kind.ExportKeyword:
                        if (compilerOptions.VerbatimModuleSyntax == Tristate.TSTrue && (node.Flags & NodeFlags.Ambient) == 0 && node.Kind != Kind.TypeAliasDeclaration && node.Kind != Kind.InterfaceDeclaration && node.Kind != Kind.ModuleDeclaration && node.Parent.Kind == Kind.SourceFile && program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.CommonJS)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.A_top_level_export_modifier_cannot_be_used_on_value_declarations_in_a_CommonJS_module_when_verbatimModuleSyntax_is_enabled);
                        }
                        if ((flags & ModifierFlags.Export) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_already_seen, "export");
                        }
                        else if ((flags & ModifierFlags.Ambient) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "export", "declare");
                        }
                        else if ((flags & ModifierFlags.Abstract) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "export", "abstract");
                        }
                        else if ((flags & ModifierFlags.Async) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "export", "async");
                        }
                        else if (AstUtil.IsClassLike(node.Parent) && !AstUtil.IsJSTypeAliasDeclaration(node))
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_class_elements_of_this_kind, "export");
                        }
                        else if (node.Kind == Kind.Parameter)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_parameter, "export");
                        }
                        else if (blockScopeKind == NodeFlags.Using)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_using_declaration, "export");
                        }
                        else if (blockScopeKind == NodeFlags.AwaitUsing)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_an_await_using_declaration, "export");
                        }
                        flags |= ModifierFlags.Export;
                        break;
                    case Kind.DefaultKeyword:
                    {
                        Node container;
                        if (node.Parent.Kind == Kind.SourceFile)
                        {
                            container = node.Parent;
                        }
                        else
                        {
                            container = node.Parent.Parent;
                        }
                        if (container.Kind == Kind.ModuleDeclaration && !AstUtil.IsAmbientModule(container))
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.A_default_export_can_only_be_used_in_an_ECMAScript_style_module);
                        }
                        else if (blockScopeKind == NodeFlags.Using)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_using_declaration, "default");
                        }
                        else if (blockScopeKind == NodeFlags.AwaitUsing)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_an_await_using_declaration, "default");
                        }
                        else if ((flags & ModifierFlags.Export) == 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "export", "default");
                        }
                        else if (sawExportBeforeDecorators)
                        {
                            return grammarErrorOnNode(firstDecorator, Diagnostics.Decorators_are_not_valid_here);
                        }

                        flags |= ModifierFlags.Default;
                        break;
                    }
                    case Kind.DeclareKeyword:
                        if ((flags & ModifierFlags.Ambient) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_already_seen, "declare");
                        }
                        else if ((flags & ModifierFlags.Abstract) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "declare", "abstract");
                        }
                        else if ((flags & ModifierFlags.Async) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_in_an_ambient_context, "async");
                        }
                        else if ((flags & ModifierFlags.Override) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_in_an_ambient_context, "override");
                        }
                        else if (AstUtil.IsClassLike(node.Parent) && !AstUtil.IsPropertyDeclaration(node))
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_class_elements_of_this_kind, "declare");
                        }
                        else if (node.Kind == Kind.Parameter)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_parameter, "declare");
                        }
                        else if (blockScopeKind == NodeFlags.Using)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_using_declaration, "declare");
                        }
                        else if (blockScopeKind == NodeFlags.AwaitUsing)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_an_await_using_declaration, "declare");
                        }
                        else if ((node.Parent.Flags & NodeFlags.Ambient) != 0 && node.Parent.Kind == Kind.ModuleBlock)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.A_declare_modifier_cannot_be_used_in_an_already_ambient_context);
                        }
                        else if (AstUtil.IsPrivateIdentifierClassElementDeclaration(node))
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_a_private_identifier, "declare");
                        }
                        else if ((flags & ModifierFlags.Accessor) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "declare", "accessor");
                        }
                        flags |= ModifierFlags.Ambient;
                        lastDeclare = modifier;
                        break;
                    case Kind.AbstractKeyword:
                    {
                        if ((flags & ModifierFlags.Abstract) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_already_seen, "abstract");
                        }
                        if (node.Kind != Kind.ClassDeclaration && node.Kind != Kind.ConstructorType)
                        {
                            if (node.Kind != Kind.MethodDeclaration && node.Kind != Kind.PropertyDeclaration && node.Kind != Kind.GetAccessor && node.Kind != Kind.SetAccessor)
                            {
                                return grammarErrorOnNode(modifier, Diagnostics.X_abstract_modifier_can_only_appear_on_a_class_method_or_property_declaration);
                            }
                            if (!(node.Parent.Kind == Kind.ClassDeclaration && AstUtil.HasSyntacticModifier(node.Parent, ModifierFlags.Abstract)))
                            {
                                Message message;
                                if (node.Kind == Kind.PropertyDeclaration)
                                {
                                    message = Diagnostics.Abstract_properties_can_only_appear_within_an_abstract_class;
                                }
                                else
                                {
                                    message = Diagnostics.Abstract_methods_can_only_appear_within_an_abstract_class;
                                }
                                return grammarErrorOnNode(modifier, message);
                            }
                            if ((flags & ModifierFlags.Static) != 0)
                            {
                                return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "static", "abstract");
                            }
                            if ((flags & ModifierFlags.Private) != 0)
                            {
                                return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "private", "abstract");
                            }
                            if ((flags & ModifierFlags.Async) != 0 && lastAsync != null)
                            {
                                return grammarErrorOnNode(lastAsync, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "async", "abstract");
                            }
                            if ((flags & ModifierFlags.Override) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                            {
                                return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "abstract", "override");
                            }
                            if ((flags & ModifierFlags.Accessor) != 0 && (modifier.Flags & NodeFlags.Reparsed) == 0)
                            {
                                return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "abstract", "accessor");
                            }
                        }
                        var name = node.Name();
                        if (name != null && name.Kind == Kind.PrivateIdentifier)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_a_private_identifier, "abstract");
                        }

                        flags |= ModifierFlags.Abstract;
                        break;
                    }
                    case Kind.AsyncKeyword:
                        if ((flags & ModifierFlags.Async) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_already_seen, "async");
                        }
                        else if ((flags & ModifierFlags.Ambient) != 0 || (node.Parent.Flags & NodeFlags.Ambient) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_in_an_ambient_context, "async");
                        }
                        else if (node.Kind == Kind.Parameter)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_appear_on_a_parameter, "async");
                        }
                        if ((flags & ModifierFlags.Abstract) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_cannot_be_used_with_1_modifier, "async", "abstract");
                        }
                        flags |= ModifierFlags.Async;
                        lastAsync = modifier;
                        break;
                    case Kind.InKeyword:
                    case Kind.OutKeyword:
                    {
                        ModifierFlags inOutFlag;
                        if (modifier.Kind == Kind.InKeyword)
                        {
                            inOutFlag = ModifierFlags.In;
                        }
                        else
                        {
                            inOutFlag = ModifierFlags.Out;
                        }
                        string inOutText;
                        if (modifier.Kind == Kind.InKeyword)
                        {
                            inOutText = "in";
                        }
                        else
                        {
                            inOutText = "out";
                        }
                        var parent = node.Parent;
                        if (node.Kind != Kind.TypeParameter || parent != null && !(AstUtil.IsInterfaceDeclaration(parent) || AstUtil.IsClassLike(parent) || AstUtil.IsTypeOrJSTypeAliasDeclaration(parent)))
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_can_only_appear_on_a_type_parameter_of_a_class_interface_or_type_alias, inOutText);
                        }
                        if ((flags & inOutFlag) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_already_seen, inOutText);
                        }
                        if ((inOutFlag & ModifierFlags.In) != 0 && (flags & ModifierFlags.Out) != 0)
                        {
                            return grammarErrorOnNode(modifier, Diagnostics.X_0_modifier_must_precede_1_modifier, "in", "out");
                        }
                        flags |= inOutFlag;
                        break;
                    }
                }
            }
        }

        if (node.Kind == Kind.Constructor)
        {
            if ((flags & ModifierFlags.Static) != 0)
            {
                return grammarErrorOnNode(lastStatic, Diagnostics.X_0_modifier_cannot_appear_on_a_constructor_declaration, "static");
            }
            if ((flags & ModifierFlags.Override) != 0)
            {
                return grammarErrorOnNode(lastOverride, Diagnostics.X_0_modifier_cannot_appear_on_a_constructor_declaration, "override");
            }
            if ((flags & ModifierFlags.Async) != 0)
            {
                return grammarErrorOnNode(lastAsync, Diagnostics.X_0_modifier_cannot_appear_on_a_constructor_declaration, "async");
            }
            return false;
        }
        else if ((node.Kind == Kind.ImportDeclaration || node.Kind == Kind.JSImportDeclaration || node.Kind == Kind.ImportEqualsDeclaration) && (flags & ModifierFlags.Ambient) != 0)
        {
            return grammarErrorOnNode(lastDeclare, Diagnostics.A_0_modifier_cannot_be_used_with_an_import_declaration, "declare");
        }
        else if (node.Kind == Kind.Parameter && (flags & ModifierFlags.ParameterPropertyModifier) != 0 && AstUtil.IsBindingPattern(node.Name()))
        {
            return grammarErrorOnNode(node, Diagnostics.A_parameter_property_may_not_be_declared_using_a_binding_pattern);
        }
        else if (node.Kind == Kind.Parameter && (flags & ModifierFlags.ParameterPropertyModifier) != 0 && node.AsParameterDeclaration().DotDotDotToken != null)
        {
            return grammarErrorOnNode(node, Diagnostics.A_parameter_property_cannot_be_declared_using_a_rest_parameter);
        }
        if ((flags & ModifierFlags.Async) != 0)
        {
            return checkGrammarAsyncModifier(node, lastAsync);
        }
        return false;
    }

    internal bool reportObviousModifierErrors(Node node)
    {
        var modifier = findFirstIllegalModifier(node);
        if (modifier == null)
        {
            return false;
        }
        return grammarErrorOnFirstToken(modifier, Diagnostics.Modifiers_cannot_appear_here);
    }

    internal Node findFirstModifierExcept(Node node, Kind allowedModifier)
    {
        var modifier = CoreUtil.Find(node.ModifierNodes(), AstUtil.IsModifier);
        if (modifier != null && modifier.Kind != allowedModifier)
        {
            return modifier;
        }
        return null;
    }
    internal Node findFirstIllegalModifier(Node node)
    {
        switch (node.Kind)
        {
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.Constructor:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.IndexSignature:
            case Kind.ModuleDeclaration:
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ImportEqualsDeclaration:
            case Kind.ExportDeclaration:
            case Kind.ExportAssignment:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.Parameter:
            case Kind.TypeParameter:
            case Kind.JSTypeAliasDeclaration:
                return null;
            case Kind.ClassStaticBlockDeclaration:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.NamespaceExportDeclaration:
            case Kind.MissingDeclaration:
                return CoreUtil.Find(node.ModifierNodes(), AstUtil.IsModifier);
            default:
                if (node.Parent.Kind == Kind.ModuleBlock || node.Parent.Kind == Kind.SourceFile)
                {
                    return null;
                }
                switch (node.Kind)
                {
                    case Kind.FunctionDeclaration:
                        return findFirstModifierExcept(node, Kind.AsyncKeyword);
                    case Kind.ClassDeclaration:
                    case Kind.ConstructorType:
                        return findFirstModifierExcept(node, Kind.AbstractKeyword);
                    case Kind.ClassExpression:
                    case Kind.InterfaceDeclaration:
                    case Kind.TypeAliasDeclaration:
                        return CoreUtil.Find(node.ModifierNodes(), AstUtil.IsModifier);
                    case Kind.VariableStatement:
                        if ((node.AsVariableStatement().DeclarationList.Flags & NodeFlags.Using) != 0)
                        {
                            return findFirstModifierExcept(node, Kind.AwaitKeyword);
                        }
                        return CoreUtil.Find(node.ModifierNodes(), AstUtil.IsModifier);
                    case Kind.EnumDeclaration:
                        return findFirstModifierExcept(node, Kind.ConstKeyword);
                    default:
                        throw new InvalidOperationException("Unhandled case in findFirstIllegalModifier.");
                }
        }
    }

    internal bool reportObviousDecoratorErrors(Node node)
    {
        var decorator = findFirstIllegalDecorator(node);
        if (decorator == null)
        {
            return false;
        }
        return grammarErrorOnFirstToken(decorator, Diagnostics.Decorators_are_not_valid_here);
    }

    internal Node findFirstIllegalDecorator(Node node)
    {
        if (AstUtil.CanHaveIllegalDecorators(node))
        {
            var decorator = CoreUtil.Find(node.ModifierNodes(), AstUtil.IsDecorator);
            return decorator;
        }
        else
        {
            return null;
        }
    }

    internal bool checkGrammarAsyncModifier(Node node, Node asyncModifier)
    {
        switch (node.Kind)
        {
            case Kind.MethodDeclaration:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
                return false;
        }

        return grammarErrorOnNode(asyncModifier, Diagnostics.X_0_modifier_cannot_be_used_here, "async");
    }

    internal bool checkGrammarForDisallowedTrailingComma(NodeList list, Message diag)
    {
        if (list != null && list.HasTrailingComma())
        {
            return grammarErrorAtPos(list.Nodes[0], list.End() - ",".Length, ",".Length, diag);
        }
        return false;
    }

    internal bool checkGrammarTypeParameterList(NodeList typeParameters, SourceFile file)
    {
        if (typeParameters != null && len(typeParameters.Nodes) == 0)
        {
            var start = typeParameters.Pos() - "<".Length;
            var end = ScannerUtil.SkipTrivia(file.Text(), typeParameters.End()) + ">".Length;
            return grammarErrorAtPos(file.AsNode(), start, end - start, Diagnostics.Type_parameter_list_cannot_be_empty);
        }
        return false;
    }

    internal bool checkGrammarParameterList(NodeList parameters)
    {
        var seenOptionalParameter = false;
        var parameterCount = len(parameters.Nodes);

        for (var i = 0; i < parameterCount; i++)
        {
            var parameter = parameters.Nodes[i].AsParameterDeclaration();
            if (parameter.DotDotDotToken != null)
            {
                if (i != parameterCount - 1)
                {
                    return grammarErrorOnNode(parameter.DotDotDotToken, Diagnostics.A_rest_parameter_must_be_last_in_a_parameter_list);
                }
                if ((parameter.Flags & NodeFlags.Ambient) == 0)
                {
                    checkGrammarForDisallowedTrailingComma(parameters, Diagnostics.A_rest_parameter_or_binding_pattern_may_not_have_a_trailing_comma);
                }

                if (parameter.QuestionToken != null)
                {
                    return grammarErrorOnNode(parameter.QuestionToken, Diagnostics.A_rest_parameter_cannot_be_optional);
                }

                if (parameter.Initializer != null)
                {
                    return grammarErrorOnNode(parameter.Name(), Diagnostics.A_rest_parameter_cannot_have_an_initializer);
                }
            }
            else if (isOptionalDeclaration(parameter.AsNode()))
            {
                seenOptionalParameter = true;
                // A reparsed '?' token indicates a bracketed name in @param tag
                if (parameter.QuestionToken != null && (parameter.QuestionToken.Flags & NodeFlags.Reparsed) == 0 && parameter.Initializer != null)
                {
                    return grammarErrorOnNode(parameter.Name(), Diagnostics.Parameter_cannot_have_question_mark_and_initializer);
                }
            }
            else if (seenOptionalParameter && parameter.Initializer == null)
            {
                return grammarErrorOnNode(parameter.Name(), Diagnostics.A_required_parameter_cannot_follow_an_optional_parameter);
            }
        }

        return false;
    }

    internal bool checkGrammarForUseStrictSimpleParameterList(Node node)
    {
        if (languageVersion >= ScriptTarget.ES2016)
        {
            var body = node.Body();
            Node useStrictDirective = null;
            if (body != null && AstUtil.IsBlock(body))
            {
                useStrictDirective = BinderUtil.FindUseStrictPrologue(AstUtil.GetSourceFileOfNode(node), body.Statements());
            }
            if (useStrictDirective != null)
            {
                var nonSimpleParameters = CoreUtil.Filter(node.Parameters(), n =>
                {
                    var parameter = n.AsParameterDeclaration();
                    return parameter.Initializer != null || AstUtil.IsBindingPattern(parameter.Name()) || isRestParameter(parameter.AsNode());
                });
                if (len(nonSimpleParameters) != 0)
                {
                    foreach (var parameter in nonSimpleParameters)
                    {
                        var parameterError = error(parameter, Diagnostics.This_parameter_is_not_allowed_with_use_strict_directive);
                        parameterError.AddRelatedInfo(createDiagnosticForNode(useStrictDirective, Diagnostics.X_use_strict_directive_used_here));
                    }

                    var err = error(useStrictDirective, Diagnostics.X_use_strict_directive_cannot_be_used_with_non_simple_parameter_list);
                    for (var index = 0; index < len(nonSimpleParameters); index++)
                    {
                        var parameter = nonSimpleParameters[index];
                        Message relatedMessage;
                        if (index == 0)
                        {
                            relatedMessage = Diagnostics.Non_simple_parameter_declared_here;
                        }
                        else
                        {
                            relatedMessage = Diagnostics.X_and_here;
                        }
                        err.AddRelatedInfo(createDiagnosticForNode(parameter, relatedMessage));
                    }

                    return true;
                }
            }
        }
        return false;
    }

    internal bool checkGrammarFunctionLikeDeclaration(Node node)
    {
        // Prevent cascading error by short-circuit
        var file = AstUtil.GetSourceFileOfNode(node);
        var funcData = node.FunctionLikeData();
        return checkGrammarModifiers(node) || checkGrammarTypeParameterList(funcData.TypeParameters, file) ||
            checkGrammarParameterList(funcData.Parameters) || checkGrammarArrowFunction(node, file) ||
            (AstUtil.IsFunctionLikeDeclaration(node) && checkGrammarForUseStrictSimpleParameterList(node));
    }

    internal bool checkGrammarClassLikeDeclaration(Node node)
    {
        var file = AstUtil.GetSourceFileOfNode(node);
        return checkGrammarClassDeclarationHeritageClauses(node, file) || checkGrammarTypeParameterList(node.TypeParameterList(), file);
    }

    internal bool checkGrammarArrowFunction(Node node, SourceFile file)
    {
        if (!AstUtil.IsArrowFunction(node))
        {
            return false;
        }

        var arrowFunc = node.AsArrowFunction();
        var typeParameters = arrowFunc.TypeParameters;
        if (typeParameters != null)
        {
            var typeParamNodes = typeParameters.Nodes;
            var hasConstraint = len(typeParamNodes) > 0 && typeParamNodes[0].AsTypeParameterDeclaration().Constraint != null;
            if (!(len(typeParamNodes) > 1 || typeParameters.HasTrailingComma() || hasConstraint))
            {
                if (file.FileName().ExtensionIsOneOf([TsPathUtil.ExtensionMts, TsPathUtil.ExtensionCts]))
                {
                    // TODO(danielr): should we return early here?
                    grammarErrorOnNode(typeParameters.Nodes[0], Diagnostics.This_syntax_is_reserved_in_files_with_the_mts_or_cts_extension_Add_a_trailing_comma_or_explicit_constraint);
                }
            }
        }

        var equalsGreaterThanToken = arrowFunc.EqualsGreaterThanToken;
        var arrowFullText = file.Text().AsSpan(equalsGreaterThanToken.Pos(), equalsGreaterThanToken.End() - equalsGreaterThanToken.Pos());
        var containsLineBreak = false;
        foreach (var ch in arrowFullText)
        {
            if (StringUtil.IsLineBreak(ch))
            {
                containsLineBreak = true;
                break;
            }
        }
        return containsLineBreak &&
            grammarErrorOnNode(equalsGreaterThanToken, Diagnostics.Line_terminator_not_permitted_before_arrow);
    }

    internal bool checkGrammarIndexSignatureParameters(IndexSignatureDeclaration node)
    {
        var paramNodes = node.Parameters.Nodes;

        if (len(paramNodes) == 0)
        {
            return grammarErrorOnNode(node.AsNode(), Diagnostics.An_index_signature_must_have_exactly_one_parameter);
        }

        var parameter = paramNodes[0].AsParameterDeclaration();
        if (len(paramNodes) != 1)
        {
            return grammarErrorOnNode(parameter.Name(), Diagnostics.An_index_signature_must_have_exactly_one_parameter);
        }

        checkGrammarForDisallowedTrailingComma(node.Parameters, Diagnostics.An_index_signature_cannot_have_a_trailing_comma);
        if (parameter.DotDotDotToken != null)
        {
            return grammarErrorOnNode(parameter.DotDotDotToken, Diagnostics.An_index_signature_cannot_have_a_rest_parameter);
        }
        if (parameter.Modifiers() != null)
        {
            return grammarErrorOnNode(parameter.Name(), Diagnostics.An_index_signature_parameter_cannot_have_an_accessibility_modifier);
        }
        if (parameter.QuestionToken != null)
        {
            return grammarErrorOnNode(parameter.QuestionToken, Diagnostics.An_index_signature_parameter_cannot_have_a_question_mark);
        }
        if (parameter.Initializer != null)
        {
            return grammarErrorOnNode(parameter.Name(), Diagnostics.An_index_signature_parameter_cannot_have_an_initializer);
        }
        var typeNode = parameter.Type;
        if (typeNode == null)
        {
            return grammarErrorOnNode(parameter.Name(), Diagnostics.An_index_signature_parameter_must_have_a_type_annotation);
        }
        var t = getTypeFromTypeNode(typeNode);
        if (someType(t, t => (t.flags & TypeFlags.StringOrNumberLiteralOrUnique) != 0) || isGenericType(t))
        {
            return grammarErrorOnNode(parameter.Name(), Diagnostics.An_index_signature_parameter_type_cannot_be_a_literal_type_or_generic_type_Consider_using_a_mapped_object_type_instead);
        }
        if (!everyType(t, isValidIndexKeyType))
        {
            return grammarErrorOnNode(parameter.Name(), Diagnostics.An_index_signature_parameter_type_must_be_string_number_symbol_or_a_template_literal_type);
        }
        return false;
    }

    internal bool checkGrammarIndexSignature(IndexSignatureDeclaration node)
    {
        // Prevent cascading error by short-circuit
        return checkGrammarModifiers(node.AsNode()) || checkGrammarIndexSignatureParameters(node);
    }

    internal bool checkGrammarForAtLeastOneTypeArgument(Node node, NodeList typeArguments)
    {
        if (typeArguments != null && len(typeArguments.Nodes) == 0)
        {
            var sourceFile = AstUtil.GetSourceFileOfNode(node);
            var start = typeArguments.Pos() - "<".Length;
            var end = ScannerUtil.SkipTrivia(sourceFile.Text(), typeArguments.End()) + ">".Length;
            return grammarErrorAtPos(sourceFile.AsNode(), start, end - start, Diagnostics.Type_argument_list_cannot_be_empty);
        }
        return false;
    }

    internal bool checkGrammarTypeArguments(Node node, NodeList typeArguments) =>
        checkGrammarForDisallowedTrailingComma(typeArguments, Diagnostics.Trailing_comma_not_allowed) || checkGrammarForAtLeastOneTypeArgument(node, typeArguments);

    internal bool checkGrammarTaggedTemplateChain(TaggedTemplateExpression node)
    {
        if (node.QuestionDotToken != null || (node.Flags & NodeFlags.OptionalChain) != 0)
        {
            return grammarErrorOnNode(node.Template, Diagnostics.Tagged_template_expressions_are_not_permitted_in_an_optional_chain);
        }
        return false;
    }

    internal bool checkGrammarHeritageClause(HeritageClause node)
    {
        var types = node.Types;
        if (checkGrammarForDisallowedTrailingComma(types, Diagnostics.Trailing_comma_not_allowed))
        {
            return true;
        }
        if (types != null && len(types.Nodes) == 0)
        {
            var listType = ScannerUtil.TokenToString(node.Token);
            // TODO(danielr): why not error on the token?
            return grammarErrorAtPos(node.AsNode(), types.Pos(), 0, Diagnostics.X_0_list_cannot_be_empty, listType);
        }

        foreach (var typeNode in types.Nodes ?? [])
        {
            if (checkGrammarExpressionWithTypeArguments(typeNode))
            {
                return true;
            }
        }
        return false;
    }

    internal bool checkGrammarExpressionWithTypeArguments(Node node /*Union[ExpressionWithTypeArguments, TypeQuery]*/)
    {
        if (AstUtil.IsExpressionWithTypeArguments(node) && node.Expression().Kind == Kind.ImportKeyword && node.TypeArgumentList() != null)
        {
            return grammarErrorOnNode(node, Diagnostics.This_use_of_import_is_invalid_import_calls_can_be_written_but_they_must_have_parentheses_and_cannot_have_type_arguments);
        }
        return checkGrammarTypeArguments(node, node.TypeArgumentList());
    }

    internal bool checkGrammarClassDeclarationHeritageClauses(Node node, SourceFile file)
    {
        var seenExtendsClause = false;
        var seenImplementsClause = false;

        var classLikeData = node.ClassLikeData();

        if (!checkGrammarModifiers(node) && classLikeData.HeritageClauses != null)
        {
            foreach (var heritageClauseNode in classLikeData.HeritageClauses.Nodes ?? [])
            {
                var heritageClause = heritageClauseNode.AsHeritageClause();
                if (heritageClause.Token == Kind.ExtendsKeyword)
                {
                    if (seenExtendsClause)
                    {
                        return grammarErrorOnFirstToken(heritageClauseNode, Diagnostics.X_extends_clause_already_seen);
                    }

                    if (seenImplementsClause)
                    {
                        return grammarErrorOnFirstToken(heritageClauseNode, Diagnostics.X_extends_clause_must_precede_implements_clause);
                    }

                    var typeNodes = heritageClause.Types.Nodes;
                    if (len(typeNodes) > 1)
                    {
                        return grammarErrorOnFirstToken(typeNodes[1], Diagnostics.Classes_can_only_extend_a_single_class);
                    }

                    seenExtendsClause = true;
                }
                else
                {
                    if (heritageClause.Token != Kind.ImplementsKeyword)
                    {
                        throw new InvalidOperationException($"Unexpected token \"{heritageClause.Token}\"");
                    }
                    if (seenImplementsClause)
                    {
                        return grammarErrorOnFirstToken(heritageClauseNode, Diagnostics.X_implements_clause_already_seen);
                    }

                    seenImplementsClause = true;
                }

                // Grammar checking heritageClause inside class declaration
                checkGrammarHeritageClause(heritageClause);
            }
        }

        return false;
    }

    internal bool checkGrammarInterfaceDeclaration(InterfaceDeclaration node)
    {
        if (node.HeritageClauses != null)
        {
            var seenExtendsClause = false;
            foreach (var heritageClauseNode in node.HeritageClauses.Nodes ?? [])
            {
                var heritageClause = heritageClauseNode.AsHeritageClause();

                switch (heritageClause.Token)
                {
                    case Kind.ExtendsKeyword:
                        if (seenExtendsClause)
                        {
                            return grammarErrorOnFirstToken(heritageClauseNode, Diagnostics.X_extends_clause_already_seen);
                        }
                        seenExtendsClause = true;
                        break;
                    case Kind.ImplementsKeyword:
                        return grammarErrorOnFirstToken(heritageClauseNode, Diagnostics.Interface_declaration_cannot_have_implements_clause);
                    default:
                        throw new InvalidOperationException($"Unexpected token \"{heritageClause.Token.String()}\"");
                }

                // Grammar checking heritageClause inside class declaration
                checkGrammarHeritageClause(heritageClause);
            }
        }

        return false;
    }

    internal bool checkGrammarComputedPropertyName(Node node)
    {
        // If node is not a computedPropertyName, just skip the grammar checking
        if (node.Kind != Kind.ComputedPropertyName)
        {
            return false;
        }

        var computedPropertyName = node.AsComputedPropertyName();
        if (computedPropertyName.Expression.Kind == Kind.BinaryExpression && computedPropertyName.Expression.AsBinaryExpression().OperatorToken.Kind == Kind.CommaToken)
        {
            return grammarErrorOnNode(computedPropertyName.Expression, Diagnostics.A_comma_expression_is_not_allowed_in_a_computed_property_name);
        }
        return false;
    }

    internal bool checkGrammarForGenerator(Node node)
    {
        var bodyData = node.BodyData();
        if (bodyData != null && bodyData.AsteriskToken != null)
        {
            if (node.Kind != Kind.FunctionDeclaration && node.Kind != Kind.FunctionExpression && node.Kind != Kind.MethodDeclaration)
            {
                throw new InvalidOperationException($"Unexpected node kind \"{node.Kind}\"");
            }
            if ((node.Flags & NodeFlags.Ambient) != 0)
            {
                return grammarErrorOnNode(bodyData.AsteriskToken, Diagnostics.Generators_are_not_allowed_in_an_ambient_context);
            }
            if (bodyData.Body == null)
            {
                return grammarErrorOnNode(bodyData.AsteriskToken, Diagnostics.An_overload_signature_cannot_be_declared_as_a_generator);
            }
        }

        return false;
    }

    internal bool checkGrammarForInvalidQuestionMark(Node postfixToken, Message message) =>
        postfixToken != null && postfixToken.Kind == Kind.QuestionToken && grammarErrorOnNode(postfixToken, message);

    internal bool checkGrammarForInvalidExclamationToken(Node postfixToken, Message message) =>
        postfixToken != null && postfixToken.Kind == Kind.ExclamationToken && grammarErrorOnNode(postfixToken, message);
    internal bool checkGrammarObjectLiteralExpression(ObjectLiteralExpression node, bool inDestructuring)
    {
        var seen = new Dictionary<string, DeclarationMeaning>();

        Node[] properties = null;
        if (node.Properties != null)
        {
            properties = node.Properties.Nodes;
        }
        if (properties == null)
        {
            return false;
        }
        foreach (var prop in properties)
        {
            if (prop.Kind == Kind.SpreadAssignment)
            {
                var spreadAssignment = prop.AsSpreadAssignment();
                if (inDestructuring)
                {
                    // a rest property cannot be destructured any further
                    var expression = AstUtil.SkipParentheses(spreadAssignment.Expression);
                    if (AstUtil.IsArrayLiteralExpression(expression) || AstUtil.IsObjectLiteralExpression(expression))
                    {
                        return grammarErrorOnNode(spreadAssignment.Expression, Diagnostics.A_rest_element_cannot_contain_a_binding_pattern);
                    }
                }
                continue;
            }
            var name = prop.Name();
            if (name.Kind == Kind.ComputedPropertyName)
            {
                // If the name is not a ComputedPropertyName, the grammar checking will skip it
                checkGrammarComputedPropertyName(name);
            }

            if (prop.Kind == Kind.ShorthandPropertyAssignment && !inDestructuring)
            {
                var shorthandProp = prop.AsShorthandPropertyAssignment();
                if (shorthandProp.ObjectAssignmentInitializer != null)
                {
                    // having objectAssignmentInitializer is only valid in an ObjectAssignmentPattern.
                    // Outside of destructuring, it is a syntax error.

                    // Try to grab the last node prior to the initializer,
                    // then error on the first token following (which should be the `=` token).
                    Node lastNodeBeforeInitializer = null;
                    shorthandProp.ForEachChild(child =>
                    {
                        if (child != shorthandProp.ObjectAssignmentInitializer)
                        {
                            lastNodeBeforeInitializer = child;
                            return false;
                        }
                        return true;
                    });

                    grammarErrorOnFirstToken(lastNodeBeforeInitializer, Diagnostics.Did_you_mean_to_use_a_Colon_An_can_only_follow_a_property_name_when_the_containing_object_literal_is_part_of_a_destructuring_pattern);
                }
            }

            if (name.Kind == Kind.PrivateIdentifier)
            {
                grammarErrorOnNode(name, Diagnostics.Private_identifiers_are_not_allowed_outside_class_bodies);
            }

            // Modifiers are never allowed on properties except for 'async' on a method declaration
            var modifiers = prop.ModifierNodes();
            if (len(modifiers) != 0)
            {
                if (AstUtil.CanHaveModifiers(prop))
                {
                    foreach (var mod in modifiers)
                    {
                        if (AstUtil.IsModifier(mod) && (mod.Kind != Kind.AsyncKeyword || prop.Kind != Kind.MethodDeclaration))
                        {
                            grammarErrorOnNode(mod, Diagnostics.X_0_modifier_cannot_be_used_here, ScannerUtil.GetTextOfNode(mod));
                        }
                    }
                }
                else if (AstUtil.CanHaveIllegalModifiers(prop))
                {
                    foreach (var mod in modifiers)
                    {
                        if (AstUtil.IsModifier(mod))
                        {
                            grammarErrorOnNode(mod, Diagnostics.X_0_modifier_cannot_be_used_here, ScannerUtil.GetTextOfNode(mod));
                        }
                    }
                }
            }

            // ECMA-262 11.1.5 Object Initializer
            // If previous is not undefined then throw a SyntaxError exception if any of the following conditions are true
            // a.This production is contained in strict code and IsDataDescriptor(previous) is true and
            // IsDataDescriptor(propId.descriptor) is true.
            //    b.IsDataDescriptor(previous) is true and IsAccessorDescriptor(propId.descriptor) is true.
            //    c.IsAccessorDescriptor(previous) is true and IsDataDescriptor(propId.descriptor) is true.
            //    d.IsAccessorDescriptor(previous) is true and IsAccessorDescriptor(propId.descriptor) is true
            // and either both previous and propId.descriptor have[[Get]] fields or both previous and propId.descriptor have[[Set]] fields
            DeclarationMeaning currentKind;
            switch (prop.Kind)
            {
                case Kind.ShorthandPropertyAssignment:
                case Kind.PropertyAssignment:
                    // Go: commonProp := &prop.As...().NamedMemberBase; only its PostfixToken is read.
                    var postfixToken = prop.PostfixToken();

                    // Grammar checking for computedPropertyName and shorthandPropertyAssignment
                    checkGrammarForInvalidExclamationToken(postfixToken, Diagnostics.A_definite_assignment_assertion_is_not_permitted_in_this_context);
                    checkGrammarForInvalidQuestionMark(postfixToken, Diagnostics.An_object_member_cannot_be_declared_optional);

                    if (name.Kind == Kind.NumericLiteral)
                    {
                        checkGrammarNumericLiteral(name.AsNumericLiteral());
                    }

                    if (name.Kind == Kind.BigIntLiteral)
                    {
                        addErrorOrSuggestion(true, createDiagnosticForNode(name, Diagnostics.A_bigint_literal_cannot_be_used_as_a_property_name));
                    }

                    currentKind = DeclarationMeaning.PropertyAssignment;
                    break;
                case Kind.MethodDeclaration:
                    currentKind = DeclarationMeaning.Method;
                    break;
                case Kind.GetAccessor:
                    currentKind = DeclarationMeaning.GetAccessor;
                    break;
                case Kind.SetAccessor:
                    currentKind = DeclarationMeaning.SetAccessor;
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected node kind \"{prop.Kind}\"");
            }

            if (!inDestructuring)
            {
                var (effectiveName, ok) = getEffectivePropertyNameForPropertyNameNode(name);
                if (!ok)
                {
                    continue;
                }

                seen.TryGetValue(effectiveName, out var existingKind);
                if (existingKind == 0)
                {
                    seen[effectiveName] = currentKind;
                }
                else
                {
                    if ((currentKind & DeclarationMeaning.Method) != 0 && (existingKind & DeclarationMeaning.Method) != 0)
                    {
                        grammarErrorOnNode(name, Diagnostics.Duplicate_identifier_0, ScannerUtil.GetTextOfNode(name));
                    }
                    else if ((currentKind & DeclarationMeaning.PropertyAssignment) != 0 && (existingKind & DeclarationMeaning.PropertyAssignment) != 0)
                    {
                        grammarErrorOnNode(name, Diagnostics.An_object_literal_cannot_have_multiple_properties_with_the_same_name, ScannerUtil.GetTextOfNode(name));
                    }
                    else if ((currentKind & DeclarationMeaning.GetOrSetAccessor) != 0 && (existingKind & DeclarationMeaning.GetOrSetAccessor) != 0)
                    {
                        if (existingKind != DeclarationMeaning.GetOrSetAccessor && currentKind != existingKind)
                        {
                            seen[effectiveName] = currentKind | existingKind;
                        }
                        else
                        {
                            return grammarErrorOnNode(name, Diagnostics.An_object_literal_cannot_have_multiple_get_Slashset_accessors_with_the_same_name);
                        }
                    }
                    else
                    {
                        return grammarErrorOnNode(name, Diagnostics.An_object_literal_cannot_have_property_and_accessor_with_the_same_name);
                    }
                }
            }
        }

        return false;
    }

    internal bool checkGrammarJsxElement(Node node)
    {
        checkGrammarJsxName(node.TagName());
        checkGrammarTypeArguments(node, node.TypeArgumentList());
        var seen = new Set<string>();
        foreach (var attrNode in node.Attributes().Properties() ?? [])
        {
            if (attrNode.Kind == Kind.JsxSpreadAttribute)
            {
                continue;
            }
            var attr = attrNode.AsJsxAttribute();
            var name = attr.Name();
            var initializer = attr.Initializer;
            var textOfName = name.Text();
            if (!seen.Has(textOfName))
            {
                seen.Add(textOfName);
            }
            else
            {
                return grammarErrorOnNode(name, Diagnostics.JSX_elements_cannot_have_multiple_attributes_with_the_same_name);
            }
            if (initializer != null && initializer.Kind == Kind.JsxExpression && initializer.Expression() == null)
            {
                return grammarErrorOnNode(initializer, Diagnostics.JSX_attributes_must_only_be_assigned_a_non_empty_expression);
            }
        }
        return false;
    }

    internal bool checkGrammarJsxName(Node node)
    {
        if (AstUtil.IsPropertyAccessExpression(node) && AstUtil.IsJsxNamespacedName(node.Expression()))
        {
            return grammarErrorOnNode(node.Expression(), Diagnostics.JSX_property_access_expressions_cannot_include_JSX_namespace_names);
        }

        if (AstUtil.IsJsxNamespacedName(node) && compilerOptions.GetJSXTransformEnabled() && !ScannerUtil.IsIntrinsicJsxName(node.AsJsxNamespacedName().Namespace.Text()))
        {
            return grammarErrorOnNode(node, Diagnostics.React_components_cannot_include_JSX_namespace_names);
        }

        return false;
    }

    internal bool checkGrammarJsxExpression(JsxExpression node)
    {
        if (node.Expression != null && AstUtil.IsCommaSequence(node.Expression))
        {
            return grammarErrorOnNode(node.Expression, Diagnostics.JSX_expressions_may_not_use_the_comma_operator_Did_you_mean_to_write_an_array);
        }

        return false;
    }

    internal bool checkGrammarForInOrForOfStatement(ForInOrOfStatement forInOrOfStatement)
    {
        var asNode = forInOrOfStatement.AsNode();
        if (checkGrammarStatementInAmbientContext(asNode))
        {
            return true;
        }

        if (forInOrOfStatement.Kind == Kind.ForOfStatement && forInOrOfStatement.AwaitModifier != null)
        {
            if ((forInOrOfStatement.Flags & NodeFlags.AwaitContext) == 0)
            {
                var sourceFile = AstUtil.GetSourceFileOfNode(asNode);
                if (AstUtil.IsInTopLevelContext(asNode))
                {
                    if (!hasParseDiagnostics(sourceFile))
                    {
                        if (!AstUtil.IsEffectiveExternalModule(sourceFile, compilerOptions))
                        {
                            addDiagnostic(createDiagnosticForNode(forInOrOfStatement.AwaitModifier, Diagnostics.X_for_await_loops_are_only_allowed_at_the_top_level_of_a_file_when_that_file_is_a_module_but_this_file_has_no_imports_or_exports_Consider_adding_an_empty_export_to_make_this_file_a_module));
                        }
                        switch (moduleKind)
                        {
                            case ModuleKind.Node16:
                            case ModuleKind.Node18:
                            case ModuleKind.Node20:
                            case ModuleKind.NodeNext:
                                var sourceFileMetaData = program.GetSourceFileMetaData(sourceFile.PathKey());
                                if (sourceFileMetaData.ImpliedNodeFormat == ModuleKind.CommonJS)
                                {
                                    addDiagnostic(createDiagnosticForNode(forInOrOfStatement.AwaitModifier, Diagnostics.The_current_file_is_a_CommonJS_module_and_cannot_use_await_at_the_top_level));
                                    break;
                                }
                                goto case ModuleKind.ES2022;
                            case ModuleKind.ES2022:
                            case ModuleKind.ESNext:
                            case ModuleKind.Preserve:
                            case ModuleKind.System:
                                if (languageVersion >= ScriptTarget.ES2017)
                                {
                                    break;
                                }
                                goto default;
                            default:
                                addDiagnostic(createDiagnosticForNode(forInOrOfStatement.AwaitModifier, Diagnostics.Top_level_for_await_loops_are_only_allowed_when_the_module_option_is_set_to_es2022_esnext_system_node16_node18_node20_nodenext_or_preserve_and_the_target_option_is_set_to_es2017_or_higher));
                                break;
                        }
                    }
                }
                else
                {
                    // use of 'for-await-of' in non-async function
                    if (!hasParseDiagnostics(sourceFile))
                    {
                        var diagnostic = createDiagnosticForNode(forInOrOfStatement.AwaitModifier, Diagnostics.X_for_await_loops_are_only_allowed_within_async_functions_and_at_the_top_levels_of_modules);
                        var containingFunc = AstUtil.GetContainingFunction(forInOrOfStatement.AsNode());
                        if (containingFunc != null && containingFunc.Kind != Kind.Constructor)
                        {
                            Debug.Assert((AstUtil.GetFunctionFlags(containingFunc) & FunctionFlags.Async) == 0, "Enclosing function should never be an async function.");
                            var relatedInfo = createDiagnosticForNode(containingFunc, Diagnostics.Did_you_mean_to_mark_this_function_as_async);
                            diagnostic.AddRelatedInfo(relatedInfo);
                        }
                        addDiagnostic(diagnostic);
                        return true;
                    }
                }
            }
        }

        if (AstUtil.IsForOfStatement(asNode) && (forInOrOfStatement.Flags & NodeFlags.AwaitContext) == 0 && AstUtil.IsIdentifier(forInOrOfStatement.Initializer) && forInOrOfStatement.Initializer.Text() == "async")
        {
            grammarErrorOnNode(forInOrOfStatement.Initializer, Diagnostics.The_left_hand_side_of_a_for_of_statement_may_not_be_async);
            return false;
        }

        if (forInOrOfStatement.Initializer.Kind == Kind.VariableDeclarationList)
        {
            var variableList = forInOrOfStatement.Initializer.AsVariableDeclarationList();
            if (!checkGrammarVariableDeclarationList(variableList))
            {
                var declarations = variableList.Declarations;

                // declarations.length can be zero if there is an error in variable declaration in for-of or for-in
                // See http://www.ecma-international.org/ecma-262/6.0/#sec-for-in-and-for-of-statements for details
                // For example:
                //      var let = 10;
                //      for (let of [1,2,3]) {} // this is invalid ES6 syntax
                //      for (let in [1,2,3]) {} // this is invalid ES6 syntax
                // We will then want to skip on grammar checking on variableList declaration
                if (len(declarations.Nodes) == 0)
                {
                    return false;
                }

                if (len(declarations.Nodes) > 1)
                {
                    Message diagnostic;
                    if (forInOrOfStatement.Kind == Kind.ForInStatement)
                    {
                        diagnostic = Diagnostics.Only_a_single_variable_declaration_is_allowed_in_a_for_in_statement;
                    }
                    else
                    {
                        diagnostic = Diagnostics.Only_a_single_variable_declaration_is_allowed_in_a_for_of_statement;
                    }
                    return grammarErrorOnFirstToken(declarations.Nodes[1], diagnostic);
                }

                var firstVariableDeclaration = declarations.Nodes[0].AsVariableDeclaration();
                if (firstVariableDeclaration.Initializer != null)
                {
                    Message diagnostic;
                    if (forInOrOfStatement.Kind == Kind.ForInStatement)
                    {
                        diagnostic = Diagnostics.The_variable_declaration_of_a_for_in_statement_cannot_have_an_initializer;
                    }
                    else
                    {
                        diagnostic = Diagnostics.The_variable_declaration_of_a_for_of_statement_cannot_have_an_initializer;
                    }
                    return grammarErrorOnNode(firstVariableDeclaration.Name(), diagnostic);
                }
                if (firstVariableDeclaration.Type != null)
                {
                    Message diagnostic;
                    if (forInOrOfStatement.Kind == Kind.ForInStatement)
                    {
                        diagnostic = Diagnostics.The_left_hand_side_of_a_for_in_statement_cannot_use_a_type_annotation;
                    }
                    else
                    {
                        diagnostic = Diagnostics.The_left_hand_side_of_a_for_of_statement_cannot_use_a_type_annotation;
                    }
                    return grammarErrorOnNode(firstVariableDeclaration.AsNode(), diagnostic);
                }
            }
        }

        return false;
    }

    internal bool checkGrammarAccessor(Node accessor)
    {
        var body = accessor.Body();
        if ((accessor.Flags & NodeFlags.Ambient) == 0 && accessor.Parent.Kind != Kind.TypeLiteral && accessor.Parent.Kind != Kind.InterfaceDeclaration)
        {
            if (body == null && !AstUtil.HasSyntacticModifier(accessor, ModifierFlags.Abstract))
            {
                return grammarErrorAtPos(accessor, accessor.End() - 1, ";".Length, Diagnostics.X_0_expected, "{");
            }
        }
        if (body != null)
        {
            if (AstUtil.HasSyntacticModifier(accessor, ModifierFlags.Abstract))
            {
                return grammarErrorOnNode(accessor, Diagnostics.An_abstract_accessor_cannot_have_an_implementation);
            }
            if (accessor.Parent.Kind == Kind.TypeLiteral || accessor.Parent.Kind == Kind.InterfaceDeclaration)
            {
                return grammarErrorOnNode(body, Diagnostics.An_implementation_cannot_be_declared_in_ambient_contexts);
            }
        }

        var funcData = accessor.FunctionLikeData();
        NodeList typeParameters = null;
        if (funcData != null)
        {
            typeParameters = funcData.TypeParameters;
        }

        if (typeParameters != null)
        {
            return grammarErrorOnNode(accessor.Name(), Diagnostics.An_accessor_cannot_have_type_parameters);
        }
        if (!doesAccessorHaveCorrectParameterCount(accessor))
        {
            return grammarErrorOnNode(accessor.Name(), CoreUtil.IfElse(accessor.Kind == Kind.GetAccessor, Diagnostics.A_get_accessor_cannot_have_parameters, Diagnostics.A_set_accessor_must_have_exactly_one_parameter));
        }
        if (accessor.Kind == Kind.SetAccessor)
        {
            if (funcData.Type != null)
            {
                return grammarErrorOnNode(accessor.Name(), Diagnostics.A_set_accessor_cannot_have_a_return_type_annotation);
            }

            var parameterNode = GetSetAccessorValueParameter(accessor);
            if (parameterNode == null)
            {
                throw new InvalidOperationException("Return value does not match parameter count assertion.");
            }
            var parameter = parameterNode.AsParameterDeclaration();
            if (parameter.DotDotDotToken != null)
            {
                return grammarErrorOnNode(parameter.DotDotDotToken, Diagnostics.A_set_accessor_cannot_have_rest_parameter);
            }
            if (parameter.QuestionToken != null)
            {
                return grammarErrorOnNode(parameter.QuestionToken, Diagnostics.A_set_accessor_cannot_have_an_optional_parameter);
            }
            if (parameter.Initializer != null)
            {
                return grammarErrorOnNode(accessor.Name(), Diagnostics.A_set_accessor_parameter_cannot_have_an_initializer);
            }
        }

        return false;
    }

    // Does the accessor have the right number of parameters?
    //
    //	A `get` accessor has no parameters or a single `this` parameter.
    //	A `set` accessor has one parameter or a `this` parameter and one more parameter.
    internal bool doesAccessorHaveCorrectParameterCount(Node accessor)
    {
        // `getAccessorThisParameter` returns `nil` if the accessor's arity is incorrect,
        // even if there is a `this` parameter declared.
        return getAccessorThisParameter(accessor) != null || len(accessor.Parameters()) == CoreUtil.IfElse(accessor.Kind == Kind.GetAccessor, 0, 1);
    }

    internal bool checkGrammarTypeOperatorNode(TypeOperatorNode node)
    {
        if (node.Operator == Kind.UniqueKeyword)
        {
            var innerType = node.Type;
            if (innerType.Kind != Kind.SymbolKeyword)
            {
                return grammarErrorOnNode(innerType, Diagnostics.X_0_expected, ScannerUtil.TokenToString(Kind.SymbolKeyword));
            }
            var parent = AstUtil.WalkUpParenthesizedTypes(node.Parent);
            switch (parent.Kind)
            {
                case Kind.VariableDeclaration:
                    var decl = parent.AsVariableDeclaration();
                    if (decl.Name().Kind != Kind.Identifier)
                    {
                        return grammarErrorOnNode(node.AsNode(), Diagnostics.X_unique_symbol_types_may_not_be_used_on_a_variable_declaration_with_a_binding_name);
                    }
                    if (!isVariableDeclarationInVariableStatement(decl.AsNode()))
                    {
                        return grammarErrorOnNode(node.AsNode(), Diagnostics.X_unique_symbol_types_are_only_allowed_on_variables_in_a_variable_statement);
                    }
                    if ((decl.Parent.Flags & NodeFlags.Const) == 0)
                    {
                        return grammarErrorOnNode(parent.AsVariableDeclaration().Name(), Diagnostics.A_variable_whose_type_is_a_unique_symbol_type_must_be_const);
                    }
                    break;
                case Kind.PropertyDeclaration:
                    if (!AstUtil.IsStatic(parent) || !hasReadonlyModifier(parent))
                    {
                        return grammarErrorOnNode(parent.AsPropertyDeclaration().Name(), Diagnostics.A_property_of_a_class_whose_type_is_a_unique_symbol_type_must_be_both_static_and_readonly);
                    }
                    break;
                case Kind.PropertySignature:
                    if (!AstUtil.HasSyntacticModifier(parent, ModifierFlags.Readonly))
                    {
                        return grammarErrorOnNode(parent.AsPropertySignatureDeclaration().Name(), Diagnostics.A_property_of_an_interface_or_type_literal_whose_type_is_a_unique_symbol_type_must_be_readonly);
                    }
                    break;
                default:
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.X_unique_symbol_types_are_not_allowed_here);
            }
        }
        else if (node.Operator == Kind.ReadonlyKeyword)
        {
            var innerType = node.Type;
            if (innerType.Kind != Kind.ArrayType && innerType.Kind != Kind.TupleType)
            {
                return grammarErrorOnFirstToken(node.AsNode(), Diagnostics.X_readonly_type_modifier_is_only_permitted_on_array_and_tuple_literal_types, ScannerUtil.TokenToString(Kind.SymbolKeyword));
            }
        }

        return false;
    }

    internal bool checkGrammarForInvalidDynamicName(Node node, Message message)
    {
        if (!isNonBindableDynamicName(node))
        {
            return false;
        }
        Node expression;
        if (AstUtil.IsElementAccessExpression(node))
        {
            expression = AstUtil.SkipParentheses(node.AsElementAccessExpression().ArgumentExpression);
        }
        else
        {
            expression = node.Expression();
        }

        if (!AstUtil.IsEntityNameExpression(expression))
        {
            return grammarErrorOnNode(node, message);
        }

        return false;
    }

    // Indicates whether a declaration name is a dynamic name that cannot be late-bound.
    internal bool isNonBindableDynamicName(Node node) =>
        AstUtil.IsDynamicName(node) && !isLateBindableName(node);
    internal bool checkGrammarMethod(Node node /*Union[MethodDeclaration, MethodSignature]*/)
    {
        if (checkGrammarFunctionLikeDeclaration(node))
        {
            return true;
        }

        if (node.Kind == Kind.MethodDeclaration)
        {
            if (node.Parent.Kind == Kind.ObjectLiteralExpression)
            {
                // We only disallow modifier on a method declaration if it is a property of object-literal-expression
                var modifiers = node.Modifiers();
                if (modifiers != null && !(len(modifiers.Nodes) == 1 && modifiers.Nodes[0].Kind == Kind.AsyncKeyword))
                {
                    return grammarErrorOnFirstToken(node, Diagnostics.Modifiers_cannot_appear_here);
                }

                var methodDecl = node.AsMethodDeclaration();
                if (checkGrammarForInvalidQuestionMark(methodDecl.PostfixToken, Diagnostics.An_object_member_cannot_be_declared_optional))
                {
                    return true;
                }
                if (checkGrammarForInvalidExclamationToken(methodDecl.PostfixToken, Diagnostics.A_definite_assignment_assertion_is_not_permitted_in_this_context))
                {
                    return true;
                }
                if (node.Body() == null)
                {
                    return grammarErrorAtPos(node, node.End() - 1, ";".Length, Diagnostics.X_0_expected, "{");
                }
            }
            if (checkGrammarForGenerator(node))
            {
                return true;
            }
        }

        if (AstUtil.IsClassLike(node.Parent))
        {
            // Technically, computed properties in ambient contexts is disallowed
            // for property declarations and accessors too, not just methods.
            // However, property declarations disallow computed names in general,
            // and accessors are not allowed in ambient contexts in general,
            // so this error only really matters for methods.
            if ((node.Flags & NodeFlags.Ambient) != 0)
            {
                return checkGrammarForInvalidDynamicName(node.Name(), Diagnostics.A_computed_property_name_in_an_ambient_context_must_refer_to_an_expression_whose_type_is_a_literal_type_or_a_unique_symbol_type);
            }
            else if (node.Kind == Kind.MethodDeclaration && node.Body() == null)
            {
                return checkGrammarForInvalidDynamicName(node.Name(), Diagnostics.A_computed_property_name_in_a_method_overload_must_refer_to_an_expression_whose_type_is_a_literal_type_or_a_unique_symbol_type);
            }
        }
        else if (node.Parent.Kind == Kind.InterfaceDeclaration)
        {
            return checkGrammarForInvalidDynamicName(node.Name(), Diagnostics.A_computed_property_name_in_an_interface_must_refer_to_an_expression_whose_type_is_a_literal_type_or_a_unique_symbol_type);
        }
        else if (node.Parent.Kind == Kind.TypeLiteral)
        {
            return checkGrammarForInvalidDynamicName(node.Name(), Diagnostics.A_computed_property_name_in_a_type_literal_must_refer_to_an_expression_whose_type_is_a_literal_type_or_a_unique_symbol_type);
        }

        return false;
    }

    internal bool checkGrammarBreakOrContinueStatement(Node node)
    {
        var targetLabel = node.Label();
        var current = node;
        while (current != null)
        {
            if (AstUtil.IsFunctionLikeOrClassStaticBlockDeclaration(current))
            {
                return grammarErrorOnNode(node, Diagnostics.Jump_target_cannot_cross_function_boundary);
            }

            switch (current.Kind)
            {
                case Kind.LabeledStatement:
                    if (targetLabel != null && current.Label().Text() == targetLabel.Text())
                    {
                        // found matching label - verify that label usage is correct
                        // continue can only target labels that are on iteration statements
                        var isMisplacedContinueLabel = node.Kind == Kind.ContinueStatement && !AstUtil.IsIterationStatement(current.Statement(), true /*lookInLabeledStatements*/);

                        if (isMisplacedContinueLabel)
                        {
                            return grammarErrorOnNode(node, Diagnostics.A_continue_statement_can_only_jump_to_a_label_of_an_enclosing_iteration_statement);
                        }

                        return false;
                    }
                    break;
                case Kind.SwitchStatement:
                    if (node.Kind == Kind.BreakStatement && targetLabel == null)
                    {
                        // unlabeled break within switch statement - ok
                        return false;
                    }
                    break;
                default:
                    if (AstUtil.IsIterationStatement(current, false /*lookInLabeledStatements*/) && targetLabel == null)
                    {
                        // unlabeled break or continue within iteration statement - ok
                        return false;
                    }
                    break;
            }

            current = current.Parent;
        }

        if (targetLabel != null)
        {
            Message message;
            if (node.Kind == Kind.BreakStatement)
            {
                message = Diagnostics.A_break_statement_can_only_jump_to_a_label_of_an_enclosing_statement;
            }
            else
            {
                message = Diagnostics.A_continue_statement_can_only_jump_to_a_label_of_an_enclosing_iteration_statement;
            }

            return grammarErrorOnNode(node, message);
        }
        else
        {
            Message message;
            if (node.Kind == Kind.BreakStatement)
            {
                message = Diagnostics.A_break_statement_can_only_be_used_within_an_enclosing_iteration_or_switch_statement;
            }
            else
            {
                message = Diagnostics.A_continue_statement_can_only_be_used_within_an_enclosing_iteration_statement;
            }
            return grammarErrorOnNode(node, message);
        }
    }

    internal bool checkGrammarBindingElement(BindingElement node)
    {
        if (node.DotDotDotToken != null)
        {
            var elements = node.Parent.ElementList();
            if (node.AsNode() != CoreUtil.LastOrNil(elements.Nodes))
            {
                return grammarErrorOnNode(node.AsNode(), Diagnostics.A_rest_element_must_be_last_in_a_destructuring_pattern);
            }
            checkGrammarForDisallowedTrailingComma(elements, Diagnostics.A_rest_parameter_or_binding_pattern_may_not_have_a_trailing_comma);

            if (node.PropertyName != null)
            {
                return grammarErrorOnNode(node.Name(), Diagnostics.A_rest_element_cannot_have_a_property_name);
            }
        }

        if (node.DotDotDotToken != null && node.Initializer != null)
        {
            // Error on equals token which immediately precedes the initializer
            return grammarErrorAtPos(node.AsNode(), node.Initializer.Pos() - 1, 1, Diagnostics.A_rest_element_cannot_have_an_initializer);
        }

        return false;
    }

    internal bool checkGrammarVariableDeclaration(VariableDeclaration node)
    {
        var nodeFlags = getCombinedNodeFlagsCached(node.AsNode());
        var blockScopeKind = nodeFlags & NodeFlags.BlockScoped;
        if (AstUtil.IsBindingPattern(node.Name()))
        {
            switch (blockScopeKind)
            {
                case NodeFlags.AwaitUsing:
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.X_0_declarations_may_not_have_binding_patterns, "await using");
                case NodeFlags.Using:
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.X_0_declarations_may_not_have_binding_patterns, "using");
            }
        }

        if (node.Parent.Parent.Kind != Kind.ForInStatement && node.Parent.Parent.Kind != Kind.ForOfStatement)
        {
            if ((nodeFlags & NodeFlags.Ambient) != 0)
            {
                checkAmbientInitializer(node.AsNode());
            }
            else if (node.Initializer == null)
            {
                if (AstUtil.IsBindingPattern(node.Name()) && !AstUtil.IsBindingPattern(node.Parent))
                {
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.A_destructuring_declaration_must_have_an_initializer);
                }
                switch (blockScopeKind)
                {
                    case NodeFlags.AwaitUsing:
                        return grammarErrorOnNode(node.AsNode(), Diagnostics.X_0_declarations_must_be_initialized, "await using");
                    case NodeFlags.Using:
                        return grammarErrorOnNode(node.AsNode(), Diagnostics.X_0_declarations_must_be_initialized, "using");
                    case NodeFlags.Const:
                        return grammarErrorOnNode(node.AsNode(), Diagnostics.X_0_declarations_must_be_initialized, "const");
                }
            }
        }

        if (node.ExclamationToken != null && (node.Parent.Parent.Kind != Kind.VariableStatement || node.Type == null || node.Initializer != null || (nodeFlags & NodeFlags.Ambient) != 0))
        {
            Message message;
            if (node.Initializer != null)
            {
                message = Diagnostics.Declarations_with_initializers_cannot_also_have_definite_assignment_assertions;
            }
            else if (node.Type == null)
            {
                message = Diagnostics.Declarations_with_definite_assignment_assertions_must_also_have_type_annotations;
            }
            else
            {
                message = Diagnostics.A_definite_assignment_assertion_is_not_permitted_in_this_context;
            }
            return grammarErrorOnNode(node.ExclamationToken, message);
        }

        if (program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node.AsNode())) < ModuleKind.System && (node.Parent.Parent.Flags & NodeFlags.Ambient) == 0 && AstUtil.HasSyntacticModifier(node.Parent.Parent, ModifierFlags.Export))
        {
            checkGrammarForEsModuleMarkerInBindingName(node.Name());
        }

        // 1. LexicalDeclaration : LetOrConst BindingList ;
        // It is a Syntax Error if the BoundNames of BindingList contains "let".
        // 2. ForDeclaration: ForDeclaration : LetOrConst ForBinding
        // It is a Syntax Error if the BoundNames of ForDeclaration contains "let".

        // It is a SyntaxError if a VariableDeclaration or VariableDeclarationNoIn occurs within strict code
        // and its Identifier is eval or arguments
        return blockScopeKind != 0 && checkGrammarNameInLetOrConstDeclarations(node.Name());
    }

    internal bool checkGrammarForEsModuleMarkerInBindingName(Node name)
    {
        if (AstUtil.IsIdentifier(name))
        {
            if (name.Text() == "__esModule")
            {
                return grammarErrorOnNodeSkippedOnNoEmit(name, Diagnostics.Identifier_expected_esModule_is_reserved_as_an_exported_marker_when_transforming_ECMAScript_modules);
            }
        }
        else
        {
            foreach (var element in name.Elements() ?? [])
            {
                if (element.Name() != null)
                {
                    return checkGrammarForEsModuleMarkerInBindingName(element.Name());
                }
            }
        }
        return false;
    }

    internal bool checkGrammarNameInLetOrConstDeclarations(Node name /*Union[Identifier, BindingPattern]*/)
    {
        if (name.Kind == Kind.Identifier)
        {
            if (name.Text() == "let")
            {
                return grammarErrorOnNode(name, Diagnostics.X_let_is_not_allowed_to_be_used_as_a_name_in_let_or_const_declarations);
            }
        }
        else
        {
            var elements = name.Elements();
            foreach (var element in elements ?? [])
            {
                var bindingElement = element.AsBindingElement();
                if (bindingElement.Name() != null)
                {
                    checkGrammarNameInLetOrConstDeclarations(bindingElement.Name());
                }
            }
        }
        return false;
    }

    internal bool checkGrammarVariableDeclarationList(VariableDeclarationList declarationList)
    {
        var declarations = declarationList.Declarations;
        if (checkGrammarForDisallowedTrailingComma(declarations, Diagnostics.Trailing_comma_not_allowed))
        {
            return true;
        }

        if (len(declarations.Nodes) == 0)
        {
            return grammarErrorAtPos(declarationList.AsNode(), declarations.Pos(), declarations.End() - declarations.Pos(), Diagnostics.Variable_declaration_list_cannot_be_empty);
        }

        var blockScopeFlags = declarationList.Flags & NodeFlags.BlockScoped;
        if (blockScopeFlags == NodeFlags.Using || blockScopeFlags == NodeFlags.AwaitUsing)
        {
            if (AstUtil.IsForInStatement(declarationList.Parent))
            {
                return grammarErrorOnNode(declarationList.AsNode(), CoreUtil.IfElse(blockScopeFlags == NodeFlags.Using, Diagnostics.The_left_hand_side_of_a_for_in_statement_cannot_be_a_using_declaration, Diagnostics.The_left_hand_side_of_a_for_in_statement_cannot_be_an_await_using_declaration));
            }
            if ((declarationList.Flags & NodeFlags.Ambient) != 0)
            {
                return grammarErrorOnNode(declarationList.AsNode(), CoreUtil.IfElse(blockScopeFlags == NodeFlags.Using, Diagnostics.X_using_declarations_are_not_allowed_in_ambient_contexts, Diagnostics.X_await_using_declarations_are_not_allowed_in_ambient_contexts));
            }
            if (AstUtil.IsVariableStatement(declarationList.Parent) && (AstUtil.IsCaseClause(declarationList.Parent.Parent) || AstUtil.IsDefaultClause(declarationList.Parent.Parent)))
            {
                return grammarErrorOnNode(declarationList.AsNode(), CoreUtil.IfElse(blockScopeFlags == NodeFlags.Using, Diagnostics.X_using_declarations_are_not_allowed_in_case_or_default_clauses_unless_contained_within_a_block, Diagnostics.X_await_using_declarations_are_not_allowed_in_case_or_default_clauses_unless_contained_within_a_block));
            }
        }

        if (blockScopeFlags == NodeFlags.AwaitUsing)
        {
            return checkGrammarAwaitOrAwaitUsing(declarationList.AsNode());
        }

        return false;
    }

    internal bool checkGrammarAwaitOrAwaitUsing(Node node)
    {
        // Grammar checking
        var hasError = false;
        var container = getContainingFunctionOrClassStaticBlock(node);
        if (container != null && AstUtil.IsClassStaticBlockDeclaration(container))
        {
            // NOTE: We report this regardless as to whether there are parse diagnostics.
            Message message;
            if (AstUtil.IsAwaitExpression(node))
            {
                message = Diagnostics.X_await_expression_cannot_be_used_inside_a_class_static_block;
            }
            else
            {
                message = Diagnostics.X_await_using_statements_cannot_be_used_inside_a_class_static_block;
            }
            error(node, message);
            hasError = true;
        }
        else if ((node.Flags & NodeFlags.AwaitContext) == 0)
        {
            if (AstUtil.IsInTopLevelContext(node))
            {
                var sourceFile = AstUtil.GetSourceFileOfNode(node);
                if (!hasParseDiagnostics(sourceFile))
                {
                    TextRange span = default;
                    var spanCalculated = false;
                    if (!AstUtil.IsEffectiveExternalModule(sourceFile, compilerOptions))
                    {
                        span = ScannerUtil.GetRangeOfTokenAtPosition(sourceFile, node.Pos());
                        spanCalculated = true;
                        Message message;
                        if (AstUtil.IsAwaitExpression(node))
                        {
                            message = Diagnostics.X_await_expressions_are_only_allowed_at_the_top_level_of_a_file_when_that_file_is_a_module_but_this_file_has_no_imports_or_exports_Consider_adding_an_empty_export_to_make_this_file_a_module;
                        }
                        else
                        {
                            message = Diagnostics.X_await_using_statements_are_only_allowed_at_the_top_level_of_a_file_when_that_file_is_a_module_but_this_file_has_no_imports_or_exports_Consider_adding_an_empty_export_to_make_this_file_a_module;
                        }
                        var diagnostic = AstUtil.NewDiagnostic(sourceFile, span, message);
                        addDiagnostic(diagnostic);
                        hasError = true;
                    }
                    switch (moduleKind)
                    {
                        case ModuleKind.Node16:
                        case ModuleKind.Node18:
                        case ModuleKind.Node20:
                        case ModuleKind.NodeNext:
                            var sourceFileMetaData = program.GetSourceFileMetaData(sourceFile.PathKey());
                            if (sourceFileMetaData.ImpliedNodeFormat == ModuleKind.CommonJS)
                            {
                                if (!spanCalculated)
                                {
                                    span = ScannerUtil.GetRangeOfTokenAtPosition(sourceFile, node.Pos());
                                }
                                addDiagnostic(AstUtil.NewDiagnostic(sourceFile, span, Diagnostics.The_current_file_is_a_CommonJS_module_and_cannot_use_await_at_the_top_level));
                                hasError = true;
                                break;
                            }
                            goto case ModuleKind.ES2022;
                        case ModuleKind.ES2022:
                        case ModuleKind.ESNext:
                        case ModuleKind.Preserve:
                        case ModuleKind.System:
                            if (languageVersion >= ScriptTarget.ES2017)
                            {
                                break;
                            }
                            goto default;
                        default:
                        {
                            if (!spanCalculated)
                            {
                                span = ScannerUtil.GetRangeOfTokenAtPosition(sourceFile, node.Pos());
                            }
                            Message message;
                            if (AstUtil.IsAwaitExpression(node))
                            {
                                message = Diagnostics.Top_level_await_expressions_are_only_allowed_when_the_module_option_is_set_to_es2022_esnext_system_node16_node18_node20_nodenext_or_preserve_and_the_target_option_is_set_to_es2017_or_higher;
                            }
                            else
                            {
                                message = Diagnostics.Top_level_await_using_statements_are_only_allowed_when_the_module_option_is_set_to_es2022_esnext_system_node16_node18_node20_nodenext_or_preserve_and_the_target_option_is_set_to_es2017_or_higher;
                            }
                            addDiagnostic(AstUtil.NewDiagnostic(sourceFile, span, message));
                            hasError = true;
                            break;
                        }
                    }
                }
            }
            else
            {
                // use of 'await' in non-async function
                var sourceFile = AstUtil.GetSourceFileOfNode(node);
                if (!hasParseDiagnostics(sourceFile))
                {
                    var span = ScannerUtil.GetRangeOfTokenAtPosition(sourceFile, node.Pos());
                    Message message;
                    if (AstUtil.IsAwaitExpression(node))
                    {
                        message = Diagnostics.X_await_expressions_are_only_allowed_within_async_functions_and_at_the_top_levels_of_modules;
                    }
                    else
                    {
                        message = Diagnostics.X_await_using_statements_are_only_allowed_within_async_functions_and_at_the_top_levels_of_modules;
                    }
                    var diagnostic = AstUtil.NewDiagnostic(sourceFile, span, message);
                    if (container != null && container.Kind != Kind.Constructor && !hasAsyncModifier(container))
                    {
                        var relatedInfo = NewDiagnosticForNode(container, Diagnostics.Did_you_mean_to_mark_this_function_as_async);
                        diagnostic.AddRelatedInfo(relatedInfo);
                    }
                    addDiagnostic(diagnostic);
                    hasError = true;
                }
            }
        }

        if (AstUtil.IsAwaitExpression(node) && isInParameterInitializerBeforeContainingFunction(node))
        {
            // NOTE: We report this regardless as to whether there are parse diagnostics.
            error(node, Diagnostics.X_await_expressions_cannot_be_used_in_a_parameter_initializer);
            hasError = true;
        }

        return hasError;
    }

    internal bool checkGrammarYieldExpression(Node node)
    {
        var hasError = false;
        if ((node.Flags & NodeFlags.YieldContext) == 0)
        {
            grammarErrorOnFirstToken(node, Diagnostics.A_yield_expression_is_only_allowed_in_a_generator_body);
            hasError = true;
        }
        if (isInParameterInitializerBeforeContainingFunction(node))
        {
            error(node, Diagnostics.X_yield_expressions_cannot_be_used_in_a_parameter_initializer);
            hasError = true;
        }
        return hasError;
    }

    internal bool checkGrammarForDisallowedBlockScopedVariableStatement(VariableStatement node)
    {
        if (!containerAllowsBlockScopedVariable(node.Parent))
        {
            var blockScopeKind = getCombinedNodeFlagsCached(node.DeclarationList) & NodeFlags.BlockScoped;
            if (blockScopeKind != 0)
            {
                string keyword;
                if (blockScopeKind == NodeFlags.Let)
                {
                    keyword = "let";
                }
                else if (blockScopeKind == NodeFlags.Const)
                {
                    keyword = "const";
                }
                else if (blockScopeKind == NodeFlags.Using)
                {
                    keyword = "using";
                }
                else if (blockScopeKind == NodeFlags.AwaitUsing)
                {
                    keyword = "await using";
                }
                else
                {
                    throw new InvalidOperationException("Unknown BlockScope flag");
                }
                error(node.AsNode(), Diagnostics.X_0_declarations_can_only_be_declared_inside_a_block, keyword);
            }
        }

        return false;
    }

    internal bool containerAllowsBlockScopedVariable(Node parent)
    {
        switch (parent.Kind)
        {
            case Kind.IfStatement:
            case Kind.DoStatement:
            case Kind.WhileStatement:
            case Kind.WithStatement:
            case Kind.ForStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                return false;
            case Kind.LabeledStatement:
                return containerAllowsBlockScopedVariable(parent.Parent);
        }

        return true;
    }
    internal bool checkGrammarMetaProperty(MetaProperty node)
    {
        var nodeName = node.Name();
        var nameText = nodeName.Text();

        switch (node.KeywordToken)
        {
            case Kind.NewKeyword:
                if (nameText != "target")
                {
                    return grammarErrorOnNode(nodeName, Diagnostics.X_0_is_not_a_valid_meta_property_for_keyword_1_Did_you_mean_2, nameText, ScannerUtil.TokenToString(node.KeywordToken), "target");
                }
                break;
            case Kind.ImportKeyword:
                if (nameText != "meta")
                {
                    var isCallee = AstUtil.IsCallExpression(node.Parent) && node.Parent.Expression() == node.AsNode();
                    if (AstUtil.IsImportPhaseMetaProperty(node.AsNode()))
                    {
                        if (!isCallee)
                        {
                            return grammarErrorAtPos(node.AsNode(), node.AsNode().End(), 0, Diagnostics.X_0_expected, "(");
                        }
                    }
                    else
                    {
                        if (isCallee)
                        {
                            return grammarErrorOnNode(nodeName, Diagnostics.X_0_is_not_a_valid_meta_property_for_keyword_import_Did_you_mean_meta_defer_or_source, nameText);
                        }
                        return grammarErrorOnNode(nodeName, Diagnostics.X_0_is_not_a_valid_meta_property_for_keyword_1_Did_you_mean_2, nameText, ScannerUtil.TokenToString(node.KeywordToken), "meta");
                    }
                }
                break;
        }

        return false;
    }

    internal bool checkGrammarConstructorTypeParameters(ConstructorDeclaration node)
    {
        var range_ = node.TypeParameters;
        if (range_ != null)
        {
            int pos;
            if (range_.Pos() == range_.End())
            {
                pos = range_.Pos();
            }
            else
            {
                pos = ScannerUtil.SkipTrivia(AstUtil.GetSourceFileOfNode(node.AsNode()).Text(), range_.Pos());
            }
            return grammarErrorAtPos(node.AsNode(), pos, range_.End() - pos, Diagnostics.Type_parameters_cannot_appear_on_a_constructor_declaration);
        }

        return false;
    }

    internal bool checkGrammarConstructorTypeAnnotation(ConstructorDeclaration node)
    {
        var t = node.Type;
        if (t != null)
        {
            return grammarErrorOnNode(t, Diagnostics.Type_annotation_cannot_appear_on_a_constructor_declaration);
        }
        return false;
    }

    internal bool checkGrammarProperty(Node node /*Union[PropertyDeclaration, PropertySignature]*/)
    {
        var propertyName = node.Name();
        if (AstUtil.IsComputedPropertyName(propertyName) && AstUtil.IsBinaryExpression(propertyName.Expression()) && propertyName.Expression().AsBinaryExpression().OperatorToken.Kind == Kind.InKeyword)
        {
            return grammarErrorOnNode(node.Parent.Members()[0], Diagnostics.A_mapped_type_may_not_declare_properties_or_methods);
        }
        if (AstUtil.IsClassLike(node.Parent))
        {
            if (AstUtil.IsStringLiteral(propertyName) && propertyName.Text() == "constructor")
            {
                return grammarErrorOnNode(propertyName, Diagnostics.Classes_may_not_have_a_field_named_constructor);
            }
            if (checkGrammarForInvalidDynamicName(propertyName, Diagnostics.A_computed_property_name_in_a_class_property_declaration_must_have_a_simple_literal_type_or_a_unique_symbol_type))
            {
                return true;
            }
            if (AstUtil.IsAutoAccessorPropertyDeclaration(node) && checkGrammarForInvalidQuestionMark(node.PostfixToken(), Diagnostics.An_accessor_property_cannot_be_declared_optional))
            {
                return true;
            }
        }
        else if (AstUtil.IsInterfaceDeclaration(node.Parent))
        {
            if (checkGrammarForInvalidDynamicName(propertyName, Diagnostics.A_computed_property_name_in_an_interface_must_refer_to_an_expression_whose_type_is_a_literal_type_or_a_unique_symbol_type))
            {
                return true;
            }
            if (!AstUtil.IsPropertySignatureDeclaration(node))
            {
                // Interfaces cannot contain property declarations
                throw new InvalidOperationException($"Unexpected node kind \"{node.Kind}\"");
            }
            var initializer = node.Initializer();
            if (initializer != null)
            {
                return grammarErrorOnNode(initializer, Diagnostics.An_interface_property_cannot_have_an_initializer);
            }
        }
        else if (AstUtil.IsTypeLiteralNode(node.Parent))
        {
            if (checkGrammarForInvalidDynamicName(node.Name(), Diagnostics.A_computed_property_name_in_a_type_literal_must_refer_to_an_expression_whose_type_is_a_literal_type_or_a_unique_symbol_type))
            {
                return true;
            }
            if (!AstUtil.IsPropertySignatureDeclaration(node))
            {
                // Type literals cannot contain property declarations
                throw new InvalidOperationException($"Unexpected node kind \"{node.Kind}\"");
            }
            var initializer = node.Initializer();
            if (initializer != null)
            {
                return grammarErrorOnNode(initializer, Diagnostics.A_type_literal_property_cannot_have_an_initializer);
            }
        }

        if ((node.Flags & NodeFlags.Ambient) != 0)
        {
            checkAmbientInitializer(node);
        }

        if (AstUtil.IsPropertyDeclaration(node))
        {
            var propDecl = node.AsPropertyDeclaration();
            var postfixToken = propDecl.PostfixToken;
            if (postfixToken != null && postfixToken.Kind == Kind.ExclamationToken)
            {
                if (propDecl.Initializer != null)
                {
                    return grammarErrorOnNode(postfixToken, Diagnostics.Declarations_with_initializers_cannot_also_have_definite_assignment_assertions);
                }
                else if (propDecl.Type == null)
                {
                    return grammarErrorOnNode(postfixToken, Diagnostics.Declarations_with_definite_assignment_assertions_must_also_have_type_annotations);
                }
                else if (!AstUtil.IsClassLike(node.Parent) || (node.Flags & NodeFlags.Ambient) != 0 || AstUtil.IsStatic(node) || AstUtil.HasAbstractModifier(node))
                {
                    return grammarErrorOnNode(postfixToken, Diagnostics.A_definite_assignment_assertion_is_not_permitted_in_this_context);
                }
            }
        }

        return false;
    }

    internal bool checkAmbientInitializer(Node node)
    {
        Node initializer;
        Node typeNode;
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
                var varDecl = node.AsVariableDeclaration();
                initializer = varDecl.Initializer;
                typeNode = varDecl.Type;
                break;
            case Kind.PropertyDeclaration:
                var propDecl = node.AsPropertyDeclaration();
                initializer = propDecl.Initializer;
                typeNode = propDecl.Type;
                break;
            case Kind.PropertySignature:
                var propSig = node.AsPropertySignatureDeclaration();
                initializer = propSig.Initializer;
                typeNode = propSig.Type;
                break;
            default:
                throw new InvalidOperationException($"Unexpected node kind \"{node.Kind}\"");
        }

        if (initializer != null)
        {
            var isInvalidInitializer = !(isInitializerStringOrNumberLiteralExpression(initializer) || isInitializerSimpleLiteralEnumReference(initializer) || initializer.Kind == Kind.TrueKeyword || initializer.Kind == Kind.FalseKeyword || isInitializerBigIntLiteralExpression(initializer));
            var isConstOrReadonly = isDeclarationReadonly(node) || AstUtil.IsVariableDeclaration(node) && isVarConstLike(node);
            if (isConstOrReadonly && typeNode == null)
            {
                if (isInvalidInitializer)
                {
                    return grammarErrorOnNode(initializer, Diagnostics.A_const_initializer_in_an_ambient_context_must_be_a_string_or_numeric_literal_or_literal_enum_reference);
                }
            }
            else
            {
                return grammarErrorOnNode(initializer, Diagnostics.Initializers_are_not_allowed_in_ambient_contexts);
            }
        }

        return false;
    }

    internal bool isInitializerSimpleLiteralEnumReference(Node expr)
    {
        if (AstUtil.IsPropertyAccessExpression(expr))
        {
            return (checkExpressionCached(expr).flags & TypeFlags.EnumLike) != 0;
        }

        if (AstUtil.IsElementAccessExpression(expr))
        {
            var elementAccess = expr.AsElementAccessExpression();

            return isInitializerStringOrNumberLiteralExpression(elementAccess.ArgumentExpression) &&
                AstUtil.IsEntityNameExpression(elementAccess.Expression) &&
                (checkExpressionCached(expr).flags & TypeFlags.EnumLike) != 0;
        }

        return false;
    }

    internal bool checkGrammarTopLevelElementForRequiredDeclareModifier(Node node)
    {
        // A declare modifier is required for any top level .d.ts declaration except export=, export default, export as namespace
        // interfaces and imports categories:
        //
        //  DeclarationElement:
        //     ExportAssignment
        //     export_opt   InterfaceDeclaration
        //     export_opt   TypeAliasDeclaration
        //     export_opt   ImportDeclaration
        //     export_opt   ExternalImportDeclaration
        //     export_opt   AmbientDeclaration
        //
        // TODO: The spec needs to be amended to reflect this grammar.
        if (node.Kind == Kind.InterfaceDeclaration || node.Kind == Kind.TypeAliasDeclaration || node.Kind == Kind.ImportDeclaration || node.Kind == Kind.JSImportDeclaration || node.Kind == Kind.ImportEqualsDeclaration || node.Kind == Kind.ExportDeclaration || node.Kind == Kind.ExportAssignment || node.Kind == Kind.NamespaceExportDeclaration || AstUtil.HasSyntacticModifier(node, ModifierFlags.Ambient | ModifierFlags.Export | ModifierFlags.Default))
        {
            return false;
        }

        return grammarErrorOnFirstToken(node, Diagnostics.Top_level_declarations_in_d_ts_files_must_start_with_either_a_declare_or_export_modifier);
    }

    internal bool checkGrammarTopLevelElementsForRequiredDeclareModifier(SourceFile file)
    {
        foreach (var decl in file.Statements.Nodes ?? [])
        {
            if (AstUtil.IsDeclarationNode(decl) || decl.Kind == Kind.VariableStatement)
            {
                if (checkGrammarTopLevelElementForRequiredDeclareModifier(decl))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal bool checkGrammarSourceFile(SourceFile node) =>
        (node.Flags & NodeFlags.Ambient) != 0 && checkGrammarTopLevelElementsForRequiredDeclareModifier(node);

    internal bool checkGrammarStatementInAmbientContext(Node node)
    {
        if ((node.Flags & NodeFlags.Ambient) != 0)
        {
            // Find containing block which is either Block, ModuleBlock, SourceFile
            ref var links = ref nodeLinks.Get(node);
            if (!links.hasReportedStatementInAmbientContext && (AstUtil.IsFunctionLike(node.Parent) || AstUtil.IsAccessor(node.Parent)))
            {
                links.hasReportedStatementInAmbientContext = grammarErrorOnFirstToken(node, Diagnostics.An_implementation_cannot_be_declared_in_ambient_contexts);
                return links.hasReportedStatementInAmbientContext;
            }

            // We are either parented by another statement, or some sort of block.
            // If we're in a block, we only want to really report an error once
            // to prevent noisiness.  So use a bit on the block to indicate if
            // this has already been reported, and don't report if it has.
            //
            if (node.Parent.Kind == Kind.Block || node.Parent.Kind == Kind.ModuleBlock || node.Parent.Kind == Kind.SourceFile)
            {
                ref var parentLinks = ref nodeLinks.Get(node.Parent);
                // Check if the containing block ever report this error
                if (!parentLinks.hasReportedStatementInAmbientContext)
                {
                    parentLinks.hasReportedStatementInAmbientContext = grammarErrorOnFirstToken(node, Diagnostics.Statements_are_not_allowed_in_ambient_contexts);
                    return parentLinks.hasReportedStatementInAmbientContext;
                }
            }
            else
            {
                // We must be parented by a statement.  If so, there's no need
                // to report the error as our parent will have already done it.
                // debug.Assert(ast.IsStatement(node.Parent)) // !!! commented out in strada - fails if uncommented
            }
        }
        return false;
    }

    internal void checkGrammarNumericLiteral(NumericLiteral node)
    {
        var nodeText = ScannerUtil.GetTextOfNode(node.AsNode());

        // Realism (size) checking
        // We should test against `getTextOfNode(node)` rather than `node.text`, because `node.text` for large numeric literals can contain "."
        // e.g. `node.text` for numeric literal `1100000000000000000000` is `1.1e21`.
        var isFractional = nodeText.Contains('.');
        var isScientific = (node.TokenFlags & TokenFlags.Scientific) != 0;

        // Scientific notation (e.g. 2e54 and 1e00000000010) can't be converted to bigint
        // Fractional numbers (e.g. 9000000000000000.001) are inherently imprecise anyway
        if (isFractional || isScientific)
        {
            return;
        }

        // Here `node` is guaranteed to be a numeric literal representing an integer.
        // We need to judge whether the integer `node` represents is <= 2 ** 53 - 1, which can be accomplished by comparing to `value` defined below because:
        // 1) when `node` represents an integer <= 2 ** 53 - 1, `node.text` is its exact string representation and thus `value` precisely represents the integer.
        // 2) otherwise, although `node.text` may be imprecise string representation, its mathematical value and consequently `value` cannot be less than 2 ** 53,
        //    thus the result of the predicate won't be affected.
        var value = JsNumUtil.FromString(node.Text);
        if (value <= JsNumUtil.MaxSafeInteger)
        {
            return;
        }

        addErrorOrSuggestion(false, createDiagnosticForNode(node.AsNode(), Diagnostics.Numeric_literals_with_absolute_values_equal_to_2_53_or_greater_are_too_large_to_be_represented_accurately_as_integers));
    }

    internal bool checkGrammarBigIntLiteral(BigIntLiteral node)
    {
        var literalType = AstUtil.IsLiteralTypeNode(node.Parent) || AstUtil.IsPrefixUnaryExpression(node.Parent) && AstUtil.IsLiteralTypeNode(node.Parent.Parent);
        if (!literalType)
        {
            // Don't error on BigInt literals in ambient contexts
            if ((node.Flags & NodeFlags.Ambient) == 0 && languageVersion < ScriptTarget.ES2020)
            {
                if (grammarErrorOnNode(node.AsNode(), Diagnostics.BigInt_literals_are_not_available_when_targeting_lower_than_ES2020))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal bool checkGrammarImportClause(ImportClause node)
    {
        switch (node.PhaseModifier)
        {
            case Kind.TypeKeyword:
                if ((node.Flags & NodeFlags.JSDoc) == 0 && node.Name() != null && node.NamedBindings != null)
                {
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.A_type_only_import_can_specify_a_default_import_or_named_bindings_but_not_both);
                }
                if (node.NamedBindings != null && node.NamedBindings.Kind == Kind.NamedImports)
                {
                    return checkGrammarTypeOnlyNamedImportsOrExports(node.NamedBindings);
                }
                break;
            case Kind.DeferKeyword:
                if (node.Name() != null)
                {
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.Default_imports_are_not_allowed_in_a_deferred_import);
                }
                if (node.NamedBindings == null)
                {
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.A_deferred_import_must_specify_a_namespace_binding);
                }
                if (node.NamedBindings.Kind == Kind.NamedImports)
                {
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.Named_imports_are_not_allowed_in_a_deferred_import);
                }
                if (moduleKind.SupportsDeferredImports())
                {
                    break;
                }
                return grammarErrorOnNode(node.AsNode(), Diagnostics.Deferred_imports_are_only_supported_when_the_module_flag_is_set_to_esnext_or_preserve);
            case Kind.SourceKeyword:
                if (node.NamedBindings != null)
                {
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.Named_and_namespace_imports_are_not_allowed_in_a_source_phase_import);
                }
                if (node.Name() == null)
                {
                    return grammarErrorOnNode(node.AsNode(), Diagnostics.A_source_phase_import_must_specify_a_local_binding);
                }
                if (moduleKind.SupportsSourcePhaseImports())
                {
                    var moduleSpecifier = getModuleSpecifierFromNode(node.Parent);
                    if (getEmitSyntaxForModuleSpecifierExpression(moduleSpecifier) == ModuleKind.CommonJS)
                    {
                        return grammarErrorOnNode(node.AsNode(), Diagnostics.Source_phase_imports_are_not_allowed_on_statements_that_compile_to_CommonJS_require_calls);
                    }
                    break;
                }
                return grammarErrorOnNode(node.AsNode(), Diagnostics.Source_phase_imports_are_only_supported_when_the_module_option_is_set_to_esnext_nodenext_or_preserve);
        }
        return false;
    }

    internal bool checkGrammarImportAttributeValues(ImportAttributes node)
    {
        var hasError = false;
        foreach (var attribute in node.Attributes.Nodes ?? [])
        {
            var value = attribute.AsImportAttribute().Value;
            if (AstUtil.IsStringLiteral(value))
            {
                continue;
            }
            hasError = true;
            error(value, Diagnostics.Import_attribute_values_must_be_string_literal_expressions);
        }
        return hasError;
    }

    internal bool checkGrammarTypeOnlyNamedImportsOrExports(Node namedBindings)
    {
        var nodeList = namedBindings.ElementList();
        foreach (var specifier in nodeList.Nodes ?? [])
        {
            bool specifierIsTypeOnly;
            Message message;
            if (specifier.Kind == Kind.ImportSpecifier)
            {
                specifierIsTypeOnly = specifier.IsTypeOnly();
                message = Diagnostics.The_type_modifier_cannot_be_used_on_a_named_import_when_import_type_is_used_on_its_import_statement;
            }
            else
            {
                specifierIsTypeOnly = specifier.IsTypeOnly();
                message = Diagnostics.The_type_modifier_cannot_be_used_on_a_named_export_when_export_type_is_used_on_its_export_statement;
            }

            if (specifierIsTypeOnly)
            {
                return grammarErrorOnFirstToken(specifier, message);
            }
        }

        return false;
    }

    internal bool checkGrammarImportCallExpression(Node node)
    {
        if (compilerOptions.VerbatimModuleSyntax == Tristate.TSTrue && moduleKind == ModuleKind.CommonJS)
        {
            return grammarErrorOnNode(node, getVerbatimModuleSyntaxErrorMessage(node));
        }

        if (AstUtil.IsImportSourceMetaProperty(node.Expression()))
        {
            if (!moduleKind.SupportsSourcePhaseImports())
            {
                return grammarErrorOnNode(node, Diagnostics.Source_phase_imports_are_only_supported_when_the_module_option_is_set_to_esnext_nodenext_or_preserve);
            }
        }
        else if (AstUtil.IsImportDeferMetaProperty(node.Expression()))
        {
            if (!moduleKind.SupportsDeferredImports())
            {
                return grammarErrorOnNode(node, Diagnostics.Deferred_imports_are_only_supported_when_the_module_flag_is_set_to_esnext_or_preserve);
            }
        }
        else if (moduleKind == ModuleKind.ES2015)
        {
            return grammarErrorOnNode(node, Diagnostics.Dynamic_imports_are_only_supported_when_the_module_flag_is_set_to_es2020_es2022_esnext_commonjs_amd_system_umd_node16_node18_node20_or_nodenext);
        }

        var nodeAsCall = node.AsCallExpression();
        if (AstUtil.IsSourcePhaseImportCall(node) && nodeAsCall.QuestionDotToken != null)
        {
            return grammarErrorOnNode(nodeAsCall.QuestionDotToken, Diagnostics.Optional_chaining_cannot_be_used_with_import_source);
        }
        if (nodeAsCall.TypeArguments != null)
        {
            return grammarErrorOnNode(node, Diagnostics.This_use_of_import_is_invalid_import_calls_can_be_written_but_they_must_have_parentheses_and_cannot_have_type_arguments);
        }

        var nodeArguments = nodeAsCall.Arguments;
        var argumentNodes = nodeArguments.Nodes;
        if (!(ModuleKind.Node16 <= moduleKind && moduleKind <= ModuleKind.NodeNext) && moduleKind != ModuleKind.ESNext && moduleKind != ModuleKind.Preserve)
        {
            // We are allowed trailing comma after proposal-import-assertions.
            checkGrammarForDisallowedTrailingComma(nodeArguments, Diagnostics.Trailing_comma_not_allowed);

            if (len(argumentNodes) > 1)
            {
                var importAttributesArgument = argumentNodes[1];
                return grammarErrorOnNode(importAttributesArgument, Diagnostics.Dynamic_imports_only_support_a_second_argument_when_the_module_option_is_set_to_esnext_node16_node18_node20_nodenext_or_preserve);
            }
        }

        if (len(argumentNodes) == 0 || len(argumentNodes) > 2)
        {
            return grammarErrorOnNode(node, Diagnostics.Dynamic_imports_can_only_accept_a_module_specifier_and_an_optional_set_of_attributes_as_arguments);
        }

        // see: parseArgumentOrArrayLiteralElement...we use this function which parse arguments of callExpression to parse specifier for dynamic import.
        // parseArgumentOrArrayLiteralElement allows spread element to be in an argument list which is not allowed as specifier in dynamic import.
        var spreadElement = CoreUtil.Find(argumentNodes, AstUtil.IsSpreadElement);
        if (spreadElement != null)
        {
            return grammarErrorOnNode(spreadElement, Diagnostics.Argument_of_dynamic_import_cannot_be_spread_element);
        }
        return false;
    }

    internal bool checkGrammarImportAttributesType(TypeLiteralNode attributes)
    {
        var members = attributes.Members;
        if (members == null)
        {
            return false;
        }
        foreach (var member in members.Nodes ?? [])
        {
            if (member.Kind != Kind.PropertySignature)
            {
                return grammarErrorOnNode(member, Diagnostics.An_import_attributes_type_may_only_contain_property_signatures);
            }
            var propertySignature = member.AsPropertySignatureDeclaration();
            var modifiers = propertySignature.Modifiers();
            if (modifiers != null)
            {
                foreach (var modifier in modifiers.Nodes ?? [])
                {
                    if (modifier.Kind == Kind.ReadonlyKeyword)
                    {
                        return grammarErrorOnNode(modifier, Diagnostics.An_import_attributes_property_cannot_have_a_readonly_modifier);
                    }
                }
            }
            if (propertySignature.Type == null)
            {
                return grammarErrorOnNode(member, Diagnostics.An_import_attributes_property_must_have_a_type_annotation);
            }
            if (propertySignature.QuestionToken() != null)
            {
                return grammarErrorOnNode(member, Diagnostics.An_import_attributes_property_cannot_be_optional);
            }
            var name = propertySignature.Name();
            if (!(AstUtil.IsStringLiteralLike(name) || AstUtil.IsIdentifier(name)))
            {
                return grammarErrorOnNode(name, Diagnostics.An_import_attributes_property_must_have_a_string_literal_or_identifier_name);
            }
            if (name.Text() == "resolution-mode")
            {
                return grammarErrorOnNode(name, Diagnostics.X_0_is_not_a_valid_key_for_an_import_attributes_type, name.Text());
            }

            var typeNode = propertySignature.Type;
            if (!AstUtil.IsLiteralTypeNode(typeNode) || !AstUtil.IsStringLiteral(typeNode.AsLiteralTypeNode().Literal))
            {
                return grammarErrorOnNode(typeNode, Diagnostics.An_import_attributes_property_must_have_a_string_literal_type_annotation);
            }
        }
        return false;
    }
}

public static partial class CheckerUtil
{
    internal static Node getLastIdentifierOfEntityName(Node name)
    {
        if (AstUtil.IsQualifiedName(name))
        {
            return name.AsQualifiedName().Right;
        }
        return name;
    }

    internal static Node getIdentifierFromEntityNameExpression(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                return node;
            case Kind.PropertyAccessExpression:
                return node.AsPropertyAccessExpression().Name();
            default:
                return null;
        }
    }

    internal static bool isInitializerStringOrNumberLiteralExpression(Node expr) =>
        AstUtil.IsStringOrNumericLiteralLike(expr) ||
        expr.Kind == Kind.PrefixUnaryExpression && expr.AsPrefixUnaryExpression().Operator == Kind.MinusToken && expr.AsPrefixUnaryExpression().Operand.Kind == Kind.NumericLiteral;

    internal static bool isInitializerBigIntLiteralExpression(Node expr)
    {
        if (expr.Kind == Kind.BigIntLiteral)
        {
            return true;
        }

        if (expr.Kind == Kind.PrefixUnaryExpression)
        {
            var unaryExpr = expr.AsPrefixUnaryExpression();
            return unaryExpr.Operator == Kind.MinusToken && unaryExpr.Operand.Kind == Kind.BigIntLiteral;
        }

        return false;
    }
}
