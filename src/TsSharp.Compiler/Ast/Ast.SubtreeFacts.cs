// Ported from TypeScript v7.1.2: tsc/internal/ast/ast.go (CompositeBase .. JsxText computeSubtreeFacts/propagateSubtreeFacts)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go selects these methods through struct embedding; the generator reproduces that selection per node class
// (see SubtreeFactsResolution in Nodes.Generated.cs). Methods Go declares on concrete nodes are overrides here;
// methods Go declares on bases are the AstBases.<Base>_<method> helpers that the generated classes call.
#nullable disable
using System;
using System.Threading;
using SF = TsSharp.Ast.SubtreeFacts;
using MF = TsSharp.Ast.ModifierFlags;

namespace TsSharp.Ast;

internal static class AstBases
{
    // CompositeBase

    internal static SF subtreeFactsWorker(ref uint facts, Node self)
    {
        // computeSubtreeFacts() is expected to be idempotent, so races will only impact time, not correctness.
        var f = (SF)Volatile.Read(ref facts);
        if ((f & SF.Computed) == 0)
        {
            f |= self.computeSubtreeFacts() | SF.Computed;
            Volatile.Write(ref facts, (uint)f);
        }
        return f & ~SF.Computed;
    }

    internal static SF CompositeBase_computeSubtreeFacts(Node node) =>
        // This method must be implemented by the concrete node type.
        throw new InvalidOperationException("not implemented");

    // TypeSyntaxBase

    internal static SF TypeSyntaxBase_computeSubtreeFacts(Node node) => SF.SubtreeContainsTypeScript;

    internal static SF TypeSyntaxBase_propagateSubtreeFacts(Node node) => SF.SubtreeContainsTypeScript;

    // ClassLikeBase

    internal static SF ClassLikeBase_computeSubtreeFacts(ClassLikeBase node)
    {
        var modifiers = node.Modifiers();
        if (modifiers != null && (modifiers.ModifierFlags & MF.Ambient) != 0)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
                AstUtil.propagateSubtreeFacts(node.Name()) |
                AstUtil.propagateEraseableSyntaxListSubtreeFacts(node.TypeParameters) |
                AstUtil.propagateNodeListSubtreeFacts(node.HeritageClauses, AstUtil.propagateSubtreeFacts) |
                AstUtil.propagateNodeListSubtreeFacts(node.Members, AstUtil.propagateSubtreeFacts);
        }
    }

    // AccessorDeclarationBase

    internal static SF AccessorDeclarationBase_computeSubtreeFacts(AccessorDeclarationBase node)
    {
        if (node.Body == null)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateModifierListSubtreeFacts(node.Modifiers()) |
                AstUtil.propagateSubtreeFacts(node.Name()) |
                AstUtil.propagateEraseableSyntaxListSubtreeFacts(node.TypeParameters) |
                AstUtil.propagateNodeListSubtreeFacts(node.Parameters, AstUtil.propagateSubtreeFacts) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(node.Type) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(node.FullSignature) |
                AstUtil.propagateSubtreeFacts(node.Body);
        }
    }

    internal static SF AccessorDeclarationBase_propagateSubtreeFacts(AccessorDeclarationBase node) =>
        (node.AsNode().SubtreeFacts() & ~SF.SubtreeExclusionsAccessor) |
        AstUtil.propagateSubtreeFacts(node.Name());
}

