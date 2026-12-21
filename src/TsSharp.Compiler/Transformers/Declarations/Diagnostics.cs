// Ported from TypeScript v7.1.2: tsc/internal/transformers/declarations/diagnostics.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// SymbolAccessibilityResult's string fields are null where Go has "" (the checker leaves them unset); every length test
// here uses string.IsNullOrEmpty, and diagnostic arguments are passed as "" when null.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.DiagnosticMessages;
using TsSharp.Printing;
using TsSharp.Scanning;

namespace TsSharp.Transformers.Declarations;

/// <summary>Go: <c>type GetSymbolAccessibilityDiagnostic = func(printer.SymbolAccessibilityResult) *SymbolAccessibilityDiagnostic</c>.</summary>
public delegate SymbolAccessibilityDiagnostic GetSymbolAccessibilityDiagnostic(SymbolAccessibilityResult symbolAccessibilityResult);

public sealed class SymbolAccessibilityDiagnostic
{
    internal Node errorNode;
    internal Message diagnosticMessage;
    internal Node typeName;
}

public static partial class DeclarationsUtil
{
    internal static GetSymbolAccessibilityDiagnostic wrapSimpleDiagnosticSelector(Node node, Func<Node, SymbolAccessibilityResult, Message> selector)
    {
        return symbolAccessibilityResult =>
        {
            var diagnosticMessage = selector(node, symbolAccessibilityResult);
            if (diagnosticMessage == null)
            {
                return null;
            }
            return new SymbolAccessibilityDiagnostic
            {
                errorNode = node,
                diagnosticMessage = diagnosticMessage,
                typeName = AstUtil.GetNameOfDeclaration(node),
            };
        };
    }

    internal static GetSymbolAccessibilityDiagnostic wrapNamedDiagnosticSelector(Node node, Func<Node, SymbolAccessibilityResult, Message> selector)
    {
        return symbolAccessibilityResult =>
        {
            var diagnosticMessage = selector(node, symbolAccessibilityResult);
            if (diagnosticMessage == null)
            {
                return null;
            }
            var name = AstUtil.GetNameOfDeclaration(node);
            return new SymbolAccessibilityDiagnostic
            {
                errorNode = name,
                diagnosticMessage = diagnosticMessage,
                typeName = name,
            };
        };
    }

    internal static GetSymbolAccessibilityDiagnostic wrapFallbackErrorDiagnosticSelector(Node node, Func<Node, SymbolAccessibilityResult, Message> selector)
    {
        return symbolAccessibilityResult =>
        {
            var diagnosticMessage = selector(node, symbolAccessibilityResult);
            if (diagnosticMessage == null)
            {
                return null;
            }
            var errorNode = AstUtil.GetNameOfDeclaration(node);
            if (errorNode == null)
            {
                errorNode = node;
            }
            return new SymbolAccessibilityDiagnostic
            {
                errorNode = errorNode,
                diagnosticMessage = diagnosticMessage,
            };
        };
    }

    internal static Message selectDiagnosticBasedOnModuleName(SymbolAccessibilityResult symbolAccessibilityResult, Message moduleNotNameable, Message privateModule, Message nonModule)
    {
        if (!string.IsNullOrEmpty(symbolAccessibilityResult.ErrorModuleName))
        {
            if (symbolAccessibilityResult.Accessibility == SymbolAccessibility.CannotBeNamed)
            {
                return moduleNotNameable;
            }
            return privateModule;
        }
        return nonModule;
    }

    internal static Message selectDiagnosticBasedOnModuleNameNoNameCheck(SymbolAccessibilityResult symbolAccessibilityResult, Message privateModule, Message nonModule)
    {
        if (!string.IsNullOrEmpty(symbolAccessibilityResult.ErrorModuleName))
        {
            return privateModule;
        }
        return nonModule;
    }

    internal static GetSymbolAccessibilityDiagnostic createGetSymbolAccessibilityDiagnosticForNodeName(Node node)
    {
        if (AstUtil.IsSetAccessorDeclaration(node) || AstUtil.IsGetAccessorDeclaration(node))
        {
            return wrapSimpleDiagnosticSelector(node, getAccessorNameVisibilityDiagnosticMessage);
        }
        else if (AstUtil.IsMethodDeclaration(node) || AstUtil.IsMethodSignatureDeclaration(node))
        {
            return wrapSimpleDiagnosticSelector(node, getMethodNameVisibilityDiagnosticMessage);
        }
        else
        {
            return createGetSymbolAccessibilityDiagnosticForNode(node);
        }
    }

    internal static Message getAccessorNameVisibilityDiagnosticMessage(Node node, SymbolAccessibilityResult symbolAccessibilityResult)
    {
        if (AstUtil.IsStatic(node))
        {
            return selectDiagnosticBasedOnModuleName(
                symbolAccessibilityResult,
                Diagnostics.Public_static_property_0_of_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                Diagnostics.Public_static_property_0_of_exported_class_has_or_is_using_name_1_from_private_module_2,
                Diagnostics.Public_static_property_0_of_exported_class_has_or_is_using_private_name_1);
        }
        else if (node.Parent.Kind == Kind.ClassDeclaration)
        {
            return selectDiagnosticBasedOnModuleName(
                symbolAccessibilityResult,
                Diagnostics.Public_property_0_of_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                Diagnostics.Public_property_0_of_exported_class_has_or_is_using_name_1_from_private_module_2,
                Diagnostics.Public_property_0_of_exported_class_has_or_is_using_private_name_1);
        }
        else
        {
            return selectDiagnosticBasedOnModuleNameNoNameCheck(
                symbolAccessibilityResult,
                Diagnostics.Property_0_of_exported_interface_has_or_is_using_name_1_from_private_module_2,
                Diagnostics.Property_0_of_exported_interface_has_or_is_using_private_name_1);
        }
    }

