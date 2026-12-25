// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/typeserializer.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;

namespace TsSharp.Transformers.TsTransforms;

internal sealed partial class metadataSerializer
{
    internal EmitResolver resolver;
    internal ScriptTarget languageVersion;
    internal bool strictNullChecks;
    internal NodeFactory f;
    internal EmitContext ec;
    internal metadataSerializerContext c;
}

internal struct metadataSerializerContext
{
    internal Node currentLexicalScope;
    internal Node currentNameScope;
    internal bool serializingConditionalTypeBranch;
}

public static partial class TsTransformsUtil
{
    internal static metadataSerializer newMetadataSerializer(EmitResolver resolver, NodeFactory f, EmitContext ec, ScriptTarget languageVersion, bool strictNullChecks)
    {
        return new metadataSerializer { resolver = resolver, languageVersion = languageVersion, f = f, ec = ec, strictNullChecks = strictNullChecks };
    }
}

internal sealed partial class metadataSerializer
{
    internal void setContext(metadataSerializerContext ctx)
    {
        c = ctx;
    }

    public Node SerializeTypeOfNode(metadataSerializerContext ctx, Node node, Node container)
    {
        var oldCtx = c;
        c = ctx;
        try
        {
            return serializeTypeOfNode(node, container);
        }
        finally
        {
            setContext(oldCtx);
        }
    }

    public Node SerializeParameterTypesOfNode(metadataSerializerContext ctx, Node node, Node container)
    {
        var oldCtx = c;
        c = ctx;
        try
        {
            return serializeParameterTypesOfNode(node, container);
        }
        finally
        {
            setContext(oldCtx);
        }
    }

    public Node SerializeReturnTypeOfNode(metadataSerializerContext ctx, Node node)
    {
        var oldCtx = c;
        c = ctx;
        try
        {
            return serializeReturnTypeOfNode(node);
        }
        finally
        {
            setContext(oldCtx);
        }
    }
}

public static partial class TsTransformsUtil
{
    public static Node GetSetAccessorValueParameter(SetAccessorDeclaration node)
    {
        if (node != null && node.Parameters.Nodes.Length > 0)
        {
            if (node.Parameters.Nodes.Length >= 2 && AstUtil.IsThisParameter(node.Parameters.Nodes[0]))
            {
                return node.Parameters.Nodes[1];
            }
            return node.Parameters.Nodes[0];
        }
        return null;
    }

    /// <summary>Get the type annotation for the value parameter.</summary>
    internal static Node getSetAccessorTypeAnnotationNode(SetAccessorDeclaration node)
    {
        var p = GetSetAccessorValueParameter(node);
        if (p != null && p.Type() != null)
        {
            return p.Type();
        }
        return null;
    }

    internal static Node getAccessorTypeNode(Node node, Node container)
    {
        var accessors = AstUtil.GetAllAccessorDeclarations(container.Members(), node);
        var typeNode = getSetAccessorTypeAnnotationNode(accessors.SetAccessor);
        if (typeNode != null)
        {
            return typeNode;
        }
        if (accessors.GetAccessor != null)
        {
            return accessors.GetAccessor.Type;
        }
        return null;
    }
}

internal sealed partial class metadataSerializer
{
    /// <summary>
    /// Serializes the type of a node for use with decorator type metadata.
    /// @param node The node that should have its type serialized.
    /// </summary>
    internal Node serializeTypeOfNode(Node node, Node container)
    {
        switch (node.Kind)
        {
            case Kind.PropertyDeclaration:
            case Kind.Parameter:
                return serializeTypeNode(node.Type());
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return serializeTypeNode(TsTransformsUtil.getAccessorTypeNode(node, container));
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.MethodDeclaration:
                return f.NewIdentifier("Function");
            default:
                return f.NewVoidZeroExpression();
        }
    }

    /// <summary>
    /// Serializes the type of a node for use with decorator type metadata.
    /// @param node The node that should have its type serialized.
    /// </summary>
    internal Node serializeParameterTypesOfNode(Node node, Node container)
    {
        Node valueDeclaration = null;
        if (AstUtil.IsClassLike(node))
        {
            valueDeclaration = AstUtil.GetFirstConstructorWithBody(node);
        }
        else if (AstUtil.IsFunctionLike(node) && AstUtil.NodeIsPresent(node.Body()))
        {
            valueDeclaration = node;
        }

        if (valueDeclaration == null)
        {
            return f.NewArrayLiteralExpression(f.NewNodeList([]), false);
        }

        var expressions = new List<Node>();
        var parameters = TsTransformsUtil.getParametersOfDecoratedDeclaration(valueDeclaration, container);
        for (var i = 0; i < parameters.Nodes.Length; i++)
        {
            var parameter = parameters.Nodes[i];
            if (i == 0 && AstUtil.IsIdentifier(parameter.Name()) && parameter.Name().Text() == "this")
            {
                continue;
            }
            if (parameter.AsParameterDeclaration().DotDotDotToken != null)
            {
                expressions.Add(serializeTypeNode(AstUtil.GetRestParameterElementType(parameter.Type())));
            }
            else
            {
                expressions.Add(serializeTypeOfNode(parameter, container));
            }
        }
        return f.NewArrayLiteralExpression(f.NewNodeList(expressions.ToArray()), false);
    }
}