public sealed partial class Token
{
    internal override SF computeSubtreeFacts()
    {
        switch (Kind)
        {
            case Kind.UsingKeyword:
                return SF.SubtreeContainsUsing;
            case Kind.PublicKeyword:
            case Kind.PrivateKeyword:
            case Kind.ProtectedKeyword:
            case Kind.ReadonlyKeyword:
            case Kind.AbstractKeyword:
            case Kind.DeclareKeyword:
            case Kind.ConstKeyword:
            case Kind.AnyKeyword:
            case Kind.NumberKeyword:
            case Kind.BigIntKeyword:
            case Kind.NeverKeyword:
            case Kind.ObjectKeyword:
            case Kind.InKeyword:
            case Kind.OutKeyword:
            case Kind.OverrideKeyword:
            case Kind.StringKeyword:
            case Kind.BooleanKeyword:
            case Kind.SymbolKeyword:
            case Kind.VoidKeyword:
            case Kind.UnknownKeyword:
            case Kind.UndefinedKeyword:
            case Kind.ExportKeyword:
                return SF.SubtreeContainsTypeScript;
            case Kind.AccessorKeyword:
                return SF.SubtreeContainsClassFields;
            case Kind.AsyncKeyword:
                return SF.SubtreeContainsAnyAwait;
            case Kind.SuperKeyword:
                return SF.SubtreeContainsLexicalSuper;
            case Kind.ThisKeyword:
                return SF.SubtreeContainsLexicalThis;
            case Kind.AsteriskAsteriskToken:
            case Kind.AsteriskAsteriskEqualsToken:
                return SF.SubtreeContainsExponentiationOperator;
            case Kind.QuestionQuestionToken:
                return SF.SubtreeContainsNullishCoalescing;
            case Kind.QuestionDotToken:
                return SF.SubtreeContainsOptionalChaining;
            case Kind.QuestionQuestionEqualsToken:
            case Kind.BarBarEqualsToken:
            case Kind.AmpersandAmpersandEqualsToken:
                return SF.SubtreeContainsLogicalAssignments;
        }
        return SF.None;
    }
}

public sealed partial class PrivateIdentifier
{
    internal override SF computeSubtreeFacts() => SF.SubtreeContainsClassFields;
}

public sealed partial class Decorator
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Expression) |
        SF.SubtreeContainsTypeScript |
        SF.SubtreeContainsDecorators;
}

public sealed partial class ForInOrOfStatement
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Initializer) |
        AstUtil.propagateSubtreeFacts(Expression) |
        AstUtil.propagateSubtreeFacts(Statement) |
        (AwaitModifier != null ? SF.SubtreeContainsForAwaitOrAsyncGenerator : SF.None);
}

public sealed partial class ReturnStatement
{
    // return in an ES2018 async generator must be awaited
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsForAwaitOrAsyncGenerator;
}

public sealed partial class CatchClause
{
    internal override SF computeSubtreeFacts()
    {
        var res = AstUtil.propagateSubtreeFacts(VariableDeclaration) |
            AstUtil.propagateSubtreeFacts(Block);
        if (VariableDeclaration == null)
        {
            res |= SF.SubtreeContainsMissingCatchClauseVariable;
        }
        return res;
    }

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsCatchClause;
}

public sealed partial class VariableStatement
{
    internal override SF computeSubtreeFacts()
    {
        if (modifiers != null && (modifiers.ModifierFlags & MF.Ambient) != 0)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
                AstUtil.propagateSubtreeFacts(DeclarationList);
        }
    }
}

public sealed partial class VariableDeclaration
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(name) |
        AstUtil.propagateEraseableSyntaxSubtreeFacts(ExclamationToken) |
        AstUtil.propagateEraseableSyntaxSubtreeFacts(Type) |
        AstUtil.propagateSubtreeFacts(Initializer);
}

public sealed partial class VariableDeclarationList
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateNodeListSubtreeFacts(Declarations, AstUtil.propagateSubtreeFacts) |
        ((Flags & NodeFlags.Using) != 0 ? SF.SubtreeContainsUsing : SF.None);

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsVariableDeclarationList;
}

public sealed partial class BindingPattern
{
    internal override SF computeSubtreeFacts()
    {
        switch (Kind)
        {
            case Kind.ObjectBindingPattern:
                return AstUtil.propagateNodeListSubtreeFacts(Elements, AstUtil.propagateObjectBindingElementSubtreeFacts);
            case Kind.ArrayBindingPattern:
                return AstUtil.propagateNodeListSubtreeFacts(Elements, AstUtil.propagateBindingElementSubtreeFacts);
            default:
                return SF.None;
        }
    }

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsBindingPattern;
}

public sealed partial class ParameterDeclaration
{
    internal override SF computeSubtreeFacts()
    {
        if (name != null && AstUtil.IsThisIdentifier(name))
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
                AstUtil.propagateSubtreeFacts(name) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(QuestionToken) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(Type) |
                AstUtil.propagateSubtreeFacts(Initializer);
        }
    }

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsParameter;
}

public sealed partial class BindingElement
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(PropertyName) |
        AstUtil.propagateSubtreeFacts(name) |
        AstUtil.propagateSubtreeFacts(Initializer) |
        (DotDotDotToken != null ? SF.SubtreeContainsRestOrSpread : SF.None);
}

