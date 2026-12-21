// Ported from TypeScript v7.1.2: tsc/internal/checker/jsdoc.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal void checkUnmatchedJSDocParameters(Node node)
    {
        List<Node> jsdocParameters = null;
        var allTags = getAllJSDocTags(node);
        if (allTags != null)
        {
            foreach (var tag in allTags)
            {
                if (tag.Kind == Kind.JSDocParameterTag)
                {
                    var name = tag.AsJSDocParameterOrPropertyTag().Name();
                    if (AstUtil.IsIdentifier(name) && name.Text().Length == 0)
                    {
                        continue;
                    }
                    (jsdocParameters ??= new()).Add(tag);
                }
            }
        }

        if (jsdocParameters == null || jsdocParameters.Count == 0)
        {
            return;
        }

        var isJs = AstUtil.IsInJSFile(node);
        var parameters = new Set<string>();
        var excludedParameters = new Set<int>();

        var i = 0;
        foreach (var param in node.Parameters() ?? [])
        {
            var name = param.AsParameterDeclaration().Name();
            if (AstUtil.IsIdentifier(name))
            {
                parameters.Add(name.Text());
            }
            if (AstUtil.IsBindingPattern(name))
            {
                excludedParameters.Add(i);
            }
            i++;
        }
        if (containsArgumentsReference(node))
        {
            if (isJs)
            {
                var lastJSDocParamIndex = jsdocParameters.Count - 1;
                var lastJSDocParam = jsdocParameters[lastJSDocParamIndex].AsJSDocParameterOrPropertyTag();
                if (lastJSDocParam == null || !AstUtil.IsIdentifier(lastJSDocParam.Name()))
                {
                    return;
                }
                if (excludedParameters.Has(lastJSDocParamIndex) || parameters.Has(lastJSDocParam.Name().Text()))
                {
                    return;
                }
                if (lastJSDocParam.TypeExpression == null || lastJSDocParam.TypeExpression.Type() == null)
                {
                    return;
                }
                if (isArrayType(getTypeFromTypeNode(lastJSDocParam.TypeExpression.Type())))
                {
                    return;
                }
                error(lastJSDocParam.Name(), Diagnostics.JSDoc_param_tag_has_name_0_but_there_is_no_parameter_with_that_name_It_would_match_arguments_if_it_had_an_array_type, lastJSDocParam.Name().Text());
            }
        }
        else
        {
            for (var index = 0; index < jsdocParameters.Count; index++)
            {
                var tag = jsdocParameters[index];
                var name = tag.AsJSDocParameterOrPropertyTag().Name();
                var isNameFirst = tag.AsJSDocParameterOrPropertyTag().IsNameFirst;

                if (excludedParameters.Has(index) || (AstUtil.IsIdentifier(name) && parameters.Has(name.Text())))
                {
                    continue;
                }

                if (AstUtil.IsQualifiedName(name))
                {
                    if (isJs)
                    {
                        error(
                            name, Diagnostics.Qualified_name_0_is_not_allowed_without_a_leading_param_object_1,
                            entityNameToString(name),
                            entityNameToString(name.AsQualifiedName().Left));
                    }
                }
                else
                {
                    if (!isNameFirst)
                    {
                        errorOrSuggestion(
                            isJs, name,
                            Diagnostics.JSDoc_param_tag_has_name_0_but_there_is_no_parameter_with_that_name,
                            name.Text());
                    }
                }
            }
        }
    }

    internal void checkJSDocAugmentsTagMatchesExtends(Node node, Node baseTypeNode, Type baseType)
    {
        if (!AstUtil.IsInJSFile(node))
        {
            return;
        }
        var file = AstUtil.GetSourceFileOfNode(node);
        var jsdocs = node.EagerJSDoc(file);
        if (jsdocs == null)
        {
            return;
        }
        foreach (var j in jsdocs)
        {
            if (j.AsJSDoc().Tags == null)
            {
                continue;
            }
            foreach (var tag in j.AsJSDoc().Tags.Nodes ?? [])
            {
                if (tag.Kind != Kind.JSDocAugmentsTag)
                {
                    continue;
                }
                var sourceTypeNode = tag.ClassName();
                var sourceType = getTypeFromTypeNode(sourceTypeNode);
                var sourceName = getLastIdentifierOfEntityName(sourceTypeNode.AsTypeReferenceNode().TypeName);
                if (AstUtil.IsEntityNameExpression(baseTypeNode.Expression()))
                {
                    if (isTypeIdenticalTo(sourceType, baseType))
                    {
                        continue;
                    }
                    var targetName = getIdentifierFromEntityNameExpression(baseTypeNode.Expression());
                    if (targetName != null && sourceName != null)
                    {
                        error(sourceName, Diagnostics.JSDoc_0_1_does_not_match_the_extends_2_clause, tag.TagName().Text(), sourceName.Text(), targetName.Text());
                    }
                }
                else if (sourceName != null && !isTypeAssignableTo(baseType, sourceType))
                {
                    error(sourceName, Diagnostics.JSDoc_0_1_does_not_match_the_extends_2_clause, tag.TagName().Text(), sourceName.Text(), ScannerUtil.GetTextOfNode(baseTypeNode.Expression()));
                }
            }
        }
    }
}

public static partial class CheckerUtil
{
    internal static Node[] getAllJSDocTags(Node node)
    {
        if ((node.Flags & NodeFlags.JSDoc) == 0)
        {
            for (var current = node; current != null; current = AstUtil.GetNextJSDocCommentLocation(current))
            {
                var jsdocs = current.JSDoc(null);
                if (len(jsdocs) == 0)
                {
                    continue;
                }
                var lastJSDoc = jsdocs[jsdocs.Length - 1].AsJSDoc();
                if (lastJSDoc.Tags != null)
                {
                    return lastJSDoc.Tags.Nodes;
                }
            }
        }
        return null;
    }
}