public static partial class TsTransformsUtil
{
    internal static NodeList getParametersOfDecoratedDeclaration(Node node, Node container)
    {
        if (container != null && node.Kind == Kind.GetAccessor)
        {
            var acc = AstUtil.GetAllAccessorDeclarations(container.Members(), node);
            if (acc.SetAccessor != null)
            {
                return acc.SetAccessor.Parameters;
            }
        }
        return node.ParameterList();
    }
}

internal sealed partial class metadataSerializer
{
    /// <summary>
    /// Serializes the return type of a node for use with decorator type metadata.
    /// @param node The node that should have its return type serialized.
    /// </summary>
    internal Node serializeReturnTypeOfNode(Node node)
    {
        if (AstUtil.IsFunctionLike(node) && node.Type() != null)
        {
            return serializeTypeNode(node.Type());
        }
        else if (AstUtil.IsAsyncFunction(node))
        {
            return f.NewIdentifier("Promise");
        }
        return f.NewVoidZeroExpression();
    }

    /// <summary>
    /// Serializes a type node for use with decorator type metadata.
    ///
    /// Types are serialized in the following fashion:
    /// - Void types point to "undefined" (e.g. "void 0")
    /// - Function and Constructor types point to the global "Function" constructor.
    /// - Interface types with a call or construct signature types point to the global
    ///   "Function" constructor.
    /// - Array and Tuple types point to the global "Array" constructor.
    /// - Type predicates and booleans point to the global "Boolean" constructor.
    /// - String literal types and strings point to the global "String" constructor.
    /// - Enum and number types point to the global "Number" constructor.
    /// - Symbol types point to the global "Symbol" constructor.
    /// - Type references to classes (or class-like variables) point to the constructor for the class.
    /// - Anything else points to the global "Object" constructor.
    ///
    /// @param node The type node to serialize.
    /// </summary>
    internal Node serializeTypeNode(Node node)
    {
        if (node == null)
        {
            return f.NewIdentifier("Object");
        }

        node = AstUtil.SkipTypeParentheses(node);

        switch (node.Kind)
        {
            case Kind.VoidKeyword:
            case Kind.UndefinedKeyword:
            case Kind.NeverKeyword:
                return f.NewVoidZeroExpression();
            case Kind.FunctionType:
            case Kind.ConstructorType:
                return f.NewIdentifier("Function");
            case Kind.ArrayType:
            case Kind.TupleType:
                return f.NewIdentifier("Array");
            case Kind.TypePredicate:
                if (node.AsTypePredicateNode().AssertsModifier != null)
                {
                    return f.NewVoidZeroExpression();
                }
                return f.NewIdentifier("Boolean");
            case Kind.BooleanKeyword:
                return f.NewIdentifier("Boolean");
            case Kind.TemplateLiteralType:
            case Kind.StringKeyword:
                return f.NewIdentifier("String");
            case Kind.ObjectKeyword:
                return f.NewIdentifier("Object");
            case Kind.LiteralType:
                return serializeLiteralOfLiteralTypeNode(node.AsLiteralTypeNode().Literal);
            case Kind.NumberKeyword:
                return f.NewIdentifier("Number");
            case Kind.BigIntKeyword:
                return serializeBigIntConstructor();
            case Kind.SymbolKeyword:
                return f.NewIdentifier("Symbol");
            case Kind.TypeReference:
                return serializeTypeReferenceNode(node.AsTypeReferenceNode());
            case Kind.IntersectionType:
                return serializeUnionOrIntersectionConstituents(node.AsIntersectionTypeNode().Types.Nodes, true);
            case Kind.UnionType:
                return serializeUnionOrIntersectionConstituents(node.AsUnionTypeNode().Types.Nodes, false);
            case Kind.ConditionalType:
            {
                var oldState = c.serializingConditionalTypeBranch;
                c.serializingConditionalTypeBranch = true;
                try
                {
                    return serializeUnionOrIntersectionConstituents([node.AsConditionalTypeNode().TrueType, node.AsConditionalTypeNode().FalseType], false);
                }
                finally
                {
                    c.serializingConditionalTypeBranch = oldState;
                }
            }
            case Kind.TypeOperator:
                if (node.AsTypeOperatorNode().Operator == Kind.ReadonlyKeyword)
                {
                    return serializeTypeNode(node.Type());
                }
                // TODO: why is `unique symbol` not handled as `Symbol`? This falls back to `Object`
                break;
            case Kind.TypeQuery:
            case Kind.IndexedAccessType:
            case Kind.MappedType:
            case Kind.TypeLiteral:
            case Kind.AnyKeyword:
            case Kind.UnknownKeyword:
            case Kind.ThisType:
            case Kind.ImportType:
                // These types fall back to Object.
                break;

            // handle JSDoc types from an invalid parse
            case Kind.JSDocAllType:
            case Kind.JSDocVariadicType:
                // no meaningful serialization for these invalid-parse JSDoc types
                break;
            case Kind.JSDocNullableType:
            case Kind.JSDocNonNullableType:
            case Kind.JSDocOptionalType:
                return serializeTypeNode(node.Type());
            default:
                Debug.Fail("Unexpected node.\nNode " + node.KindString() + " was unexpected."); // Go: debug.FailBadSyntaxKind(node)
                return null;
        }
        return f.NewIdentifier("Object");
    }

