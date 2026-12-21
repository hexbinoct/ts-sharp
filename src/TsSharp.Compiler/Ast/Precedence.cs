// Ported from TypeScript v7.1.2: tsc/internal/ast/precedence.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;

namespace TsSharp.Ast;

public enum OperatorPrecedence
{
    // Expression:
    //     AssignmentExpression
    //     Expression `,` AssignmentExpression
    Comma = 0,
    // NOTE: `Spread` is higher than `Comma` due to how it is parsed in |ElementList|
    // SpreadElement:
    //     `...` AssignmentExpression
    Spread = 1,
    // AssignmentExpression:
    //     ConditionalExpression
    //     YieldExpression
    //     ArrowFunction
    //     AsyncArrowFunction
    //     LeftHandSideExpression `=` AssignmentExpression
    //     LeftHandSideExpression AssignmentOperator AssignmentExpression
    //
    // NOTE: AssignmentExpression is broken down into several precedences due to the requirements
    //       of the parenthesizer rules.
    // AssignmentExpression: YieldExpression
    // YieldExpression:
    //     `yield`
    //     `yield` AssignmentExpression
    //     `yield` `*` AssignmentExpression
    Yield = 2,
    // AssignmentExpression: LeftHandSideExpression `=` AssignmentExpression
    // AssignmentExpression: LeftHandSideExpression AssignmentOperator AssignmentExpression
    // AssignmentOperator: one of
    //     `*=` `/=` `%=` `+=` `-=` `<<=` `>>=` `>>>=` `&=` `^=` `|=` `**=`
    Assignment = 3,
    // NOTE: `Conditional` is considered higher than `Assignment` here, but in reality they have
    //       the same precedence.
    // AssignmentExpression: ConditionalExpression
    // ConditionalExpression:
    //     ShortCircuitExpression
    //     ShortCircuitExpression `?` AssignmentExpression `:` AssignmentExpression
    Conditional = 4,
    // LogicalORExpression:
    //     LogicalANDExpression
    //     LogicalORExpression `||` LogicalANDExpression
    LogicalOR = 5,
    // LogicalANDExpression:
    //     BitwiseORExpression
    //     LogicalANDExprerssion `&&` BitwiseORExpression
    LogicalAND = 6,
    // BitwiseORExpression:
    //     BitwiseXORExpression
    //     BitwiseORExpression `|` BitwiseXORExpression
    BitwiseOR = 7,
    // BitwiseXORExpression:
    //     BitwiseANDExpression
    //     BitwiseXORExpression `^` BitwiseANDExpression
    BitwiseXOR = 8,
    // BitwiseANDExpression:
    //     EqualityExpression
    //     BitwiseANDExpression `&` EqualityExpression
    BitwiseAND = 9,
    // EqualityExpression:
    //     RelationalExpression
    //     EqualityExpression `==` RelationalExpression
    //     EqualityExpression `!=` RelationalExpression
    //     EqualityExpression `===` RelationalExpression
    //     EqualityExpression `!==` RelationalExpression
    Equality = 10,
    // RelationalExpression:
    //     ShiftExpression
    //     RelationalExpression `<` ShiftExpression
    //     RelationalExpression `>` ShiftExpression
    //     RelationalExpression `<=` ShiftExpression
    //     RelationalExpression `>=` ShiftExpression
    //     RelationalExpression `instanceof` ShiftExpression
    //     RelationalExpression `in` ShiftExpression
    //     [+TypeScript] RelationalExpression `as` Type
    Relational = 11,
    // ShiftExpression:
    //     AdditiveExpression
    //     ShiftExpression `<<` AdditiveExpression
    //     ShiftExpression `>>` AdditiveExpression
    //     ShiftExpression `>>>` AdditiveExpression
    Shift = 12,
    // AdditiveExpression:
    //     MultiplicativeExpression
    //     AdditiveExpression `+` MultiplicativeExpression
    //     AdditiveExpression `-` MultiplicativeExpression
    Additive = 13,
    // MultiplicativeExpression:
    //     ExponentiationExpression
    //     MultiplicativeExpression MultiplicativeOperator ExponentiationExpression
    // MultiplicativeOperator: one of `*`, `/`, `%`
    Multiplicative = 14,
    // ExponentiationExpression:
    //     UnaryExpression
    //     UpdateExpression `**` ExponentiationExpression
    Exponentiation = 15,
    // UnaryExpression:
    //     UpdateExpression
    //     `delete` UnaryExpression
    //     `void` UnaryExpression
    //     `typeof` UnaryExpression
    //     `+` UnaryExpression
    //     `-` UnaryExpression
    //     `~` UnaryExpression
    //     `!` UnaryExpression
    //     AwaitExpression
    // UpdateExpression:            // TODO: Do we need to investigate the precedence here?
    //     `++` UnaryExpression
    //     `--` UnaryExpression
    Unary = 16,
    // UpdateExpression:
    //     LeftHandSideExpression
    //     LeftHandSideExpression `++`
    //     LeftHandSideExpression `--`
    Update = 17,
    // LeftHandSideExpression:
    //     NewExpression
    // NewExpression:
    //     MemberExpression
    //     `new` NewExpression
    LeftHandSide = 18,
    // LeftHandSideExpression:
    //     OptionalExpression
    // OptionalExpression:
    //     MemberExpression OptionalChain
    //     CallExpression OptionalChain
    //     OptionalExpression OptionalChain
    OptionalChain = 19,
    // LeftHandSideExpression:
    //     CallExpression
    // CallExpression:
    //     CoverCallExpressionAndAsyncArrowHead
    //     SuperCall
    //     ImportCall
    //     CallExpression Arguments
    //     CallExpression `[` Expression `]`
    //     CallExpression `.` IdentifierName
    //     CallExpression TemplateLiteral
    // MemberExpression:
    //     PrimaryExpression
    //     MemberExpression `[` Expression `]`
    //     MemberExpression `.` IdentifierName
    //     MemberExpression TemplateLiteral
    //     SuperProperty
    //     MetaProperty
    //     `new` MemberExpression Arguments
    Member = 20,
    // TODO: JSXElement?
    // PrimaryExpression:
    //     `this`
    //     IdentifierReference
    //     Literal
    //     ArrayLiteral
    //     ObjectLiteral
    //     FunctionExpression
    //     ClassExpression
    //     GeneratorExpression
    //     AsyncFunctionExpression
    //     AsyncGeneratorExpression
    //     RegularExpressionLiteral
    //     TemplateLiteral
    Primary = 21,
    // PrimaryExpression:
    //     CoverParenthesizedExpressionAndArrowParameterList
    Parentheses = 22,
    Lowest = Comma,
    Highest = Parentheses,
    DisallowComma = Yield,
    // ShortCircuitExpression:
    //     LogicalORExpression
    //     CoalesceExpression
    // CoalesceExpression:
    //     CoalesceExpressionHead `??` BitwiseORExpression
    // CoalesceExpressionHead:
    //     CoalesceExpression
    //     BitwiseORExpression
    Coalesce = LogicalOR,
    // -1 is lower than all other precedences. Returning it will cause binary expression
    // parsing to stop.
    Invalid = -1,
}

