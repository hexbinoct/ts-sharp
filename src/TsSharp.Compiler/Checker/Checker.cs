// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 1-1345: declarations, the Checker struct,
// NewChecker, intrinsic and global type creation). The rest of checker.go is split into partial files by
// docs/CHECKER.md; types declared further down in checker.go are in Checker.Decls.cs.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Evaluation;
using TsSharp.JsNum;
using TsSharp.Module;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.ModuleSpecifiers;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

// CheckMode

[Flags]
public enum CheckMode : uint
{
    Normal = 0u, // Normal type checking
    Contextual = (1u << 0), // Explicitly assigned contextual type, therefore not cacheable
    Inferential = (1u << 1), // Inferential typing
    SkipContextSensitive = (1u << 2), // Skip context sensitive function expressions
    SkipGenericFunctions = (1u << 3), // Skip single signature generic functions
    IsForSignatureHelp = (1u << 4), // Call resolution for purposes of signature help
    RestBindingElement = (1u << 5), // Checking a type that is going to be used to determine the type of a rest binding element
    TypeOnly = (1u << 6), // Called from getTypeOfExpression, diagnostics may be omitted
    ForceTuple = (1u << 7),
}


// Go: `type TypeSystemEntity any` — object in C#.

public enum TypeSystemPropertyName : int
{
    Type = 0,
    ResolvedBaseConstructorType = 1,
    DeclaredType = 2,
    ResolvedReturnType = 3,
    ResolvedBaseConstraint = 4,
    ResolvedTypeArguments = 5,
    ResolvedBaseTypes = 6,
    WriteType = 7,
    InitializerIsUndefined = 8,
    AliasTarget = 9,
}

public sealed partial class TypeResolution
{
    internal object target;
    internal TypeSystemPropertyName propertyName;
    internal bool result;
}

public partial struct ContextualInfo
{
    internal Node node;
    internal Type t;
    internal bool isCache;
}

public partial struct InferenceContextInfo
{
    internal Node node;
    internal InferenceContext context;
}

public enum WideningKind : int
{
    Normal = 0,
    FunctionReturn = 1,
    GeneratorNext = 2,
    GeneratorYield = 3,
}

public partial record struct EnumLiteralKey
{
    internal Symbol enumSymbol;
    internal object value;
}

public partial record struct EnumRelationKey
{
    internal SymbolId sourceId;
    internal SymbolId targetId;
}

public enum CachedTypeKind : int
{
    LiteralUnionBaseType = 0,
    IndexType = 1,
    StringIndexType = 2,
    EquivalentBaseType = 3,
    ApparentType = 4,
    AwaitedType = 5,
    EvolvingArrayType = 6,
    ArrayLiteralType = 7,
    PermissiveInstantiation = 8,
    RestrictiveInstantiation = 9,
    RestrictiveTypeParameter = 10,
    IndexedAccessForReading = 11,
    IndexedAccessForWriting = 12,
    Widened = 13,
    RegularObjectLiteral = 14,
    PromisedTypeOfPromise = 15,
    DefaultOnlyType = 16,
    SyntheticType = 17,
    DecoratorContext = 18,
    DecoratorContextStatic = 19,
    DecoratorContextPrivate = 20,
    DecoratorContextPrivateStatic = 21,
    NonDistributedConditionalType = 22,
    SimplifiedConditionalTypeForReading = 23,
    SimplifiedConditionalTypeForWriting = 24,
}

public partial record struct CachedTypeKey
{
    internal CachedTypeKind kind;
    internal TypeId typeId;
}

public partial record struct NarrowedTypeKey
{
    internal Type t;
    internal Type candidate;
    internal bool assumeTrue;
    internal bool checkDerived;
}

public partial record struct UnionOfUnionKey
{
    internal TypeId id1;
    internal TypeId id2;
    internal UnionReduction r;
    internal CacheHashKey a;
}

public partial record struct CachedSignatureKey
{
    internal Signature sig;
    internal CacheHashKey key; // Type list key or one of the special keys below
}


public static partial class CheckerUtil
{
    public static readonly CacheHashKey SignatureKeyErased = (CacheHashKey)Xxh3.HashString128("-");
    public static readonly CacheHashKey SignatureKeyCanonical = (CacheHashKey)Xxh3.HashString128("*");
    public static readonly CacheHashKey SignatureKeyBase = (CacheHashKey)Xxh3.HashString128("#");
    public static readonly CacheHashKey SignatureKeyInner = (CacheHashKey)Xxh3.HashString128("<");
    public static readonly CacheHashKey SignatureKeyOuter = (CacheHashKey)Xxh3.HashString128(">");
}

// StringMappingKey

public partial record struct StringMappingKey
{
    internal Symbol s;
    internal Type t;
}

public partial record struct AssignmentReducedKey
{
    internal TypeId id1;
    internal TypeId id2;
}

public partial record struct DiscriminatedContextualTypeKey
{
    internal NodeId nodeId;
    internal TypeId typeId;
}

public partial record struct InstantiationExpressionKey
{
    internal NodeId nodeId;
    internal TypeId typeId;
}

public partial record struct SubstitutionTypeKey
{
    internal TypeId baseId;
    internal TypeId constraintId;
}

public partial record struct ReverseMappedTypeKey
{
    internal TypeId sourceId;
    internal TypeId targetId;
    internal TypeId constraintId;
}

public partial record struct IterationTypesKey
{
    internal TypeId typeId;
    internal IterationUse use;
}

public partial record struct PropertiesTypesKey
{
    internal TypeId typeId;
    internal TypeFlags include;
    internal bool includeOrigin;
}


public partial struct NonExistentPropertyKey
{
    internal Node propNode;
    internal Type containingType;
    internal bool isUncheckedJS;
}

public partial record struct FlowLoopKey
{
    internal FlowNode flowNode;
    internal CacheHashKey refKey;
}

public partial struct FlowLoopInfo
{
    internal FlowLoopKey key;
    internal Type[] types;
}

[Flags]
public enum InferenceFlags : uint
{
    None = 0u, // No special inference behaviors
    NoDefault = (1u << 0), // Infer silentNeverType for no inferences (otherwise anyType or unknownType)
    AnyDefault = (1u << 1), // Infer anyType (in JS files) for no inferences (otherwise unknownType)
    SkippedGenericFunction = (1u << 2), // A generic function was skipped during inference
    NoConstraintChecks = (1u << 3),
}

public sealed partial class InferenceContext
{
    internal InferenceInfo[] inferences; // Inferences made for each type parameter
    internal Signature signature; // Generic signature for which inferences are made (if any)
    internal InferenceFlags flags; // Inference flags
    internal TypeComparer compareTypes; // Type comparer function
    internal TypeMapper mapper; // Mapper that fixes inferences
    internal TypeMapper nonFixingMapper; // Mapper that doesn't fix inferences
    internal TypeMapper returnMapper; // Type mapper for inferences from return types (if any)
    internal TypeMapper outerReturnMapper; // Type mapper for inferences from return types of outer function (if any)
    internal Type[] inferredTypeParameters; // Inferred type parameters for function result
    internal List<IntraExpressionInferenceSite> intraExpressionInferenceSites; // Go: appended slice
    internal InferenceTypeMapper[] mapperStorage;
}

public sealed partial class InferenceInfo
{
    internal Type typeParameter; // Type parameter for which inferences are being made
    internal List<Type> candidates; // Candidates in covariant positions in decreasing depth order // Go: appended slice
    internal List<Type> contraCandidates; // Candidates in contravariant positions // Go: appended slice
    internal Type inferredType; // Cache for resolved inferred type
    internal InferencePriority priority; // Priority of current inference set
    internal bool topLevel; // True if all inferences are to top level occurrences
    internal bool isFixed; // True if inferences are fixed
    internal int impliedArity; // Implied arity (or -1)
}


[Flags]
public enum InferencePriority : int
{
    None = 0,
    NakedTypeVariable = (1 << 0), // Naked type variable in union or intersection type
    SpeculativeTuple = (1 << 1), // Speculative tuple inference
    SubstituteSource = (1 << 2), // Source of inference originated within a substitution type's substitute
    HomomorphicMappedType = (1 << 3), // Reverse inference for homomorphic mapped type
    PartialHomomorphicMappedType = (1 << 4), // Partial reverse inference for homomorphic mapped type
    MappedTypeConstraint = (1 << 5), // Reverse inference for mapped type
    ContravariantConditional = (1 << 6), // Conditional type in contravariant position
    ReturnType = (1 << 7), // Inference made from return type of generic function
    LiteralKeyof = (1 << 8), // Inference made from a string literal to a keyof T
    NoConstraints = (1 << 9), // Don't infer from constraints of instantiable types
    AlwaysStrict = (1 << 10), // Always use strict rules for contravariant inferences
    MaxValue = (1 << 11), // Seed for inference priority tracking
    Circularity = -1, // Inference circularity (value less than all other priorities)
    PriorityImpliesCombination = ReturnType | MappedTypeConstraint | LiteralKeyof, // These priorities imply that the resulting type should be a combination of all candidates
}

public partial struct IntraExpressionInferenceSite
{
    internal Node node;
    internal Type t;
}


[Flags]
public enum DeclarationMeaning : uint
{
    GetAccessor = 1,
    SetAccessor = 1u << 1,
    PropertyAssignment = 1u << 2,
    Method = 1u << 3,
    PrivateStatic = 1u << 4,
    GetOrSetAccessor = GetAccessor | SetAccessor,
    PropertyAssignmentOrMethod = PropertyAssignment | Method,
}