    internal Node serializeUnionOrIntersectionConstituents(NodeSlice types, bool isIntersection)
    {
        // Note when updating logic here also update `getEntityNameForDecoratorMetadata` in checker.ts so that aliases can be marked as referenced
        Node serializedType = null;
        foreach (var t in types)
        {
            var typeNode = AstUtil.SkipTypeParentheses(t);
            if (typeNode.Kind == Kind.NeverKeyword)
            {
                if (isIntersection)
                {
                    return f.NewVoidZeroExpression(); // Reduce to `never` in an intersection
                }
                continue; // Elide `never` in a union
            }

            if (typeNode.Kind == Kind.UnknownKeyword)
            {
                if (!isIntersection)
                {
                    return f.NewIdentifier("Object"); // Reduce to `unknown` in a union
                }
                continue; // Elide `unknown` in an intersection
            }

            if (typeNode.Kind == Kind.AnyKeyword)
            {
                return f.NewIdentifier("Object"); // Reduce to `any` in a union or intersection
            }

            if (!strictNullChecks && ((AstUtil.IsLiteralTypeNode(typeNode) && typeNode.AsLiteralTypeNode().Literal.Kind == Kind.NullKeyword) || typeNode.Kind == Kind.UndefinedKeyword))
            {
                continue; // Elide null and undefined from unions for metadata, just like what we did prior to the implementation of strict null checks
            }

            var serializedConstituent = serializeTypeNode(typeNode);
            if (AstUtil.IsIdentifier(serializedConstituent) && serializedConstituent.AsIdentifier().Text == "Object")
            {
                // One of the individual is global object, return immediately
                return serializedConstituent;
            }

            // If there exists union that is not `void 0` expression, check if the the common type is identifier.
            // anything more complex and we will just default to Object
            if (serializedType != null)
            {
                // Different types
                if (!equateSerializedTypeNodes(serializedType, serializedConstituent))
                {
                    return f.NewIdentifier("Object");
                }
            }
            else
            {
                // Initialize the union type
                serializedType = serializedConstituent;
            }
        }

        // If we were able to find common type, use it
        if (serializedType != null)
        {
            return serializedType;
        }
        return f.NewVoidZeroExpression(); // Fallback is only hit if all union constituents are null/undefined/never
    }