[Flags]
public enum OperatorPrecedenceFlags
{
    None = 0,
    NewWithoutArguments = 1 << 0,
    OptionalChain = 1 << 1,
}

public enum TypePrecedence
{
    // Conditional precedence (lowest)
    //
    //   Type[Extends]:
    //       ConditionalTypeNode[?Extends]
    //
    //   ConditionalTypeNode[Extends]:
    //       [~Extends] UnionTypeNode `extends` Type[+Extends] `?` Type[~Extends] `:` Type[~Extends]
    //
    Conditional = 0,

    // JSDoc precedence (optional and variadic types)
    //
    //    JSDocType:
    //      `...`? Type `=`?
    JSDoc = 1,

    // Function precedence
    //
    //   Type[Extends]:
    //       ConditionalTypeNode[?Extends]
    //       FunctionTypeNode[?Extends]
    //       ConstructorTypeNode[?Extends]
    //
    //   ConditionalTypeNode[Extends]:
    //       UnionTypeNode
    //
    //   FunctionTypeNode[Extends]:
    //       TypeParameters? ArrowParameters `=>` Type[?Extends]
    //
    //   ConstructorTypeNode[Extends]:
    //       `abstract`? TypeParameters? ArrowParameters `=>` Type[?Extends]
    //
    Function = 2,

    // Union precedence
    //
    //   UnionTypeNode:
    //       `|`? UnionTypeNoBar
    //
    //   UnionTypeNoBar:
    //       IntersectionTypeNode
    //       UnionTypeNoBar `|` IntersectionTypeNode
    //
    Union = 3,

