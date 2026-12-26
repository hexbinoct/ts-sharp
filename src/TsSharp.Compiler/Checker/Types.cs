// Ported from TypeScript v7.1.2: tsc/internal/checker/types.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go embeds a Type header at offset zero of every concrete type struct and casts *Type to the concrete struct by
// its kind tag (castType). Here the Go embedding chain is the C# class hierarchy
//     Type <- TypeBase <- {IntrinsicType, LiteralType, UniqueESSymbolType, ConstrainedType}
//     ConstrainedType <- {TypeParameter, IndexType, IndexedAccessType, TemplateLiteralType, StringMappingType,
//                         SubstitutionType, ConditionalType, StructuredType}
//     StructuredType <- {ObjectType, UnionOrIntersectionType}
//     ObjectType <- {TypeReference <- InterfaceType <- TupleType, InstantiationExpressionType, MappedType,
//                    ReverseMappedType, EvolvingArrayType}
//     UnionOrIntersectionType <- {UnionType, IntersectionType}
// so every cast is a kind check plus a reference reinterpretation, exactly like Go. Methods that Go declares on an
// embedded struct and shadows on an outer one are `new` members here; calls bind statically as in Go.
#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Evaluation;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public partial struct RelationCacheSizes
{
    public int Assignable;
    public int Identity;
    public int Subtype;
    public int StrictSubtype;
}

[Flags]
public enum ParseFlags : uint
{
    None = 0u,
    Yield = (1u << 0),
    Await = (1u << 1),
    Type = (1u << 2),
    IgnoreMissingOpenBrace = (1u << 4),
    JSDoc = (1u << 5),
}

public enum SignatureKind : int
{
    Call = 0,
    Construct = 1,
}

public enum IndexKind : int
{
    String = 0,
    Number = 1,
}

public enum MemberOverrideStatus : int
{
    None = 0,
    NeedsOverride = 1,
    HasInvalidOverride = 2,
}

[Flags]
public enum ContextFlags : uint
{
    None = 0u,
    Signature = (1u << 0), // Obtaining contextual signature
    NoConstraints = (1u << 1), // Don't obtain type variable constraints
    IgnoreNodeInferences = (1u << 2), // Ignore inference to current node and parent nodes out to the containing call for, for example, completions
    SkipBindingPatterns = (1u << 3), // Ignore contextual types applied by binding patterns
}

[Flags]
public enum TypeFormatFlags : uint
{
    None = 0u,
    NoTruncation = (1u << 0), // Don't truncate typeToString result
    WriteArrayAsGenericType = (1u << 1), // Write Array<T> instead T[]
    GenerateNamesForShadowedTypeParams = (1u << 2), // When a type parameter T is shadowing another T, generate a name for it so it can still be referenced
    UseStructuralFallback = (1u << 3), // When an alias cannot be named by its symbol, rather than report an error, fallback to a structural printout if possible
    WriteTypeArgumentsOfSignature = (1u << 5), // Write the type arguments instead of type parameters of the signature
    UseFullyQualifiedType = (1u << 6), // Write out the fully qualified type name (eg. Module.Type, instead of Type)
    SuppressAnyReturnType = (1u << 8), // If the return type is any-like, don't offer a return type.
    MultilineObjectLiterals = (1u << 10), // Always print object literals across multiple lines (only used to map into node builder flags)
    WriteClassExpressionAsTypeLiteral = (1u << 11), // Write a type literal instead of (Anonymous class)
    UseTypeOfFunction = (1u << 12), // Write typeof instead of function type literal
    OmitParameterModifiers = (1u << 13), // Omit modifiers on parameters
    UseAliasDefinedOutsideCurrentScope = (1u << 14), // For a `type T = ... ` defined in a different file, write `T` instead of its value, even though `T` can't be accessed in the current scope.
    UseSingleQuotesForStringLiteralType = (1u << 28), // Use single quotes for string literal type
    NoTypeReduction = (1u << 29), // Don't call getReducedType
    UseInstantiationExpressions = (1u << 30), // Use instantiation expressions for qualified instantiated names like Foo<string>.Bar
    OmitThisParameter = (1u << 25),
    WriteCallStyleSignature = (1u << 27), // Write construct signatures as call style signatures
    AllowUniqueESSymbolType = (1u << 20), // This is bit 20 to align with the same bit in `NodeBuilderFlags`
    AddUndefined = (1u << 17), // Add undefined to types of initialized, non-optional parameters
    WriteArrowStyleSignature = (1u << 18), // Write arrow style signature
    InArrayType = (1u << 19), // Writing an array element type
    InElementType = (1u << 21), // Writing an array or union element type
    InFirstTypeArgument = (1u << 22), // Writing first type argument of the instantiated type
    InTypeAlias = (1u << 23), // Writing type in type alias declaration
    NodeBuilderFlagsMask = NoTruncation | WriteArrayAsGenericType | GenerateNamesForShadowedTypeParams | UseStructuralFallback | WriteTypeArgumentsOfSignature | UseFullyQualifiedType | SuppressAnyReturnType | MultilineObjectLiterals | WriteClassExpressionAsTypeLiteral | UseTypeOfFunction | OmitParameterModifiers | UseAliasDefinedOutsideCurrentScope | AllowUniqueESSymbolType | InTypeAlias | UseInstantiationExpressions | UseSingleQuotesForStringLiteralType | NoTypeReduction | OmitThisParameter,
}

[Flags]
public enum SymbolFormatFlags : uint
{
    None = 0u,
    WriteTypeParametersOrArguments = (1u << 0),
    UseOnlyExternalAliasing = (1u << 1),
    AllowAnyNodeKind = (1u << 2),
    UseAliasDefinedOutsideCurrentScope = (1u << 3),
    WriteComputedProps = (1u << 4),
    DoNotIncludeSymbolChain = (1u << 5),
}


[Flags]
public enum ExternalEmitHelpers : uint
{
    Rest = 1, // __rest (used by ESNext object rest transformation)
    Decorate = 1u << 1, // __decorate (used by TypeScript decorators transformation)
    Metadata = 1u << 2, // __metadata (used by TypeScript decorators transformation)
    Param = 1u << 3, // __param (used by TypeScript decorators transformation)
    Awaiter = 1u << 4, // __awaiter (used by ES2017 async functions transformation)
    Await = 1u << 5, // __await (used by ES2017 async generator transformation)
    AsyncGenerator = 1u << 6, // __asyncGenerator (used by ES2017 async generator transformation)
    AsyncDelegator = 1u << 7, // __asyncDelegator (used by ES2017 async generator yield* transformation)
    AsyncValues = 1u << 8, // __asyncValues (used by ES2017 for..await..of transformation)
    ExportStar = 1u << 9, // __exportStar (used by CommonJS/AMD/UMD module transformation)
    ImportStar = 1u << 10, // __importStar (used by CommonJS/AMD/UMD module transformation)
    ImportDefault = 1u << 11, // __importDefault (used by CommonJS/AMD/UMD module transformation)
    MakeTemplateObject = 1u << 12, // __makeTemplateObject (used for constructing template string array objects)
    ClassPrivateFieldGet = 1u << 13, // __classPrivateFieldGet (used by the class private field transformation)
    ClassPrivateFieldSet = 1u << 14, // __classPrivateFieldSet (used by the class private field transformation)
    ClassPrivateFieldIn = 1u << 15, // __classPrivateFieldIn (used by the class private field transformation)
    SetFunctionName = 1u << 16, // __setFunctionName (used by class fields and ECMAScript decorators)
    PropKey = 1u << 17, // __propKey (used by class fields and ECMAScript decorators)
    AddDisposableResourceAndDisposeResources = 1u << 18, // __addDisposableResource and __disposeResources (used by ESNext transformations)
    RewriteRelativeImportExtension = 1u << 19, // __rewriteRelativeImportExtension (used by --rewriteRelativeImportExtensions)
    ESDecorateAndRunInitializers = Decorate, // __esDecorate and __runInitializers (used by ECMAScript decorators transformation)
    FirstEmitHelper = Rest,
    LastEmitHelper = RewriteRelativeImportExtension,
    ForAwaitOfIncludes = AsyncValues,
    AsyncGeneratorIncludes = Await | AsyncGenerator,
    AsyncDelegatorIncludes = Await | AsyncDelegator | AsyncValues,
}


public static partial class CheckerUtil
{
    internal const string externalHelpersModuleNameText = "tslib";
}

// Ids: TypeId and SignatureId are the global aliases in Checker/Ids.cs.

// Links for referenced symbols

/// <summary>Go: the <c>*ast.Symbol</c> values of the store mergedSymbols.</summary>
public partial struct MergedSymbolLinks
{
    internal Symbol target;
}

public partial struct SymbolReferenceLinks
{
    internal SymbolFlags referenceKinds; // Flags for the meanings of the symbol that were referenced
}


// Links for value symbols

public partial struct ValueSymbolLinks
{
    internal Type resolvedType; // Type of value symbol
    internal Symbol target;
    internal TypeMapper mapper;
    internal valueSymbolExtra extra;