[Flags]
public enum DeclarationSpaces : int
{
    None = 0,
    ExportValue = (1 << 0),
    ExportType = (1 << 1),
    ExportNamespace = (1 << 2),
}

public enum IntrinsicTypeKind : int
{
    Unknown = 0,
    Uppercase = 1,
    Lowercase = 2,
    Capitalize = 3,
    Uncapitalize = 4,
    NoInfer = 5,
}


public static partial class CheckerUtil
{
    internal static readonly Dictionary<string, IntrinsicTypeKind> intrinsicTypeKinds = new()
    {
        ["Uppercase"] = IntrinsicTypeKind.Uppercase,
        ["Lowercase"] = IntrinsicTypeKind.Lowercase,
        ["Capitalize"] = IntrinsicTypeKind.Capitalize,
        ["Uncapitalize"] = IntrinsicTypeKind.Uncapitalize,
        ["NoInfer"] = IntrinsicTypeKind.NoInfer,
    };
}

[Flags]
public enum MappedTypeModifiers : uint
{
    IncludeReadonly = (1u << 0),
    ExcludeReadonly = (1u << 1),
    IncludeOptional = (1u << 2),
    ExcludeOptional = (1u << 3),
}

public enum MappedTypeNameTypeKind : int
{
    None = 0,
    Filtering = 1,
    Remapping = 2,
}

public enum ReferenceHint : int
{
    Unspecified = 0,
    Identifier = 1,
    Property = 2,
    ExportAssignment = 3,
    Jsx = 4,
    ExportImportEquals = 5,
    ExportSpecifier = 6,
    Decorator = 7,
}

[Flags]
public enum TypeFacts : uint
{
    None = 0u,
    TypeofEQString = (1u << 0),
    TypeofEQNumber = (1u << 1),
    TypeofEQBigInt = (1u << 2),
    TypeofEQBoolean = (1u << 3),
    TypeofEQSymbol = (1u << 4),
    TypeofEQObject = (1u << 5),
    TypeofEQFunction = (1u << 6),
    TypeofEQHostObject = (1u << 7),
    TypeofNEString = (1u << 8),
    TypeofNENumber = (1u << 9),
    TypeofNEBigInt = (1u << 10),
    TypeofNEBoolean = (1u << 11),
    TypeofNESymbol = (1u << 12),
    TypeofNEObject = (1u << 13),
    TypeofNEFunction = (1u << 14),
    TypeofNEHostObject = (1u << 15),
    EQUndefined = (1u << 16),
    EQNull = (1u << 17),
    EQUndefinedOrNull = (1u << 18),
    NEUndefined = (1u << 19),
    NENull = (1u << 20),
    NEUndefinedOrNull = (1u << 21),
    Truthy = (1u << 22),
    Falsy = (1u << 23),
    IsUndefined = (1u << 24),
    IsNull = (1u << 25),
    IsUndefinedOrNull = IsUndefined | IsNull,
    All = ((1u << 27)) - 1u,
    BaseStringStrictFacts = TypeofEQString | TypeofNENumber | TypeofNEBigInt | TypeofNEBoolean | TypeofNESymbol | TypeofNEObject | TypeofNEFunction | TypeofNEHostObject | NEUndefined | NENull | NEUndefinedOrNull,
    BaseStringFacts = BaseStringStrictFacts | EQUndefined | EQNull | EQUndefinedOrNull | Falsy,
    StringStrictFacts = BaseStringStrictFacts | Truthy | Falsy,
    StringFacts = BaseStringFacts | Truthy,
    EmptyStringStrictFacts = BaseStringStrictFacts | Falsy,
    EmptyStringFacts = BaseStringFacts,
    NonEmptyStringStrictFacts = BaseStringStrictFacts | Truthy,
    NonEmptyStringFacts = BaseStringFacts | Truthy,
    BaseNumberStrictFacts = TypeofEQNumber | TypeofNEString | TypeofNEBigInt | TypeofNEBoolean | TypeofNESymbol | TypeofNEObject | TypeofNEFunction | TypeofNEHostObject | NEUndefined | NENull | NEUndefinedOrNull,
    BaseNumberFacts = BaseNumberStrictFacts | EQUndefined | EQNull | EQUndefinedOrNull | Falsy,
    NumberStrictFacts = BaseNumberStrictFacts | Truthy | Falsy,
    NumberFacts = BaseNumberFacts | Truthy,
    ZeroNumberStrictFacts = BaseNumberStrictFacts | Falsy,
    ZeroNumberFacts = BaseNumberFacts,
    NonZeroNumberStrictFacts = BaseNumberStrictFacts | Truthy,
    NonZeroNumberFacts = BaseNumberFacts | Truthy,
    BaseBigIntStrictFacts = TypeofEQBigInt | TypeofNEString | TypeofNENumber | TypeofNEBoolean | TypeofNESymbol | TypeofNEObject | TypeofNEFunction | TypeofNEHostObject | NEUndefined | NENull | NEUndefinedOrNull,
    BaseBigIntFacts = BaseBigIntStrictFacts | EQUndefined | EQNull | EQUndefinedOrNull | Falsy,
    BigIntStrictFacts = BaseBigIntStrictFacts | Truthy | Falsy,
    BigIntFacts = BaseBigIntFacts | Truthy,
    ZeroBigIntStrictFacts = BaseBigIntStrictFacts | Falsy,
    ZeroBigIntFacts = BaseBigIntFacts,
    NonZeroBigIntStrictFacts = BaseBigIntStrictFacts | Truthy,
    NonZeroBigIntFacts = BaseBigIntFacts | Truthy,
    BaseBooleanStrictFacts = TypeofEQBoolean | TypeofNEString | TypeofNENumber | TypeofNEBigInt | TypeofNESymbol | TypeofNEObject | TypeofNEFunction | TypeofNEHostObject | NEUndefined | NENull | NEUndefinedOrNull,
    BaseBooleanFacts = BaseBooleanStrictFacts | EQUndefined | EQNull | EQUndefinedOrNull | Falsy,
    BooleanStrictFacts = BaseBooleanStrictFacts | Truthy | Falsy,
    BooleanFacts = BaseBooleanFacts | Truthy,
    FalseStrictFacts = BaseBooleanStrictFacts | Falsy,
    FalseFacts = BaseBooleanFacts,
    TrueStrictFacts = BaseBooleanStrictFacts | Truthy,
    TrueFacts = BaseBooleanFacts | Truthy,
    SymbolStrictFacts = TypeofEQSymbol | TypeofNEString | TypeofNENumber | TypeofNEBigInt | TypeofNEBoolean | TypeofNEObject | TypeofNEFunction | TypeofNEHostObject | NEUndefined | NENull | NEUndefinedOrNull | Truthy,
    SymbolFacts = SymbolStrictFacts | EQUndefined | EQNull | EQUndefinedOrNull | Falsy,
    ObjectStrictFacts = TypeofEQObject | TypeofEQHostObject | TypeofNEString | TypeofNENumber | TypeofNEBigInt | TypeofNEBoolean | TypeofNESymbol | TypeofNEFunction | NEUndefined | NENull | NEUndefinedOrNull | Truthy,
    ObjectFacts = ObjectStrictFacts | EQUndefined | EQNull | EQUndefinedOrNull | Falsy,
    FunctionStrictFacts = TypeofEQFunction | TypeofEQHostObject | TypeofNEString | TypeofNENumber | TypeofNEBigInt | TypeofNEBoolean | TypeofNESymbol | TypeofNEObject | NEUndefined | NENull | NEUndefinedOrNull | Truthy,
    FunctionFacts = FunctionStrictFacts | EQUndefined | EQNull | EQUndefinedOrNull | Falsy,
    VoidFacts = TypeofNEString | TypeofNENumber | TypeofNEBigInt | TypeofNEBoolean | TypeofNESymbol | TypeofNEObject | TypeofNEFunction | TypeofNEHostObject | EQUndefined | EQUndefinedOrNull | NENull | Falsy,
    UndefinedFacts = TypeofNEString | TypeofNENumber | TypeofNEBigInt | TypeofNEBoolean | TypeofNESymbol | TypeofNEObject | TypeofNEFunction | TypeofNEHostObject | EQUndefined | EQUndefinedOrNull | NENull | Falsy | IsUndefined,
    NullFacts = TypeofEQObject | TypeofNEString | TypeofNENumber | TypeofNEBigInt | TypeofNEBoolean | TypeofNESymbol | TypeofNEFunction | TypeofNEHostObject | EQNull | EQUndefinedOrNull | NEUndefined | Falsy | IsNull,
    EmptyObjectStrictFacts = All & ~(EQUndefined | EQNull | EQUndefinedOrNull | IsUndefinedOrNull),
    EmptyObjectFacts = All & ~IsUndefinedOrNull,
    UnknownFacts = All & ~IsUndefinedOrNull,
    AllTypeofNE = TypeofNEString | TypeofNENumber | TypeofNEBigInt | TypeofNEBoolean | TypeofNESymbol | TypeofNEObject | TypeofNEFunction | NEUndefined,
    OrFactsMask = TypeofEQFunction | TypeofNEObject,
    AndFactsMask = All & ~OrFactsMask,
}