    internal static Message getMethodNameVisibilityDiagnosticMessage(Node node, SymbolAccessibilityResult symbolAccessibilityResult)
    {
        if (AstUtil.IsStatic(node))
        {
            return selectDiagnosticBasedOnModuleName(
                symbolAccessibilityResult,
                Diagnostics.Public_static_method_0_of_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                Diagnostics.Public_static_method_0_of_exported_class_has_or_is_using_name_1_from_private_module_2,
                Diagnostics.Public_static_method_0_of_exported_class_has_or_is_using_private_name_1);
        }
        else if (node.Parent.Kind == Kind.ClassDeclaration)
        {
            return selectDiagnosticBasedOnModuleName(
                symbolAccessibilityResult,
                Diagnostics.Public_method_0_of_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                Diagnostics.Public_method_0_of_exported_class_has_or_is_using_name_1_from_private_module_2,
                Diagnostics.Public_method_0_of_exported_class_has_or_is_using_private_name_1);
        }
        else
        {
            return selectDiagnosticBasedOnModuleNameNoNameCheck(
                symbolAccessibilityResult,
                Diagnostics.Method_0_of_exported_interface_has_or_is_using_name_1_from_private_module_2,
                Diagnostics.Method_0_of_exported_interface_has_or_is_using_private_name_1);
        }
    }