    internal Type getWriteType()
    {
        if (extra == null)
        {
            return null;
        }
        return extra.writeType;
    }

    internal Type getNameType()
    {
        if (extra == null)
        {
            return null;
        }
        return extra.nameType;
    }

    internal Type getContainingType()
    {
        if (extra == null)
        {
            return null;
        }
        return extra.containingType;
    }

    internal void setWriteType(Checker c, Type typ)
    {
        if (extra == null)
        {
            if (typ == null)
            {
                return;
            }
            extra = c.valueSymbolExtraArena.New();
        }
        extra.writeType = typ;
    }

    internal void setNameType(Checker c, Type typ)
    {
        if (extra == null)
        {
            if (typ == null)
            {
                return;
            }
            extra = c.valueSymbolExtraArena.New();
        }
        extra.nameType = typ;
    }

    internal void setContainingType(Checker c, Type typ)
    {
        if (extra == null)
        {
            if (typ == null)
            {
                return;
            }
            extra = c.valueSymbolExtraArena.New();
        }
        extra.containingType = typ;
    }
}

internal sealed partial class valueSymbolExtra
{
    internal Type writeType;
    internal Type nameType;
    internal Type containingType; // Mapped type for mapped type property, containing union or intersection type for synthetic property
}


// Additional links for mapped symbols

public partial struct MappedSymbolLinks
{
    internal Type keyType; // Key type for mapped type member
    internal Symbol syntheticOrigin; // For a property on a mapped or spread type, points back to the original property
}


// Additional links for deferred type symbols

public partial struct DeferredSymbolLinks
{
    internal Type parent; // Source union/intersection of a deferred type
    internal Type[] constituents; // Calculated list of constituents for a deferred type
    internal Type[] writeConstituents; // Constituents of a deferred `writeType`
}


// Links for alias symbols

public partial struct AliasSymbolLinks
{
    internal Symbol immediateTarget; // Immediate target of an alias. May be another alias. Do not access directly, use `checker.getImmediateAliasedSymbol` instead.
    internal Symbol aliasTarget; // Resolved (non-alias) target of an alias
    internal bool referenced; // True if alias symbol has been referenced as a value that can be emitted
    internal Node typeOnlyDeclaration; // First resolved alias declaration that makes the symbol only usable in type constructs
}


// Links for module symbols

public partial struct ModuleSymbolLinks
{
    internal SymbolTable resolvedExports; // Resolved exports of module or combined early- and late-bound static members of a class.
    internal Dictionary<string, Node> typeOnlyExportStarMap; // Set on a module symbol when some of its exports were resolved through a 'export type * from "mod"' declaration
    internal bool exportsChecked;
}

public partial struct ReverseMappedSymbolLinks
{
    internal Type propertyType;
    internal Type mappedType; // References a mapped type
    internal Type constraintType; // References an index type
}


// Links for late-bound symbols

public partial struct LateBoundLinks
{
    internal Symbol lateSymbol;
}


// Links for export type symbols

public partial struct ExportTypeLinks
{
    internal Symbol target; // Target symbol
    internal Node originatingImport; // Import declaration which produced the symbol, present if the symbol is marked as uncallable but had call signatures in `resolveESModuleSymbol`
}


// Links for type aliases

public partial struct TypeAliasLinks
{
    internal Type declaredType;
    internal Type[] typeParameters; // Type parameters of type alias (undefined if non-generic)
    internal CacheHashMap<Type> instantiations; // Instantiations of generic type alias (undefined if non-generic)
    internal bool isConstructorDeclaredProperty;
}


// Links for declared types (type parameters, class types, interface types, enums)

public partial struct DeclaredTypeLinks
{
    internal Type declaredType;
    internal bool interfaceChecked;
    internal bool indexSignaturesChecked;
    internal bool typeParametersChecked;
    internal bool enumChecked;
}


// Links for switch clauses

public enum ExhaustiveState : byte
{
    Unknown = 0, // Exhaustive state not computed
    Computing = 1, // Exhaustive state computation in progress
    False = 2, // Switch statement is not exhaustive
    True = 3, // Switch statement is exhaustive
}

public partial struct SwitchStatementLinks
{
    internal ExhaustiveState exhaustiveState; // Switch statement exhaustiveness
    internal bool switchTypesComputed;
    internal bool witnessesComputed;
    internal Type[] switchTypes;
    internal string[] witnesses;
}

public partial struct ArrayLiteralLinks
{
    internal bool indicesComputed;
    internal int firstSpreadIndex; // Index of first spread expression (or -1 if none)
    internal int lastSpreadIndex; // Index of last spread expression (or -1 if none)
}


// Links for late-binding containers

public enum MembersOrExportsResolutionKind : int
{
    ResolvedExports = 0,
    ResolvedMembers = 1,
}


/// <summary>Go: <c>type MembersAndExportsLinks [2]ast.SymbolTable</c> (indexed by MembersOrExportsResolutionKind).</summary>
public partial struct MembersAndExportsLinks
{
    private SymbolTable resolvedExports;
    private SymbolTable resolvedMembers;

    [UnscopedRef]
    internal ref SymbolTable this[MembersOrExportsResolutionKind kind] =>
        ref kind == MembersOrExportsResolutionKind.ResolvedExports ? ref resolvedExports : ref resolvedMembers;
}

// Links for synthetic spread properties

public partial struct SpreadLinks
{
    internal Symbol leftSpread; // Left source for synthetic spread property
    internal Symbol rightSpread; // Right source for synthetic spread property
}


// Links for variances of type aliases and interface types

public partial struct VarianceLinks
{
    internal VarianceFlags[] variances;
}

[Flags]
public enum VarianceFlags : uint
{
    Invariant = 0u, // Neither covariant nor contravariant
    Covariant = (1u << 0), // Covariant
    Contravariant = (1u << 1), // Contravariant
    Bivariant = Covariant | Contravariant, // Both covariant and contravariant
    Independent = (1u << 2), // Unwitnessed type parameter
    VarianceMask = Invariant | Covariant | Contravariant | Independent, // Mask containing all measured variances without the unmeasurable flag
    Unmeasurable = (1u << 3), // Variance result is unusable - relationship relies on structural comparisons which are not reflected in generic relationships
    Unreliable = (1u << 4), // Variance result is unreliable - checking may produce false negatives, but not false positives
    AllowsStructuralFallback = Unmeasurable | Unreliable,
}

public partial struct MarkedAssignmentSymbolLinks
{
    internal int lastAssignmentPos;
    internal bool hasDefiniteAssignment; // Symbol is definitely assigned somewhere
}

internal partial record struct accessibleChainCacheKey
{
    internal bool useOnlyExternalAliasing;
    internal Node location;
    internal SymbolFlags meaning;
}

public partial struct ContainingSymbolLinks
{
    internal Dictionary<NodeId, Symbol[]> extendedContainersByFile; // Symbols of nodes which which logically contain this one, cached by file the request is made within
    internal StrongBox<Symbol[]> extendedContainers; // Containers (other than the parent) which this symbol is aliased in
    internal Dictionary<accessibleChainCacheKey, Symbol[]> accessibleChainCache;
}

[Flags]
public enum AccessFlags : uint
{
    None = 0u,
    IncludeUndefined = (1u << 0),
    NoIndexSignatures = (1u << 1),
    Writing = (1u << 2),
    CacheSymbol = (1u << 3),
    AllowMissing = (1u << 4),
    ExpressionPosition = (1u << 5),
    ReportDeprecated = (1u << 6),
    SuppressNoImplicitAnyError = (1u << 7),
    Contextual = (1u << 8),
    Persistent = IncludeUndefined,
}

[Flags]
public enum NodeCheckFlags : uint
{
    None = 0u,
    TypeChecked = (1u << 0), // Node has been type checked
    ContextChecked = (1u << 6), // Contextual types have been assigned
    EnumValuesComputed = (1u << 10), // Values for enum members have been computed, and any errors have been reported for them.
    AssignmentsMarked = (1u << 17), // Parameter assignments have been marked
    ContainsClassWithPrivateIdentifiers = (1u << 20), // Marked on all block-scoped containers containing a class with private identifiers.
    ContainsSuperPropertyInStaticInitializer = (1u << 21), // Marked on all block-scoped containers containing a static initializer with 'super.x' or 'super[x]'.
    InCheckIdentifier = (1u << 22),
    InitializerIsUndefined = (1u << 24),
    InitializerIsUndefinedComputed = (1u << 25),
}


// Common links

public partial struct NodeLinks
{
    internal NodeCheckFlags flags; // Set of flags specific to Node
    internal Tristate declarationRequiresScopeChange; // Set by `useOuterVariableScopeInParameter` in checker when downlevel emit would change the name resolution scope inside of a parameter.
    internal bool hasReportedStatementInAmbientContext; // Cache boolean if we report statements in ambient context
}

public partial struct SymbolNodeLinks
{
    internal Symbol resolvedSymbol; // Resolved symbol associated with node
}