[Flags]
public enum IterationUse : uint
{
    AllowsSyncIterablesFlag = (1u << 0),
    AllowsAsyncIterablesFlag = (1u << 1),
    AllowsStringInputFlag = (1u << 2),
    ForOfFlag = (1u << 3),
    YieldStarFlag = (1u << 4),
    SpreadFlag = (1u << 5),
    DestructuringFlag = (1u << 6),
    PossiblyOutOfBounds = (1u << 7),
    Element = AllowsSyncIterablesFlag,
    Spread = AllowsSyncIterablesFlag | SpreadFlag,
    Destructuring = AllowsSyncIterablesFlag | DestructuringFlag,
    ForOf = AllowsSyncIterablesFlag | AllowsStringInputFlag | ForOfFlag,
    ForAwaitOf = AllowsSyncIterablesFlag | AllowsAsyncIterablesFlag | AllowsStringInputFlag | ForOfFlag,
    YieldStar = AllowsSyncIterablesFlag | YieldStarFlag,
    AsyncYieldStar = AllowsSyncIterablesFlag | AllowsAsyncIterablesFlag | YieldStarFlag,
    GeneratorReturnType = AllowsSyncIterablesFlag,
    AsyncGeneratorReturnType = AllowsAsyncIterablesFlag,
    CacheFlags = AllowsSyncIterablesFlag | AllowsAsyncIterablesFlag | ForOfFlag,
}


public partial struct IterationTypes
{
    internal Type yieldType;
    internal Type returnType;
    internal Type nextType;
}

public enum IterationTypeKind : int
{
    Yield = 0,
    Return = 1,
    Next = 2,
}

public sealed partial class IterationTypesResolver
{
    internal string iteratorSymbolName;
    internal Func<Type> getGlobalIteratorType;
    internal Func<Type> getGlobalIterableType;
    internal Func<Type> getGlobalIterableTypeChecked;
    internal Func<Type> getGlobalIterableIteratorType;
    internal Func<Type> getGlobalIterableIteratorTypeChecked;
    internal Func<Type> getGlobalIteratorObjectType;
    internal Func<Type> getGlobalGeneratorType;
    internal Func<Type[]> getGlobalBuiltinIteratorTypes;
    internal Func<Type, Node, Type> resolveIterationType;
    internal Message mustHaveANextMethodDiagnostic;
    internal Message mustBeAMethodDiagnostic;
    internal Message mustHaveAValueDiagnostic;
}

public sealed partial class WideningContext
{
    internal WideningContext parent; // Parent context
    internal string propertyName; // Name of property in parent
    internal Type[] siblings; // Types of siblings
    internal Symbol[] resolvedProperties; // Properties occurring in sibling object literals
    internal Dictionary<string, WideningContext> childContexts;
    internal Dictionary<Type, Type> widenedTypes;
}

public partial struct VarianceStackEntry
{
    internal Symbol symbol;
    internal Type[] typeParameters;
}

public sealed partial class ResolvingObjectType
{
    internal Type t; // Type being resolved
    internal TypeMapper mapper; // Instantiation mapper
    internal Type[] baseTypes; // Instantiated base types
    internal SymbolTable resolvedMembers; // Members resolved by getDeclaredPropertyOfResolvingType
}


public static partial class CheckerUtil
{
    internal const int maxSerializationLevel = 2;
}

public interface Program : Host
{
    CompilerOptions Options();
    SourceFile[] SourceFiles();
    void BindSourceFiles();
    SourceFile GetSourceFileForResolvedModule(ResolvedModule resolved);
    ModuleKind GetEmitModuleFormatOfFile(HasFileName sourceFile);
    ModuleKind GetEmitSyntaxForUsageLocation(HasFileName sourceFile, Node usageLocation);
    ModuleKind GetImpliedNodeFormatForEmit(HasFileName sourceFile);
    ResolvedModule GetResolvedModule(HasFileName currentSourceFile, string moduleReference, ModuleKind mode);
    Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedModule>> GetResolvedModules();
    Dictionary<string, bool> GetPackagesMap();
    SourceFileMetaData GetSourceFileMetaData(PathKey path);
    (string moduleReference, Node specifier) GetJSXRuntimeImportSpecifier(PathKey path);
    Node GetImportHelpersImportSpecifier(PathKey path);
    bool SourceFileMayBeEmitted(SourceFile sourceFile, bool forceDtsEmit);
    bool IsSourceFileDefaultLibrary(PathKey path);
    SourceOutputAndProjectReference GetProjectReferenceFromOutputDts(PathKey path);
    ParsedCommandLine GetRedirectForResolution(HasFileName file);
}

public interface Host : ModuleSpecifierGenerationHost
{
}

// Checker

public static partial class CheckerUtil
{
    internal static uint nextCheckerID; // Go: atomic.Uint32
}