    internal Node serializeLiteralOfLiteralTypeNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
                return f.NewIdentifier("String");
            case Kind.PrefixUnaryExpression:
            {
                var operand = node.AsPrefixUnaryExpression().Operand;
                switch (operand.Kind)
                {
                    case Kind.NumericLiteral:
                    case Kind.BigIntLiteral:
                        return serializeLiteralOfLiteralTypeNode(operand);
                    default:
                        Debug.Fail("Unexpected node.\nNode " + operand.KindString() + " was unexpected."); // Go: debug.FailBadSyntaxKind(operand)
                        break;
                }
                break;
            }
            case Kind.NumericLiteral:
                return f.NewIdentifier("Number");
            case Kind.BigIntLiteral:
                return serializeBigIntConstructor();
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
                return f.NewIdentifier("Boolean");
            case Kind.NullKeyword:
                return f.NewVoidZeroExpression();
            default:
                Debug.Fail("Unexpected node.\nNode " + node.KindString() + " was unexpected."); // Go: debug.FailBadSyntaxKind(node)
                return null;
        }
        return null;
    }

    /// <summary>
    /// Serializes a TypeReferenceNode to an appropriate JS constructor value for use with decorator type metadata.
    /// @param node The type reference node.
    /// </summary>
    internal Node serializeTypeReferenceNode(TypeReferenceNode node)
    {
        var serialScope = c.currentNameScope;
        if (serialScope == null)
        {
            serialScope = c.currentLexicalScope;
        }
        var kind = resolver.GetTypeReferenceSerializationKind(ec.ParseNode(node.TypeName), ec.ParseNode(serialScope));
        switch (kind)
        {
            case TypeReferenceSerializationKind.Unknown:
            {
                // From conditional type type reference that cannot be resolved is Similar to any or unknown
                if (c.serializingConditionalTypeBranch)
                {
                    return f.NewIdentifier("Object");
                }

                var serialized = serializeEntityNameAsExpressionFallback(node.TypeName);
                var temp = f.NewTempVariable();
                ec.AddVariableDeclaration(temp);
                return f.NewConditionalExpression(
                    f.NewTypeCheck(f.NewAssignmentExpression(temp, serialized), "function"),
                    f.NewToken(Kind.QuestionToken),
                    temp,
                    f.NewToken(Kind.ColonToken),
                    f.NewIdentifier("Object"));
            }

            case TypeReferenceSerializationKind.TypeWithConstructSignatureAndValue:
                return serializeEntityNameAsExpression(node.TypeName);

            case TypeReferenceSerializationKind.VoidNullableOrNeverType:
                return f.NewVoidZeroExpression();

            case TypeReferenceSerializationKind.BigIntLikeType:
                return serializeBigIntConstructor();

            case TypeReferenceSerializationKind.BooleanType:
                return f.NewIdentifier("Boolean");

            case TypeReferenceSerializationKind.NumberLikeType:
                return f.NewIdentifier("Number");

            case TypeReferenceSerializationKind.StringLikeType:
                return f.NewIdentifier("String");

            case TypeReferenceSerializationKind.ArrayLikeType:
                return f.NewIdentifier("Array");

            case TypeReferenceSerializationKind.ESSymbolType:
                return f.NewIdentifier("Symbol");

            case TypeReferenceSerializationKind.TypeWithCallSignature:
                return f.NewIdentifier("Function");

            case TypeReferenceSerializationKind.Promise:
                return f.NewIdentifier("Promise");

            case TypeReferenceSerializationKind.ObjectType:
                return f.NewIdentifier("Object");
            default:
                Debug.AssertNever((int)kind, "unknown type reference serialization kind");
                return null;
        }
    }

    internal Node serializeBigIntConstructor()
    {
        if (languageVersion >= ScriptTarget.ES2020)
        {
            return f.NewIdentifier("BigInt");
        }
        return f.NewConditionalExpression(
            f.NewTypeCheck(f.NewIdentifier("BigInt"), "function"),
            f.NewToken(Kind.QuestionToken),
            f.NewIdentifier("BigInt"),
            f.NewToken(Kind.ColonToken),
            f.NewIdentifier("Object"));
    }

    /// <summary>
    /// Serializes an entity name as an expression for decorator type metadata.
    /// @param node The entity name to serialize.
    /// </summary>
    internal Node serializeEntityNameAsExpression(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            {
                // Create a clone of the name with a new parent, and treat it as if it were
                // a source tree node for the purposes of the checker.
                var name = node.Clone(f);
                name.Loc = node.Loc;
                ec.UnsetOriginal(name); // make this identifier emulate a parse node, making it behave correctly when inspected by the module transforms
                name.Parent = ec.ParseNode(c.currentLexicalScope); // ensure the parent is set to a parse tree node.
                return name;
            }
            case Kind.QualifiedName:
                return serializeQualifiedNameAsExpression(node.AsQualifiedName());
        }
        return null;
    }

    /// <summary>
    /// Serializes an qualified name as an expression for decorator type metadata.
    /// @param node The qualified name to serialize.
    /// </summary>
    internal Node serializeQualifiedNameAsExpression(QualifiedName node)
    {
        return f.NewPropertyAccessExpression(serializeEntityNameAsExpression(node.Left), null, node.Right, NodeFlags.None);
    }

    /// <summary>
    /// Serializes an entity name which may not exist at runtime, but whose access shouldn't throw
    /// @param node The entity name to serialize.
    /// </summary>
    internal Node serializeEntityNameAsExpressionFallback(Node node)
    {
        if (node.Kind == Kind.Identifier)
        {
            // A -> typeof A !== "undefined" && A
            var copied = serializeEntityNameAsExpression(node);
            return createCheckedValue(copied, copied);
        }
        if (node.AsQualifiedName().Left.Kind == Kind.Identifier)
        {
            // A.B -> typeof A !== "undefined" && A.B
            return createCheckedValue(serializeEntityNameAsExpression(node.AsQualifiedName().Left), serializeEntityNameAsExpression(node));
        }
        // A.B.C -> typeof A !== "undefined" && (_a = A.B) !== void 0 && _a.C
        var left = serializeEntityNameAsExpressionFallback(node.AsQualifiedName().Left);
        var temp = f.NewTempVariable();
        ec.AddVariableDeclaration(temp);
        return f.NewLogicalANDExpression(
            f.NewLogicalANDExpression(
                left.AsBinaryExpression().Left,
                f.NewStrictInequalityExpression(f.NewAssignmentExpression(temp, left.AsBinaryExpression().Right), f.NewVoidZeroExpression())),
            f.NewPropertyAccessExpression(temp, null, node.AsQualifiedName().Right, NodeFlags.None));
    }

    /// <summary>
    /// Produces an expression that results in `right` if `left` is not undefined at runtime:
    ///
    /// ```
    /// typeof left !== "undefined" &amp;&amp; right
    /// ```
    ///
    /// We use `typeof L !== "undefined"` (rather than `L !== undefined`) since `L` may not be declared.
    /// It's acceptable for this expression to result in `false` at runtime, as the result is intended to be
    /// further checked by any containing expression.
    /// </summary>
    internal Node createCheckedValue(Node left, Node right)
    {
        return f.NewLogicalANDExpression(
            f.NewStrictInequalityExpression(f.NewTypeOfExpression(left), f.NewStringLiteral("undefined", TokenFlags.None)),
            right);
    }

    internal bool equateSerializedTypeNodes(Node left, Node right)
    {
        // temp vars used in fallback
        if (TransformersUtil.IsGeneratedIdentifier(ec, left))
        {
            return TransformersUtil.IsGeneratedIdentifier(ec, right);
        }
        // entity names
        if (AstUtil.IsIdentifier(left))
        {
            return AstUtil.IsIdentifier(right) && left.Text() == right.Text();
        }
        if (AstUtil.IsPropertyAccessExpression(left))
        {
            return AstUtil.IsPropertyAccessExpression(right) && equateSerializedTypeNodes(left.Expression(), right.Expression()) && equateSerializedTypeNodes(left.Name(), right.Name());
        }
        // `void 0`
        if (AstUtil.IsVoidExpression(left))
        {
            return AstUtil.IsVoidExpression(right) && AstUtil.IsNumericLiteral(left.Expression()) && AstUtil.IsNumericLiteral(right.Expression()) && left.Expression().Text() == "0" && right.Expression().Text() == "0";
        }
        // `"undefined"` or `"function"` in `typeof` checks
        if (AstUtil.IsStringLiteral(left))
        {
            return AstUtil.IsStringLiteral(right) && left.Text() == right.Text();
        }
        // used in `typeof` checks for fallback
        if (AstUtil.IsTypeOfExpression(left))
        {
            return AstUtil.IsTypeOfExpression(right) && equateSerializedTypeNodes(left.Expression(), right.Expression());
        }
        // parens in `typeof` checks with temps
        if (AstUtil.IsParenthesizedExpression(left))
        {
            return AstUtil.IsParenthesizedExpression(right) && equateSerializedTypeNodes(left.Expression(), right.Expression());
        }
        // conditionals used in fallback
        if (AstUtil.IsConditionalExpression(left))
        {
            return AstUtil.IsConditionalExpression(right) && equateSerializedTypeNodes(left.AsConditionalExpression().Condition, right.AsConditionalExpression().Condition) && equateSerializedTypeNodes(left.AsConditionalExpression().WhenTrue, right.AsConditionalExpression().WhenTrue) && equateSerializedTypeNodes(left.AsConditionalExpression().WhenFalse, right.AsConditionalExpression().WhenFalse);
        }
        // logical binary and assignments used in fallback
        if (AstUtil.IsBinaryExpression(left))
        {
            return AstUtil.IsBinaryExpression(right) && left.AsBinaryExpression().OperatorToken.Kind == right.AsBinaryExpression().OperatorToken.Kind && equateSerializedTypeNodes(left.AsBinaryExpression().Left, right.AsBinaryExpression().Left) && equateSerializedTypeNodes(left.AsBinaryExpression().Right, right.AsBinaryExpression().Right);
        }
        return false;
    }
}