// C#-only: a type that was found once can be replaced by another, if it was asked for again while it was being resolved: the call
// inside stores what it found, and then the one outside does. That happens rarely, and is counted here for what is derived from such
// types and kept (see getTypeOfBranch), for all checkers together.
internal static class ReplacedTypes
{
    private static int count;

    internal static int Count => System.Threading.Volatile.Read(ref count);

    internal static void Set(ref Type field, Type value)
    {
        if (field != null && field != value)
        {
            System.Threading.Interlocked.Increment(ref count);
        }
        field = value;
    }
}

// C#-only: a type that is as good as a new call of getTypeFromTypeNode, see Checker.getTypeOfBranch
internal struct keptType
{
    internal Type type;
    internal int replacedTypes; // ReplacedTypes.Count
    internal bool isSettled;

    internal readonly bool isValid() => isSettled && replacedTypes == ReplacedTypes.Count;
}

public partial struct TypeNodeLinks
{
    // Resolved type associated with node
    internal Type resolvedType
    {
        readonly get => _resolvedType;
        set => ReplacedTypes.Set(ref _resolvedType, value);
    }
    private Type _resolvedType;

    internal StrongBox<Type[]> outerTypeParameters; // Outer type parameters of anonymous object type

    internal Type[] getOuterTypeParameters()
    {
        if (outerTypeParameters == null)
        {
            return null;
        }
        return outerTypeParameters.Value;
    }

    internal void setOuterTypeParameters(Checker c, Type[] types)
    {
        if (types == null)
        {
            outerTypeParameters = null;
            return;
        }
        if (outerTypeParameters == null)
        {
            outerTypeParameters = c.outerTypeParameterListArena.New();
        }
        outerTypeParameters.Value = types;
    }
}

public partial struct ComputedNameNodeLinks
{
    internal Tristate hasName; // If the node has a computable name
    internal string name; // Resolved name associated with the type of the node
}


// Links for enum members

public partial struct EnumMemberLinks
{
    internal Result value; // Constant value of enum member
}


// Links for assertion expressions

public partial struct AssertionLinks
{
    internal Type exprType; // Assertion expression type
}


// SourceFile links

public sealed partial class SourceFileLinks
{
    internal bool typeChecked;
    internal bool unusedChecked;
    internal Symbol externalHelpersModule;
    internal ExternalEmitHelpers requestedExternalEmitHelpers;
    internal OrderedSet<Node> deferredNodes = new();
    internal List<Node> identifierCheckNodes; // Go: appended slice
    internal string localJsxNamespace;
    internal string localJsxFragmentNamespace;
    internal Node localJsxFactory;
    internal Node localJsxFragmentFactory;
    internal Type jsxFragmentType;
}


// Signature specific links

public partial struct SignatureLinks
{
    internal Signature resolvedSignature; // Cached signature of signature node or call expression
    internal Signature effectsSignature; // Signature with possible control flow effects
    internal Signature decoratorSignature; // Signature for decorator as if invoked by the runtime
}


// Note that for types of different kinds, the numeric values of TypeFlags determine the order
// computed by the CompareTypes function and therefore the order of constituent types in union types.
// Since union type processing often bails out early when a result is known, it is important to order
// TypeFlags in increasing order of potential type complexity. In particular, indexed access and
// conditional types should sort last as those types are potentially recursive and possibly infinite.

[Flags]
public enum TypeFlags : uint
{
    None = 0u,
    Any = (1u << 0),
    Unknown = (1u << 1),
    Undefined = (1u << 2),
    Null = (1u << 3),
    Void = (1u << 4),
    String = (1u << 5),
    Number = (1u << 6),
    BigInt = (1u << 7),
    Boolean = (1u << 8),
    ESSymbol = (1u << 9), // Type of symbol primitive introduced in ES6
    StringLiteral = (1u << 10),
    NumberLiteral = (1u << 11),
    BigIntLiteral = (1u << 12),
    BooleanLiteral = (1u << 13),
    UniqueESSymbol = (1u << 14), // unique symbol
    EnumLiteral = (1u << 15), // Always combined with StringLiteral, NumberLiteral, or Union
    Enum = (1u << 16), // Numeric computed enum member value (must be right after EnumLiteral, see getSortOrderFlags)
    NonPrimitive = (1u << 17), // intrinsic object type
    Never = (1u << 18), // Never type
    TypeParameter = (1u << 19), // Type parameter
    Object = (1u << 20), // Object type
    Index = (1u << 21), // keyof T
    TemplateLiteral = (1u << 22), // Template literal type
    StringMapping = (1u << 23), // Uppercase/Lowercase type
    Substitution = (1u << 24), // Type parameter substitution
    IndexedAccess = (1u << 25), // T[K]
    Conditional = (1u << 26), // T extends U ? X : Y
    Union = (1u << 27), // Union (T | U)
    Intersection = (1u << 28), // Intersection (T & U)
    Reserved1 = (1u << 29), // Used by union/intersection type construction
    Reserved2 = (1u << 30), // Used by union/intersection type construction
    Reserved3 = (1u << 31),
    AnyOrUnknown = Any | Unknown,
    Nullable = Undefined | Null,
    Literal = StringLiteral | NumberLiteral | BigIntLiteral | BooleanLiteral,
    Unit = Enum | Literal | UniqueESSymbol | Nullable,
    Freshable = Enum | Literal,
    StringOrNumberLiteral = StringLiteral | NumberLiteral,
    StringOrNumberLiteralOrUnique = StringLiteral | NumberLiteral | UniqueESSymbol,
    DefinitelyFalsy = StringLiteral | NumberLiteral | BigIntLiteral | BooleanLiteral | Void | Undefined | Null,
    PossiblyFalsy = DefinitelyFalsy | String | Number | BigInt | Boolean,
    Intrinsic = Any | Unknown | String | Number | BigInt | ESSymbol | Void | Undefined | Null | Never | NonPrimitive,
    StringLike = String | StringLiteral | TemplateLiteral | StringMapping,
    NumberLike = Number | NumberLiteral | Enum,
    BigIntLike = BigInt | BigIntLiteral,
    BooleanLike = Boolean | BooleanLiteral,
    EnumLike = Enum | EnumLiteral,
    ESSymbolLike = ESSymbol | UniqueESSymbol,
    VoidLike = Void | Undefined,
    Primitive = StringLike | NumberLike | BigIntLike | BooleanLike | EnumLike | ESSymbolLike | VoidLike | Null,
    DefinitelyNonNullable = StringLike | NumberLike | BigIntLike | BooleanLike | EnumLike | ESSymbolLike | Object | NonPrimitive,
    DisjointDomains = NonPrimitive | StringLike | NumberLike | BigIntLike | BooleanLike | ESSymbolLike | VoidLike | Null,
    UnionOrIntersection = Union | Intersection,
    StructuredType = Object | Union | Intersection,
    TypeVariable = TypeParameter | IndexedAccess,
    InstantiableNonPrimitive = TypeVariable | Conditional | Substitution,
    InstantiablePrimitive = Index | TemplateLiteral | StringMapping,
    Instantiable = InstantiableNonPrimitive | InstantiablePrimitive,
    StructuredOrInstantiable = StructuredType | Instantiable,
    ObjectFlagsType = Any | Nullable | Never | Object | Union | Intersection,
    Simplifiable = IndexedAccess | Conditional | Index,
    Singleton = Any | Unknown | String | Number | Boolean | BigInt | ESSymbol | Void | Undefined | Null | Never | NonPrimitive,
    Narrowable = Any | Unknown | StructuredOrInstantiable | StringLike | NumberLike | BigIntLike | BooleanLike | ESSymbol | UniqueESSymbol | NonPrimitive,
    IncludesMask = Any | Unknown | Primitive | Never | Object | Union | Intersection | NonPrimitive | TemplateLiteral | StringMapping,
    IncludesMissingType = TypeParameter,
    IncludesNonWideningType = Index,
    IncludesWildcard = IndexedAccess,
    IncludesEmptyObject = Conditional,
    IncludesInstantiable = Substitution,
    IncludesConstrainedTypeVariable = Reserved1,
    IncludesError = Reserved2,
    NotPrimitiveUnion = Any | Unknown | Void | Never | Object | Intersection | IncludesInstantiable,
}