    // Intersection precedence
    //
    //   IntersectionTypeNode:
    //       `&`? IntersectionTypeNoAmpersand
    //
    //   IntersectionTypeNoAmpersand:
    //       TypeOperatorNode
    //       IntersectionTypeNoAmpersand `&` TypeOperatorNode
    //
    Intersection = 4,

    // TypeOperatorNode precedence
    //
    //   TypeOperatorNode:
    //     PostfixType
    //     InferTypeNode
    //     `keyof` TypeOperatorNode
    //     `unique` TypeOperatorNode
    //     `readonly` PostfixType
    //
    //   InferTypeNode:
    //     `infer` BindingIdentifier
    //     `infer` BindingIdentifier `extends` Type[+Extends]
    //
    TypeOperator = 5,

    // Postfix precedence
    //
    //   PostfixType:
    //       NonArrayType
    //       OptionalTypeNode
    //       ArrayTypeNode
    //       IndexedAccessTypeNode
    //
    //   OptionalTypeNode:
    //       PostfixType `?`
    //
    //   ArrayTypeNode:
    //       PostfixType `[` `]`
    //
    //   IndexedAccessTypeNode:
    //       PostfixType `[` Type[~Extends] `]`
    //
    Postfix = 6,

    // NonArray precedence (highest)
    //
    //   NonArrayType:
    //       KeywordType
    //       LiteralTypeNode
    //       ThisTypeNode
    //       ImportType
    //       TypeQueryNode
    //       MappedTypeNode
    //       TypeLiteralNode
    //       TupleTypeNode
    //       ParenthesizedTypeNode
    //       TypePredicateNode
    //       TypeReferenceNode
    //       TemplateType
    //
    //   KeywordType: one of
    //       `any`       `unknown` `string`    `number` `bigint`
    //       `symbol`    `boolean` `undefined` `never`  `object`
    //       `intrinsic` `void`
    //
    //   LiteralTypeNode:
    //       StringLiteral
    //       NoSubstitutionTemplateLiteral
    //       NumericLiteral
    //       BigIntLiteral
    //       `-` NumericLiteral
    //       `-` BigIntLiteral
    //       `true`
    //       `false`
    //       `null`
    //
    //   ThisTypeNode:
    //       `this`
    //
    //   ImportType:
    //       `typeof`? `import` `(` Type[~Extends] `,`? `)` ImportTypeQualifier? TypeArguments?
    //       `typeof`? `import` `(` Type[~Extends] `,` ImportTypeAttributes `,`? `)` ImportTypeQualifier? TypeArguments?
    //
    //   ImportTypeQualifier:
    //       `.` EntityName
    //
    //   ImportTypeAttributes:
    //       `{` `with` `:` ImportAttributes `,`? `}`
    //
    //   TypeQueryNode:
    //
    //   MappedTypeNode:
    //       `{` MappedTypePrefix? MappedTypePropertyName MappedTypeSuffix? `:` Type[~Extends] `;` `}`
    //
    //   MappedTypePrefix:
    //       `readonly`
    //       `+` `readonly`
    //       `-` `readonly`
    //
    //   MappedTypePropertyName:
    //       `[` BindingIdentifier `in` Type[~Extends] `]`
    //       `[` BindingIdentifier `in` Type[~Extends] `as` Type[~Extends] `]`
    //
    //   MappedTypeSuffix:
    //       `?`
    //       `+` `?`
    //       `-` `?`
    //
    //   TypeLiteralNode:
    //       `{` TypeElementList `}`
    //
    //   TypeElementList:
    //       [empty]
    //       TypeElementList TypeElement
    //
    //   TypeElement:
    //       PropertySignatureDeclaration
    //       MethodSignatureDeclaration
    //       IndexSignatureDeclaration
    //       CallSignatureDeclaration
    //       ConstructSignatureDeclaration
    //
    //   PropertySignatureDeclaration:
    //       PropertyName `?`? TypeAnnotation? `;`
    //
    //   MethodSignatureDeclaration:
    //       PropertyName `?`? TypeParameters? `(` FormalParameterList `)` TypeAnnotation? `;`
    //       `get` PropertyName TypeParameters? `(` FormalParameterList `)` TypeAnnotation? `;` // GetAccessorDeclaration
    //       `set` PropertyName TypeParameters? `(` FormalParameterList `)` TypeAnnotation? `;` // SetAccessorDeclaration
    //
    //   IndexSignatureDeclaration:
    //       `[` IdentifierName`]` TypeAnnotation `;`
    //
    //   CallSignatureDeclaration:
    //       TypeParameters? `(` FormalParameterList `)` TypeAnnotation? `;`
    //
    //   ConstructSignatureDeclaration:
    //       `new` TypeParameters? `(` FormalParameterList `)` TypeAnnotation? `;`
    //
    //   TupleTypeNode:
    //       `[` `]`
    //       `[` NamedTupleElementTypes `,`? `]`
    //       `[` TupleElementTypes `,`? `]`
    //
    //   NamedTupleElementTypes:
    //       NamedTupleMember
    //       NamedTupleElementTypes `,` NamedTupleMember
    //
    //   NamedTupleMember:
    //       IdentifierName `?`? `:` Type[~Extends]
    //       `...` IdentifierName `:` Type[~Extends]
    //
    //   TupleElementTypes:
    //       TupleElementType
    //       TupleElementTypes `,` TupleElementType
    //
    //   TupleElementType:
    //       Type[~Extends]
    //       OptionalTypeNode
    //       RestTypeNode
    //
    //   RestTypeNode:
    //       `...` Type[~Extends]
    //
    //   ParenthesizedTypeNode:
    //       `(` Type[~Extends] `)`
    //
    //   TypePredicateNode:
    //       `asserts`? TypePredicateParameterName
    //       `asserts`? TypePredicateParameterName `is` Type[~Extends]
    //
    //   TypePredicateParameterName:
    //       `this`
    //       IdentifierReference
    //
    //   TypeReferenceNode:
    //       EntityName TypeArguments?
    //
    //   TemplateType:
    //       TemplateHead Type[~Extends] TemplateTypeSpans
    //
    //   TemplateTypeSpans:
    //       TemplateTail
    //       TemplateTypeMiddleList TemplateTail
    //
    //   TemplateTypeMiddleList:
    //       TemplateMiddle Type[~Extends]
    //       TemplateTypeMiddleList TemplateMiddle Type[~Extends]
    //
    //   TypeArguments:
    //       `<` TypeArgumentList `,`? `>`
    //
    //   TypeArgumentList:
    //       Type[~Extends]
    //       TypeArgumentList `,` Type[~Extends]
    //
    NonArray = 7,

