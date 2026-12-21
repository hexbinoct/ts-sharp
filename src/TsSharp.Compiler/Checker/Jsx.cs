// Ported from TypeScript v7.1.2: tsc/internal/checker/jsx.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.Parsing;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal Type checkJsxElement(Node node, CheckMode checkMode)
    {
        checkNodeDeferred(node);
        return getJsxElementTypeAt(node);
    }

    internal void checkJsxElementDeferred(Node node)
    {
        var jsxElement = node.AsJsxElement();
        checkJsxOpeningLikeElementOrOpeningFragment(jsxElement.OpeningElement);
        // Perform resolution on the closing tag so that rename/go to definition/etc work
        if (isJsxIntrinsicTagName(jsxElement.ClosingElement.TagName()))
        {
            getIntrinsicTagSymbol(jsxElement.ClosingElement);
        }
        else
        {
            checkExpression(jsxElement.ClosingElement.TagName());
        }
        checkJsxChildren(node, CheckMode.Normal);
    }

    internal Type checkJsxExpression(Node node, CheckMode checkMode)
    {
        checkGrammarJsxExpression(node.AsJsxExpression());
        if (node.Expression() == null)
        {
            return errorType;
        }
        var t = checkExpressionEx(node.Expression(), checkMode);
        if (node.AsJsxExpression().DotDotDotToken != null && t != anyType && !isArrayType(t))
        {
            error(node, Diagnostics.JSX_spread_child_must_be_an_array_type);
        }
        return t;
    }

    internal Type checkJsxSelfClosingElement(Node node, CheckMode checkMode)
    {
        checkNodeDeferred(node);
        return getJsxElementTypeAt(node);
    }

    internal void checkJsxSelfClosingElementDeferred(Node node) => checkJsxOpeningLikeElementOrOpeningFragment(node);

    internal Type checkJsxFragment(Node node)
    {
        checkJsxOpeningLikeElementOrOpeningFragment(node.AsJsxFragment().OpeningFragment);
        // by default, jsx:'react' will use jsxFactory = React.createElement and jsxFragmentFactory = React.Fragment
        // if jsxFactory compiler option is provided, ensure jsxFragmentFactory compiler option or @jsxFrag pragma is provided too
        var nodeSourceFile = AstUtil.GetSourceFileOfNode(node);
        if (compilerOptions.GetJSXTransformEnabled() && (compilerOptions.JsxFactory != "" || AstUtil.GetPragmaFromSourceFile(nodeSourceFile, "jsx") != null) && compilerOptions.JsxFragmentFactory == "" && AstUtil.GetPragmaFromSourceFile(nodeSourceFile, "jsxfrag") == null)
        {
            var message = CoreUtil.IfElse(compilerOptions.JsxFactory != "",
                Diagnostics.The_jsxFragmentFactory_compiler_option_must_be_provided_to_use_JSX_fragments_with_the_jsxFactory_compiler_option,
                Diagnostics.An_jsxFrag_pragma_is_required_when_using_an_jsx_pragma_with_JSX_fragments);
            error(node, message);
        }
        checkJsxChildren(node, CheckMode.Normal);
        var t = getJsxElementTypeAt(node);
        return CoreUtil.IfElse(isErrorType(t), anyType, t);
    }

    internal Type checkJsxAttributes(Node node, CheckMode checkMode)
    {
        checkNodeDeferred(node);
        return createJsxAttributesTypeFromAttributesProperty(node.Parent, checkMode);
    }

    internal void checkJsxOpeningLikeElementOrOpeningFragment(Node node)
    {
        var isNodeOpeningLikeElement = AstUtil.IsJsxOpeningLikeElement(node);
        if (isNodeOpeningLikeElement)
        {
            checkGrammarJsxElement(node);
        }
        checkJsxPreconditions(node);
        markJsxAliasReferenced(node);
        var sig = getResolvedSignature(node, null, CheckMode.Normal);
        checkDeprecatedSignature(sig, node);
        if (isNodeOpeningLikeElement)
        {
            var elementTypeConstraint = getJsxElementTypeTypeAt(node);
            if (elementTypeConstraint != null)
            {
                var tagName = node.TagName();
                Type tagType;
                if (isJsxIntrinsicTagName(tagName))
                {
                    tagType = getStringLiteralType(tagName.Text());
                }
                else
                {
                    tagType = checkExpression(tagName);
                }
                var diags = new List<Diagnostic>();
                if (!checkTypeRelatedToEx(tagType, elementTypeConstraint, assignableRelation, tagName, Diagnostics.Its_type_0_is_not_a_valid_JSX_element_type, diags))
                {
                    addDiagnostic(AstUtil.NewDiagnosticChain(diags[0], Diagnostics.X_0_cannot_be_used_as_a_JSX_component, ScannerUtil.GetTextOfNode(tagName)));
                }
            }
            else
            {
                checkJsxReturnAssignableToAppropriateBound(getJsxReferenceKind(node), getReturnTypeOfSignature(sig), node);
            }
        }
    }

    internal void checkJsxPreconditions(Node errorNode)
    {
        // Preconditions for using JSX
        if (compilerOptions.Jsx == JsxEmit.None)
        {
            error(errorNode, Diagnostics.Cannot_use_JSX_unless_the_jsx_flag_is_provided);
        }
        if (noImplicitAny && getJsxElementTypeAt(errorNode) == null)
        {
            error(errorNode, Diagnostics.JSX_element_implicitly_has_type_any_because_the_global_type_JSX_Element_does_not_exist);
        }
    }

    internal void checkJsxReturnAssignableToAppropriateBound(JsxReferenceKind refKind, Type elemInstanceType, Node openingLikeElement)
    {
        var diags = new List<Diagnostic>();
        switch (refKind)
        {
            case JsxReferenceKind.Function:
            {
                var sfcReturnConstraint = getJsxStatelessElementTypeAt(openingLikeElement);
                if (sfcReturnConstraint != null)
                {
                    checkTypeRelatedToEx(elemInstanceType, sfcReturnConstraint, assignableRelation, openingLikeElement.TagName(), Diagnostics.Its_return_type_0_is_not_a_valid_JSX_element, diags);
                }
                break;
            }
            case JsxReferenceKind.Component:
            {
                var classConstraint = getJsxElementClassTypeAt(openingLikeElement);
                if (classConstraint != null)
                {
                    // Issue an error if this return type isn't assignable to JSX.ElementClass, failing that
                    checkTypeRelatedToEx(elemInstanceType, classConstraint, assignableRelation, openingLikeElement.TagName(), Diagnostics.Its_instance_type_0_is_not_a_valid_JSX_element, diags);
                }
                break;
            }
            default:
            {
                var sfcReturnConstraint = getJsxStatelessElementTypeAt(openingLikeElement);
                var classConstraint = getJsxElementClassTypeAt(openingLikeElement);
                if (sfcReturnConstraint == null || classConstraint == null)
                {
                    return;
                }
                var combined = getUnionType([sfcReturnConstraint, classConstraint]);
                checkTypeRelatedToEx(elemInstanceType, combined, assignableRelation, openingLikeElement.TagName(), Diagnostics.Its_element_type_0_is_not_a_valid_JSX_element, diags);
                break;
            }
        }
        if (diags.Count != 0)
        {
            addDiagnostic(AstUtil.NewDiagnosticChain(diags[0], Diagnostics.X_0_cannot_be_used_as_a_JSX_component, ScannerUtil.GetTextOfNode(openingLikeElement.TagName())));
        }
    }

    internal Type[] inferJsxTypeArguments(Node node, Signature signature, CheckMode checkMode, InferenceContext context)
    {
        var paramType = getEffectiveFirstArgumentForJsxSignature(signature, node);
        var checkAttrType = checkExpressionWithContextualType(node.Attributes(), paramType, context, checkMode);
        inferTypes(context.inferences, checkAttrType, paramType, InferencePriority.None, false);
        return getInferredTypes(context);
    }

    internal Type getContextualTypeForJsxExpression(Node node, ContextFlags contextFlags)
    {
        if (AstUtil.IsJsxAttributeLike(node.Parent))
        {
            return getContextualType(node, contextFlags);
        }
        if (AstUtil.IsJsxElement(node.Parent))
        {
            return getContextualTypeForChildJsxExpression(node.Parent, node, contextFlags);
        }
        return null;
    }

    internal Type getContextualTypeForJsxAttribute(Node attribute, ContextFlags contextFlags)
    {
        // When we trying to resolve JsxOpeningLikeElement as a stateless function element, we will already give its attributes a contextual type
        // which is a type of the parameter of the signature we are trying out.
        // If there is no contextual type (e.g. we are trying to resolve stateful component), get attributes type from resolving element's tagName
        if (AstUtil.IsJsxAttribute(attribute))
        {
            var attributesType = getApparentTypeOfContextualType(attribute.Parent, contextFlags);
            if (attributesType == null || IsTypeAny(attributesType))
            {
                return null;
            }
            return getTypeOfPropertyOfContextualType(attributesType, attribute.Name().Text());
        }
        return getContextualType(attribute.Parent, contextFlags);
    }

    internal Type getContextualJsxElementAttributesType(Node node, ContextFlags contextFlags)
    {
        if (AstUtil.IsJsxOpeningElement(node) && contextFlags != ContextFlags.IgnoreNodeInferences)
        {
            var index = findContextualNode(node.Parent, contextFlags == ContextFlags.None);
            if (index >= 0)
            {
                // Contextually applied type is moved from attributes up to the outer jsx attributes so when walking up from the children they get hit
                // _However_ to hit them from the _attributes_ we must look for them here; otherwise we'll used the declared type
                // (as below) instead!
                return contextualInfos[index].t;
            }
        }
        return getContextualTypeForArgumentAtIndex(node, 0);
    }

    internal Type getContextualTypeForChildJsxExpression(Node node, Node child, ContextFlags contextFlags)
    {
        var attributesType = getApparentTypeOfContextualType(node.AsJsxElement().OpeningElement.Attributes(), contextFlags);
        // JSX expression is in children of JSX Element, we will look for an "children" attribute (we get the name from JSX.ElementAttributesProperty)
        var jsxChildrenPropertyName = getJsxElementChildrenPropertyName(getJsxNamespaceAt(node));
        if (!(attributesType != null && !IsTypeAny(attributesType) && jsxChildrenPropertyName != AstUtil.InternalSymbolNameMissing && jsxChildrenPropertyName != ""))
        {
            return null;
        }
        var realChildren = AstUtil.GetSemanticJsxChildren(node.Children().Nodes);
        var childIndex = CoreUtil.FindIndex(realChildren, n => n == child);
        var childFieldType = getTypeOfPropertyOfContextualType(attributesType, jsxChildrenPropertyName);
        if (childFieldType == null)
        {
            return null;
        }
        if (len(realChildren) == 1)
        {
            return childFieldType;
        }
        return mapTypeEx(childFieldType, t =>
        {
            if (isArrayLikeType(t))
            {
                return getIndexedAccessType(t, getNumberLiteralType((Number)childIndex));
            }
            return t;
        }, true /*noReductions*/);
    }

    internal Type discriminateContextualTypeByJSXAttributes(Node node, Type contextualType)
    {
        var key = new DiscriminatedContextualTypeKey { nodeId = AstUtil.GetNodeId(node), typeId = contextualType.id };
        var discriminatedCached = discriminatedContextualTypes.GetValueOrDefault(key);
        if (discriminatedCached != null)
        {
            return discriminatedCached;
        }
        var jsxChildrenPropertyName = getJsxElementChildrenPropertyName(getJsxNamespaceAt(node));
        var discriminantProperties = CoreUtil.Filter(node.Properties(), p =>
        {
            var symbol = p.Symbol();
            if (symbol == null || !AstUtil.IsJsxAttribute(p))
            {
                return false;
            }
            var initializer = p.Initializer();
            return (initializer == null || isPossiblyDiscriminantValue(initializer)) && isDiscriminantProperty(contextualType, symbol.Name());
        });
        var discriminantMembers = CoreUtil.Filter(getPropertiesOfType(contextualType), s =>
        {
            if ((s.Flags() & SymbolFlags.Optional) == 0 || node.Symbol() == null)
            {
                return false;
            }
            var element = node.Parent.Parent;
            if (s.Name() == jsxChildrenPropertyName && AstUtil.IsJsxElement(element) && len(AstUtil.GetSemanticJsxChildren(element.Children().Nodes)) != 0)
            {
                return false;
            }
            return node.Symbol().Members().Get(s.Name()) == null && isDiscriminantProperty(contextualType, s.Name());
        });
        var discriminator = new ObjectLiteralDiscriminator { c = this, props = discriminantProperties, members = discriminantMembers };
        var discriminated = discriminateTypeByDiscriminableItems(contextualType, discriminator);
        discriminatedContextualTypes[key] = discriminated;
        return discriminated;
    }
}