public static partial class CheckerUtil
{
    internal static readonly (TypeFlags flag, string name)[] typeFlagNames =
    [
        (TypeFlags.Any, "Any"),
        (TypeFlags.Unknown, "Unknown"),
        (TypeFlags.Undefined, "Undefined"),
        (TypeFlags.Null, "Null"),
        (TypeFlags.Void, "Void"),
        (TypeFlags.String, "String"),
        (TypeFlags.Number, "Number"),
        (TypeFlags.BigInt, "BigInt"),
        (TypeFlags.Boolean, "Boolean"),
        (TypeFlags.ESSymbol, "ESSymbol"),
        (TypeFlags.StringLiteral, "StringLiteral"),
        (TypeFlags.NumberLiteral, "NumberLiteral"),
        (TypeFlags.BigIntLiteral, "BigIntLiteral"),
        (TypeFlags.BooleanLiteral, "BooleanLiteral"),
        (TypeFlags.UniqueESSymbol, "UniqueESSymbol"),
        (TypeFlags.EnumLiteral, "EnumLiteral"),
        (TypeFlags.Enum, "Enum"),
        (TypeFlags.NonPrimitive, "NonPrimitive"),
        (TypeFlags.Never, "Never"),
        (TypeFlags.TypeParameter, "TypeParameter"),
        (TypeFlags.Object, "Object"),
        (TypeFlags.Index, "Index"),
        (TypeFlags.TemplateLiteral, "TemplateLiteral"),
        (TypeFlags.StringMapping, "StringMapping"),
        (TypeFlags.Substitution, "Substitution"),
        (TypeFlags.IndexedAccess, "IndexedAccess"),
        (TypeFlags.Conditional, "Conditional"),
        (TypeFlags.Union, "Union"),
        (TypeFlags.Intersection, "Intersection"),
    ];

    /// <summary>FormatTypeFlags returns the individual flag names as a slice of strings.</summary>
    public static string[] FormatTypeFlags(TypeFlags flags)
    {
        var result = new List<string>(System.Numerics.BitOperations.PopCount((uint)flags));
        foreach (var fn in typeFlagNames)
        {
            if ((flags & fn.flag) != 0)
            {
                result.Add(fn.name);
            }
        }
        if (result.Count == 0)
        {
            result.Add("None");
        }
        return result.ToArray();
    }

    /// <summary>String returns a pipe-separated string of flag names.</summary>
    public static string String(this TypeFlags f) => string.Join("|", FormatTypeFlags(f));

    public static string String(this VarianceFlags v)
    {
        var variance = v & VarianceFlags.VarianceMask;
        string result;
        switch (variance)
        {
            case VarianceFlags.Invariant:
                result = "in out";
                break;
            case VarianceFlags.Bivariant:
                result = "[bivariant]";
                break;
            case VarianceFlags.Contravariant:
                result = "in";
                break;
            case VarianceFlags.Covariant:
                result = "out";
                break;
            case VarianceFlags.Independent:
                result = "[independent]";
                break;
            default:
                result = "";
                break;
        }
        if ((v & VarianceFlags.Unmeasurable) != 0)
        {
            result += " (unmeasurable)";
        }
        else if ((v & VarianceFlags.Unreliable) != 0)
        {
            result += " (unreliable)";
        }
        return result;
    }
}

// Types included in TypeFlags.ObjectFlagsType have an objectFlags property. Some ObjectFlags
// are specific to certain types and reuse the same bit position. Those ObjectFlags require a check
// for a certain TypeFlags value to determine their meaning.
[Flags]
public enum ObjectFlags : uint
{
    None = 0u,
    Class = (1u << 0), // Class
    Interface = (1u << 1), // Interface
    Reference = (1u << 2), // Generic type reference
    Tuple = (1u << 3), // Synthesized generic tuple type
    Anonymous = (1u << 4), // Anonymous
    Mapped = (1u << 5), // Mapped
    Instantiated = (1u << 6), // Instantiated anonymous or mapped type
    ObjectLiteral = (1u << 7), // Originates in an object literal
    EvolvingArray = (1u << 8), // Evolving array type
    ObjectLiteralPatternWithComputedProperties = (1u << 9), // Object literal pattern with computed properties
    ReverseMapped = (1u << 10), // Object contains a property from a reverse-mapped type
    JsxAttributes = (1u << 11), // Jsx attributes type
    JSLiteral = (1u << 12), // Object type declared in JS - disables errors on read/write of nonexisting members
    FreshLiteral = (1u << 13), // Fresh object literal
    ArrayLiteral = (1u << 14), // Originates in an array literal
    PrimitiveUnion = (1u << 15), // Union of only primitive types
    ContainsWideningType = (1u << 16), // Type is or contains undefined or null widening type
    ContainsObjectOrArrayLiteral = (1u << 17), // Type is or contains object literal type
    NonInferrableType = (1u << 18), // Type is or contains anyFunctionType or silentNeverType
    CouldContainTypeVariablesComputed = (1u << 19), // CouldContainTypeVariables flag has been computed
    CouldContainTypeVariables = (1u << 20), // Type could contain a type variable
    MembersResolved = (1u << 21), // Members have been resolved
    ClassOrInterface = Class | Interface,
    RequiresWidening = ContainsWideningType | ContainsObjectOrArrayLiteral,
    PropagatingFlags = ContainsWideningType | ContainsObjectOrArrayLiteral | NonInferrableType,
    InstantiatedMapped = Mapped | Instantiated,
    ObjectTypeKindMask = ClassOrInterface | Reference | Tuple | Anonymous | Mapped | ReverseMapped | EvolvingArray | InstantiationExpressionType | SingleSignatureType,
    ContainsSpread = (1u << 22), // Object literal contains spread operation
    ObjectRestType = (1u << 23), // Originates in object rest declaration
    InstantiationExpressionType = (1u << 24), // Originates in instantiation expression
    SingleSignatureType = (1u << 25), // A single signature type extracted from a potentially broader type
    IsClassInstanceClone = (1u << 26), // Type is a clone of a class instance type
    IdenticalBaseTypeCalculated = (1u << 27), // has had `getSingleBaseForNonAugmentingSubtype` invoked on it already
    IdenticalBaseTypeExists = (1u << 28), // has a defined cachedEquivalentBaseType member
    FromTypeNode = (1u << 29), // Originates in resolution of AST type node
    IsGenericTypeComputed = (1u << 22), // IsGenericObjectType flag has been computed
    IsGenericObjectType = (1u << 23), // Union or intersection contains generic object type
    IsGenericIndexType = (1u << 24), // Union or intersection contains generic index type
    IsGenericType = IsGenericObjectType | IsGenericIndexType,
    ContainsIntersections = (1u << 25), // Union contains intersections
    IsUnknownLikeUnionComputed = (1u << 26), // IsUnknownLikeUnion flag has been computed
    IsUnknownLikeUnion = (1u << 27), // Union of null, undefined, and empty object type
    IsUniformEnumComputed = (1u << 28), // IsUniformEnum flag has been computed
    IsUniformEnum = (1u << 29), // Union contains uniform literal types
    IsNeverIntersectionComputed = (1u << 25), // IsNeverLike flag has been computed
    IsNeverIntersection = (1u << 26), // Intersection reduces to never
    IsConstrainedTypeVariable = (1u << 27), // T & C, where T's constraint and C are primitives, object, or {}
}


// TypeAlias

public sealed partial class TypeAlias
{
    internal Symbol symbol;
    internal Type[] typeArguments;
}

public static partial class CheckerUtil
{
    // Go methods on a nil-able *TypeAlias.
    public static Symbol Symbol(this TypeAlias a)
    {
        if (a == null)
        {
            return null;
        }
        return a.symbol;
    }

    public static Type[] TypeArguments(this TypeAlias a)
    {
        if (a == null)
        {
            return null;
        }
        return a.typeArguments;
    }
}

// Type

// The concrete kind is separate from mutable semantic flags. All concrete types
// embed Type at offset zero, so a tag replaces the self-referential interface.
// The ordering groups types by their embedded bases for the base casts below.
internal enum typeKind : byte
{
    Intrinsic = 1,
    Literal = 2,
    UniqueESSymbol = 3,
    TypeParameter = 4,
    Index = 5,
    IndexedAccess = 6,
    TemplateLiteral = 7,
    StringMapping = 8,
    Substitution = 9,
    Conditional = 10,
    Object = 11,
    TypeReference = 12,
    Interface = 13,
    Tuple = 14,
    InstantiationExpression = 15,
    Mapped = 16,
    ReverseMapped = 17,
    EvolvingArray = 18,
    Union = 19,
    Intersection = 20,
}


public partial class Type
{
    internal TypeFlags flags;
    internal ObjectFlags objectFlags;
    internal TypeId id;
    internal typeKind kind;

    // C#-only: isThisType and isDistributed of TypeParameter. Beside kind they take the padding that every type has anyway.
    private protected bool typeParameterIsThisType;
    private protected bool typeParameterIsDistributed;

    internal Symbol symbol;
    internal TypeAlias alias;
    internal Checker checker;

    public TypeId Id() => id;

    public TypeFlags Flags() => flags;

    public ObjectFlags ObjectFlags() => objectFlags;

    // Casts for concrete struct types

    public IntrinsicType AsIntrinsicType() => castType<IntrinsicType>(this, typeKind.Intrinsic);

    public LiteralType AsLiteralType() => castType<LiteralType>(this, typeKind.Literal);

    public UniqueESSymbolType AsUniqueESSymbolType() => castType<UniqueESSymbolType>(this, typeKind.UniqueESSymbol);

    public TupleType AsTupleType() => castType<TupleType>(this, typeKind.Tuple);

    public InstantiationExpressionType AsInstantiationExpressionType() =>
        castType<InstantiationExpressionType>(this, typeKind.InstantiationExpression);