    Lowest = Conditional,
    Highest = NonArray,
}

public static partial class AstUtil
{
    internal static Kind getOperator(Node expression)
    {
        switch (expression.Kind)
        {
            case Kind.BinaryExpression:
                return expression.AsBinaryExpression().OperatorToken.Kind;
            case Kind.PrefixUnaryExpression:
                return expression.AsPrefixUnaryExpression().Operator;
            case Kind.PostfixUnaryExpression:
                return expression.AsPostfixUnaryExpression().Operator;
            default:
                return expression.Kind;
        }
    }

    /// <summary>Gets the precedence of an expression</summary>
    public static OperatorPrecedence GetExpressionPrecedence(Node expression)
    {
        var @operator = getOperator(expression);
        var flags = OperatorPrecedenceFlags.None;
        if (expression.Kind == Kind.NewExpression && expression.ArgumentList() == null)
        {
            flags = OperatorPrecedenceFlags.NewWithoutArguments;
        }
        else if (IsOptionalChain(expression))
        {
            flags = OperatorPrecedenceFlags.OptionalChain;
        }
        return GetOperatorPrecedence(expression.Kind, @operator, flags);
    }

    /// <summary>Gets the precedence of an operator</summary>
    public static OperatorPrecedence GetOperatorPrecedence(Kind nodeKind, Kind operatorKind, OperatorPrecedenceFlags flags)
    {
        switch (nodeKind)
        {
            case Kind.SpreadElement:
                return OperatorPrecedence.Spread;
            case Kind.YieldExpression:
                return OperatorPrecedence.Yield;
            // !!! By necessity, this differs from the old compiler to better align with ParenthesizerRules. consider backporting
            case Kind.ArrowFunction:
                return OperatorPrecedence.Assignment;
            case Kind.ConditionalExpression:
                return OperatorPrecedence.Conditional;
            case Kind.BinaryExpression:
                switch (operatorKind)
                {
                    case Kind.CommaToken:
                        return OperatorPrecedence.Comma;

                    case Kind.EqualsToken:
                    case Kind.PlusEqualsToken:
                    case Kind.MinusEqualsToken:
                    case Kind.AsteriskAsteriskEqualsToken:
                    case Kind.AsteriskEqualsToken:
                    case Kind.SlashEqualsToken:
                    case Kind.PercentEqualsToken:
                    case Kind.LessThanLessThanEqualsToken:
                    case Kind.GreaterThanGreaterThanEqualsToken:
                    case Kind.GreaterThanGreaterThanGreaterThanEqualsToken:
                    case Kind.AmpersandEqualsToken:
                    case Kind.CaretEqualsToken:
                    case Kind.BarEqualsToken:
                    case Kind.BarBarEqualsToken:
                    case Kind.AmpersandAmpersandEqualsToken:
                    case Kind.QuestionQuestionEqualsToken:
                        return OperatorPrecedence.Assignment;

                    default:
                        return GetBinaryOperatorPrecedence(operatorKind);
                }
            // TODO: Should prefix `++` and `--` be moved to the `Update` precedence?
            case Kind.TypeAssertionExpression:
            case Kind.NonNullExpression:
            case Kind.PrefixUnaryExpression:
            case Kind.TypeOfExpression:
            case Kind.VoidExpression:
            case Kind.DeleteExpression:
            case Kind.AwaitExpression:
                return OperatorPrecedence.Unary;

            case Kind.PostfixUnaryExpression:
                return OperatorPrecedence.Update;

            // !!! By necessity, this differs from the old compiler to better align with ParenthesizerRules. consider backporting
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
                if ((flags & OperatorPrecedenceFlags.OptionalChain) != 0)
                {
                    return OperatorPrecedence.OptionalChain;
                }
                return OperatorPrecedence.Member;

            case Kind.CallExpression:
                if ((flags & OperatorPrecedenceFlags.OptionalChain) != 0)
                {
                    return OperatorPrecedence.OptionalChain;
                }
                return OperatorPrecedence.Member;

            // !!! By necessity, this differs from the old compiler to better align with ParenthesizerRules. consider backporting
            case Kind.NewExpression:
                if ((flags & OperatorPrecedenceFlags.NewWithoutArguments) != 0)
                {
                    return OperatorPrecedence.LeftHandSide;
                }
                return OperatorPrecedence.Member;

            // !!! By necessity, this differs from the old compiler to better align with ParenthesizerRules. consider backporting
            case Kind.TaggedTemplateExpression:
            case Kind.MetaProperty:
            case Kind.ExpressionWithTypeArguments:
                return OperatorPrecedence.Member;

            case Kind.AsExpression:
            case Kind.SatisfiesExpression:
                return OperatorPrecedence.Relational;

            case Kind.ThisKeyword:
            case Kind.SuperKeyword:
            case Kind.ImportKeyword:
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
            case Kind.NullKeyword:
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.StringLiteral:
            case Kind.ArrayLiteralExpression:
            case Kind.ObjectLiteralExpression:
            case Kind.FunctionExpression:
            case Kind.ClassExpression:
            case Kind.RegularExpressionLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.TemplateExpression:
            case Kind.OmittedExpression:
            case Kind.JsxElement:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxFragment:
                return OperatorPrecedence.Primary;

            // !!! By necessity, this differs from the old compiler to support emit. consider backporting
            case Kind.ParenthesizedExpression:
                return OperatorPrecedence.Parentheses;

            default:
                return OperatorPrecedence.Invalid;
        }
    }