    internal static GetSymbolAccessibilityDiagnostic createGetSymbolAccessibilityDiagnosticForNode(Node node)
    {
        if (AstUtil.IsVariableDeclaration(node) || AstUtil.IsPropertyDeclaration(node) || AstUtil.IsPropertySignatureDeclaration(node) || AstUtil.IsPropertyAccessExpression(node) || AstUtil.IsElementAccessExpression(node) || AstUtil.IsBinaryExpression(node) || AstUtil.IsBindingElement(node) || AstUtil.IsConstructorDeclaration(node))
        {
            return wrapSimpleDiagnosticSelector(node, getVariableDeclarationTypeVisibilityDiagnosticMessage);
        }
        else if (AstUtil.IsSetAccessorDeclaration(node) || AstUtil.IsGetAccessorDeclaration(node))
        {
            return wrapNamedDiagnosticSelector(node, getAccessorDeclarationTypeVisibilityDiagnosticMessage);
        }
        else if (AstUtil.IsConstructSignatureDeclaration(node) || AstUtil.IsCallSignatureDeclaration(node) || AstUtil.IsMethodDeclaration(node) || AstUtil.IsMethodSignatureDeclaration(node) || AstUtil.IsFunctionDeclaration(node) || AstUtil.IsIndexSignatureDeclaration(node))
        {
            return wrapFallbackErrorDiagnosticSelector(node, getReturnTypeVisibilityDiagnosticMessage);
        }
        else if (AstUtil.IsParameterDeclaration(node))
        {
            if (AstUtil.IsParameterPropertyDeclaration(node, node.Parent) && AstUtil.HasSyntacticModifier(node.Parent, ModifierFlags.Private))
            {
                return wrapSimpleDiagnosticSelector(node, getVariableDeclarationTypeVisibilityDiagnosticMessage);
            }
            return wrapSimpleDiagnosticSelector(node, getParameterDeclarationTypeVisibilityDiagnosticMessage);
        }
        else if (AstUtil.IsTypeParameterDeclaration(node))
        {
            return wrapSimpleDiagnosticSelector(node, getTypeParameterConstraintVisibilityDiagnosticMessage);
        }
        else if (AstUtil.IsExpressionWithTypeArguments(node) ||
            (AstUtil.IsTypeReferenceNode(node) &&
                AstUtil.IsHeritageClause(node.Parent) &&
                !AstUtil.IsClassExpression(node.Parent.Parent)))
        {
            // unique node selection behavior, inline closure
            return symbolAccessibilityResult =>
            {
                Message diagnosticMessage;
                // Heritage clause is written by user so it can always be named
                if (AstUtil.IsClassDeclaration(node.Parent.Parent))
                {
                    // Class or Interface implemented/extended is inaccessible
                    if (AstUtil.IsHeritageClause(node.Parent) && node.Parent.AsHeritageClause().Token == Kind.ImplementsKeyword)
                    {
                        if (node.Parent.Parent.Name() != null)
                        {
                            diagnosticMessage = Diagnostics.Implements_clause_of_exported_class_0_has_or_is_using_private_name_1;
                        }
                        else
                        {
                            diagnosticMessage = Diagnostics.Default_export_of_the_module_has_or_is_using_private_name_0;
                        }
                    }
                    else
                    {
                        if (node.Parent.Parent.Name() != null)
                        {
                            diagnosticMessage = Diagnostics.X_extends_clause_of_exported_class_0_has_or_is_using_private_name_1;
                        }
                        else
                        {
                            diagnosticMessage = Diagnostics.X_extends_clause_of_exported_class_has_or_is_using_private_name_0;
                        }
                    }
                }
                else
                {
                    // interface is inaccessible
                    diagnosticMessage = Diagnostics.X_extends_clause_of_exported_interface_0_has_or_is_using_private_name_1;
                }

                return new SymbolAccessibilityDiagnostic
                {
                    diagnosticMessage = diagnosticMessage,
                    errorNode = node,
                    typeName = AstUtil.GetNameOfDeclaration(node.Parent.Parent),
                };
            };
        }
        else if (AstUtil.IsImportEqualsDeclaration(node))
        {
            return wrapSimpleDiagnosticSelector(node, (_, _) => Diagnostics.Import_declaration_0_is_using_private_name_1);
        }
        else if (AstUtil.IsTypeAliasDeclaration(node) || AstUtil.IsJSTypeAliasDeclaration(node))
        {
            // unique node selection behavior, inline closure
            return symbolAccessibilityResult =>
            {
                var diagnosticMessage = selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Exported_type_alias_0_has_or_is_using_private_name_1_from_module_2,
                    Diagnostics.Exported_type_alias_0_has_or_is_using_private_name_1);
                var errorNode = node.Type();
                var typeName = node.Name();
                return new SymbolAccessibilityDiagnostic
                {
                    errorNode = errorNode,
                    diagnosticMessage = diagnosticMessage,
                    typeName = typeName,
                };
            };
        }
        else if (AstUtil.IsCallExpression(node))
        {
            // JS object.defineProperty call
            // unique node selection behavior, inline closure
            return symbolAccessibilityResult =>
            {
                var diagnosticMessage = selectDiagnosticBasedOnModuleName(
                    symbolAccessibilityResult,
                    Diagnostics.Exported_variable_0_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                    Diagnostics.Exported_variable_0_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Exported_variable_0_has_or_is_using_private_name_1);
                var errorNode = node.Arguments()[1];
                var typeName = node.Arguments()[1];
                return new SymbolAccessibilityDiagnostic
                {
                    errorNode = errorNode,
                    diagnosticMessage = diagnosticMessage,
                    typeName = typeName,
                };
            };
        }
        else
        {
            throw new InvalidOperationException("Attempted to set a declaration diagnostic context for unhandled node kind: " + node.Kind.ToString());
        }
    }

    internal static Message getVariableDeclarationTypeVisibilityDiagnosticMessage(Node node, SymbolAccessibilityResult symbolAccessibilityResult)
    {
        if (node.Kind == Kind.VariableDeclaration || node.Kind == Kind.BindingElement)
        {
            return selectDiagnosticBasedOnModuleName(
                symbolAccessibilityResult,
                Diagnostics.Exported_variable_0_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                Diagnostics.Exported_variable_0_has_or_is_using_name_1_from_private_module_2,
                Diagnostics.Exported_variable_0_has_or_is_using_private_name_1);

            // This check is to ensure we don't report error on constructor parameter property as that error would be reported during parameter emit
            // The only exception here is if the constructor was marked as private. we are not emitting the constructor parameters at all.
        }
        else if (node.Kind == Kind.PropertyDeclaration || node.Kind == Kind.PropertyAccessExpression || node.Kind == Kind.ElementAccessExpression || node.Kind == Kind.BinaryExpression || node.Kind == Kind.PropertySignature ||
            (node.Kind == Kind.Parameter && AstUtil.HasSyntacticModifier(node.Parent, ModifierFlags.Private)))
        {
            // TODO(jfreeman): Deal with computed properties in error reporting.
            if (AstUtil.IsStatic(node))
            {
                return selectDiagnosticBasedOnModuleName(
                    symbolAccessibilityResult,
                    Diagnostics.Public_static_property_0_of_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                    Diagnostics.Public_static_property_0_of_exported_class_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Public_static_property_0_of_exported_class_has_or_is_using_private_name_1);
            }
            else if (node.Parent.Kind == Kind.ClassDeclaration || node.Kind == Kind.Parameter)
            {
                return selectDiagnosticBasedOnModuleName(
                    symbolAccessibilityResult,
                    Diagnostics.Public_property_0_of_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                    Diagnostics.Public_property_0_of_exported_class_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Public_property_0_of_exported_class_has_or_is_using_private_name_1);
            }
            else
            {
                // Interfaces cannot have types that cannot be named
                return selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Property_0_of_exported_interface_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Property_0_of_exported_interface_has_or_is_using_private_name_1);
            }
        }
        return null; // TODO: Audit behavior - should this panic? potentially silent error state in strada
    }

    internal static Message getAccessorDeclarationTypeVisibilityDiagnosticMessage(Node node, SymbolAccessibilityResult symbolAccessibilityResult)
    {
        if (node.Kind == Kind.SetAccessor)
        {
            // Getters can infer the return type from the returned expression, but setters cannot, so the
            // "_from_external_module_1_but_cannot_be_named" case cannot occur.
            if (AstUtil.IsStatic(node))
            {
                return selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Parameter_type_of_public_static_setter_0_from_exported_class_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Parameter_type_of_public_static_setter_0_from_exported_class_has_or_is_using_private_name_1);
            }
            else
            {
                return selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Parameter_type_of_public_setter_0_from_exported_class_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Parameter_type_of_public_setter_0_from_exported_class_has_or_is_using_private_name_1);
            }
        }
        else
        {
            if (AstUtil.IsStatic(node))
            {
                return selectDiagnosticBasedOnModuleName(
                    symbolAccessibilityResult,
                    Diagnostics.Return_type_of_public_static_getter_0_from_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                    Diagnostics.Return_type_of_public_static_getter_0_from_exported_class_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Return_type_of_public_static_getter_0_from_exported_class_has_or_is_using_private_name_1);
            }
            else
            {
                return selectDiagnosticBasedOnModuleName(
                    symbolAccessibilityResult,
                    Diagnostics.Return_type_of_public_getter_0_from_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                    Diagnostics.Return_type_of_public_getter_0_from_exported_class_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Return_type_of_public_getter_0_from_exported_class_has_or_is_using_private_name_1);
            }
        }
    }

    internal static Message getReturnTypeVisibilityDiagnosticMessage(Node node, SymbolAccessibilityResult symbolAccessibilityResult)
    {
        switch (node.Kind)
        {
            case Kind.ConstructSignature:
                // Interfaces cannot have return types that cannot be named
                return selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Return_type_of_constructor_signature_from_exported_interface_has_or_is_using_name_0_from_private_module_1,
                    Diagnostics.Return_type_of_constructor_signature_from_exported_interface_has_or_is_using_private_name_0);
            case Kind.CallSignature:
                // Interfaces cannot have return types that cannot be named
                return selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Return_type_of_call_signature_from_exported_interface_has_or_is_using_name_0_from_private_module_1,
                    Diagnostics.Return_type_of_call_signature_from_exported_interface_has_or_is_using_private_name_0);
            case Kind.IndexSignature:
                // Interfaces cannot have return types that cannot be named
                return selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Return_type_of_index_signature_from_exported_interface_has_or_is_using_name_0_from_private_module_1,
                    Diagnostics.Return_type_of_index_signature_from_exported_interface_has_or_is_using_private_name_0);

            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
                if (AstUtil.IsStatic(node))
                {
                    return selectDiagnosticBasedOnModuleName(
                        symbolAccessibilityResult,
                        Diagnostics.Return_type_of_public_static_method_from_exported_class_has_or_is_using_name_0_from_external_module_1_but_cannot_be_named,
                        Diagnostics.Return_type_of_public_static_method_from_exported_class_has_or_is_using_name_0_from_private_module_1,
                        Diagnostics.Return_type_of_public_static_method_from_exported_class_has_or_is_using_private_name_0);
                }
                else if (node.Parent.Kind == Kind.ClassDeclaration)
                {
                    return selectDiagnosticBasedOnModuleName(
                        symbolAccessibilityResult,
                        Diagnostics.Return_type_of_public_method_from_exported_class_has_or_is_using_name_0_from_external_module_1_but_cannot_be_named,
                        Diagnostics.Return_type_of_public_method_from_exported_class_has_or_is_using_name_0_from_private_module_1,
                        Diagnostics.Return_type_of_public_method_from_exported_class_has_or_is_using_private_name_0);
                }
                else
                {
                    // Interfaces cannot have return types that cannot be named
                    return selectDiagnosticBasedOnModuleNameNoNameCheck(
                        symbolAccessibilityResult,
                        Diagnostics.Return_type_of_method_from_exported_interface_has_or_is_using_name_0_from_private_module_1,
                        Diagnostics.Return_type_of_method_from_exported_interface_has_or_is_using_private_name_0);
                }
            case Kind.FunctionDeclaration:
                return selectDiagnosticBasedOnModuleName(
                    symbolAccessibilityResult,
                    Diagnostics.Return_type_of_exported_function_has_or_is_using_name_0_from_external_module_1_but_cannot_be_named,
                    Diagnostics.Return_type_of_exported_function_has_or_is_using_name_0_from_private_module_1,
                    Diagnostics.Return_type_of_exported_function_has_or_is_using_private_name_0);
            default:
                throw new InvalidOperationException("This is unknown kind for signature: " + node.Kind.ToString());
        }
    }

    internal static Message getParameterDeclarationTypeVisibilityDiagnosticMessage(Node node, SymbolAccessibilityResult symbolAccessibilityResult)
    {
        switch (node.Parent.Kind)
        {
            case Kind.Constructor:
                return selectDiagnosticBasedOnModuleName(
                    symbolAccessibilityResult,
                    Diagnostics.Parameter_0_of_constructor_from_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                    Diagnostics.Parameter_0_of_constructor_from_exported_class_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Parameter_0_of_constructor_from_exported_class_has_or_is_using_private_name_1);

            case Kind.ConstructSignature:
            case Kind.ConstructorType:
                // Interfaces cannot have parameter types that cannot be named
                return selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Parameter_0_of_constructor_signature_from_exported_interface_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Parameter_0_of_constructor_signature_from_exported_interface_has_or_is_using_private_name_1);

            case Kind.CallSignature:
                // Interfaces cannot have parameter types that cannot be named
                return selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Parameter_0_of_call_signature_from_exported_interface_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Parameter_0_of_call_signature_from_exported_interface_has_or_is_using_private_name_1);

            case Kind.IndexSignature:
                // Interfaces cannot have parameter types that cannot be named
                return selectDiagnosticBasedOnModuleNameNoNameCheck(
                    symbolAccessibilityResult,
                    Diagnostics.Parameter_0_of_index_signature_from_exported_interface_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Parameter_0_of_index_signature_from_exported_interface_has_or_is_using_private_name_1);

            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
                if (AstUtil.IsStatic(node.Parent))
                {
                    return selectDiagnosticBasedOnModuleName(
                        symbolAccessibilityResult,
                        Diagnostics.Parameter_0_of_public_static_method_from_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                        Diagnostics.Parameter_0_of_public_static_method_from_exported_class_has_or_is_using_name_1_from_private_module_2,
                        Diagnostics.Parameter_0_of_public_static_method_from_exported_class_has_or_is_using_private_name_1);
                }
                else if (node.Parent.Parent.Kind == Kind.ClassDeclaration)
                {
                    return selectDiagnosticBasedOnModuleName(
                        symbolAccessibilityResult,
                        Diagnostics.Parameter_0_of_public_method_from_exported_class_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                        Diagnostics.Parameter_0_of_public_method_from_exported_class_has_or_is_using_name_1_from_private_module_2,
                        Diagnostics.Parameter_0_of_public_method_from_exported_class_has_or_is_using_private_name_1);
                }
                else
                {
                    // Interfaces cannot have parameter types that cannot be named
                    return selectDiagnosticBasedOnModuleNameNoNameCheck(
                        symbolAccessibilityResult,
                        Diagnostics.Parameter_0_of_method_from_exported_interface_has_or_is_using_name_1_from_private_module_2,
                        Diagnostics.Parameter_0_of_method_from_exported_interface_has_or_is_using_private_name_1);
                }

            case Kind.FunctionDeclaration:
            case Kind.FunctionType:
            case Kind.ArrowFunction:
            case Kind.FunctionExpression:
                return selectDiagnosticBasedOnModuleName(
                    symbolAccessibilityResult,
                    Diagnostics.Parameter_0_of_exported_function_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                    Diagnostics.Parameter_0_of_exported_function_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Parameter_0_of_exported_function_has_or_is_using_private_name_1);
            case Kind.SetAccessor:
            case Kind.GetAccessor:
                return selectDiagnosticBasedOnModuleName(
                    symbolAccessibilityResult,
                    Diagnostics.Parameter_0_of_accessor_has_or_is_using_name_1_from_external_module_2_but_cannot_be_named,
                    Diagnostics.Parameter_0_of_accessor_has_or_is_using_name_1_from_private_module_2,
                    Diagnostics.Parameter_0_of_accessor_has_or_is_using_private_name_1);

            default:
                throw new InvalidOperationException("Unknown parent for parameter: " + node.Parent.Kind.ToString());
        }
    }

    internal static Message getTypeParameterConstraintVisibilityDiagnosticMessage(Node node, SymbolAccessibilityResult symbolAccessibilityResult)
    {
        // Type parameter constraints are named by user so we should always be able to name it
        switch (node.Parent.Kind)
        {
            case Kind.ClassDeclaration:
                return Diagnostics.Type_parameter_0_of_exported_class_has_or_is_using_private_name_1;
            case Kind.InterfaceDeclaration:
                return Diagnostics.Type_parameter_0_of_exported_interface_has_or_is_using_private_name_1;
            case Kind.MappedType:
                return Diagnostics.Type_parameter_0_of_exported_mapped_object_type_is_using_private_name_1;
            case Kind.ConstructorType:
            case Kind.ConstructSignature:
                return Diagnostics.Type_parameter_0_of_constructor_signature_from_exported_interface_has_or_is_using_private_name_1;
            case Kind.CallSignature:
                return Diagnostics.Type_parameter_0_of_call_signature_from_exported_interface_has_or_is_using_private_name_1;
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
                if (AstUtil.IsStatic(node.Parent))
                {
                    return Diagnostics.Type_parameter_0_of_public_static_method_from_exported_class_has_or_is_using_private_name_1;
                }
                else if (node.Parent.Parent.Kind == Kind.ClassDeclaration)
                {
                    return Diagnostics.Type_parameter_0_of_public_method_from_exported_class_has_or_is_using_private_name_1;
                }
                else
                {
                    return Diagnostics.Type_parameter_0_of_method_from_exported_interface_has_or_is_using_private_name_1;
                }
            case Kind.FunctionType:
            case Kind.FunctionDeclaration:
                return Diagnostics.Type_parameter_0_of_exported_function_has_or_is_using_private_name_1;

            case Kind.InferType:
                return Diagnostics.Extends_clause_for_inferred_type_0_has_or_is_using_private_name_1;

            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                return Diagnostics.Type_parameter_0_of_exported_type_alias_has_or_is_using_private_name_1;

            default:
                throw new InvalidOperationException("This is unknown parent for type parameter: " + node.Parent.Kind.ToString());
        }
    }

    internal static Message getRelatedSuggestionByDeclarationKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.ArrowFunction:
                return Diagnostics.Add_a_return_type_to_the_function_expression;
            case Kind.FunctionExpression:
                return Diagnostics.Add_a_return_type_to_the_function_expression;
            case Kind.MethodDeclaration:
                return Diagnostics.Add_a_return_type_to_the_method;
            case Kind.GetAccessor:
                return Diagnostics.Add_a_return_type_to_the_get_accessor_declaration;
            case Kind.SetAccessor:
                return Diagnostics.Add_a_type_to_parameter_of_the_set_accessor_declaration;
            case Kind.FunctionDeclaration:
                return Diagnostics.Add_a_return_type_to_the_function_declaration;
            case Kind.ConstructSignature:
                return Diagnostics.Add_a_return_type_to_the_function_declaration;
            case Kind.Parameter:
                return Diagnostics.Add_a_type_annotation_to_the_parameter_0;
            case Kind.VariableDeclaration:
                return Diagnostics.Add_a_type_annotation_to_the_variable_0;
            case Kind.PropertyDeclaration:
                return Diagnostics.Add_a_type_annotation_to_the_property_0;
            case Kind.PropertySignature:
                return Diagnostics.Add_a_type_annotation_to_the_property_0;
            case Kind.ExportAssignment:
                return Diagnostics.Move_the_expression_in_default_export_to_a_variable_and_add_a_type_annotation_to_it;
            default:
                return null;
        }
    }

    internal static Message getErrorByDeclarationKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.FunctionExpression:
                return Diagnostics.Function_must_have_an_explicit_return_type_annotation_with_isolatedDeclarations;
            case Kind.FunctionDeclaration:
                return Diagnostics.Function_must_have_an_explicit_return_type_annotation_with_isolatedDeclarations;
            case Kind.ArrowFunction:
                return Diagnostics.Function_must_have_an_explicit_return_type_annotation_with_isolatedDeclarations;
            case Kind.MethodDeclaration:
                return Diagnostics.Method_must_have_an_explicit_return_type_annotation_with_isolatedDeclarations;
            case Kind.ConstructSignature:
                return Diagnostics.Method_must_have_an_explicit_return_type_annotation_with_isolatedDeclarations;
            case Kind.GetAccessor:
                return Diagnostics.At_least_one_accessor_must_have_an_explicit_type_annotation_with_isolatedDeclarations;
            case Kind.SetAccessor:
                return Diagnostics.At_least_one_accessor_must_have_an_explicit_type_annotation_with_isolatedDeclarations;
            case Kind.Parameter:
                return Diagnostics.Parameter_must_have_an_explicit_type_annotation_with_isolatedDeclarations;
            case Kind.VariableDeclaration:
                return Diagnostics.Variable_must_have_an_explicit_type_annotation_with_isolatedDeclarations;
            case Kind.PropertyDeclaration:
                return Diagnostics.Property_must_have_an_explicit_type_annotation_with_isolatedDeclarations;
            case Kind.PropertySignature:
                return Diagnostics.Property_must_have_an_explicit_type_annotation_with_isolatedDeclarations;
            case Kind.ComputedPropertyName:
                return Diagnostics.Computed_property_names_on_class_or_object_literals_cannot_be_inferred_with_isolatedDeclarations;
            case Kind.SpreadAssignment:
                return Diagnostics.Objects_that_contain_spread_assignments_can_t_be_inferred_with_isolatedDeclarations;
            case Kind.ShorthandPropertyAssignment:
                return Diagnostics.Objects_that_contain_shorthand_properties_can_t_be_inferred_with_isolatedDeclarations;
            case Kind.ArrayLiteralExpression:
                return Diagnostics.Only_const_arrays_can_be_inferred_with_isolatedDeclarations;
            case Kind.ExportAssignment:
                return Diagnostics.Default_exports_can_t_be_inferred_with_isolatedDeclarations;
            case Kind.SpreadElement:
                return Diagnostics.Arrays_with_spread_elements_can_t_inferred_with_isolatedDeclarations;
            default:
                return null;
        }
    }

    internal static bool isDeclarationEnoughForErrors(Node node)
    {
        return AstUtil.IsExportAssignment(node) || AstUtil.IsStatement(node) || AstUtil.IsVariableDeclaration(node) || AstUtil.IsPropertyDeclaration(node) || AstUtil.IsParameterDeclaration(node);
    }

    internal static bool isFunctionLikeAndNotConstructor(Node node)
    {
        return AstUtil.IsFunctionLikeDeclaration(node) && !AstUtil.IsConstructorDeclaration(node);
    }

    internal static Node findNearestDeclaration(Node node)
    {
        var result = AstUtil.FindAncestor(node, isDeclarationEnoughForErrors);
        if (result == null)
        {
            return null;
        }
        if (AstUtil.IsExportAssignment(result))
        {
            return result;
        }
        if (AstUtil.IsReturnStatement(result))
        {
            return AstUtil.FindAncestor(result, isFunctionLikeAndNotConstructor);
        }
        if (AstUtil.IsStatement(result))
        {
            return null;
        }
        return result;
    }

    internal static Diagnostic createEntityInTypeNodeError(Node node)
    {
        var diag = createDiagnosticForNode(node, Diagnostics.Type_containing_private_name_0_can_t_be_used_with_isolatedDeclarations, ScannerUtil.GetTextOfNode(node));
        addParentDeclarationRelatedInfo(node, diag);
        return diag;
    }

    internal static void addParentDeclarationRelatedInfo(Node node, Diagnostic diag)
    {
        var parentDeclaration = findNearestDeclaration(node);
        if (parentDeclaration == null)
        {
            return;
        }
        var targetStr = "";
        if (!AstUtil.IsExportAssignment(parentDeclaration) && parentDeclaration.Name() != null)
        {
            targetStr = ScannerUtil.GetTextOfNode(parentDeclaration.Name());
        }
        diag.AddRelatedInfo(createDiagnosticForNode(parentDeclaration, getRelatedSuggestionByDeclarationKind(parentDeclaration.Kind), targetStr));
    }

    internal static Diagnostic createAccessorTypeError(Node node)
    {
        var allDeclarations = AstUtil.GetAllAccessorDeclarationsForDeclaration(node, node.Symbol().Declarations());
        var getAccessor = allDeclarations.GetAccessor;
        var setAccessor = allDeclarations.SetAccessor;
        var targetNode = node;
        if (AstUtil.IsSetAccessorDeclaration(node) && node.Parameters().Length > 0)
        {
            targetNode = node.Parameters()[0];
        }
        var diag = createDiagnosticForNode(targetNode, getErrorByDeclarationKind(node.Kind));
        if (setAccessor != null)
        {
            diag.AddRelatedInfo(createDiagnosticForNode(setAccessor.AsNode(), getRelatedSuggestionByDeclarationKind(setAccessor.Kind)));
        }
        if (getAccessor != null)
        {
            diag.AddRelatedInfo(createDiagnosticForNode(getAccessor.AsNode(), getRelatedSuggestionByDeclarationKind(getAccessor.Kind)));
        }
        return diag;
    }

    internal static Diagnostic createObjectLiteralError(Node node)
    {
        var diag = createDiagnosticForNode(node, getErrorByDeclarationKind(node.Kind));
        addParentDeclarationRelatedInfo(node, diag);
        return diag;
    }

    internal static Diagnostic createArrayLiteralError(Node node)
    {
        var diag = createDiagnosticForNode(node, getErrorByDeclarationKind(node.Kind));
        addParentDeclarationRelatedInfo(node, diag);
        return diag;
    }

    internal static Diagnostic createReturnTypeError(Node node)
    {
        var diag = createDiagnosticForNode(node, getErrorByDeclarationKind(node.Kind));
        addParentDeclarationRelatedInfo(node, diag);
        diag.AddRelatedInfo(createDiagnosticForNode(node, getRelatedSuggestionByDeclarationKind(node.Kind)));
        return diag;
    }

    internal static Diagnostic createBindingElementError(Node node)
    {
        return createDiagnosticForNode(node, Diagnostics.Binding_elements_with_initializers_can_t_be_exported_directly_with_isolatedDeclarations);
    }

    internal static Diagnostic createVariableOrPropertyError(Node node)
    {
        var diag = createDiagnosticForNode(node, getErrorByDeclarationKind(node.Kind));
        diag.AddRelatedInfo(createDiagnosticForNode(node, getRelatedSuggestionByDeclarationKind(node.Kind), ScannerUtil.GetTextOfNode(node.Name())));
        return diag;
    }

    internal static Diagnostic createExpressionError(Node node)
    {
        return createExpressionErrorEx(node, null);
    }

    internal static Diagnostic createClassExpressionError(Node node)
    {
        return createExpressionErrorEx(node, Diagnostics.Inference_from_class_expressions_is_not_supported_with_isolatedDeclarations);
    }

    internal static FindAncestorResult isParentForIDDIagnostic(Node node)
    {
        if (AstUtil.IsExportAssignment(node))
        {
            return FindAncestorResult.True;
        }
        if (AstUtil.IsStatement(node))
        {
            return FindAncestorResult.Quit;
        }
        return AstUtil.ToFindAncestorResult(!AstUtil.IsParenthesizedExpression(node) && !AstUtil.IsAssertionExpression(node));
    }

    internal static Diagnostic createExpressionErrorEx(Node node, Message diagnosticMessage)
    {
        var parentDeclaration = findNearestDeclaration(node);
        if (parentDeclaration == null)
        {
            if (diagnosticMessage == null)
            {
                diagnosticMessage = Diagnostics.Expression_type_can_t_be_inferred_with_isolatedDeclarations;
            }
            return createDiagnosticForNode(node, diagnosticMessage);
        }

        var targetStr = "";
        if (!AstUtil.IsExportAssignment(parentDeclaration) && parentDeclaration.Name() != null)
        {
            targetStr = ScannerUtil.GetTextOfNode(parentDeclaration.Name());
        }
        var parent = AstUtil.FindAncestorOrQuit(node.Parent, isParentForIDDIagnostic);

        if (parentDeclaration == parent)
        {
            if (diagnosticMessage == null)
            {
                diagnosticMessage = getErrorByDeclarationKind(parentDeclaration.Kind);
            }
            var d = createDiagnosticForNode(node, diagnosticMessage);
            d.AddRelatedInfo(createDiagnosticForNode(parentDeclaration, getRelatedSuggestionByDeclarationKind(parentDeclaration.Kind), targetStr));
            return d;
        }
        if (diagnosticMessage == null)
        {
            diagnosticMessage = Diagnostics.Expression_type_can_t_be_inferred_with_isolatedDeclarations;
        }
        var diag = createDiagnosticForNode(node, diagnosticMessage);
        diag.AddRelatedInfo(createDiagnosticForNode(parentDeclaration, getRelatedSuggestionByDeclarationKind(parentDeclaration.Kind), targetStr));
        diag.AddRelatedInfo(createDiagnosticForNode(node, Diagnostics.Add_satisfies_and_a_type_assertion_to_this_expression_satisfies_T_as_T_to_make_the_type_explicit));
        return diag;
    }

    internal static Func<Node, Diagnostic> createGetIsolatedDeclarationErrors(EmitResolver resolver)
    {
        Func<Node, Diagnostic> createParameterError = node =>
        {
            if (AstUtil.IsSetAccessorDeclaration(node.Parent))
            {
                return createAccessorTypeError(node.Parent);
            }
            var addUndefined = resolver.RequiresAddingImplicitUndefinedUnsafe(node, null, null); // skip checker lock - node builder will already have one
            if (!addUndefined && node.Initializer() != null)
            {
                return createExpressionError(node.Initializer());
            }
            var message = getErrorByDeclarationKind(node.Kind);
            if (addUndefined)
            {
                message = Diagnostics.Declaration_emit_for_this_parameter_requires_implicitly_adding_undefined_to_its_type_This_is_not_supported_with_isolatedDeclarations;
            }
            var diag = createDiagnosticForNode(node, message);
            var targetStr = ScannerUtil.GetTextOfNode(node.Name());
            diag.AddRelatedInfo(createDiagnosticForNode(node, getRelatedSuggestionByDeclarationKind(node.Kind), targetStr));
            return diag;
        };

        return node =>
        {
            var heritageClause = AstUtil.FindAncestor(node, AstUtil.IsHeritageClause);
            if (heritageClause != null)
            {
                return createDiagnosticForNode(node, Diagnostics.Extends_clause_can_t_contain_an_expression_with_isolatedDeclarations);
            }
            if (AstUtil.IsPartOfTypeNode(node) || AstUtil.IsTypeQueryNode(node))
            {
                return createEntityInTypeNodeError(node);
            }
            if (AstUtil.IsEntityName(node) || AstUtil.IsEntityNameExpression(node))
            {
                return createEntityInTypeNodeError(node);
            }
            switch (node.Kind)
            {
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                    return createAccessorTypeError(node);
                case Kind.ComputedPropertyName:
                case Kind.ShorthandPropertyAssignment:
                case Kind.SpreadAssignment:
                    return createObjectLiteralError(node);
                case Kind.ArrayLiteralExpression:
                case Kind.SpreadElement:
                    return createArrayLiteralError(node);
                case Kind.MethodDeclaration:
                case Kind.ConstructSignature:
                case Kind.FunctionExpression:
                case Kind.ArrowFunction:
                case Kind.FunctionDeclaration:
                    return createReturnTypeError(node);
                case Kind.BindingElement:
                    return createBindingElementError(node);
                case Kind.PropertyDeclaration:
                case Kind.VariableDeclaration:
                    return createVariableOrPropertyError(node);
                case Kind.Parameter:
                    return createParameterError(node);
                case Kind.PropertyAssignment:
                    return createExpressionError(node.Initializer());
                case Kind.ClassExpression:
                    return createClassExpressionError(node);
                default:
                    return createExpressionError(node);
            }
        };
    }
}