public sealed partial class FunctionDeclaration
{
    internal override SF computeSubtreeFacts()
    {
        if (Body == null || (ModifierFlags() & MF.Ambient) != 0)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            var isAsync = (ModifierFlags() & MF.Async) != 0;
            var isGenerator = AsteriskToken != null;
            return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
                AstUtil.propagateSubtreeFacts(AsteriskToken) |
                AstUtil.propagateSubtreeFacts(name) |
                AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeParameters) |
                AstUtil.propagateNodeListSubtreeFacts(Parameters, AstUtil.propagateSubtreeFacts) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(Type) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(FullSignature) |
                AstUtil.propagateSubtreeFacts(Body) |
                (isAsync && isGenerator ? SF.SubtreeContainsForAwaitOrAsyncGenerator : SF.None) |
                (isAsync && !isGenerator ? SF.SubtreeContainsAnyAwait : SF.None);
        }
    }

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsFunction;
}

public sealed partial class ClassDeclaration
{
    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsClass;
}

public sealed partial class ClassExpression
{
    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsClass;
}

public sealed partial class HeritageClause
{
    internal override SF computeSubtreeFacts()
    {
        switch (Token)
        {
            case Kind.ExtendsKeyword:
                return AstUtil.propagateNodeListSubtreeFacts(Types, AstUtil.propagateSubtreeFacts);
            case Kind.ImplementsKeyword:
                return SF.SubtreeContainsTypeScript;
            default:
                return SF.None;
        }
    }
}

public sealed partial class EnumMember
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(name) |
        AstUtil.propagateSubtreeFacts(Initializer) |
        SF.SubtreeContainsTypeScript;
}

public sealed partial class EnumDeclaration
{
    internal override SF computeSubtreeFacts()
    {
        if (modifiers != null && (modifiers.ModifierFlags & MF.Ambient) != 0)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
                AstUtil.propagateSubtreeFacts(name) |
                AstUtil.propagateNodeListSubtreeFacts(Members, AstUtil.propagateSubtreeFacts) |
                SF.SubtreeContainsTypeScript;
        }
    }
}

public sealed partial class ModuleDeclaration
{
    internal override SF computeSubtreeFacts()
    {
        if ((ModifierFlags() & MF.Ambient) != 0)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
                AstUtil.propagateSubtreeFacts(name) |
                AstUtil.propagateSubtreeFacts(Body) |
                SF.SubtreeContainsTypeScript;
        }
    }

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsModule;
}

public sealed partial class ImportEqualsDeclaration
{
    internal override SF computeSubtreeFacts()
    {
        if (IsTypeOnly || !AstUtil.IsExternalModuleReference(ModuleReference))
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
                AstUtil.propagateSubtreeFacts(name) |
                AstUtil.propagateSubtreeFacts(ModuleReference);
        }
    }
}

public sealed partial class ImportSpecifier
{
    internal override SF computeSubtreeFacts()
    {
        if (IsTypeOnly)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateSubtreeFacts(PropertyName) |
                AstUtil.propagateSubtreeFacts(name);
        }
    }
}

public sealed partial class ImportClause
{
    internal override SF computeSubtreeFacts()
    {
        if (PhaseModifier == Kind.TypeKeyword)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateSubtreeFacts(name) |
                AstUtil.propagateSubtreeFacts(NamedBindings);
        }
    }
}

public sealed partial class ExportAssignment
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateModifierListSubtreeFacts(modifiers) | AstUtil.propagateSubtreeFacts(Type) | AstUtil.propagateSubtreeFacts(Expression) | (IsExportEquals ? SF.SubtreeContainsTypeScript : SF.None);
}

public sealed partial class ExportDeclaration
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateModifierListSubtreeFacts(modifiers) |
        AstUtil.propagateSubtreeFacts(ExportClause) |
        AstUtil.propagateSubtreeFacts(ModuleSpecifier) |
        AstUtil.propagateSubtreeFacts(Attributes) |
        (IsTypeOnly ? SF.SubtreeContainsTypeScript : SF.None);
}

public sealed partial class ExportSpecifier
{
    internal override SF computeSubtreeFacts()
    {
        if (IsTypeOnly)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateSubtreeFacts(PropertyName) |
                AstUtil.propagateSubtreeFacts(name);
        }
    }
}