    public MappedType AsMappedType() => castType<MappedType>(this, typeKind.Mapped);

    public ReverseMappedType AsReverseMappedType() => castType<ReverseMappedType>(this, typeKind.ReverseMapped);

    public EvolvingArrayType AsEvolvingArrayType() => castType<EvolvingArrayType>(this, typeKind.EvolvingArray);

    public TypeParameter AsTypeParameter() => castType<TypeParameter>(this, typeKind.TypeParameter);

    public UnionType AsUnionType() => castType<UnionType>(this, typeKind.Union);

    public IntersectionType AsIntersectionType() => castType<IntersectionType>(this, typeKind.Intersection);

    public IndexType AsIndexType() => castType<IndexType>(this, typeKind.Index);

    public IndexedAccessType AsIndexedAccessType() => castType<IndexedAccessType>(this, typeKind.IndexedAccess);

    public TemplateLiteralType AsTemplateLiteralType() => castType<TemplateLiteralType>(this, typeKind.TemplateLiteral);

    public StringMappingType AsStringMappingType() => castType<StringMappingType>(this, typeKind.StringMapping);

    public SubstitutionType AsSubstitutionType() => castType<SubstitutionType>(this, typeKind.Substitution);

    public ConditionalType AsConditionalType() => castType<ConditionalType>(this, typeKind.Conditional);

    // Casts for embedded struct types

    public ConstrainedType AsConstrainedType()
    {
        if (kind >= typeKind.TypeParameter && kind <= typeKind.Intersection)
        {
            // SAFETY: Types of these kinds are classes derived from ConstrainedType.
            return Unsafe.As<ConstrainedType>(this);
        }
        return null;
    }

    public StructuredType AsStructuredType()
    {
        if (kind >= typeKind.Object && kind <= typeKind.Intersection)
        {
            // SAFETY: Types of these kinds are classes derived from StructuredType.
            return Unsafe.As<StructuredType>(this);
        }
        return null;
    }

    public ObjectType AsObjectType()
    {
        if (kind >= typeKind.Object && kind <= typeKind.EvolvingArray)
        {
            // SAFETY: Types of these kinds are classes derived from ObjectType.
            return Unsafe.As<ObjectType>(this);
        }
        return null;
    }

    public TypeReference AsTypeReference()
    {
        if (kind >= typeKind.TypeReference && kind <= typeKind.Tuple)
        {
            // SAFETY: Types of these kinds are classes derived from TypeReference.
            return Unsafe.As<TypeReference>(this);
        }
        return null;
    }

    public InterfaceType AsInterfaceType()
    {
        if (kind >= typeKind.Interface && kind <= typeKind.Tuple)
        {
            // SAFETY: Types of these kinds are classes derived from InterfaceType.
            return Unsafe.As<InterfaceType>(this);
        }
        return null;
    }

    public UnionOrIntersectionType AsUnionOrIntersectionType()
    {
        if (kind >= typeKind.Union && kind <= typeKind.Intersection)
        {
            // SAFETY: Types of these kinds are classes derived from UnionOrIntersectionType.
            return Unsafe.As<UnionOrIntersectionType>(this);
        }
        return null;
    }

    public Type[] Distributed()
    {
        if ((flags & TypeFlags.Union) != 0)
        {
            return AsUnionType().types;
        }
        if ((flags & TypeFlags.Never) != 0)
        {
            return null;
        }
        return [this];
    }

    // Common accessors

    public Type Target()
    {
        if ((flags & TypeFlags.Object) != 0)
        {
            return AsObjectType().target;
        }
        if ((flags & TypeFlags.TypeParameter) != 0)
        {
            return AsTypeParameter().target;
        }
        if ((flags & TypeFlags.Index) != 0)
        {
            return AsIndexType().target;
        }
        if ((flags & TypeFlags.StringMapping) != 0)
        {
            return AsStringMappingType().target;
        }
        if ((flags & TypeFlags.Object) != 0 && (objectFlags & Checking.ObjectFlags.Mapped) != 0)
        {
            return AsMappedType().target;
        }
        throw new InvalidOperationException("Unhandled case in Type.Target");
    }

    public TypeMapper Mapper()
    {
        if ((flags & TypeFlags.Object) != 0)
        {
            return AsObjectType().mapper;
        }
        if ((flags & TypeFlags.TypeParameter) != 0)
        {
            return AsTypeParameter().mapper;
        }
        if ((flags & TypeFlags.Conditional) != 0)
        {
            return AsConditionalType().mapper;
        }
        throw new InvalidOperationException("Unhandled case in Type.Mapper");
    }

    public Type[] Types()
    {
        if ((flags & TypeFlags.UnionOrIntersection) != 0)
        {
            return AsUnionOrIntersectionType().types;
        }
        if ((flags & TypeFlags.TemplateLiteral) != 0)
        {
            return AsTemplateLiteralType().types;
        }
        throw new InvalidOperationException("Unhandled case in Type.Types");
    }

    public InterfaceType TargetInterfaceType() => AsTypeReference().target.AsInterfaceType();

    public TupleType TargetTupleType() => AsTypeReference().target.AsTupleType();

    public Symbol Symbol() => symbol;

    public TypeAlias Alias() => alias;

    public bool IsUnion() => (flags & TypeFlags.Union) != 0;

    public bool IsString() => (flags & TypeFlags.String) != 0;

    public bool IsIntersection() => (flags & TypeFlags.Intersection) != 0;

    public bool IsStringLiteral() => (flags & TypeFlags.StringLiteral) != 0;

    public bool IsNumberLiteral() => (flags & TypeFlags.NumberLiteral) != 0;

    public bool IsBigIntLiteral() => (flags & TypeFlags.BigIntLiteral) != 0;

    public bool IsEnumLiteral() => (flags & TypeFlags.EnumLiteral) != 0;

    public bool IsBooleanLike() => (flags & TypeFlags.BooleanLike) != 0;

    public bool IsStringLike() => (flags & TypeFlags.StringLike) != 0;

    public bool IsClass() => (objectFlags & Checking.ObjectFlags.Class) != 0;

    public bool IsTypeParameter() => (flags & TypeFlags.TypeParameter) != 0;

    public bool IsIndex() => (flags & TypeFlags.Index) != 0;

    public bool IsTupleType() => isTupleType(this);
}

public static partial class CheckerUtil
{
    // Inlined, with the throw out of line: the As* accessors are among the checker's most frequent calls.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static T castType<T>(Type t, typeKind kind) where T : Type
    {
        if (t.kind != kind)
        {
            throwInvalidTypeCast();
        }
        // SAFETY: Each kind is only assigned by newType to an instance of the class for that kind, and every caller
        // pairs T with its kind.
        return Unsafe.As<T>(t);
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void throwInvalidTypeCast() => throw new InvalidOperationException("Invalid type cast");
}

// TypeBase

public partial class TypeBase : Type
{
    public Type AsType() => this;

    public new ConstrainedType AsConstrainedType() => null;

    public new StructuredType AsStructuredType() => null;

    public new ObjectType AsObjectType() => null;

    public new TypeReference AsTypeReference() => null;

    public new InterfaceType AsInterfaceType() => null;

    public new UnionOrIntersectionType AsUnionOrIntersectionType() => null;
}

// IntrinsicTypeData

public sealed partial class IntrinsicType : TypeBase
{
    internal string intrinsicName;

    public string IntrinsicName() => intrinsicName;
}

// LiteralTypeData

public sealed partial class LiteralType : TypeBase
{
    internal object value; // string | jsnum.Number | bool | PseudoBigInt | nil (computed enum)
    internal Type freshType; // Fresh version of type
    internal Type regularType; // Regular version of type

    public object Value() => value;

    public Type FreshType() => freshType;

    public Type RegularType() => regularType;

    public string String() => ValueToString(value);
}

// UniqueESSymbolTypeData

public sealed partial class UniqueESSymbolType : TypeBase
{
    internal string name;

    public string Name() => name;
}

// ConstrainedType (type with computed base constraint)

public partial class ConstrainedType : TypeBase
{
    internal Type resolvedBaseConstraint;

    public new ConstrainedType AsConstrainedType() => this;
}

// StructuredType (base of all types with members)

public partial class StructuredType : ConstrainedType
{
    internal SymbolTable members;
    internal Symbol[] properties;
    internal structuredTypeExtra extra;

    public new StructuredType AsStructuredType() => this;

    public Signature[] CallSignatures()
    {
        if (extra == null)
        {
            return null;
        }
        // Go: slices.Clip(signatures[:count])
        return extra.callSignatureCount == (extra.signatures?.Length ?? 0) ? extra.signatures ?? [] : extra.signatures.AsSpan(0, extra.callSignatureCount).ToArray();
    }

    public Signature[] ConstructSignatures()
    {
        if (extra == null)
        {
            return null;
        }
        // Go: slices.Clip(signatures[count:])
        return extra.callSignatureCount == 0 ? extra.signatures ?? [] : extra.signatures.AsSpan(extra.callSignatureCount).ToArray();
    }