/// <summary>
/// symbolAccessibilityDiagnosticContext describes how to produce a symbol accessibility diagnostic
/// for the declaration currently being emitted. Diagnostics are rarely reported, so for the common
/// node-based contexts the selector closure is only created once a diagnostic is actually needed.
/// </summary>
internal struct symbolAccessibilityDiagnosticContext
{
    internal Node node;
    internal bool forNodeName;
    internal GetSymbolAccessibilityDiagnostic custom;

    internal readonly SymbolAccessibilityDiagnostic getDiagnostic(SymbolAccessibilityResult symbolAccessibilityResult)
    {
        if (custom != null)
        {
            return custom(symbolAccessibilityResult);
        }
        if (node == null)
        {
            return DeclarationsUtil.throwDiagnostic(symbolAccessibilityResult);
        }
        if (forNodeName)
        {
            return DeclarationsUtil.createGetSymbolAccessibilityDiagnosticForNodeName(node)(symbolAccessibilityResult);
        }
        return DeclarationsUtil.createGetSymbolAccessibilityDiagnosticForNode(node)(symbolAccessibilityResult);
    }
}

public static partial class DeclarationsUtil
{
    internal static symbolAccessibilityDiagnosticContext diagnosticContextForNode(Node node) => new() { node = node };

    internal static symbolAccessibilityDiagnosticContext diagnosticContextForNodeName(Node node) => new() { node = node, forNodeName = true };

    internal static symbolAccessibilityDiagnosticContext customDiagnosticContext(GetSymbolAccessibilityDiagnostic fn) => new() { custom = fn };
}