public sealed partial class ConstructorDeclaration
{
    internal override SF computeSubtreeFacts()
    {
        if (Body == null)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
                AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeParameters) |
                AstUtil.propagateNodeListSubtreeFacts(Parameters, AstUtil.propagateSubtreeFacts) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(Type) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(FullSignature) |
                AstUtil.propagateSubtreeFacts(Body);
        }
    }

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsConstructor;
}

public sealed partial class MethodDeclaration
{
    internal override SF computeSubtreeFacts()
    {
        if (Body == null)
        {
            return SF.SubtreeContainsTypeScript;
        }
        else
        {
            var isAsync = modifiers != null && (modifiers.ModifierFlags & MF.Async) != 0;
            var isGenerator = AsteriskToken != null;
            return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
                AstUtil.propagateSubtreeFacts(AsteriskToken) |
                AstUtil.propagateSubtreeFacts(name) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(PostfixToken) |
                AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeParameters) |
                AstUtil.propagateNodeListSubtreeFacts(Parameters, AstUtil.propagateSubtreeFacts) |
                AstUtil.propagateSubtreeFacts(Body) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(Type) |
                AstUtil.propagateEraseableSyntaxSubtreeFacts(FullSignature) |
                (isAsync && isGenerator ? SF.SubtreeContainsForAwaitOrAsyncGenerator : SF.None) |
                (isAsync && !isGenerator ? SF.SubtreeContainsAnyAwait : SF.None);
        }
    }

    internal override SF propagateSubtreeFacts() =>
        (SubtreeFacts() & ~SF.SubtreeExclusionsMethod) |
        AstUtil.propagateSubtreeFacts(name);
}

public sealed partial class PropertyDeclaration
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateModifierListSubtreeFacts(modifiers) |
        AstUtil.propagateSubtreeFacts(name) |
        AstUtil.propagateEraseableSyntaxSubtreeFacts(PostfixToken) |
        AstUtil.propagateEraseableSyntaxSubtreeFacts(Type) |
        AstUtil.propagateSubtreeFacts(Initializer) |
        SF.SubtreeContainsClassFields;

    internal override SF propagateSubtreeFacts() =>
        (SubtreeFacts() & ~SF.SubtreeExclusionsProperty) |
        AstUtil.propagateSubtreeFacts(name);
}

public sealed partial class ClassStaticBlockDeclaration
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateModifierListSubtreeFacts(modifiers) |
        AstUtil.propagateSubtreeFacts(Body) |
        SF.SubtreeContainsClassFields;
}

public sealed partial class KeywordExpression
{
    internal override SF computeSubtreeFacts()
    {
        switch (Kind)
        {
            case Kind.ThisKeyword:
                return SF.SubtreeContainsLexicalThis;
            case Kind.SuperKeyword:
                return SF.SubtreeContainsLexicalSuper;
        }
        return SF.None;
    }
}

public sealed partial class BigIntLiteral
{
    internal override SF computeSubtreeFacts() => SF.None; // `bigint` is not downleveled in any way
}

public sealed partial class Identifier
{
    internal override SF computeSubtreeFacts() => SF.SubtreeContainsIdentifier;
}

public sealed partial class NoSubstitutionTemplateLiteral
{
    internal override SF computeSubtreeFacts()
    {
        if ((TemplateFlags & TokenFlags.ContainsInvalidEscape) != 0)
        {
            return SF.SubtreeContainsInvalidTemplateEscape;
        }
        return SF.None;
    }
}

public sealed partial class BinaryExpression
{
    internal override SF computeSubtreeFacts()
    {
        var facts = AstUtil.propagateModifierListSubtreeFacts(modifiers) |
            AstUtil.propagateSubtreeFacts(Left) |
            AstUtil.propagateSubtreeFacts(Type) |
            AstUtil.propagateSubtreeFacts(OperatorToken) |
            AstUtil.propagateSubtreeFacts(Right) |
            (OperatorToken.Kind == Kind.InKeyword && AstUtil.IsPrivateIdentifier(Left) ? SF.SubtreeContainsClassFields | SF.SubtreeContainsPrivateIdentifierInExpression : SF.None);
        if (OperatorToken.Kind == Kind.EqualsToken)
        {
            if ((AstUtil.IsObjectLiteralExpression(Left) || AstUtil.IsArrayLiteralExpression(Left)) && AstUtil.ContainsObjectRestOrSpread(Left))
            {
                facts |= SF.SubtreeContainsObjectRestOrSpread;
            }
        }
        return facts;
    }