    internal Symbol getMember(string name)
    {
        if (members != null)
        {
            return members.Get(name);
        }
        var lazy = getLazyState();
        if (lazy == null)
        {
            return null;
        }
        var index = lazy.layout.Find(name);
        if (index < 0)
        {
            return null;
        }
        return getPropertyAt(index);
    }

    // C#-only: getMember returns null for a name that does not have all its bits in here (see SymbolTable.NameBits).
    internal uint memberNameBits()
    {
        if (members != null)
        {
            return members.NameBits;
        }
        var layout = getLazyState()?.layout;
        // The elements and the length of a tuple are not in the table.
        return layout == null ? 0 : layout.tuple != null ? uint.MaxValue : layout.members.NameBits;
    }

    internal SymbolTable getMembers()
    {
        if (members == null)
        {
            var properties = getProperties();
            if (properties != null && properties.Length != 0)
            {
                members = AstUtil.NewSymbolTableWithCapacity(properties.Length);
                foreach (var member in properties)
                {
                    members.Set(member.Name(), member);
                }
            }
        }
        return members;
    }

    internal Symbol getPropertyAt(int index)
    {
        var lazy = getLazyState();
        if (lazy == null)
        {
            return properties[index];
        }
        if (properties == null)
        {
            properties = new Symbol[lazy.layout.Len()];
        }
        var member = properties[index];
        if (member == null)
        {
            var symbol = lazy.layout.SymbolAt(index);
            var baseIndex = lazy.layout.BaseIndexAt(index);
            if (baseIndex < 0)
            {
                member = checker.instantiateSymbol(symbol, lazy.mapper);
            }
            else
            {
                member = checker.getPropertyOfType(lazy.baseTypes[baseIndex], symbol.Name());
            }
            properties[index] = member;
        }
        return member;
    }

    internal Symbol[] getProperties()
    {
        var lazy = getLazyState();
        if (lazy != null && !lazy.propertiesResolved)
        {
            var n = lazy.layout.Len();
            for (var i = 0; i < n; i++)
            {
                getPropertyAt(i);
            }
            lazy.propertiesResolved = true;
        }
        return AsStructuredType().properties;
    }

    internal bool hasProperties()
    {
        if (properties != null && properties.Length != 0)
        {
            return true;
        }
        var lazy = getLazyState();
        if (lazy == null)
        {
            return false;
        }
        return lazy.layout.Len() != 0;
    }

    internal LazyState getLazyState()
    {
        if ((objectFlags & (Checking.ObjectFlags.ClassOrInterface | Checking.ObjectFlags.Reference)) != 0)
        {
            return ((Type)this).AsTypeReference().lazy;
        }
        return null;
    }

    internal Signature[] getSignatures()
    {
        if (extra == null)
        {
            return null;
        }
        return extra.signatures;
    }

    internal IndexInfo[] getIndexInfos()
    {
        if (extra == null)
        {
            return null;
        }
        return extra.indexInfos;
    }

    internal structuredTypeExtra ensureExtra()
    {
        if (extra == null)
        {
            extra = checker.structuredTypeExtraArena.New();
        }
        return extra;
    }

    public Symbol[] Properties() => getProperties();
}

internal sealed partial class structuredTypeExtra
{
    internal Signature[] signatures; // Signatures (call + construct)
    internal int callSignatureCount; // Count of call signatures
    internal IndexInfo[] indexInfos;

    internal Type objectTypeWithoutAbstractConstructSignatures;
}

// Except for tuple type references and reverse mapped types, all object types have an associated symbol.
// Possible object type instances are listed in the following.

// InterfaceType:
// ObjectFlagsClass: Originating non-generic class type
// ObjectFlagsClass|ObjectFlagsReference: Originating generic class type
// ObjectFlagsInterface: Originating non-generic interface type
// ObjectFlagsInterface|ObjectFlagsReference: Originating generic interface type

// TupleType:
// ObjectFlagsReference|ObjectFlagsTuple: Originating generic tuple type (synthesized)

// TypeReference
// ObjectFlagsReference: Instantiated generic class, interface, or tuple type

// ObjectType:
// ObjectFlagsAnonymous: Originating anonymous object type
// ObjectFlagsAnonymous|ObjectFlagsInstantiated: Instantiated anonymous object type

// MappedType:
// ObjectFlagsMapped: Originating mapped type
// ObjectFlagsMapped|ObjectFlagsInstantiated: Instantiated mapped type

// InstantiationExpressionType:
// ObjectFlagsAnonymous|ObjectFlagsInstantiationExpression: Originating instantiation expression type
// ObjectFlagsAnonymous|ObjectFlagsInstantiated|ObjectFlagsInstantiationExpression: Instantiated instantiation expression type

// ReverseMappedType:
// ObjectFlagsAnonymous|ObjectFlagsReverseMapped: Reverse mapped type

// EvolvingArrayType:
// ObjectFlagsEvolvingArray: Evolving array type

public partial class ObjectType : StructuredType
{
    internal Type target; // Target of instantiated type
    internal TypeMapper mapper; // Type mapper for instantiated type
    internal CacheHashMap<Type> instantiations; // Map of type instantiations

    public new ObjectType AsObjectType() => this;
}

// TypeReference (instantiation of an InterfaceType)

public partial class TypeReference : ObjectType
{
    internal Node node; // TypeReferenceNode | ArrayTypeNode | TupleTypeNode when deferred, else nil
    internal Type[] resolvedTypeArguments;
    internal LazyState lazy; // Resolved member layout and instantiation state

    public new TypeReference AsTypeReference() => this;
}

public sealed partial class LazyState
{
    internal MemberLayout layout;
    internal TypeMapper mapper;
    internal Type[] baseTypes;
    internal bool propertiesResolved;
}

public sealed partial class MemberLayout
{
    internal uint id; // Unique identifier for the member layout
    internal SymbolTable members; // MemberInfos keyed by property name
    internal int[] baseIndices; // Indices of base types for each member (-1 if locally declared)
    internal Symbol[] layoutProperties; // Lazily created list of layout properties (the symbols in members)

    // C#-only: the layout of a tuple type. Before members come its elements (TupleType.getElementProperty) and "length", and members, all
    // from the base type, are shared by all tuples. baseIndices is null.
    internal TupleType tuple;

    internal int Len() => tuple == null ? members.Len() : tuple.fixedLength + 1 + members.Len();

    internal int Find(string name)
    {
        if (tuple == null)
        {
            return members.Find(name);
        }
        var index = tuple.findDeclaredMember(name);
        if (index < 0)
        {
            index = members.Find(name);
            index = index < 0 ? index : tuple.fixedLength + 1 + index;
        }
        return index;
    }

    internal Symbol SymbolAt(int index)
    {
        if (tuple == null)
        {
            return members.SymbolAt(index);
        }
        return index <= tuple.fixedLength ? tuple.getDeclaredMemberAt(index) : members.SymbolAt(index - tuple.fixedLength - 1);
    }

    internal int BaseIndexAt(int index)
    {
        if (tuple == null)
        {
            return baseIndices[index];
        }
        return index <= tuple.fixedLength ? -1 : 0;
    }
}

// InterfaceType (when generic, serves as reference to instantiation of itself)

public partial class InterfaceType : TypeReference
{
    internal Type[] allTypeParameters; // Type parameters (outer + local + thisType)
    internal int outerTypeParameterCount; // Count of outer type parameters
    internal Type thisType; // The "this" type (nil if none)
    internal bool baseTypesResolved;
    internal bool declaredMembersResolved;
    internal Type resolvedBaseConstructorType;
    internal Type[] resolvedBaseTypes;
    internal SymbolTable declaredMembers; // Declared members
    internal Signature[] declaredCallSignatures; // Declared call signatures
    internal Signature[] declaredConstructSignatures; // Declared construct signatures
    internal IndexInfo[] declaredIndexInfos; // Declared index signatures

    public new InterfaceType AsInterfaceType() => this;

    public Type[] OuterTypeParameters()
    {
        if (allTypeParameters == null || allTypeParameters.Length == 0)
        {
            return null;
        }
        return allTypeParameters.AsSpan(0, outerTypeParameterCount).ToArray();
    }

    public Type[] LocalTypeParameters()
    {
        if (outerTypeParameterCount == 0)
        {
            return TypeParameters();
        }
        if (allTypeParameters == null || allTypeParameters.Length == 0)
        {
            return null;
        }
        return allTypeParameters.AsSpan(outerTypeParameterCount, allTypeParameters.Length - 1 - outerTypeParameterCount).ToArray();
    }

    public Type[] TypeParameters()
    {
        // C#-only: a generic type refers to itself with its own type parameters, so the list that Go takes a slice for is there already.
        if (target == this && resolvedTypeArguments != null)
        {
            return resolvedTypeArguments;
        }
        if (allTypeParameters == null || allTypeParameters.Length == 0)
        {
            return null;
        }
        return allTypeParameters.AsSpan(0, allTypeParameters.Length - 1).ToArray();
    }

