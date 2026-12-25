// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/taggedtemplate.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Printing;
using TsSharp.Scanning;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Transformers.EsTransforms.EsTransformsUtil;

namespace TsSharp.Transformers.EsTransforms;

public static partial class EsTransformsUtil
{
    /// <summary>Go: <c>strings.NewReplacer("\r\n", "\n", "\r", "\n")</c>.</summary>
    internal static string newlineNormalizerReplace(string s) => s.Replace("\r\n", "\n").Replace("\r", "\n");
}

internal sealed class taggedTemplateTransformer : Transformer
{
    internal SourceFile currentSourceFile;

    internal List<Node> taggedTemplateStringDeclarations;

    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsInvalidTemplateEscape) == 0)
        {
            return node;
        }
        switch (node.Kind)
        {
            case Kind.SourceFile:
                return visitSourceFile(node.AsSourceFile());
            case Kind.TaggedTemplateExpression:
                return visitTaggedTemplateExpression(node.AsTaggedTemplateExpression());
            default:
                return Visitor().VisitEachChild(node);
        }
    }

    internal Node visitSourceFile(SourceFile node)
    {
        currentSourceFile = node;
        taggedTemplateStringDeclarations = null;
        var visited = Visitor().VisitEachChild(node.AsNode());

        if (taggedTemplateStringDeclarations != null && taggedTemplateStringDeclarations.Count > 0)
        {
            var visitedSourceFile = visited.AsSourceFile();
            var statements = new List<Node>(visitedSourceFile.Statements.Nodes.ToArray());
            statements.Add(
                Factory().NewVariableStatement(
                    null, /*modifiers*/
                    Factory().NewVariableDeclarationList(
                        Factory().NewNodeList(taggedTemplateStringDeclarations.ToArray()),
                        NodeFlags.None)));
            var stmtList = Factory().NewNodeList(statements.ToArray());
            stmtList.Loc = node.Statements.Loc;
            visited = Factory().UpdateSourceFile(visitedSourceFile, stmtList, visitedSourceFile.EndOfFileToken);
        }

        EmitContext().AddEmitHelper(visited, EmitContext().ReadEmitHelpers());
        return visited;
    }

    internal Node visitTaggedTemplateExpression(TaggedTemplateExpression node) => processTaggedTemplateExpression(node);

    internal Node processTaggedTemplateExpression(TaggedTemplateExpression node)
    {
        var tag = Visitor().VisitNode(node.Tag);
        var template = node.Template;

        if (!hasInvalidEscape(template))
        {
            return Visitor().VisitEachChild(node.AsNode());
        }

        var f = Factory();

        // Build up the template arguments and the raw and cooked strings for the template.
        var templateArguments = new List<Node> { null }; // placeholder for the template object
        var cookedStrings = new List<Node>();
        var rawStrings = new List<Node>();

        if (AstUtil.IsNoSubstitutionTemplateLiteral(template))
        {
            cookedStrings.Add(createTemplateCooked(f, template.TemplateLiteralLikeData()));
            rawStrings.Add(getRawLiteral(f, template));
        }
        else
        {
            var te = template.AsTemplateExpression();
            cookedStrings.Add(createTemplateCooked(f, te.Head.TemplateLiteralLikeData()));
            rawStrings.Add(getRawLiteral(f, te.Head));
            foreach (var span in te.TemplateSpans.Nodes)
            {
                var ts = span.AsTemplateSpan();
                cookedStrings.Add(createTemplateCooked(f, ts.Literal.TemplateLiteralLikeData()));
                rawStrings.Add(getRawLiteral(f, ts.Literal));
                templateArguments.Add(Visitor().VisitNode(ts.Expression));
            }
        }

        var helperCall = f.NewTemplateObjectHelper(
            f.NewArrayLiteralExpression(f.NewNodeList(cookedStrings.ToArray()), false),
            f.NewArrayLiteralExpression(f.NewNodeList(rawStrings.ToArray()), false));

        // Create a variable to cache the template object if we're in a module.
        // Do not do this in the global scope, as any variable we currently generate could conflict with
        // variables from outside of the current compilation. In the future, we can revisit this behavior.
        if (AstUtil.IsExternalModule(currentSourceFile))
        {
            var tempVar = f.NewUniqueName("templateObject");
            taggedTemplateStringDeclarations ??= new List<Node>();
            taggedTemplateStringDeclarations.Add(f.NewVariableDeclaration(tempVar, null, null, null));
            templateArguments[0] = f.NewLogicalORExpression(
                tempVar,
                f.NewAssignmentExpression(tempVar, helperCall));
        }
        else
        {
            templateArguments[0] = helperCall;
        }

        var call = f.NewCallExpression(tag, null /*questionDotToken*/, null /*typeArguments*/, f.NewNodeList(templateArguments.ToArray()), NodeFlags.None);
        call.Loc = node.Loc;
        return call;
    }
}

public static partial class EsTransformsUtil
{
    internal static Transformer newTaggedTemplateLiftRestrictionTransformer(TransformOptions opts)
    {
        var tx = new taggedTemplateTransformer();
        return tx.NewTransformer(tx.visit, opts.Context);
    }

    internal static Node createTemplateCooked(NodeFactory f, TemplateLiteralLikeNodeBase template)
    {
        if ((template.TemplateFlags & TokenFlags.IsInvalid) != 0)
        {
            return f.NewVoidZeroExpression();
        }
        return f.NewStringLiteral(template.Text, TokenFlags.None);
    }

    internal static Node getRawLiteral(NodeFactory f, Node node)
    {
        var text = node.TemplateLiteralLikeData().RawText;
        if (string.IsNullOrEmpty(text)) // Go: text == "" (an unset C# string field is null)
        {
            text = ScannerUtil.GetSourceTextOfNodeFromSourceFile(AstUtil.GetSourceFileOfNode(node), node, false /*includeTrivia*/);
            // text contains the original source, it will also contain quotes ("`"), dollar signs and braces ("${" and "}"),
            // thus we need to remove those characters.
            // First template piece starts with "`", others with "}"
            // Last template piece ends with "`", others with "${"
            var isLast = node.Kind == Kind.NoSubstitutionTemplateLiteral || node.Kind == Kind.TemplateTail;
            var endLen = 2;
            if (isLast)
            {
                endLen = 1;
            }
            text = text[1..(text.Length - endLen)];
        }

        // Newline normalization:
        // ES6 Spec 11.8.6.1 - Static Semantics of TV's and TRV's
        // <CR><LF> and <CR> LineTerminatorSequences are normalized to <LF> for both TV and TRV.
        text = newlineNormalizerReplace(text);

        var result = f.NewStringLiteral(text, TokenFlags.None);
        result.Loc = node.Loc;
        return result;
    }

    internal static bool hasInvalidEscape(Node template)
    {
        if (AstUtil.IsNoSubstitutionTemplateLiteral(template))
        {
            return (template.TemplateLiteralLikeData().TemplateFlags & TokenFlags.ContainsInvalidEscape) != 0;
        }
        var te = template.AsTemplateExpression();
        if ((te.Head.TemplateLiteralLikeData().TemplateFlags & TokenFlags.ContainsInvalidEscape) != 0)
        {
            return true;
        }
        foreach (var span in te.TemplateSpans.Nodes)
        {
            if ((span.AsTemplateSpan().Literal.TemplateLiteralLikeData().TemplateFlags & TokenFlags.ContainsInvalidEscape) != 0)
            {
                return true;
            }
        }
        return false;
    }
}