    /// <summary>Gets the precedence of a binary operator</summary>
    public static OperatorPrecedence GetBinaryOperatorPrecedence(Kind operatorKind)
    {
        switch (operatorKind)
        {
            case Kind.QuestionQuestionToken:
                return OperatorPrecedence.Coalesce;
            case Kind.BarBarToken:
                return OperatorPrecedence.LogicalOR;
            case Kind.AmpersandAmpersandToken:
                return OperatorPrecedence.LogicalAND;
            case Kind.BarToken:
                return OperatorPrecedence.BitwiseOR;
            case Kind.CaretToken:
                return OperatorPrecedence.BitwiseXOR;
            case Kind.AmpersandToken:
                return OperatorPrecedence.BitwiseAND;
            case Kind.EqualsEqualsToken:
            case Kind.ExclamationEqualsToken:
            case Kind.EqualsEqualsEqualsToken:
            case Kind.ExclamationEqualsEqualsToken:
                return OperatorPrecedence.Equality;
            case Kind.LessThanToken:
            case Kind.GreaterThanToken:
            case Kind.LessThanEqualsToken:
            case Kind.GreaterThanEqualsToken:
            case Kind.InstanceOfKeyword:
            case Kind.InKeyword:
            case Kind.AsKeyword:
            case Kind.SatisfiesKeyword:
                return OperatorPrecedence.Relational;
            case Kind.LessThanLessThanToken:
            case Kind.GreaterThanGreaterThanToken:
            case Kind.GreaterThanGreaterThanGreaterThanToken:
                return OperatorPrecedence.Shift;
            case Kind.PlusToken:
            case Kind.MinusToken:
                return OperatorPrecedence.Additive;
            case Kind.AsteriskToken:
            case Kind.SlashToken:
            case Kind.PercentToken:
                return OperatorPrecedence.Multiplicative;
            case Kind.AsteriskAsteriskToken:
                return OperatorPrecedence.Exponentiation;
        }
        // -1 is lower than all other precedences.  Returning it will cause binary expression
        // parsing to stop.
        return OperatorPrecedence.Invalid;
    }