    // Go also declares (*BinaryExpression).setModifiers; the generated one is identical.
}

public sealed partial class YieldExpression
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsForAwaitOrAsyncGenerator;
}

public sealed partial class ArrowFunction
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateModifierListSubtreeFacts(modifiers) |
        AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeParameters) |
        AstUtil.propagateNodeListSubtreeFacts(Parameters, AstUtil.propagateSubtreeFacts) |
        AstUtil.propagateEraseableSyntaxSubtreeFacts(Type) |
        AstUtil.propagateEraseableSyntaxSubtreeFacts(FullSignature) |
        AstUtil.propagateSubtreeFacts(Body) |
        ((ModifierFlags() & MF.Async) != 0 ? SF.SubtreeContainsAnyAwait : SF.None);

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsArrowFunction;
}

public sealed partial class FunctionExpression
{
    internal override SF computeSubtreeFacts()
    {
        var isAsync = modifiers != null && (modifiers.ModifierFlags & MF.Async) != 0;
        var isGenerator = AsteriskToken != null;
        return AstUtil.propagateModifierListSubtreeFacts(modifiers) |
            AstUtil.propagateSubtreeFacts(AsteriskToken) |
            AstUtil.propagateSubtreeFacts(name) |
            AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeParameters) |
            AstUtil.propagateNodeListSubtreeFacts(Parameters, AstUtil.propagateSubtreeFacts) |
            AstUtil.propagateEraseableSyntaxSubtreeFacts(Type) |
            AstUtil.propagateEraseableSyntaxSubtreeFacts(FullSignature) |
            AstUtil.propagateSubtreeFacts(Body) |
            (isAsync && isGenerator ? SF.SubtreeContainsForAwaitOrAsyncGenerator : SF.None) |
            (isAsync && !isGenerator ? SF.SubtreeContainsAnyAwait : SF.None);
    }

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsFunction;
}

public sealed partial class AsExpression
{
    internal override SF computeSubtreeFacts() => AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsTypeScript;

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsOuterExpression;
}

public sealed partial class SatisfiesExpression
{
    internal override SF computeSubtreeFacts() => AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsTypeScript;

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsOuterExpression;
}

public sealed partial class PropertyAccessExpression
{
    internal override SF computeSubtreeFacts()
    {
        var privateName = SF.None;
        if (!AstUtil.IsIdentifier(name))
        {
            privateName = SF.SubtreeContainsPrivateIdentifierInExpression;
        }
        return AstUtil.propagateSubtreeFacts(Expression) |
            AstUtil.propagateSubtreeFacts(QuestionDotToken) |
            AstUtil.propagateSubtreeFacts(name) | privateName;
    }

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsPropertyAccess;
}

public sealed partial class ElementAccessExpression
{
    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsElementAccess;
}

public sealed partial class CallExpression
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Expression) |
        AstUtil.propagateSubtreeFacts(QuestionDotToken) |
        AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeArguments) |
        AstUtil.propagateNodeListSubtreeFacts(Arguments, AstUtil.propagateSubtreeFacts) |
        (AstUtil.IsImportCall(this) ? SF.SubtreeContainsDynamicImport : SF.None);

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsCall;
}

public sealed partial class NewExpression
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Expression) |
        AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeArguments) |
        AstUtil.propagateNodeListSubtreeFacts(Arguments, AstUtil.propagateSubtreeFacts);

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsNew;
}

public sealed partial class MetaProperty
{
    internal override SF computeSubtreeFacts() => AstUtil.propagateSubtreeFacts(name) & ~SF.SubtreeContainsIdentifier;
}

public sealed partial class NonNullExpression
{
    internal override SF computeSubtreeFacts() => AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsTypeScript;
}

public sealed partial class SpreadElement
{
    internal override SF computeSubtreeFacts() => AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsRestOrSpread;
}

public sealed partial class TaggedTemplateExpression
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Tag) |
        AstUtil.propagateSubtreeFacts(QuestionDotToken) |
        AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeArguments) |
        AstUtil.propagateSubtreeFacts(Template);
}

// Hand-written subtree facts for nontrivial generated nodes.

public sealed partial class ArrayLiteralExpression
{
    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsArrayLiteral;
}

public sealed partial class ObjectLiteralExpression
{
    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsObjectLiteral;
}