public sealed partial class Checker
{
    internal uint id;
    internal Program program;
    internal CompilerOptions compilerOptions;
    internal SourceFile[] files;
    internal Dictionary<SourceFile, int> fileIndexMap;
    internal Func<Symbol, Symbol, int> compareSymbols;
    internal Func<Symbol[], Symbol[], int> compareSymbolChains;
    public uint TypeCount;
    public uint SymbolCount;
    public uint SignatureCount;
    public uint TotalInstantiationCount;
    internal uint instantiationCount;
    internal uint memberLayoutCount;
    internal List<Type> instantiationStack; // Go: appended slice
    internal uint conditionalConstraintDepth;
    internal int inlineLevel;
    internal int serializationLevel;
    internal Node currentNode;
    internal Type varianceTypeParameter;
    internal ScriptTarget languageVersion;
    internal ModuleKind moduleKind;
    internal ModuleResolutionKind moduleResolutionKind;
    internal bool isInferencePartiallyBlocked;
    internal bool legacyDecorators;
    internal bool emitStandardClassFields;
    internal bool strictNullChecks;
    internal bool strictFunctionTypes;
    internal bool strictBindCallApply;
    internal bool strictPropertyInitialization;
    internal bool strictBuiltinIteratorReturn;
    internal bool noImplicitAny;
    internal bool noImplicitThis;
    internal bool useUnknownInCatchVariables;
    internal bool exactOptionalPropertyTypes;
    internal bool canCollectSymbolAliasAccessibilityData;
    internal bool wasCanceled;
    internal VarianceFlags[] arrayVariances;
    internal SymbolTable globals;
    internal Evaluator evaluate;
    internal Dictionary<string, Type> stringLiteralTypes;
    internal Dictionary<Number, Type> numberLiteralTypes;
    internal Type nanType;
    internal Dictionary<PseudoBigInt, Type> bigintLiteralTypes;
    internal Dictionary<EnumLiteralKey, Type> enumLiteralTypes;
    internal Dictionary<Symbol, Type> enumNaNLiteralTypes;
    internal Dictionary<CacheHashKey, Type> indexedAccessTypes;
    internal Dictionary<CacheHashKey, Type> templateLiteralTypes;
    internal Dictionary<StringMappingKey, Type> stringMappingTypes;
    internal Dictionary<Symbol, Type> uniqueESSymbolTypes;
    internal Dictionary<Symbol, thisAssignmentDeclarationKind> thisExpandoKinds;
    internal Dictionary<Symbol, Node> thisExpandoLocations;
    internal Dictionary<CacheHashKey, Type[]> subtypeReductionCache;
    internal Dictionary<CachedTypeKey, Type> cachedTypes;
    internal Dictionary<CachedSignatureKey, Signature> cachedSignatures;
    internal Dictionary<Symbol, Symbol> undefinedProperties;
    internal Dictionary<NarrowedTypeKey, Type> narrowedTypes;
    internal Dictionary<AssignmentReducedKey, Type> assignmentReducedTypes;
    internal Dictionary<DiscriminatedContextualTypeKey, Type> discriminatedContextualTypes;
    internal Dictionary<InstantiationExpressionKey, Type> instantiationExpressionTypes;
    internal Dictionary<SubstitutionTypeKey, Type> substitutionTypes;
    internal Dictionary<ReverseMappedTypeKey, Type> reverseMappedCache;
    internal Dictionary<ReverseMappedTypeKey, Type> reverseHomomorphicMappedCache;
    internal Dictionary<IterationTypesKey, IterationTypes> iterationTypesCache;
    internal Dictionary<CacheHashKey, MemberLayout> memberLayoutCache;
    internal Set<Type> markerTypes = new();
    internal Set<Symbol> resolvingExplicitTypeOfSymbol = new();
    internal Set<Symbol> constructorOrFunctionChecked = new();
    internal Symbol undefinedSymbol;
    internal Symbol argumentsSymbol;
    internal Symbol requireSymbol;
    internal Symbol unknownSymbol;
    internal Dictionary<string, Symbol> unresolvedSymbols;
    internal Dictionary<CacheHashKey, Type> errorTypes;
    internal Dictionary<Node, Symbol> moduleSymbols;
    internal Symbol globalThisSymbol;
    internal Dictionary<symbolTableID, Symbol[]> symbolTableAliasCache;
    internal Dictionary<NodeId, SymbolTable> classExpressionNameTables;
    internal Func<Node, string, SymbolFlags, Message, bool, bool, Symbol> resolveName;
    internal Func<Node, string, SymbolFlags, Message, bool, bool, Symbol> resolveNameForSymbolSuggestion;
    internal Dictionary<CacheHashKey, Type> tupleTypes;
    internal Dictionary<CacheHashKey, Type> unionTypes;
    internal Dictionary<UnionOfUnionKey, Type> unionOfUnionTypes;
    internal Dictionary<CacheHashKey, Type> intersectionTypes;
    internal Dictionary<PropertiesTypesKey, Type> propertiesTypes;
    internal DiagnosticsCollection diagnostics = new();
    internal DiagnosticsCollection suggestionDiagnostics = new();
    internal Arena<Symbol> symbolArena = new();
    internal Arena<SymbolWithData> symbolWithDataArena = new();
    internal SymbolExtraArena symbolExtraArena = new();
    internal Arena<Signature> signatureArena = new();
    internal Arena<signatureExtra> signatureExtraArena = new();
    internal Arena<IndexInfo> indexInfoArena = new();
    internal Arena<LiteralType> literalTypeArena = new();
    internal Arena<ObjectType> objectTypeArena = new();
    internal Arena<TypeReference> typeReferenceArena = new();
    internal Arena<InterfaceType> interfaceTypeArena = new();
    internal Arena<MappedType> mappedTypeArena = new();
    internal Arena<UnionType> unionTypeArena = new();
    internal Arena<IntersectionType> intersectionTypeArena = new();
    internal Arena<TypeParameter> typeParameterArena = new();
    internal Arena<IndexedAccessType> indexedAccessTypeArena = new();
    internal Arena<ConditionalType> conditionalTypeArena = new();
    internal Arena<Type> typeListArena = new();
    internal Arena<StrongBox<Type[]>> outerTypeParameterListArena = new();
    internal Arena<valueSymbolExtra> valueSymbolExtraArena = new();
    internal Arena<structuredTypeExtra> structuredTypeExtraArena = new();
    internal Arena<LazyState> lazyStateArena = new();
    internal Arena<MemberLayout> memberLayoutArena = new();
    internal SymbolTable layoutMembers;
    internal int[] layoutBaseIndices;
    internal temporaryTypeSet freeTypeSets;
    internal temporaryPropertyCounts freePropertyCounts;
    internal symbolLinkStore<StrongBox<Symbol>> mergedSymbols = new(); // Go: symbolLinkStore[*ast.Symbol] (Get returns **Symbol)
    internal Set<Symbol> mergedExportsChecked = new();
    internal NodeFactory factory = new();
    internal LinkStore<Node, NodeLinks> nodeLinks = new();
    internal nodeLinkStore<SignatureLinks> signatureLinks = new();
    internal nodeLinkStore<SymbolNodeLinks> symbolNodeLinks = new();
    internal nodeLinkStore<TypeNodeLinks> typeNodeLinks = new();
    internal LinkStore<Node, EnumMemberLinks> enumMemberLinks = new();
    internal LinkStore<Node, AssertionLinks> assertionLinks = new();
    internal LinkStore<Node, ArrayLiteralLinks> arrayLiteralLinks = new();
    internal LinkStore<Node, SwitchStatementLinks> switchStatementLinks = new();
    internal LinkStore<Node, JsxElementLinks> jsxElementLinks = new();
    internal LinkStore<Node, ComputedNameNodeLinks> computedNameLinks = new();
    internal LinkStore<Symbol, SymbolReferenceLinks> symbolReferenceLinks = new();
    internal symbolLinkStore<ValueSymbolLinks> valueSymbolLinks = new();
    internal LinkStore<Symbol, MappedSymbolLinks> mappedSymbolLinks = new();
    internal LinkStore<Symbol, DeferredSymbolLinks> deferredSymbolLinks = new();
    internal LinkStore<Symbol, AliasSymbolLinks> aliasSymbolLinks = new();
    internal LinkStore<Symbol, ModuleSymbolLinks> moduleSymbolLinks = new();
    internal LinkStore<Symbol, LateBoundLinks> lateBoundLinks = new();
    internal LinkStore<Symbol, ExportTypeLinks> exportTypeLinks = new();
    internal LinkStore<Symbol, MembersAndExportsLinks> membersAndExportsLinks = new();
    internal LinkStore<Symbol, TypeAliasLinks> typeAliasLinks = new();
    internal LinkStore<Symbol, DeclaredTypeLinks> declaredTypeLinks = new();
    internal LinkStore<Symbol, SpreadLinks> spreadLinks = new();
    internal LinkStore<Symbol, VarianceLinks> varianceLinks = new();
    public LinkStore<Symbol, ReverseMappedSymbolLinks> ReverseMappedSymbolLinks = new();
    internal LinkStore<Symbol, MarkedAssignmentSymbolLinks> markedAssignmentSymbolLinks = new();
    internal LinkStore<Symbol, ContainingSymbolLinks> symbolContainerLinks = new();
    internal externalModuleContainerIndex externalModuleContainers;
    internal LinkStore<SourceFile, SourceFileLinks> sourceFileLinks = new();
    internal TsSharp.Scanning.Scanner regExpScanner;
    internal Dictionary<Type, Node> patternForType;
    internal Dictionary<Node, Type> contextFreeTypes;
    internal Type anyType;
    internal Type autoType;
    internal Type wildcardType;
    internal Type blockedStringType;
    internal Type errorType;
    internal Type unresolvedType;
    internal Type nonInferrableAnyType;
    internal Type intrinsicMarkerType;
    internal Type unknownType;
    internal Type undefinedType;
    internal Type undefinedWideningType;
    internal Type missingType;
    internal Type undefinedOrMissingType;
    internal Type optionalType;
    internal Type nullType;
    internal Type nullWideningType;
    internal Type stringType;
    internal Type numberType;
    internal Type bigintType;
    internal Type regularFalseType;
    internal Type falseType;
    internal Type regularTrueType;
    internal Type trueType;
    internal Type booleanType;
    internal Type esSymbolType;
    internal Type voidType;
    internal Type neverType;
    internal Type silentNeverType;
    internal Type implicitNeverType;
    internal Type unreachableNeverType;
    internal Type nonPrimitiveType;
    internal Type stringOrNumberType;
    internal Type stringNumberSymbolType;
    internal Type numberOrBigIntType;
    internal Type templateConstraintType;
    internal Type numericStringType;
    internal Type uniqueLiteralType;
    internal TypeMapper uniqueLiteralMapper;
    internal RelationComparisonResult reliabilityFlags;
    internal TypeMapper reportUnreliableMapper;
    internal TypeMapper reportUnmeasurableMapper;
    internal TypeMapper restrictiveMapper;
    internal TypeMapper permissiveMapper;
    internal Type emptyObjectType;
    internal Type emptyJsxObjectType;
    internal Type emptyFreshJsxObjectType;
    internal Type emptyTypeLiteralType;
    internal Type unknownEmptyObjectType;
    internal Type unknownUnionType;
    internal Type emptyGenericType;
    internal Type anyFunctionType;
    internal Type noConstraintType;
    internal Type circularConstraintType;
    internal Type resolvingDefaultType;
    internal Type markerSuperType;
    internal Type markerSubType;
    internal Type markerOtherType;
    internal Type markerSuperTypeForCheck;
    internal Type markerSubTypeForCheck;
    internal TypePredicate noTypePredicate;
    internal Signature anySignature;
    internal Signature unknownSignature;
    internal Signature resolvingSignature;
    internal Signature silentNeverSignature;
    internal Dictionary<Node, bool> cachedArgumentsReferenced;
    internal IndexInfo enumNumberIndexInfo;
    internal IndexInfo anyBaseTypeIndexInfo;
    internal List<PatternAmbientModule> patternAmbientModules; // Go: appended slice
    internal SymbolTable patternAmbientModuleAugmentations;
    internal SymbolTable patternAmbientModuleAugmentationTargets;
    internal Dictionary<Symbol, Type> moduleImportAttributesTypes;
    internal Type globalObjectType;
    internal Type globalFunctionType;
    internal Type globalCallableFunctionType;
    internal Type globalNewableFunctionType;
    internal Type globalArrayType;
    internal Type globalReadonlyArrayType;
    internal Type globalStringType;
    internal Type globalNumberType;
    internal Type globalBooleanType;
    internal Type globalRegExpType;
    internal Type globalThisType;
    internal Type anyArrayType;
    internal Type autoArrayType;
    internal Type anyReadonlyArrayType;
    internal Type deferredGlobalImportMetaExpressionType;
    internal List<Node> contextualBindingPatterns; // Go: appended slice
    internal Type emptyStringType;
    internal Type zeroType;
    internal Type zeroBigIntType;
    internal Type typeofType;
    internal List<TypeResolution> typeResolutions; // Go: appended slice
    internal int resolutionStart;
    internal List<VarianceStackEntry> varianceStack; // Go: appended slice
    internal List<Node> callResolutionStack; // Go: appended slice
    internal StrongBox<int> apparentArgumentCount;
    internal Node lastGetCombinedNodeFlagsNode;
    internal NodeFlags lastGetCombinedNodeFlagsResult;
    internal Node lastGetCombinedModifierFlagsNode;
    internal ModifierFlags lastGetCombinedModifierFlagsResult;
    internal InferenceState freeinferenceState;
    internal FlowState freeFlowState;
    internal Dictionary<FlowLoopKey, Type> flowLoopCache;
    internal List<FlowLoopInfo> flowLoopStack; // Go: appended slice
    internal List<SharedFlow> sharedFlows; // Go: appended slice
    internal List<Type> antecedentTypes; // Go: appended slice
    internal bool flowAnalysisDisabled;
    internal int flowInvocationCount;
    internal Dictionary<Node, Type> flowTypeCache;
    internal FlowNode lastFlowNode;
    internal bool lastFlowNodeReachable;
    internal Dictionary<FlowNode, bool> flowNodeReachable;
    internal Dictionary<FlowNode, bool> flowNodePostSuper;
    internal List<Node> renamedBindingElementsInTypes; // Go: appended slice
    internal List<ContextualInfo> contextualInfos; // Go: appended slice
    internal List<InferenceContextInfo> inferenceContextInfos; // Go: appended slice
    internal List<Type> awaitedTypeStack; // Go: appended slice
    internal List<Type> reverseMappedSourceStack; // Go: appended slice
    internal List<Type> reverseMappedTargetStack; // Go: appended slice
    internal List<ResolvingObjectType> resolvingObjectTypeStack; // Go: appended slice
    internal ExpandingFlags reverseExpandingFlags;
    internal Relater freeRelater;
    internal Relation subtypeRelation;
    internal Relation strictSubtypeRelation;
    internal Relation assignableRelation;
    internal Relation comparableRelation;
    internal Relation identityRelation;
    internal Dictionary<EnumRelationKey, RelationComparisonResult> enumRelation;
    internal Func<Type> getGlobalESSymbolType;
    internal Func<Type> getGlobalBigIntType;
    internal Func<Type> getGlobalImportMetaType;
    internal Func<Type> getGlobalImportAttributesType;
    internal Func<Type> getGlobalImportAttributesTypeChecked;
    internal Func<Symbol> getGlobalNonNullableTypeAliasOrNil;
    internal Func<Symbol> getGlobalExtractSymbol;
    internal Func<Type> getGlobalDisposableType;
    internal Func<Type> getGlobalAsyncDisposableType;
    internal Func<Symbol> getGlobalAwaitedSymbol;
    internal Func<Symbol> getGlobalAwaitedSymbolOrNil;
    internal Func<Symbol> getGlobalNaNSymbolOrNil;
    internal Func<Symbol> getGlobalRecordSymbol;
    internal Func<Type> getGlobalTemplateStringsArrayType;
    internal Func<Symbol> getGlobalESSymbolConstructorSymbolOrNil;
    internal Func<Symbol> getGlobalESSymbolConstructorTypeSymbolOrNil;
    internal Func<Type> getGlobalImportCallOptionsType;
    internal Func<Type> getGlobalImportCallOptionsTypeChecked;
    internal Func<Type> getGlobalPromiseType;
    internal Func<Type> getGlobalPromiseTypeChecked;
    internal Func<Type> getGlobalPromiseLikeType;
    internal Func<Type> getGlobalAbstractModuleSourceType;
    internal Func<Symbol> getGlobalPromiseConstructorSymbol;
    internal Func<Symbol> getGlobalPromiseConstructorSymbolOrNil;
    internal Func<Symbol> getGlobalOmitSymbol;
    internal Func<Symbol> getGlobalNoInferSymbolOrNil;
    internal Func<Type> getGlobalIteratorType;
    internal Func<Type> getGlobalIterableType;
    internal Func<Type> getGlobalIterableTypeChecked;
    internal Func<Type> getGlobalIterableIteratorType;
    internal Func<Type> getGlobalIterableIteratorTypeChecked;
    internal Func<Type> getGlobalIteratorObjectType;
    internal Func<Type> getGlobalGeneratorType;
    internal Func<Type> getGlobalAsyncIteratorType;
    internal Func<Type> getGlobalAsyncIterableType;
    internal Func<Type> getGlobalAsyncIterableTypeChecked;
    internal Func<Type> getGlobalAsyncIterableIteratorType;
    internal Func<Type> getGlobalAsyncIterableIteratorTypeChecked;
    internal Func<Type> getGlobalAsyncIteratorObjectType;
    internal Func<Type> getGlobalAsyncGeneratorType;
    internal Func<Type> getGlobalIteratorYieldResultType;
    internal Func<Type> getGlobalIteratorReturnResultType;
    internal Func<Type> getGlobalTypedPropertyDescriptorType;
    internal Func<Type> getGlobalClassDecoratorContextType;
    internal Func<Type> getGlobalClassMethodDecoratorContextType;
    internal Func<Type> getGlobalClassGetterDecoratorContextType;
    internal Func<Type> getGlobalClassSetterDecoratorContextType;
    internal Func<Type> getGlobalClassAccessorDecoratorContxtType;
    internal Func<Type> getGlobalClassAccessorDecoratorContextType;
    internal Func<Type> getGlobalClassAccessorDecoratorTargetType;
    internal Func<Type> getGlobalClassAccessorDecoratorResultType;
    internal Func<Type> getGlobalClassFieldDecoratorContextType;
    internal IterationTypesResolver syncIterationTypesResolver;
    internal IterationTypesResolver asyncIterationTypesResolver;
    internal Func<Type, bool> isPrimitiveOrObjectOrEmptyType;
    internal Func<Type, bool> couldContainTypeVariables;
    internal Func<Type, bool> isStringIndexSignatureOnlyType;
    internal Visitor markNodeAssignments; // Go: func(*ast.Node) bool; a Visitor, so ForEachChild needs no wrapper delegate
    internal TypeComparer compareTypesAssignable;
    internal EmitResolverLinks emitResolverLinks = new();
    internal string _jsxNamespace;
    internal Node _jsxFactoryEntity;
    internal Set<Node> skipDirectInferenceNodes = new();
    internal System.Threading.CancellationToken ctx;
    internal Dictionary<string, bool> packagesMap;
    internal List<TypeMapper> activeMappers; // Go: appended slice
    internal clearableMap<Type>[] activeTypeMappersCaches = []; // Go: []clearableMap[*Type], reused up to its capacity (the array length)
    internal int activeTypeMappersCachesLen; // Go: len(activeTypeMappersCaches)
    internal int ambientModulesOnce; // Go: sync.Once
    internal List<Symbol> ambientModules; // Go: appended slice
    internal bool withinUnreachableCode;
    internal Set<Node> reportedUnreachableNodes = new();
    internal Set<NonExistentPropertyKey> nonExistentProperties = new();
    internal List<Action> deferredDiagnosticCallbacks; // Go: appended slice
    internal NodeBuilder typeToStringNodebuilder;
    internal Lock mu = new();
    internal Tracer tracer; // Optional tracer for trace events and type recording (for --generateTrace)
}