    public Type ThisType() => thisType;
}

// TupleType

[Flags]
public enum ElementFlags : uint
{
    None = 0u,
    Required = (1u << 0), // T
    Optional = (1u << 1), // T?
    Rest = (1u << 2), // ...T[]
    Variadic = (1u << 3), // ...T
    Fixed = Required | Optional,
    Variable = Rest | Variadic,
    NonRequired = Optional | Rest | Variadic,
    NonRest = Required | Optional | Variadic,
}


public struct TupleElementInfo
{
    internal ElementFlags flags;
    internal Node labeledDeclaration; // NamedTupleMember | ParameterDeclaration | nil

    public readonly ElementFlags TupleElementFlags() => flags;

    public readonly Node LabeledDeclaration() => labeledDeclaration;
}

public sealed partial class TupleType : InterfaceType
{
    internal TupleElementInfo[] elementInfos;
    internal int minLength; // Number of required or variadic elements
    internal int fixedLength; // Number of initial required or optional elements
    internal ElementFlags combinedFlags;
    internal bool @readonly;

    // C#-only: the properties "0", "1", ... of the first fixedLength elements, where somebody has asked for them. Go makes them all with the
    // type, in declaredMembers. They have been counted in SymbolCount, but have no other effect until then.
    private Symbol[] elementProperties;

    private Symbol getElementProperty(int index)
    {
        elementProperties ??= new Symbol[fixedLength];
        return elementProperties[index] ??= checker.newTupleElementProperty(this, index);
    }

    /// <summary>The declared member at this index: the elements, and then "length".</summary>
    internal Symbol getDeclaredMemberAt(int index) => index < fixedLength ? getElementProperty(index) : declaredMembers.SymbolAt(0);

    /// <summary>The index of the declared member with this name, or -1.</summary>
    internal int findDeclaredMember(string name)
    {
        if (name == "length")
        {
            return fixedLength;
        }
        var index = parseElementName(name);
        return index < fixedLength ? index : -1;
    }

    /// <summary>The number that this name stands for if it is the name of an element (no sign, no zeros before it), or -1.</summary>
    internal static int parseElementName(string name)
    {
        if (name.Length is 0 or > 9 || name[0] == '0' && name.Length > 1)
        {
            return -1;
        }
        var number = 0;
        foreach (var c in name)
        {
            if (!char.IsAsciiDigit(c))
            {
                return -1;
            }
            number = number * 10 + (c - '0');
        }
        return number;
    }

    public int FixedLength() => fixedLength;

    public bool IsReadonly() => @readonly;

    public ElementFlags[] ElementFlags()
    {
        var elementFlags = new Checking.ElementFlags[elementInfos == null ? 0 : elementInfos.Length];
        for (var i = 0; i < elementFlags.Length; i++)
        {
            elementFlags[i] = elementInfos[i].flags;
        }
        return elementFlags;
    }

    public TupleElementInfo[] ElementInfos() => elementInfos;
}

// InstantiationExpressionType

public sealed partial class InstantiationExpressionType : ObjectType
{
    internal Node node;
}

// MappedType

public sealed partial class MappedType : ObjectType
{
    internal MappedTypeNode declaration;
    internal Type typeParameter;
    internal Type constraintType;
    internal Type nameType;
    internal Type templateType;
    internal Type modifiersType;
    internal Type resolvedApparentType;
    internal bool containsError;

    public Type TypeParameter() => typeParameter;

    public Type ConstraintType() => constraintType;

    public Type NameType() => nameType;

    public Type TemplateType() => templateType;

    public void ResolveComponents(Checker c, Type typ)
    {
        c.getTypeParameterFromMappedType(typ);
        c.getConstraintTypeFromMappedType(typ);
        c.getNameTypeFromMappedType(typ);
        c.getTemplateTypeFromMappedType(typ);
    }
}

// ReverseMappedType

public sealed partial class ReverseMappedType : ObjectType
{
    internal Type source;
    internal Type mappedType;
    internal Type constraintType;
}

// EvolvingArrayType

public sealed partial class EvolvingArrayType : ObjectType
{
    internal Type elementType;
    internal Type finalArrayType;
}

// UnionOrIntersectionTypeData

public partial class UnionOrIntersectionType : StructuredType
{
    internal Type[] types;
    internal SymbolTable propertyCache; // Augmented entries, except complete ones already in the non-augmented cache.
    internal SymbolTable propertyCacheWithoutFunctionPropertyAugment;
    internal Symbol[] resolvedProperties;

    public new UnionOrIntersectionType AsUnionOrIntersectionType() => this;

    public new Type[] Types() => types;
}

// UnionType

public sealed partial class UnionType : UnionOrIntersectionType
{
    internal Type resolvedReducedType;
    internal Type regularType;
    internal Type origin; // Denormalized union, intersection, or index type in which union originates
    internal string keyPropertyName; // Property with unique unit type that exists in every object/intersection in union type
    internal Dictionary<Type, Type> constituentMap; // Constituents keyed by unit type discriminants

    public Type Origin() => origin;
}

// IntersectionType

public sealed partial class IntersectionType : UnionOrIntersectionType
{
    internal Type resolvedApparentType;
    internal Type uniqueLiteralFilledInstantiation; // Instantiation with type parameters mapped to never type
}

// TypeParameter

public sealed partial class TypeParameter : ConstrainedType
{
    internal Type constraint;
    internal Type target;
    internal TypeMapper mapper;

    // C#-only: what few type parameters have is in an object of its own. Each tuple type of n elements has n + 1 type parameters.
    private typeParameterExtra extra;

    internal bool isThisType { get => typeParameterIsThisType; set => typeParameterIsThisType = value; }
    internal bool isDistributed { get => typeParameterIsDistributed; set => typeParameterIsDistributed = value; }
    internal Type resolvedDefaultType { get => extra?.resolvedDefaultType; set => (extra ??= new()).resolvedDefaultType = value; }
    internal Type distributedType { get => extra?.distributedType; set => (extra ??= new()).distributedType = value; }

    public bool IsThisType() => isThisType;
}

internal sealed class typeParameterExtra
{
    internal Type resolvedDefaultType;
    internal Type distributedType;
}

// IndexFlags

[Flags]
public enum IndexFlags : uint
{
    None = 0u,
    StringsOnly = (1u << 0),
    NoIndexSignatures = (1u << 1),
    NoReducibleCheck = (1u << 2),
}


// IndexType

public sealed partial class IndexType : ConstrainedType
{
    internal Type target;
    internal IndexFlags indexFlags;

    public new Type Target() => target;
}

// IndexedAccessType

public sealed partial class IndexedAccessType : ConstrainedType
{
    internal Type objectType;
    internal Type indexType;
    internal AccessFlags accessFlags; // Only includes AccessFlags.Persistent
    internal Type resolvedConstraint;

    public Type ObjectType() => objectType;

    public Type IndexType() => indexType;
}

public sealed partial class TemplateLiteralType : ConstrainedType
{
    internal string[] texts; // Always one element longer than types
    internal Type[] types; // Always at least one element

    public string[] Texts() => texts;

    public new Type[] Types() => types;
}

public sealed partial class StringMappingType : ConstrainedType
{
    internal Type target;

    public new Type Target() => target;
}

public sealed partial class SubstitutionType : ConstrainedType
{
    internal Type baseType; // Target type
    internal Type constraint; // Constraint that target type is known to satisfy

    public Type BaseType() => baseType;

    public Type SubstConstraint() => constraint;
}

public sealed partial class ConditionalRoot
{
    internal ConditionalTypeNode node;
    internal Type checkType;
    internal Type extendsType;
    internal bool isDistributive;
    internal Type[] inferTypeParameters;
    internal Type[] outerTypeParameters;
    internal CacheHashMap<Type> instantiations;
    internal TypeAlias alias;

    // C#-only: the types of the two branches, see getTypeOfBranch
    internal keptType trueType;
    internal keptType falseType;

    public Node Node() => node.AsNode();

    public Type CheckType() => checkType;

    public Type ExtendsType() => extendsType;

    public bool IsDistributive() => isDistributive;

    public Type[] InferTypeParameters() => inferTypeParameters;

    public Type[] OuterTypeParameters() => outerTypeParameters;

    public TypeAlias Alias() => alias;
}

public sealed partial class ConditionalType : ConstrainedType
{
    internal ConditionalRoot root;
    internal Type checkType;
    internal Type extendsType;
    internal Type resolvedTrueType;
    internal Type resolvedFalseType;
    internal Type resolvedInferredTrueType; // The `trueType` instantiated with the `combinedMapper`, if present
    internal Type resolvedDefaultConstraint;
    internal Type resolvedConstraintOfDistributive;
    internal TypeMapper mapper;
    internal TypeMapper combinedMapper;

    public ConditionalRoot Root() => root;

    public Type CheckType() => checkType;