public sealed partial class SpreadAssignment
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsESObjectRestOrSpread | SF.SubtreeContainsObjectRestOrSpread;
}

public sealed partial class PropertyAssignment
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(name) |
        AstUtil.propagateSubtreeFacts(Type) |
        AstUtil.propagateSubtreeFacts(Initializer);
}

public sealed partial class ShorthandPropertyAssignment
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(name) |
        AstUtil.propagateSubtreeFacts(Type) |
        AstUtil.propagateSubtreeFacts(ObjectAssignmentInitializer) |
        SF.SubtreeContainsTypeScript;
}

public sealed partial class AwaitExpression
{
    // await in an ES2018 async generator must use `yield __await(expr)`
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsAwait | SF.SubtreeContainsAnyAwait | SF.SubtreeContainsForAwaitOrAsyncGenerator;
}

public sealed partial class TypeAssertion
{
    internal override SF computeSubtreeFacts() => AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsTypeScript;

    internal override SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsOuterExpression;
}

public sealed partial class ExpressionWithTypeArguments
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Expression) |
        AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeArguments);
}

public sealed partial class TemplateHead
{
    internal override SF computeSubtreeFacts() =>
        (TemplateFlags & TokenFlags.ContainsInvalidEscape) != 0 ? SF.SubtreeContainsInvalidTemplateEscape : SF.None;
}

public sealed partial class TemplateMiddle
{
    internal override SF computeSubtreeFacts() =>
        (TemplateFlags & TokenFlags.ContainsInvalidEscape) != 0 ? SF.SubtreeContainsInvalidTemplateEscape : SF.None;
}

public sealed partial class TemplateTail
{
    internal override SF computeSubtreeFacts() =>
        (TemplateFlags & TokenFlags.ContainsInvalidEscape) != 0 ? SF.SubtreeContainsInvalidTemplateEscape : SF.None;
}

public sealed partial class JsxElement
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(OpeningElement) |
        AstUtil.propagateNodeListSubtreeFacts(Children, AstUtil.propagateSubtreeFacts) |
        AstUtil.propagateSubtreeFacts(ClosingElement) |
        SF.SubtreeContainsJsx;
}

public sealed partial class JsxAttributes
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateNodeListSubtreeFacts(Properties, AstUtil.propagateSubtreeFacts) |
        SF.SubtreeContainsJsx;
}

public sealed partial class JsxNamespacedName
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(Namespace) |
        AstUtil.propagateSubtreeFacts(name) |
        SF.SubtreeContainsJsx;
}

public sealed partial class JsxOpeningElement
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(TagName) |
        AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeArguments) |
        AstUtil.propagateSubtreeFacts(Attributes) |
        SF.SubtreeContainsJsx;
}

public sealed partial class JsxSelfClosingElement
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(TagName) |
        AstUtil.propagateEraseableSyntaxListSubtreeFacts(TypeArguments) |
        AstUtil.propagateSubtreeFacts(Attributes) |
        SF.SubtreeContainsJsx;
}

public sealed partial class JsxFragment
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateNodeListSubtreeFacts(Children, AstUtil.propagateSubtreeFacts) |
        SF.SubtreeContainsJsx;
}

public sealed partial class JsxOpeningFragment
{
    internal override SF computeSubtreeFacts() => SF.SubtreeContainsJsx;
}

public sealed partial class JsxClosingFragment
{
    internal override SF computeSubtreeFacts() => SF.SubtreeContainsJsx;
}

public sealed partial class JsxAttribute
{
    internal override SF computeSubtreeFacts() =>
        AstUtil.propagateSubtreeFacts(name) |
        AstUtil.propagateSubtreeFacts(Initializer) |
        SF.SubtreeContainsJsx;
}

public sealed partial class JsxSpreadAttribute
{
    internal override SF computeSubtreeFacts() => AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsJsx;
}

public sealed partial class JsxClosingElement
{
    internal override SF computeSubtreeFacts() => AstUtil.propagateSubtreeFacts(TagName) | SF.SubtreeContainsJsx;
}

public sealed partial class JsxExpression
{
    internal override SF computeSubtreeFacts() => AstUtil.propagateSubtreeFacts(Expression) | SF.SubtreeContainsJsx;
}

public sealed partial class JsxText
{
    internal override SF computeSubtreeFacts() => SF.SubtreeContainsJsx;
}