public static partial class CheckerUtil
{
    public static (Checker, Lock) NewChecker(Program program, Tracer tracer)
    {
        program.BindSourceFiles();

        var c = new Checker();
        c.id = Interlocked.Increment(ref nextCheckerID);
        c.tracer = tracer;
        c.program = program;
        c.compilerOptions = program.Options();
        c.files = program.SourceFiles();
        c.fileIndexMap = createFileIndexMap(c.files);
        c.compareSymbols = c.compareSymbolsWorker; // Closure optimization
        c.compareSymbolChains = c.compareSymbolChainsWorker; // Closure optimization
        c.languageVersion = c.compilerOptions.GetEmitScriptTarget();
        c.moduleKind = c.compilerOptions.GetEmitModuleKind();
        c.moduleResolutionKind = c.compilerOptions.GetModuleResolutionKind();
        c.legacyDecorators = c.compilerOptions.ExperimentalDecorators == Tristate.TSTrue;
        c.emitStandardClassFields = c.compilerOptions.GetEmitStandardClassFields();
        c.strictNullChecks = c.compilerOptions.GetStrictOptionValue(c.compilerOptions.StrictNullChecks);
        c.strictFunctionTypes = c.compilerOptions.GetStrictOptionValue(c.compilerOptions.StrictFunctionTypes);
        c.strictBindCallApply = c.compilerOptions.GetStrictOptionValue(c.compilerOptions.StrictBindCallApply);
        c.strictPropertyInitialization = c.compilerOptions.GetStrictOptionValue(c.compilerOptions.StrictPropertyInitialization);
        c.strictBuiltinIteratorReturn = c.compilerOptions.GetStrictOptionValue(c.compilerOptions.StrictBuiltinIteratorReturn);
        c.noImplicitAny = c.compilerOptions.GetStrictOptionValue(c.compilerOptions.NoImplicitAny);
        c.noImplicitThis = c.compilerOptions.GetStrictOptionValue(c.compilerOptions.NoImplicitThis);
        c.useUnknownInCatchVariables = c.compilerOptions.GetStrictOptionValue(c.compilerOptions.UseUnknownInCatchVariables);
        c.exactOptionalPropertyTypes = c.compilerOptions.ExactOptionalPropertyTypes == Tristate.TSTrue;
        c.canCollectSymbolAliasAccessibilityData = c.compilerOptions.VerbatimModuleSyntax.IsFalseOrUnknown();
        c.arrayVariances = [VarianceFlags.Covariant];
        c.globals = AstUtil.NewSymbolTableWithCapacity(countGlobalSymbols(c.files));
        c.evaluate = EvaluatorUtil.NewEvaluator(c.evaluateEntity, OuterExpressionKinds.OEKParentheses);
        c.stringLiteralTypes = new Dictionary<string, Type>();
        c.numberLiteralTypes = new Dictionary<Number, Type>();
        c.bigintLiteralTypes = new Dictionary<PseudoBigInt, Type>();
        c.enumLiteralTypes = new Dictionary<EnumLiteralKey, Type>();
        c.enumNaNLiteralTypes = new Dictionary<Symbol, Type>();
        c.indexedAccessTypes = new Dictionary<CacheHashKey, Type>();
        c.templateLiteralTypes = new Dictionary<CacheHashKey, Type>();
        c.stringMappingTypes = new Dictionary<StringMappingKey, Type>();
        c.uniqueESSymbolTypes = new Dictionary<Symbol, Type>();
        c.thisExpandoKinds = new Dictionary<Symbol, thisAssignmentDeclarationKind>();
        c.thisExpandoLocations = new Dictionary<Symbol, Node>();
        c.subtypeReductionCache = new Dictionary<CacheHashKey, Type[]>();
        c.cachedTypes = new Dictionary<CachedTypeKey, Type>();
        c.cachedSignatures = new Dictionary<CachedSignatureKey, Signature>();
        c.undefinedProperties = new Dictionary<Symbol, Symbol>();
        c.narrowedTypes = new Dictionary<NarrowedTypeKey, Type>();
        c.assignmentReducedTypes = new Dictionary<AssignmentReducedKey, Type>();
        c.discriminatedContextualTypes = new Dictionary<DiscriminatedContextualTypeKey, Type>();
        c.instantiationExpressionTypes = new Dictionary<InstantiationExpressionKey, Type>();
        c.substitutionTypes = new Dictionary<SubstitutionTypeKey, Type>();
        c.reverseMappedCache = new Dictionary<ReverseMappedTypeKey, Type>();
        c.reverseHomomorphicMappedCache = new Dictionary<ReverseMappedTypeKey, Type>();
        c.iterationTypesCache = new Dictionary<IterationTypesKey, IterationTypes>();
        c.undefinedSymbol = c.newSymbol(SymbolFlags.Property, "undefined");
        c.argumentsSymbol = c.newSymbol(SymbolFlags.Property, "arguments");
        c.requireSymbol = c.newSymbol(SymbolFlags.Property, "require");
        c.unknownSymbol = c.newSymbol(SymbolFlags.Property, "unknown");
        c.unresolvedSymbols = new Dictionary<string, Symbol>();
        c.errorTypes = new Dictionary<CacheHashKey, Type>();
        c.moduleSymbols = new Dictionary<Node, Symbol>();
        c.globalThisSymbol = c.newSymbolEx(SymbolFlags.Module, "globalThis", CheckFlags.Readonly);
        c.globalThisSymbol.SetExports(c.globals, c.symbolExtraArena);
        c.globals.Set(c.globalThisSymbol.Name(), c.globalThisSymbol);
        c.resolveName = c.createNameResolver().Resolve;
        c.resolveNameForSymbolSuggestion = c.createNameResolverForSuggestion().Resolve;
        c.tupleTypes = new Dictionary<CacheHashKey, Type>();
        c.unionTypes = new Dictionary<CacheHashKey, Type>();
        c.unionOfUnionTypes = new Dictionary<UnionOfUnionKey, Type>();
        c.intersectionTypes = new Dictionary<CacheHashKey, Type>();
        c.propertiesTypes = new Dictionary<PropertiesTypesKey, Type>();
        c.patternForType = new Dictionary<Type, Node>();
        c.contextFreeTypes = new Dictionary<Node, Type>();
        c.anyType = c.newIntrinsicType(TypeFlags.Any, "any");
        c.autoType = c.newIntrinsicTypeEx(TypeFlags.Any, "any", ObjectFlags.NonInferrableType);
        c.wildcardType = c.newIntrinsicType(TypeFlags.Any, "any");
        c.blockedStringType = c.newIntrinsicType(TypeFlags.Any, "any");
        c.errorType = c.newIntrinsicType(TypeFlags.Any, "error");
        c.unresolvedType = c.newIntrinsicType(TypeFlags.Any, "unresolved");
        c.nonInferrableAnyType = c.newIntrinsicTypeEx(TypeFlags.Any, "any", ObjectFlags.ContainsWideningType);
        c.intrinsicMarkerType = c.newIntrinsicType(TypeFlags.Any, "intrinsic");
        c.unknownType = c.newIntrinsicType(TypeFlags.Unknown, "unknown");
        c.undefinedType = c.newIntrinsicType(TypeFlags.Undefined, "undefined");
        c.undefinedWideningType = c.createWideningType(c.undefinedType);
        c.missingType = c.newIntrinsicType(TypeFlags.Undefined, "undefined");
        c.undefinedOrMissingType = CoreUtil.IfElse(c.exactOptionalPropertyTypes, c.missingType, c.undefinedType);
        c.optionalType = c.newIntrinsicType(TypeFlags.Undefined, "undefined");
        c.nullType = c.newIntrinsicType(TypeFlags.Null, "null");
        c.nullWideningType = c.createWideningType(c.nullType);
        c.stringType = c.newIntrinsicType(TypeFlags.String, "string");
        c.numberType = c.newIntrinsicType(TypeFlags.Number, "number");
        c.bigintType = c.newIntrinsicType(TypeFlags.BigInt, "bigint");
        c.regularFalseType = c.newLiteralType(TypeFlags.BooleanLiteral, false, null);
        c.falseType = c.newLiteralType(TypeFlags.BooleanLiteral, false, c.regularFalseType);
        c.regularFalseType.AsLiteralType().freshType = c.falseType;
        c.falseType.AsLiteralType().freshType = c.falseType;
        c.regularTrueType = c.newLiteralType(TypeFlags.BooleanLiteral, true, null);
        c.trueType = c.newLiteralType(TypeFlags.BooleanLiteral, true, c.regularTrueType);
        c.regularTrueType.AsLiteralType().freshType = c.trueType;
        c.trueType.AsLiteralType().freshType = c.trueType;
        c.booleanType = c.getUnionType([c.regularFalseType, c.regularTrueType]);
        c.esSymbolType = c.newIntrinsicType(TypeFlags.ESSymbol, "symbol");
        c.voidType = c.newIntrinsicType(TypeFlags.Void, "void");
        c.neverType = c.newIntrinsicType(TypeFlags.Never, "never");
        c.silentNeverType = c.newIntrinsicTypeEx(TypeFlags.Never, "never", ObjectFlags.NonInferrableType);
        c.implicitNeverType = c.newIntrinsicType(TypeFlags.Never, "never");
        c.unreachableNeverType = c.newIntrinsicType(TypeFlags.Never, "never");
        c.nonPrimitiveType = c.newIntrinsicType(TypeFlags.NonPrimitive, "object");
        c.stringOrNumberType = c.getUnionType([c.stringType, c.numberType]);
        c.stringNumberSymbolType = c.getUnionType([c.stringType, c.numberType, c.esSymbolType]);
        c.numberOrBigIntType = c.getUnionType([c.numberType, c.bigintType]);
        c.numericStringType = c.getTemplateLiteralType(["", ""], [c.numberType]); // The `${number}` type
        c.templateConstraintType = c.getUnionType([c.stringType, c.numberType, c.booleanType, c.bigintType, c.nullType, c.undefinedType]);
        c.uniqueLiteralType = c.newIntrinsicType(TypeFlags.Never, "never"); // Special `never` flagged by union reduction to behave as a literal
        c.uniqueLiteralMapper = newFunctionTypeMapper(c.getUniqueLiteralTypeForTypeParameter);
        c.reportUnreliableMapper = newFunctionTypeMapper(c.reportUnreliableWorker);
        c.reportUnmeasurableMapper = newFunctionTypeMapper(c.reportUnmeasurableWorker);
        c.restrictiveMapper = newFunctionTypeMapper(c.restrictiveMapperWorker);
        c.permissiveMapper = newFunctionTypeMapper(c.permissiveMapperWorker);
        c.emptyObjectType = c.newAnonymousType(null /*symbol*/, null, null, null, null);
        c.emptyJsxObjectType = c.newAnonymousType(null /*symbol*/, null, null, null, null);
        c.emptyFreshJsxObjectType = c.newAnonymousType(null /*symbol*/, null, null, null, null);
        c.emptyTypeLiteralType = c.newAnonymousType(c.newSymbol(SymbolFlags.TypeLiteral, AstUtil.InternalSymbolNameType), null, null, null, null);
        c.unknownEmptyObjectType = c.newAnonymousType(null /*symbol*/, null, null, null, null);
        c.unknownUnionType = c.createUnknownUnionType();
        c.emptyGenericType = c.newAnonymousType(null /*symbol*/, null, null, null, null);
        c.emptyGenericType.AsObjectType().instantiations = new Dictionary<CacheHashKey, Type>();
        c.anyFunctionType = c.newAnonymousType(null /*symbol*/, null, null, null, null);
        c.anyFunctionType.objectFlags |= ObjectFlags.NonInferrableType;
        c.noConstraintType = c.newAnonymousType(null /*symbol*/, null, null, null, null);
        c.circularConstraintType = c.newAnonymousType(null /*symbol*/, null, null, null, null);
        c.resolvingDefaultType = c.newAnonymousType(null /*symbol*/, null, null, null, null);
        c.markerSuperType = c.newTypeParameter(null);
        c.markerSubType = c.newTypeParameter(null);
        c.markerSubType.AsTypeParameter().constraint = c.markerSuperType;
        c.markerOtherType = c.newTypeParameter(null);
        c.markerSuperTypeForCheck = c.newTypeParameter(null);
        c.markerSubTypeForCheck = c.newTypeParameter(null);
        c.markerSubTypeForCheck.AsTypeParameter().constraint = c.markerSuperTypeForCheck;
        c.noTypePredicate = new TypePredicate { kind = TypePredicateKind.Identifier, parameterIndex = 0, parameterName = "<<unresolved>>", t = c.anyType };
        c.anySignature = c.newSignature(SignatureFlags.None, null, null, null, null, c.anyType, null, 0);
        c.unknownSignature = c.newSignature(SignatureFlags.None, null, null, null, null, c.errorType, null, 0);
        c.resolvingSignature = c.newSignature(SignatureFlags.None, null, null, null, null, c.anyType, null, 0);
        c.silentNeverSignature = c.newSignature(SignatureFlags.None, null, null, null, null, c.silentNeverType, null, 0);
        c.cachedArgumentsReferenced = new Dictionary<Node, bool>();
        c.enumNumberIndexInfo = new IndexInfo { keyType = c.numberType, valueType = c.stringType, isReadonly = true };
        c.anyBaseTypeIndexInfo = new IndexInfo { keyType = c.stringType, valueType = c.anyType, isReadonly = false };
        c.emptyStringType = c.getStringLiteralType("");
        c.zeroType = c.getNumberLiteralType(0);
        c.zeroBigIntType = c.getBigIntLiteralType(default(PseudoBigInt));
        c.typeofType = c.getUnionType(CoreUtil.Map<string, Type>(sortedKeys(typeofNEFacts), c.getStringLiteralType));
        c.flowLoopCache = new Dictionary<FlowLoopKey, Type>();
        c.flowNodeReachable = new Dictionary<FlowNode, bool>();
        c.flowNodePostSuper = new Dictionary<FlowNode, bool>();
        c.subtypeRelation = new Relation();
        c.strictSubtypeRelation = new Relation();
        c.assignableRelation = new Relation();
        c.comparableRelation = new Relation();
        c.identityRelation = new Relation();
        c.enumRelation = new Dictionary<EnumRelationKey, RelationComparisonResult>();
        c.moduleImportAttributesTypes = new Dictionary<Symbol, Type>();
        c.getGlobalESSymbolType = c.getGlobalTypeResolver("Symbol", 0 /*arity*/, false /*reportErrors*/);
        c.getGlobalBigIntType = c.getGlobalTypeResolver("BigInt", 0 /*arity*/, false /*reportErrors*/);
        c.getGlobalImportMetaType = c.getGlobalTypeResolver("ImportMeta", 0 /*arity*/, true /*reportErrors*/);
        c.getGlobalImportAttributesType = c.getGlobalTypeResolver("ImportAttributes", 0 /*arity*/, false /*reportErrors*/);
        c.getGlobalImportAttributesTypeChecked = c.getGlobalTypeResolver("ImportAttributes", 0 /*arity*/, true /*reportErrors*/);
        c.getGlobalNonNullableTypeAliasOrNil = c.getGlobalTypeAliasResolver("NonNullable", 1 /*arity*/, false /*reportErrors*/);
        c.getGlobalExtractSymbol = c.getGlobalTypeAliasResolver("Extract", 2 /*arity*/, true /*reportErrors*/);
        c.getGlobalDisposableType = c.getGlobalTypeResolver("Disposable", 0 /*arity*/, true /*reportErrors*/);
        c.getGlobalAsyncDisposableType = c.getGlobalTypeResolver("AsyncDisposable", 0 /*arity*/, true /*reportErrors*/);
        c.getGlobalAwaitedSymbol = c.getGlobalTypeAliasResolver("Awaited", 1 /*arity*/, true /*reportErrors*/);
        c.getGlobalAwaitedSymbolOrNil = c.getGlobalTypeAliasResolver("Awaited", 1 /*arity*/, false /*reportErrors*/);
        c.getGlobalNaNSymbolOrNil = c.getGlobalValueSymbolResolver("NaN", false /*reportErrors*/);
        c.getGlobalRecordSymbol = c.getGlobalTypeAliasResolver("Record", 2 /*arity*/, true /*reportErrors*/);
        c.getGlobalTemplateStringsArrayType = c.getGlobalTypeResolver("TemplateStringsArray", 0 /*arity*/, true /*reportErrors*/);
        c.getGlobalESSymbolConstructorSymbolOrNil = c.getGlobalValueSymbolResolver("Symbol", false /*reportErrors*/);
        c.getGlobalESSymbolConstructorTypeSymbolOrNil = c.getGlobalTypeSymbolResolver("SymbolConstructor", false /*reportErrors*/);
        c.getGlobalImportCallOptionsType = c.getGlobalTypeResolver("ImportCallOptions", 0 /*arity*/, false /*reportErrors*/);
        c.getGlobalImportCallOptionsTypeChecked = c.getGlobalTypeResolver("ImportCallOptions", 0 /*arity*/, true /*reportErrors*/);
        c.getGlobalPromiseType = c.getGlobalTypeResolver("Promise", 1 /*arity*/, false /*reportErrors*/);
        c.getGlobalPromiseTypeChecked = c.getGlobalTypeResolver("Promise", 1 /*arity*/, true /*reportErrors*/);
        c.getGlobalPromiseLikeType = c.getGlobalTypeResolver("PromiseLike", 1 /*arity*/, true /*reportErrors*/);
        c.getGlobalAbstractModuleSourceType = c.getGlobalTypeResolver("AbstractModuleSource", 0 /*arity*/, true /*reportErrors*/);
        c.getGlobalPromiseConstructorSymbol = c.getGlobalValueSymbolResolver("Promise", true /*reportErrors*/);
        c.getGlobalPromiseConstructorSymbolOrNil = c.getGlobalValueSymbolResolver("Promise", false /*reportErrors*/);
        c.getGlobalOmitSymbol = c.getGlobalTypeAliasResolver("Omit", 2 /*arity*/, true /*reportErrors*/);
        c.getGlobalNoInferSymbolOrNil = c.getGlobalTypeAliasResolver("NoInfer", 1 /*arity*/, false /*reportErrors*/);
        c.getGlobalIteratorType = c.getGlobalTypeResolver("Iterator", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalIterableType = c.getGlobalTypeResolver("Iterable", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalIterableTypeChecked = c.getGlobalTypeResolver("Iterable", 3 /*arity*/, true /*reportErrors*/);
        c.getGlobalIterableIteratorType = c.getGlobalTypeResolver("IterableIterator", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalIterableIteratorTypeChecked = c.getGlobalTypeResolver("IterableIterator", 3 /*arity*/, true /*reportErrors*/);
        c.getGlobalIteratorObjectType = c.getGlobalTypeResolver("IteratorObject", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalGeneratorType = c.getGlobalTypeResolver("Generator", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalAsyncIteratorType = c.getGlobalTypeResolver("AsyncIterator", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalAsyncIterableType = c.getGlobalTypeResolver("AsyncIterable", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalAsyncIterableTypeChecked = c.getGlobalTypeResolver("AsyncIterable", 3 /*arity*/, true /*reportErrors*/);
        c.getGlobalAsyncIterableIteratorType = c.getGlobalTypeResolver("AsyncIterableIterator", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalAsyncIterableIteratorTypeChecked = c.getGlobalTypeResolver("AsyncIterableIterator", 3 /*arity*/, true /*reportErrors*/);
        c.getGlobalAsyncIteratorObjectType = c.getGlobalTypeResolver("AsyncIteratorObject", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalAsyncGeneratorType = c.getGlobalTypeResolver("AsyncGenerator", 3 /*arity*/, false /*reportErrors*/);
        c.getGlobalIteratorYieldResultType = c.getGlobalTypeResolver("IteratorYieldResult", 1 /*arity*/, false /*reportErrors*/);
        c.getGlobalIteratorReturnResultType = c.getGlobalTypeResolver("IteratorReturnResult", 1 /*arity*/, false /*reportErrors*/);
        c.getGlobalTypedPropertyDescriptorType = c.getGlobalTypeResolver("TypedPropertyDescriptor", 1 /*arity*/, true /*reportErrors*/);
        c.getGlobalClassDecoratorContextType = c.getGlobalTypeResolver("ClassDecoratorContext", 1 /*arity*/, true /*reportErrors*/);
        c.getGlobalClassMethodDecoratorContextType = c.getGlobalTypeResolver("ClassMethodDecoratorContext", 2 /*arity*/, true /*reportErrors*/);
        c.getGlobalClassGetterDecoratorContextType = c.getGlobalTypeResolver("ClassGetterDecoratorContext", 2 /*arity*/, true /*reportErrors*/);
        c.getGlobalClassSetterDecoratorContextType = c.getGlobalTypeResolver("ClassSetterDecoratorContext", 2 /*arity*/, true /*reportErrors*/);
        c.getGlobalClassAccessorDecoratorContextType = c.getGlobalTypeResolver("ClassAccessorDecoratorContext", 2 /*arity*/, true /*reportErrors*/);
        c.getGlobalClassAccessorDecoratorTargetType = c.getGlobalTypeResolver("ClassAccessorDecoratorTarget", 2 /*arity*/, true /*reportErrors*/);
        c.getGlobalClassAccessorDecoratorResultType = c.getGlobalTypeResolver("ClassAccessorDecoratorResult", 2 /*arity*/, true /*reportErrors*/);
        c.getGlobalClassFieldDecoratorContextType = c.getGlobalTypeResolver("ClassFieldDecoratorContext", 2 /*arity*/, true /*reportErrors*/);
        c.initializeClosures();
        c.initializeIterationResolvers();
        c.initializeChecker();
        return (c, c.mu);
    }
}

public sealed partial class Checker
{
    internal Type reportUnreliableWorker(Type t)
    {
        if (t == markerSuperType || t == markerSubType || t == markerOtherType)
        {
            reliabilityFlags |= RelationComparisonResult.ReportsUnreliable;
        }
        return t;
    }

    internal Type reportUnmeasurableWorker(Type t)
    {
        if (t == markerSuperType || t == markerSubType || t == markerOtherType)
        {
            reliabilityFlags |= RelationComparisonResult.ReportsUnmeasurable;
        }
        return t;
    }

    // Resolve to the global class or interface by the given name and arity, or emptyObjectType/emptyGenericType otherwise
    internal Func<Type> getGlobalTypeResolver(string name, int arity, bool reportErrors) =>
        CoreUtil.Memoize(() => getGlobalType(name, arity, reportErrors));

    // Resolve to the global type alias symbol by the given name and arity, or nil otherwise
    internal Func<Symbol> getGlobalTypeAliasResolver(string name, int arity, bool reportErrors) =>
        CoreUtil.Memoize(() => getGlobalTypeAliasSymbol(name, arity, reportErrors));

    // Resolve to the global value symbol by the given name, or nil otherwise
    internal Func<Symbol> getGlobalValueSymbolResolver(string name, bool reportErrors) =>
        CoreUtil.Memoize(() => getGlobalSymbol(name, SymbolFlags.Value, CoreUtil.IfElse(reportErrors, Diagnostics.Cannot_find_global_value_0, null)));

    internal Func<Symbol> getGlobalTypeSymbolResolver(string name, bool reportErrors) =>
        CoreUtil.Memoize(() => getGlobalSymbol(name, SymbolFlags.Type, CoreUtil.IfElse(reportErrors, Diagnostics.Cannot_find_global_type_0, null)));

    internal Func<Type[]> getGlobalTypesResolver(string[] names, int arity, bool reportErrors) =>
        CoreUtil.Memoize(() => CoreUtil.Map<string, Type>(names, name => getGlobalType(name, arity, reportErrors)));

    internal Symbol getGlobalTypeAliasSymbol(string name, int arity, bool reportErrors)
    {
        var symbol = getGlobalSymbol(name, SymbolFlags.TypeAlias, CoreUtil.IfElse(reportErrors, Diagnostics.Cannot_find_global_type_0, null));
        if (symbol == null)
        {
            return null;
        }
        // Resolve the declared type of the symbol. This resolves type parameters for the type alias so that we can check arity.
        getDeclaredTypeOfSymbol(symbol);
        if (len(typeAliasLinks.Get(symbol).typeParameters) != arity)
        {
            if (reportErrors)
            {
                var decl = CoreUtil.Find<Node>(symbol.Declarations(), AstUtil.IsTypeAliasDeclaration);
                error(decl, Diagnostics.Global_type_0_must_have_1_type_parameter_s, AstUtil.SymbolName(symbol), arity);
            }
            return null;
        }
        return symbol;
    }

    public Type[] GetTypeAliasTypeParameters(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.TypeAlias) == 0)
        {
            throw new InvalidOperationException("Attempted to fetch type alias parameters for non-type-alias symbol");
        }
        getDeclaredTypeOfSymbol(symbol);
        return typeAliasLinks.Get(symbol).typeParameters;
    }

    internal Type getGlobalType(string name, int arity, bool reportErrors)
    {
        var symbol = getGlobalSymbol(name, SymbolFlags.Type, CoreUtil.IfElse(reportErrors, Diagnostics.Cannot_find_global_type_0, null));
        if (symbol != null)
        {
            if ((symbol.Flags() & (SymbolFlags.Class | SymbolFlags.Interface)) != 0)
            {
                var t = getDeclaredTypeOfSymbol(symbol);
                if (len(t.AsInterfaceType().TypeParameters()) == arity)
                {
                    return t;
                }
                if (reportErrors)
                {
                    error(getGlobalTypeDeclaration(symbol), Diagnostics.Global_type_0_must_have_1_type_parameter_s, AstUtil.SymbolName(symbol), arity);
                }
            }
            else if (reportErrors)
            {
                error(getGlobalTypeDeclaration(symbol), Diagnostics.Global_type_0_must_be_a_class_or_interface_type, AstUtil.SymbolName(symbol));
            }
        }
        if (arity != 0)
        {
            return emptyGenericType;
        }
        return emptyObjectType;
    }

    internal Symbol getGlobalSymbol(string name, SymbolFlags meaning, Message diagnostic) =>
        // Don't track references for global symbols anyway, so value if `isReference` is arbitrary
        resolveName(null, name, meaning, diagnostic, false /*isUse*/, false /*excludeGlobals*/);

    internal void initializeClosures()
    {
        isPrimitiveOrObjectOrEmptyType = (Type t) => (t.flags & (TypeFlags.Primitive | TypeFlags.NonPrimitive)) != 0 || IsEmptyAnonymousObjectType(t);
        couldContainTypeVariables = couldContainTypeVariablesWorker;
        isStringIndexSignatureOnlyType = isStringIndexSignatureOnlyTypeWorker;
        markNodeAssignments = markNodeAssignmentsWorker;
        compareTypesAssignable = compareTypesAssignableWorker;
    }

    internal bool containsMissingType(Type t) =>
        t == missingType || (t.flags & TypeFlags.Union) != 0 && t.Types()[0] == missingType;

    internal void initializeIterationResolvers()
    {
        syncIterationTypesResolver = new IterationTypesResolver
        {
            iteratorSymbolName = "iterator",
            getGlobalIteratorType = getGlobalIteratorType,
            getGlobalIterableType = getGlobalIterableType,
            getGlobalIterableTypeChecked = getGlobalIterableTypeChecked,
            getGlobalIterableIteratorType = getGlobalIterableIteratorType,
            getGlobalIterableIteratorTypeChecked = getGlobalIterableIteratorTypeChecked,
            getGlobalIteratorObjectType = getGlobalIteratorObjectType,
            getGlobalGeneratorType = getGlobalGeneratorType,
            getGlobalBuiltinIteratorTypes = getGlobalTypesResolver(["ArrayIterator", "MapIterator", "SetIterator", "StringIterator"], 1, false /*reportErrors*/),
            resolveIterationType = static (Type t, Node errorNode) => t,
            mustHaveANextMethodDiagnostic = Diagnostics.An_iterator_must_have_a_next_method,
            mustBeAMethodDiagnostic = Diagnostics.The_0_property_of_an_iterator_must_be_a_method,
            mustHaveAValueDiagnostic = Diagnostics.The_type_returned_by_the_0_method_of_an_iterator_must_have_a_value_property,
        };
        asyncIterationTypesResolver = new IterationTypesResolver
        {
            iteratorSymbolName = "asyncIterator",
            getGlobalIteratorType = getGlobalAsyncIteratorType,
            getGlobalIterableType = getGlobalAsyncIterableType,
            getGlobalIterableTypeChecked = getGlobalAsyncIterableTypeChecked,
            getGlobalIterableIteratorType = getGlobalAsyncIterableIteratorType,
            getGlobalIterableIteratorTypeChecked = getGlobalAsyncIterableIteratorTypeChecked,
            getGlobalIteratorObjectType = getGlobalAsyncIteratorObjectType,
            getGlobalGeneratorType = getGlobalAsyncGeneratorType,
            getGlobalBuiltinIteratorTypes = getGlobalTypesResolver(["ReadableStreamAsyncIterator"], 1, false /*reportErrors*/),
            resolveIterationType = (Type t, Node errorNode) =>
                getAwaitedTypeEx(t, errorNode, Diagnostics.Type_of_await_operand_must_either_be_a_valid_promise_or_must_not_contain_a_callable_then_member),
            mustHaveANextMethodDiagnostic = Diagnostics.An_async_iterator_must_have_a_next_method,
            mustBeAMethodDiagnostic = Diagnostics.The_0_property_of_an_async_iterator_must_be_a_method,
            mustHaveAValueDiagnostic = Diagnostics.The_type_returned_by_the_0_method_of_an_async_iterator_must_be_a_promise_for_a_type_with_a_value_property,
        };
    }
}

public static partial class CheckerUtil
{
    internal static Dictionary<SourceFile, int> createFileIndexMap(SourceFile[] files)
    {
        var result = new Dictionary<SourceFile, int>(files.Length);
        for (var i = 0; i < files.Length; i++)
        {
            result[files[i]] = i;
        }
        return result;
    }

    internal static int countGlobalSymbols(SourceFile[] files)
    {
        var count = 0;
        foreach (var file in files)
        {
            if (!AstUtil.IsExternalOrCommonJSModule(file))
            {
                count += file.Locals.Len();
            }
        }
        return count;
    }

    internal static Node getGlobalTypeDeclaration(Symbol symbol)
    {
        foreach (var declaration in symbol.Declarations() ?? [])
        {
            switch (declaration.Kind)
            {
                case Kind.ClassDeclaration:
                case Kind.InterfaceDeclaration:
                case Kind.EnumDeclaration:
                case Kind.TypeAliasDeclaration:
                    return declaration;
            }
        }
        return null;
    }

    /// <summary>Go: <c>slices.Sorted(maps.Keys(m))</c> for string keys (code-point order).</summary>
    internal static string[] sortedKeys<V>(Dictionary<string, V> m)
    {
        var keys = new string[m.Count];
        m.Keys.CopyTo(keys, 0);
        GoSort.SortFunc(keys, StringUtil.CompareCodePoints);
        return keys;
    }
}