    public Type ExtendsType() => extendsType;
}

// SignatureFlags

[Flags]
public enum SignatureFlags : uint
{
    None = 0u,
    HasRestParameter = (1u << 0), // Indicates last parameter is rest parameter
    HasLiteralTypes = (1u << 1), // Indicates signature is specialized
    Construct = (1u << 2), // Indicates signature is a construct signature
    Abstract = (1u << 3), // Indicates signature comes from an abstract class, abstract construct signature, or abstract constructor type
    IsInnerCallChain = (1u << 4), // Indicates signature comes from a CallChain nested in an outer OptionalChain
    IsOuterCallChain = (1u << 5), // Indicates signature comes from a CallChain that is the outermost chain of an optional expression
    IsUntypedSignatureInJSFile = (1u << 6), // Indicates signature is from a js file and has no types
    IsNonInferrable = (1u << 7), // Indicates signature comes from a non-inferrable type
    IsSignatureCandidateForOverloadFailure = (1u << 8),
    NoTypePredicate = (1u << 9),
    PropagatingFlags = HasRestParameter | HasLiteralTypes | Construct | Abstract | IsUntypedSignatureInJSFile | IsSignatureCandidateForOverloadFailure,
    CallChainFlags = IsInnerCallChain | IsOuterCallChain,
}


// Signature

public sealed partial class Signature
{
    internal SignatureId id;
    internal SignatureFlags flags;
    internal int minArgumentCount;
    internal int resolvedMinArgumentCount;
    internal Node declaration;
    internal Symbol[] parameters;
    internal Type resolvedReturnType;
    internal Signature target;
    internal TypeMapper mapper;
    internal signatureExtra extra;

    internal signatureExtra ensureExtra(Checker c)
    {
        if (extra == null)
        {
            extra = c.signatureExtraArena.New();
        }
        return extra;
    }

    internal void setTypeParameters(Checker c, Type[] types)
    {
        if (types != null || extra != null)
        {
            ensureExtra(c).typeParameters = types;
        }
    }

    internal void setThisParameter(Checker c, Symbol parameter)
    {
        if (parameter != null || extra != null)
        {
            ensureExtra(c).thisParameter = parameter;
        }
    }

    internal TypePredicate getResolvedTypePredicate(Checker c)
    {
        if ((flags & SignatureFlags.NoTypePredicate) != 0)
        {
            return c.noTypePredicate;
        }
        if (extra == null)
        {
            return null;
        }
        return extra.resolvedTypePredicate;
    }

    internal void setResolvedTypePredicate(Checker c, TypePredicate predicate)
    {
        flags &= ~SignatureFlags.NoTypePredicate;
        if (predicate != null && predicate == c.noTypePredicate)
        {
            flags |= SignatureFlags.NoTypePredicate;
            predicate = null;
        }
        if (predicate != null || extra != null)
        {
            ensureExtra(c).resolvedTypePredicate = predicate;
        }
    }

    internal CompositeSignature getComposite()
    {
        if (extra == null)
        {
            return null;
        }
        return extra.composite;
    }

    internal void setComposite(Checker c, CompositeSignature composite)
    {
        if (composite != null || extra != null)
        {
            ensureExtra(c).composite = composite;
        }
    }

    internal Type getIsolatedSignatureType()
    {
        if (extra == null)
        {
            return null;
        }
        return extra.isolatedSignatureType;
    }

    public SignatureId Id() => id;

    public SignatureFlags Flags() => flags & ~SignatureFlags.NoTypePredicate;

    public Type[] TypeParameters()
    {
        if (extra == null)
        {
            return null;
        }
        return extra.typeParameters;
    }

    public Node Declaration() => declaration;

    public Signature Target() => target;

    public Symbol ThisParameter()
    {
        if (extra == null)
        {
            return null;
        }
        return extra.thisParameter;
    }

    public Symbol[] Parameters() => parameters;

    public bool HasRestParameter() => (flags & SignatureFlags.HasRestParameter) != 0;

    public int MinArgumentCount() => minArgumentCount;
}

internal sealed partial class signatureExtra
{
    internal Type[] typeParameters;
    internal Symbol thisParameter;
    internal TypePredicate resolvedTypePredicate;
    internal Type isolatedSignatureType;
    internal CompositeSignature composite;
}

public sealed partial class CompositeSignature
{
    internal bool isUnion; // True for union, false for intersection
    internal Signature[] signatures; // Individual signatures
}

public enum TypePredicateKind : int
{
    This = 0,
    Identifier = 1,
    AssertsThis = 2,
    AssertsIdentifier = 3,
}


public sealed partial class TypePredicate
{
    internal TypePredicateKind kind;
    internal int parameterIndex;
    internal string parameterName;
    internal Type t;

    public Type Type() => t;

    public TypePredicateKind Kind() => kind;

    public int ParameterIndex() => parameterIndex;

    public string ParameterName() => parameterName;
}

public static partial class CheckerUtil
{
    public static TypePredicate NewTypePredicate(TypePredicateKind kind, string parameterName, int parameterIndex, Type t) =>
        new() { kind = kind, parameterName = parameterName, parameterIndex = parameterIndex, t = t };

    public static IndexInfo NewIndexInfo(Type keyType, Type valueType, bool isReadonly, Node declaration) =>
        new() { keyType = keyType, valueType = valueType, isReadonly = isReadonly, declaration = declaration };
}

// IndexInfo

public sealed partial class IndexInfo
{
    internal Type keyType;
    internal Type valueType;
    internal bool isReadonly;
    internal Node declaration; // IndexSignatureDeclaration
    internal Symbol indexSymbol; // Synthetic property symbol for this index signature
    internal Node[] components; // ElementWithComputedPropertyName

    public Type KeyType() => keyType;

    public Type ValueType() => valueType;

    public bool IsReadonly() => isReadonly;

    public Node Declaration() => declaration;
}

/// <summary>
/// Ternary values are defined such that
/// x &amp; y picks the lesser in the order False &lt; Unknown &lt; Maybe &lt; True, and
/// x | y picks the greater in the order False &lt; Unknown &lt; Maybe &lt; True.
/// Generally, Ternary.Maybe is used as the result of a relation that depends on itself, and
/// Ternary.Unknown is used as the result of a variance check that depends on itself. We make
/// a distinction because we don't want to cache circular variance check results.
/// </summary>
public enum Ternary : sbyte
{
    False = 0,
    Unknown = 1,
    Maybe = 3,
    True = -1,
}

public delegate Ternary TypeComparer(Type s, Type t, bool reportErrors);

public partial struct LanguageFeatureMinimumTargetMap
{
    public ScriptTarget Exponentiation;
    public ScriptTarget AsyncFunctions;
    public ScriptTarget ForAwaitOf;
    public ScriptTarget AsyncGenerators;
    public ScriptTarget AsyncIteration;
    public ScriptTarget ObjectSpreadRest;
    public ScriptTarget RegularExpressionFlagsDotAll;
    public ScriptTarget BindinglessCatch;
    public ScriptTarget BigInt;
    public ScriptTarget NullishCoalesce;
    public ScriptTarget OptionalChaining;
    public ScriptTarget LogicalAssignment;
    public ScriptTarget TopLevelAwait;
    public ScriptTarget ClassFields;
    public ScriptTarget PrivateNamesAndClassStaticBlocks;
    public ScriptTarget RegularExpressionFlagsHasIndices;
    public ScriptTarget ShebangComments;
    public ScriptTarget UsingAndAwaitUsing;
    public ScriptTarget ClassAndClassElementDecorators;
    public ScriptTarget RegularExpressionFlagsUnicodeSets;
}


public static partial class CheckerUtil
{
    public static readonly LanguageFeatureMinimumTargetMap LanguageFeatureMinimumTarget = new()
    {
        Exponentiation = ScriptTarget.ES2016,
        AsyncFunctions = ScriptTarget.ES2017,
        ForAwaitOf = ScriptTarget.ES2018,
        AsyncGenerators = ScriptTarget.ES2018,
        AsyncIteration = ScriptTarget.ES2018,
        ObjectSpreadRest = ScriptTarget.ES2018,
        RegularExpressionFlagsDotAll = ScriptTarget.ES2018,
        BindinglessCatch = ScriptTarget.ES2019,
        BigInt = ScriptTarget.ES2020,
        NullishCoalesce = ScriptTarget.ES2020,
        OptionalChaining = ScriptTarget.ES2020,
        LogicalAssignment = ScriptTarget.ES2021,
        TopLevelAwait = ScriptTarget.ES2022,
        ClassFields = ScriptTarget.ES2022,
        PrivateNamesAndClassStaticBlocks = ScriptTarget.ES2022,
        RegularExpressionFlagsHasIndices = ScriptTarget.ES2022,
        ShebangComments = ScriptTarget.ESNext,
        UsingAndAwaitUsing = ScriptTarget.ESNext,
        ClassAndClassElementDecorators = ScriptTarget.ESNext,
        RegularExpressionFlagsUnicodeSets = ScriptTarget.ESNext,
    };
}

// Aliases for types: Go `type StringLiteralType = Type` — C# uses Type directly.