    /// <summary>Gets the leftmost expression of an expression, e.g. `a` in `a.b`, `a[b]`, `a++`, `a+b`, `a?b:c`, `a as B`, etc.</summary>
    public static Node GetLeftmostExpression(Node node, bool stopAtCallExpressions)
    {
        while (true)
        {
            switch (node.Kind)
            {
                case Kind.PostfixUnaryExpression:
                    node = node.AsPostfixUnaryExpression().Operand;
                    continue;
                case Kind.BinaryExpression:
                    node = node.AsBinaryExpression().Left;
                    continue;
                case Kind.ConditionalExpression:
                    node = node.AsConditionalExpression().Condition;
                    continue;
                case Kind.TaggedTemplateExpression:
                    node = node.AsTaggedTemplateExpression().Tag;
                    continue;
                case Kind.CallExpression:
                    if (stopAtCallExpressions)
                    {
                        return node;
                    }
                    goto case Kind.AsExpression;
                case Kind.AsExpression:
                case Kind.ElementAccessExpression:
                case Kind.PropertyAccessExpression:
                case Kind.NonNullExpression:
                case Kind.PartiallyEmittedExpression:
                case Kind.SatisfiesExpression:
                    node = node.Expression();
                    continue;
            }
            return node;
        }
    }

    public static TypePrecedence GetTypeNodePrecedence(Node n)
    {
        switch (n.Kind)
        {
            case Kind.ConditionalType:
                return TypePrecedence.Conditional;
            case Kind.JSDocOptionalType:
            case Kind.JSDocVariadicType:
                return TypePrecedence.JSDoc;
            case Kind.FunctionType:
            case Kind.ConstructorType:
                return TypePrecedence.Function;
            case Kind.UnionType:
                return TypePrecedence.Union;
            case Kind.IntersectionType:
                return TypePrecedence.Intersection;
            case Kind.TypeOperator:
                return TypePrecedence.TypeOperator;
            case Kind.InferType:
                if (n.AsInferTypeNode().TypeParameter.AsTypeParameterDeclaration().Constraint != null)
                {
                    return TypePrecedence.Function;
                }
                return TypePrecedence.TypeOperator;
            case Kind.IndexedAccessType:
            case Kind.ArrayType:
            case Kind.OptionalType:
                return TypePrecedence.Postfix;
            case Kind.TypeQuery:
                return TypePrecedence.TypeOperator;
            case Kind.AnyKeyword:
            case Kind.UnknownKeyword:
            case Kind.StringKeyword:
            case Kind.NumberKeyword:
            case Kind.BigIntKeyword:
            case Kind.SymbolKeyword:
            case Kind.BooleanKeyword:
            case Kind.UndefinedKeyword:
            case Kind.NeverKeyword:
            case Kind.ObjectKeyword:
            case Kind.IntrinsicKeyword:
            case Kind.VoidKeyword:
            case Kind.JSDocAllType:
            case Kind.JSDocNullableType:
            case Kind.JSDocNonNullableType:
            case Kind.LiteralType:
            case Kind.TypePredicate:
            case Kind.TypeReference:
            case Kind.TypeLiteral:
            case Kind.TupleType:
            case Kind.RestType:
            case Kind.ParenthesizedType:
            case Kind.ThisType:
            case Kind.MappedType:
            case Kind.NamedTupleMember:
            case Kind.TemplateLiteralType:
            case Kind.ImportType:
                return TypePrecedence.NonArray;
            default:
                throw new InvalidOperationException("unhandled TypeNode: " + n.Kind.String());
        }
    }
}
