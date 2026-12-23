// Ported from TypeScript v7.1.2: tsc/internal/api/session.go (what a checker answers), checker_serialization.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.JsNum;
using TsSharp.Json;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.Projects;
using TsSharp.Semver;
using CompletionList = TsSharp.LanguageServices.CompletionList;
using Program = TsSharp.Compiling.Program;
using Project = TsSharp.Projects.Project;
using Type = TsSharp.Checking.Type;

namespace TsSharp.Api;

public sealed partial class Session
{
    /// <summary>
    /// Answers a request with the checker that a project keeps for the API: the types that it gave a client are only good
    /// for that one.
    /// </summary>
    private object? Check<T>(Context ctx, JsonValue json, Func<CheckerSetup, T, object?> answer) where T : ILspReadable<T>, IProjectParams
    {
        T @params = Read<T>(json);
        SnapshotData data = GetSnapshot(@params.Snapshot);
        Program program = data.GetProgram(@params.Project);
        (Checker checker, Action done) = program.GetTypeChecker(CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.API));
        try
        {
            return answer(new CheckerSetup(data, program, checker, @params.Project), @params);
        }
        finally
        {
            done();
        }
    }

    private object? AnswerCheckerRequest(Context ctx, string method, JsonValue json) => method switch
    {
        "getProgramStatistics" => Check<GetProjectDiagnosticsParams>(ctx, json, static (c, _) => Statistics(c)),

        // Symbols and types of a place
        "getSymbolAtPosition" => Check<GetSymbolAtPositionParams>(ctx, json, static (c, p) => c.Symbol(SymbolAt(c, NodeAt(File(c, p.File), p.Position)))),
        "getSymbolsAtPositions" => Check<GetSymbolsAtPositionsParams>(ctx, json, static (c, p) =>
        {
            SourceFile file = File(c, p.File);
            return Array.ConvertAll(p.Positions, position => c.Symbol(SymbolAt(c, NodeAt(file, position))));
        }),
        "getSymbolAtLocation" => Check<GetSymbolAtLocationParams>(ctx, json, static (c, p) => c.Symbol(SymbolAt(c, c.ResolveNode(p.Location)))),
        "getSymbolsAtLocations" => Check<GetSymbolsAtLocationsParams>(ctx, json, static (c, p) =>
            Array.ConvertAll(p.Locations, location => c.Symbol(SymbolAt(c, c.ResolveNode(location))))),
        "getSymbolOfSourceFile" => Check<GetSymbolOfSourceFileParams>(ctx, json, static (c, p) => c.Symbol(SymbolAt(c, File(c, p.File)))),
        "getSymbolsOfSourceFiles" => Check<GetSymbolsOfSourceFilesParams>(ctx, json, static (c, p) =>
            Array.ConvertAll(p.Files, file => c.Symbol(SymbolAt(c, File(c, file))))),
        "getTypeAtLocation" => Check<GetTypeAtLocationParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetTypeAtLocation(c.ResolveNode(p.Location)))),
        "getTypeAtLocations" => Check<GetTypeAtLocationsParams>(ctx, json, static (c, p) =>
            Array.ConvertAll(p.Locations, location => c.Type(c.Checker.GetTypeAtLocation(c.ResolveNode(location))))),
        "getTypeAtPosition" => Check<GetTypeAtPositionParams>(ctx, json, static (c, p) => c.Type(TypeAt(c, NodeAt(File(c, p.File), p.Position)))),
        "getTypesAtPositions" => Check<GetTypesAtPositionsParams>(ctx, json, static (c, p) =>
        {
            SourceFile file = File(c, p.File);
            return Array.ConvertAll(p.Positions, position => c.Type(TypeAt(c, NodeAt(file, position))));
        }),
        "resolveName" => Check<ResolveNameParams>(ctx, json, static (c, p) =>
            c.Symbol(c.Checker.ResolveName(p.Name, c.ResolveLocation(p.Location, p.File, p.Position)!, (SymbolFlags)p.Meaning, p.ExcludeGlobals))),
        "getSymbolsInScope" => Check<GetSymbolsInScopeParams>(ctx, json, static (c, p) => c.Symbols(c.Checker.GetSymbolsInScope(
            c.ResolveLocation(p.Location, p.File, p.Position) ?? throw RequestException.Client("getSymbolsInScope requires a location"), (SymbolFlags)p.Meaning))),
        "getResolvedSignature" => Check<GetResolvedSignatureParams>(ctx, json, static (c, p) => c.Signature(c.Checker.GetResolvedSignature(c.ResolveNode(p.Location)))),
        "getContextualType" => Check<GetContextualTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetContextualType(c.ResolveNode(p.Location), ContextFlags.None))),
        "getContextualTypeForArgument" => Check<GetContextualTypeForArgumentParams>(ctx, json, static (c, p) =>
            c.Type(c.Checker.GetContextualTypeForArgumentAtIndex(c.ResolveNode(p.Location), p.Index))),
        "isContextSensitive" => Check<GetContextualTypeParams>(ctx, json, static (c, p) => c.Checker.IsContextSensitive(c.ResolveNode(p.Location))),
        "getTypeFromTypeNode" => Check<GetTypeFromTypeNodeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetTypeFromTypeNode(c.ResolveNode(p.Location)))),
        "getTypeOfAssignmentPattern" => Check<CheckerNodeParams>(ctx, json, static (c, p) =>
            c.Type(c.Checker.GetTypeOfAssignmentPattern(Expect(c.ResolveNode(p.Location), IsSupportedAssignmentPattern, "an object or array assignment pattern in an assignment or for-of initializer")))),
        "getShorthandAssignmentValueSymbol" => Check<GetTypeAtLocationParams>(ctx, json, static (c, p) =>
            c.Symbol(c.Checker.GetShorthandAssignmentValueSymbol(c.ResolveNode(p.Location)))),
        "getPropertySymbolOfDestructuringAssignment" => Check<CheckerNodeParams>(ctx, json, static (c, p) =>
            c.Symbol(c.Checker.GetPropertySymbolOfDestructuringAssignment(c.ResolveNode(p.Location)))),
        "getExportSpecifierLocalTargetSymbol" => Check<CheckerNodeParams>(ctx, json, static (c, p) =>
            c.Symbol(c.Checker.GetExportSpecifierLocalTargetSymbol(c.ResolveNode(p.Location)))),
        "getSymbolOfNode" => Check<CheckerNodeParams>(ctx, json, static (c, p) => c.Symbol(c.Checker.GetSymbolOfNode(c.ResolveNode(p.Location)))),
        "getSymbolOfDeclarationForChecker" => Check<CheckerNodeParams>(ctx, json, static (c, p) => c.Symbol(c.Checker.GetSymbolOfDeclaration(c.ResolveNode(p.Location)))),
        "getSymbolsOfParameterPropertyDeclaration" => Check<CheckerNodeParams>(ctx, json, static (c, p) =>
        {
            Node node = Expect(
                c.ResolveNode(p.Location), static node => AstUtil.IsParameterPropertyDeclaration(node, node.Parent) && AstUtil.IsIdentifier(node.Name()), "a parameter property with an identifier name");
            (Symbol parameter, Symbol property) = c.Checker.GetSymbolsOfParameterPropertyDeclaration(node, node.Name().Text());
            return new ParameterPropertySymbolsResponse { Parameter = c.Symbol(parameter), Property = c.Symbol(property) };
        }),
        "getSignatureFromDeclaration" => Check<CheckerNodeParams>(ctx, json, static (c, p) => c.Signature(c.Checker.GetSignatureFromDeclaration(c.ResolveNode(p.Location)))),
        "getConstantValue" => Check<CheckerNodeParams>(ctx, json, static (c, p) =>
        {
            object? value = c.Checker.GetConstantValue(c.ResolveNode(p.Location));
            return new ConstantValueResponse { IsNumber = value is Number, Value = Responses.LiteralValue(value) };
        }),
        "getJsxIntrinsicTagNamesAt" => Check<CheckerNodeParams>(ctx, json, static (c, p) => c.Symbols(c.Checker.GetJsxIntrinsicTagNamesAt(c.ResolveNode(p.Location)))),
        "isOptionalParameter" => Check<CheckerNodeParams>(ctx, json, static (c, p) =>
            c.Checker.IsOptionalParameter(Expect(c.ResolveNode(p.Location), AstUtil.IsParameterDeclaration, "a parameter declaration"))),
        "isImplementationOfOverload" => Check<CheckerNodeParams>(ctx, json, static (c, p) =>
            c.ResolveNode(p.Location) is var node && AstUtil.IsFunctionLike(node) && c.Checker.NewEmitResolver(PrinterUtil.NewEmitContext()).IsImplementationOfOverload(node)),
        "isValidPropertyAccess" => Check<IsValidPropertyAccessParams>(ctx, json, static (c, p) => c.Checker.IsValidPropertyAccess(
            Expect(c.ResolveNode(p.Location), static node => node.Kind is Kind.PropertyAccessExpression or Kind.QualifiedName or Kind.ImportType, "a property access, qualified name, or import type"),
            p.PropertyName)),

        // Of a symbol
        "getTypeOfSymbol" => Check<GetTypeOfSymbolParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetTypeOfSymbol(c.ResolveSymbol(p.Symbol)))),
        "getTypesOfSymbols" => Check<GetTypesOfSymbolsParams>(ctx, json, static (c, p) =>
            Array.ConvertAll(p.Symbols, symbol => c.Type(c.Checker.GetTypeOfSymbol(c.ResolveSymbol(symbol))))),
        "getDeclaredTypeOfSymbol" => Check<GetTypeOfSymbolParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetDeclaredTypeOfSymbol(c.ResolveSymbol(p.Symbol)))),
        "getNonMissingTypeOfSymbol" => Check<GetTypeOfSymbolParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetNonMissingTypeOfSymbol(c.ResolveSymbol(p.Symbol)))),
        "getTypeOfSymbolAtLocation" => Check<GetTypeOfSymbolAtLocationParams>(ctx, json, static (c, p) =>
            c.Type(c.Checker.GetTypeOfSymbolAtLocation(c.ResolveSymbol(p.Symbol), c.ResolveNode(p.Location)))),
        "getAliasedSymbol" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Symbol(c.Checker.GetAliasedSymbol(c.ResolveSymbol(p.Symbol)))),
        "getImmediateAliasedSymbol" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Symbol(c.Checker.GetImmediateAliasedSymbol(c.ResolveSymbol(p.Symbol)))),
        "getTargetSymbol" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Symbol(c.Checker.GetTargetSymbol(c.ResolveSymbol(p.Symbol)))),
        "getMergedSymbol" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Symbol(c.Checker.GetMergedSymbol(c.ResolveSymbol(p.Symbol)))),
        "getRootSymbols" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Symbols(c.Checker.GetRootSymbols(c.ResolveSymbol(p.Symbol)))),
        "getParentOfSymbolForChecker" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Symbol(c.Checker.GetParentOfSymbol(c.ResolveSymbol(p.Symbol)))),
        "getExportSymbolOfSymbolForChecker" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Symbol(c.Checker.GetExportSymbolOfSymbol(c.ResolveSymbol(p.Symbol)))),
        "getExportsOfModule" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Symbols(Sorted(c.Checker, c.Checker.GetExportsOfModule(c.ResolveSymbol(p.Symbol))))),
        "getMemberInModuleExports" => Check<GetMemberInModuleExportsParams>(ctx, json, static (c, p) =>
            c.Symbol(c.Checker.TryGetMemberInModuleExports(p.Name, c.ResolveSymbol(p.Symbol)))),
        "getSymbolFlags" => Check<GetSymbolFlagsParams>(ctx, json, static (c, p) => (uint)c.Checker.GetSymbolFlags(c.ResolveSymbol(p.Symbol), p.ExcludeTypeOnlyMeanings)),
        "getFullyQualifiedName" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Checker.GetFullyQualifiedName(c.ResolveSymbol(p.Symbol))),
        "getJsDocTags" => Check<CheckerSymbolParams>(ctx, json, static (c, p) =>
            LanguageServiceUtil.GetSymbolJSDocTags(c.ResolveSymbol(p.Symbol)).ConvertAll(static tag => new JSDocTagInfo { Name = tag.Name, Text = tag.Text }).ToArray()),
        "getDocumentationComment" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => LanguageServiceUtil.GetSymbolDocumentationComment(c.Checker, c.ResolveSymbol(p.Symbol))),
        "isReadonlySymbol" => Check<CheckerSymbolParams>(ctx, json, static (c, p) => c.Checker.IsReadonlySymbol(c.ResolveSymbol(p.Symbol))),
        "getReferencesToSymbolInFile" => Check<GetReferencesToSymbolInFileParams>(ctx, json, static (c, p) =>
        {
            Symbol symbol = c.ResolveSymbol(p.Symbol);
            IReadOnlyCollection<Node> nodes = c.Checker.GetReferencesToSymbolInFile(File(c, p.File), symbol) ?? [];
            var handles = new NodeHandle[nodes.Count];
            int count = 0;
            foreach (Node node in nodes)
            {
                handles[count++] = Responses.Node(node);
            }
            return handles;
        }),
        "getParentOfSymbol" => SymbolOfSymbol(Read<GetSymbolPropertyParams>(json), static symbol => symbol.Parent()),
        "getExportSymbolOfSymbol" => SymbolOfSymbol(Read<GetSymbolPropertyParams>(json), static symbol => symbol.ExportSymbol()),
        "getMembersOfSymbol" => SymbolsOfSymbol(ctx, Read<GetSymbolPropertyParams>(json), static symbol => symbol.Members()),
        "getExportsOfSymbol" => SymbolsOfSymbol(ctx, Read<GetSymbolPropertyParams>(json), static symbol => symbol.Exports()),

        // Of a type
        "getSymbolOfType" => SymbolOfType(Read<GetTypePropertyParams>(json), static type => type.Symbol()),
        "getAliasSymbolOfType" => SymbolOfType(Read<GetTypePropertyParams>(json), static type => type.Alias()?.Symbol()),
        "getTargetOfType" => TypeOfType(ctx, json, static type => type.Target()),
        "getFreshTypeOfType" => TypeOfType(ctx, json, static type => type.AsLiteralType().FreshType()),
        "getRegularTypeOfType" => TypeOfType(ctx, json, static type => type.AsLiteralType().RegularType()),
        "getOriginOfType" => TypeOfType(ctx, json, static type => type.AsUnionType().Origin()),
        "getThisTypeOfType" => TypeOfType(ctx, json, static type => type.AsInterfaceType().ThisType()),
        "getObjectTypeOfType" => TypeOfType(ctx, json, static type => type.AsIndexedAccessType().ObjectType()),
        "getIndexTypeOfType" => TypeOfType(ctx, json, static type => type.AsIndexedAccessType().IndexType()),
        "getCheckTypeOfType" => TypeOfType(ctx, json, static type => type.AsConditionalType().CheckType()),
        "getExtendsTypeOfType" => TypeOfType(ctx, json, static type => type.AsConditionalType().ExtendsType()),
        "getBaseTypeOfType" => TypeOfType(ctx, json, static type => type.AsSubstitutionType().BaseType()),
        "getConstraintOfType" => TypeOfType(ctx, json, static type => type.AsSubstitutionType().SubstConstraint()),
        "getTypeParameterOfMappedType" => TypeOfType(ctx, json, static type => type.AsMappedType().TypeParameter()),
        "getConstraintTypeOfMappedType" => TypeOfType(ctx, json, static type => type.AsMappedType().ConstraintType()),
        "getNameTypeOfMappedType" => TypeOfType(ctx, json, static type => type.AsMappedType().NameType()),
        "getTemplateTypeOfMappedType" => TypeOfType(ctx, json, static type => type.AsMappedType().TemplateType()),
        "getTypesOfType" => TypesOfType(ctx, json, static type => type.Types()),
        "getTypeParametersOfType" => TypesOfType(ctx, json, static type => type.AsInterfaceType().TypeParameters()),
        "getOuterTypeParametersOfType" => TypesOfType(ctx, json, static type => type.AsInterfaceType().OuterTypeParameters()),
        "getLocalTypeParametersOfType" => TypesOfType(ctx, json, static type => type.AsInterfaceType().LocalTypeParameters()),
        "getAliasTypeArgumentsOfType" => TypesOfType(ctx, json, static type => type.Alias()?.TypeArguments()),
        "getRootOfConditionalType" => Check<GetTypePropertyParams>(ctx, json, static (c, p) => ConditionalRoot(c, p)),
        "getTrueTypeOfConditionalType" => Check<GetTypePropertyParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetTrueTypeOfConditionalType(c.ResolveType(p.Type)))),
        "getFalseTypeOfConditionalType" => Check<GetTypePropertyParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetFalseTypeOfConditionalType(c.ResolveType(p.Type)))),
        "getAwaitedType" => Check<CheckerTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetAwaitedType(c.ResolveType(p.Type)))),
        "getBaseTypeOfLiteralType" => Check<GetBaseTypeOfLiteralTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetBaseTypeOfLiteralType(c.ResolveType(p.Type)))),
        "getNonNullableType" => Check<GetTypePropertyParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetNonNullableType(c.ResolveType(p.Type)))),
        "getNullableType" => Check<GetNullableTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetNullableType(c.ResolveType(p.Type), (TypeFlags)p.Flags))),
        "getWidenedType" => Check<GetWidenedTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetWidenedType(c.ResolveType(p.Type)))),
        "getApparentType" => Check<GetTypePropertyParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetApparentType(c.ResolveType(p.Type)))),
        "getReducedType" => Check<GetTypePropertyParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetReducedType(c.ResolveType(p.Type)))),
        "getBaseTypes" => Check<CheckerTypeParams>(ctx, json, static (c, p) => c.Types(c.Checker.GetBaseTypes(c.ResolveType(p.Type)))),
        "getPropertiesOfType" => Check<CheckerTypeParams>(ctx, json, static (c, p) => c.Symbols(c.Checker.GetPropertiesOfType(c.ResolveType(p.Type)))),
        "getApparentPropertiesOfType" => Check<GetTypePropertyParams>(ctx, json, static (c, p) => c.Symbols(c.Checker.GetApparentProperties(c.ResolveType(p.Type)))),
        "getPropertyOfType" => Check<GetPropertyOfTypeParams>(ctx, json, static (c, p) => c.Symbol(c.Checker.GetPropertyOfType(c.ResolveType(p.Type), p.Name))),
        "getTypeOfPropertyOfType" => Check<GetPropertyOfTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetTypeOfPropertyOfType(c.ResolveType(p.Type), p.Name))),
        "getPrivateIdentifierPropertyOfType" => Check<GetPrivateIdentifierPropertyOfTypeParams>(ctx, json, static (c, p) =>
            c.Symbol(c.Checker.GetPrivateIdentifierPropertyOfType(c.ResolveType(p.Type), p.Name, c.ResolveNode(p.Location)))),
        "getSignaturesOfType" => Check<GetSignaturesOfTypeParams>(ctx, json, static (c, p) =>
            Array.ConvertAll(c.Checker.GetSignaturesOfType(c.ResolveType(p.Type), (SignatureKind)p.Kind) ?? [], c.Signature)),
        "getIndexInfosOfType" => Check<CheckerTypeParams>(ctx, json, static (c, p) =>
            Array.ConvertAll(c.Checker.GetIndexInfosOfType(c.ResolveType(p.Type)) ?? [], c.IndexInfo)),
        "getIndexInfoOfType" => Check<GetIndexInfoOfTypeParams>(ctx, json, static (c, p) => c.IndexInfo(c.Checker.GetIndexInfoOfType(c.ResolveType(p.Type), (IndexKind)p.Kind switch
        {
            IndexKind.String => c.Checker.GetStringType(),
            IndexKind.Number => c.Checker.GetNumberType(),
            _ => throw RequestException.Client($"invalid index kind {p.Kind}"),
        }))),
        "getConstraintOfTypeParameter" => Check<GetTypePropertyParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetConstraintOfTypeParameter(c.ResolveType(p.Type)))),
        "getBaseConstraintOfType" => Check<CheckerTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetBaseConstraintOfType(c.ResolveType(p.Type)))),
        "getDefaultFromTypeParameter" => Check<GetTypePropertyParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetDefaultFromTypeParameter(c.ResolveType(p.Type)))),
        "getTypeArguments" => Check<CheckerTypeParams>(ctx, json, static (c, p) => c.Types(c.Checker.GetTypeArguments(c.ResolveType(p.Type)))),
        "isArrayType" => Check<CheckerTypeParams>(ctx, json, static (c, p) => c.Checker.IsArrayType(c.ResolveType(p.Type))),
        "isArrayLikeType" => Check<IsArrayLikeTypeParams>(ctx, json, static (c, p) => c.Checker.IsArrayLikeType(c.ResolveType(p.Type))),
        "isTypeAssignableTo" => Check<IsTypeAssignableToParams>(ctx, json, static (c, p) =>
        {
            Type source = c.ResolveType(p.Source);
            return c.Checker.IsTypeAssignableTo(source, c.ResolveType(p.Target));
        }),

        // Of a signature
        "getTypeParametersOfSignature" => Check<GetSignaturePropertyParams>(ctx, json, static (c, p) => c.Types(c.ResolveSignature(p.Signature).TypeParameters())),
        "getParametersOfSignature" => OfSignature(json, static (data, project, signature) =>
            Array.ConvertAll(signature.Parameters() ?? [], parameter => data.Symbol(parameter, project))),
        "getThisParameterOfSignature" => OfSignature(json, static (data, project, signature) => data.Symbol(signature.ThisParameter(), project)),
        "getTargetOfSignature" => OfSignature(json, static (data, project, signature) => data.Signature(project, signature.Target())),
        "getTypeArgumentsForResolvedSignature" => Check<GetSignaturePropertyParams>(ctx, json, static (c, p) =>
            c.Types(c.Checker.GetTypeArgumentsForResolvedSignature(c.ResolveSignature(p.Signature)))),
        "getReturnTypeOfSignature" => Check<GetSignaturePropertyParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetReturnTypeOfSignature(c.ResolveSignature(p.Signature)))),
        "getRestTypeOfSignature" => Check<CheckerSignatureParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetRestTypeOfSignature(c.ResolveSignature(p.Signature)))),
        "getTypePredicateOfSignature" => Check<CheckerSignatureParams>(ctx, json, static (c, p) => c.Checker.GetTypePredicateOfSignature(c.ResolveSignature(p.Signature)) is not { } predicate
            ? null
            : new TypePredicateResponse
            {
                Kind = (int)predicate.Kind(),
                ParameterIndex = predicate.ParameterIndex(),
                ParameterName = predicate.ParameterName(),
                Type = c.Type(predicate.Type()),
            }),
        "getParameterType" => Check<GetParameterTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetTypeAtPosition(c.ResolveSignature(p.Signature), ParameterIndex(p)))),
        "getTypeParameterAtPosition" => Check<GetParameterTypeParams>(ctx, json, static (c, p) =>
            c.Type(c.Checker.GetTypeParameterAtPosition(c.ResolveSignature(p.Signature), ParameterIndex(p)))),

        // What a checker has of its own
        "getStringLiteralType" => Check<GetStringLiteralTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetStringLiteralType(p.Value))),
        "getNumberLiteralType" => Check<GetNumberLiteralTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetNumberLiteralType(Responses.NumberLiteralValue(p.Value)))),
        "getBigIntLiteralType" => Check<GetBigIntLiteralTypeParams>(ctx, json, static (c, p) => c.Type(c.Checker.GetBigIntLiteralType(new PseudoBigInt(p.Negative, p.Base10Value)))),
        "getAmbientModules" => Check<GetIntrinsicTypeParams>(ctx, json, static (c, _) => c.Symbols(Sorted(c.Checker, c.Checker.GetAmbientModules()))),
        "getAnyType" => Intrinsic(ctx, json, static checker => checker.GetAnyType()),
        "getStringType" => Intrinsic(ctx, json, static checker => checker.GetStringType()),
        "getNumberType" => Intrinsic(ctx, json, static checker => checker.GetNumberType()),
        "getBooleanType" => Intrinsic(ctx, json, static checker => checker.GetBooleanType()),
        "getVoidType" => Intrinsic(ctx, json, static checker => checker.GetVoidType()),
        "getUndefinedType" => Intrinsic(ctx, json, static checker => checker.GetUndefinedType()),
        "getNullType" => Intrinsic(ctx, json, static checker => checker.GetNullType()),
        "getNeverType" => Intrinsic(ctx, json, static checker => checker.GetNeverType()),
        "getUnknownType" => Intrinsic(ctx, json, static checker => checker.GetUnknownType()),
        "getBigIntType" => Intrinsic(ctx, json, static checker => checker.GetBigIntType()),
        "getESSymbolType" => Intrinsic(ctx, json, static checker => checker.GetESSymbolType()),
        "getNonPrimitiveType" => Intrinsic(ctx, json, static checker => checker.GetNonPrimitiveType()),
        "getFalseType" => Intrinsic(ctx, json, static checker => checker.GetFalseType()),
        "getTrueType" => Intrinsic(ctx, json, static checker => checker.GetTrueType()),
        "getWellKnownSymbols" => Check<GetIntrinsicTypeParams>(ctx, json, static (c, _) => new WellKnownSymbolsResponse
        {
            Unknown = c.Symbol(c.Checker.GetUnknownSymbol())!.Reference.Id,
            Undefined = c.Symbol(c.Checker.GetUndefinedSymbol())!.Reference.Id,
            Arguments = c.Symbol(c.Checker.GetArgumentsSymbol())!.Reference.Id,
        }),
        "getWellKnownSignatures" => Check<GetIntrinsicTypeParams>(ctx, json, static (c, _) => new WellKnownSignaturesResponse { Unknown = c.Signature(c.Checker.GetUnknownSignature())!.Id }),

        // Nodes and text for a type, a symbol or a signature
        "typeToTypeNode" => Check<TypeToTypeNodeParams>(ctx, json, static (c, p) =>
            Encode(c.Checker.TypeToTypeNode(c.ResolveType(p.Type), c.ResolveLocation(p.Location)!, (Flags)p.Flags, null!))),
        "signatureToSignatureDeclaration" => Check<SignatureToSignatureDeclarationParams>(ctx, json, static (c, p) =>
            Encode(c.Checker.SignatureToSignatureDeclaration(c.ResolveSignature(p.Signature), (Kind)p.Kind, c.ResolveLocation(p.Location)!, (Flags)p.Flags))),
        "symbolToEntityName" => Check<SymbolToNodeParams>(ctx, json, static (c, p) =>
            Encode(c.Checker.SymbolToEntityName(c.ResolveSymbol(p.Symbol), (SymbolFlags)p.Meaning, c.ResolveLocation(p.Location)!, (Flags)p.Flags))),
        "symbolToExpression" => Check<SymbolToNodeParams>(ctx, json, static (c, p) =>
            Encode(c.Checker.SymbolToExpression(c.ResolveSymbol(p.Symbol), (SymbolFlags)p.Meaning, c.ResolveLocation(p.Location)!, (Flags)p.Flags))),
        "symbolToParameterDeclaration" => Check<SymbolToDeclarationParams>(ctx, json, static (c, p) =>
            Encode(c.Checker.SymbolToParameterDeclaration(c.ResolveSymbol(p.Symbol), c.ResolveLocation(p.Location)!, (Flags)p.Flags))),
        "symbolToTypeParameterDeclarations" => Check<SymbolToDeclarationParams>(ctx, json, static (c, p) =>
            Array.ConvertAll(c.Checker.SymbolToTypeParameterDeclarations(c.ResolveSymbol(p.Symbol), c.ResolveLocation(p.Location)!, (Flags)p.Flags) ?? [], Encode)),
        "typeParameterToDeclaration" => Check<TypeToTypeNodeParams>(ctx, json, static (c, p) =>
        {
            Type parameter = c.ResolveType(p.Type);
            return (parameter.Flags() & TypeFlags.TypeParameter) != 0
                ? Encode(c.Checker.TypeParameterToDeclaration(parameter, c.ResolveLocation(p.Location)!, (Flags)p.Flags))
                : throw RequestException.Client("expected a type parameter");
        }),
        "indexInfoToIndexSignatureDeclaration" => Check<IndexInfoToIndexSignatureDeclarationParams>(ctx, json, static (c, p) => IndexSignature(c, p)),
        "typeToString" => Check<TypeToTypeNodeParams>(ctx, json, static (c, p) => c.Checker.TypeToStringEx(
            c.ResolveType(p.Type),
            c.ResolveLocation(p.Location)!,
            p.Flags != 0 ? (TypeFormatFlags)p.Flags : TypeFormatFlags.AllowUniqueESSymbolType | TypeFormatFlags.UseAliasDefinedOutsideCurrentScope,
            null!)),
        "signatureToString" => Check<SignatureToStringParams>(ctx, json, static (c, p) =>
            c.Checker.SignatureToStringEx(c.ResolveSignature(p.Signature), c.ResolveLocation(p.Location)!, (TypeFormatFlags)p.Flags, null!)),
        "symbolToString" => Check<SymbolToStringParams>(ctx, json, static (c, p) => c.Checker.SymbolToStringEx(
            c.ResolveSymbol(p.Symbol),
            c.ResolveLocation(p.Location)!,
            (SymbolFlags?)p.Meaning ?? SymbolFlags.All,
            (SymbolFormatFlags?)p.Flags ?? SymbolFormatFlags.AllowAnyNodeKind)),
        "typePredicateToString" => Check<TypePredicateToStringParams>(ctx, json, static (c, p) => TypePredicateText(c, p)),

        // What a language service answers, or an import adder
        "getImportAdderEdits" => GetImportAdderEdits(ctx, Read<GetImportAdderEditsParams>(json)),
        "getReferencedSymbolsForNode" => GetReferencedSymbolsForNode(ctx, Read<GetReferencedSymbolsForNodeParams>(json)),
        "getSignatureUsages" => GetSignatureUsages(ctx, Read<GetSignatureUsagesParams>(json)),
        "getCompletionsAtPosition" => GetCompletionsAtPosition(ctx, Read<GetCompletionsAtPositionParams>(json)),
        _ => s_unknown,
    };

    private static SourceFile File(CheckerSetup c, DocumentIdentifier file) => RequireSourceFile(c.Program, file);

    private static Node? NodeAt(SourceFile file, uint position) => AstNavUtil.GetTouchingPropertyName(file, (int)position);

    private static Symbol? SymbolAt(CheckerSetup c, Node? node) => node is null ? null : c.Checker.GetSymbolAtLocation(node);

    private static Type? TypeAt(CheckerSetup c, Node? node) => node is null ? null : c.Checker.GetTypeAtLocation(node);

    private static Node Expect(Node node, Func<Node, bool> isExpected, string expected) => isExpected(node) ? node : throw RequestException.Invalid("expected " + expected);

    private static int ParameterIndex(GetParameterTypeParams @params) => @params.Index >= 0 ? @params.Index : throw RequestException.Client("invalid parameter index");

    private static ReadOnlySpan<Symbol> Sorted(Checker checker, IReadOnlyCollection<Symbol>? symbols)
    {
        if (symbols is null or { Count: 0 })
        {
            return [];
        }
        Symbol[] sorted = [.. symbols];
        GoSort.SortFunc(sorted, checker.CompareSymbols);
        return sorted;
    }

    private static ProgramStatisticsResponse Statistics(CheckerSetup c)
    {
        int nodes = 0;
        int identifiers = 0;
        int symbols = (int)c.Checker.SymbolCount;
        foreach (SourceFile file in c.Program.GetSourceFiles())
        {
            nodes += file.NodeCount;
            identifiers += file.IdentifierCount;
            symbols += file.SymbolCount;
        }
        return new ProgramStatisticsResponse
        {
            NodeCount = nodes,
            IdentifierCount = identifiers,
            SymbolCount = symbols,
            TypeCount = c.Checker.TypeCount,
            InstantiationCount = c.Checker.TotalInstantiationCount,
            RelationCacheSizes = c.Checker.GetRelationCacheSizes(),
        };
    }

    private object? Intrinsic(Context ctx, JsonValue json, Func<Checker, Type> get) => Check<GetIntrinsicTypeParams>(ctx, json, (c, _) => c.Type(get(c.Checker)));

    private object? TypeOfType(Context ctx, JsonValue json, Func<Type, Type?> get) => Check<GetTypePropertyParams>(ctx, json, (c, p) => c.Type(get(c.ResolveType(p.Type))));

    private object? TypesOfType(Context ctx, JsonValue json, Func<Type, Type[]?> get) => Check<GetTypePropertyParams>(ctx, json, (c, p) => c.Types(get(c.ResolveType(p.Type))));

    private SymbolResponse? SymbolOfType(GetTypePropertyParams @params, Func<Type, Symbol?> get)
    {
        SnapshotData data = GetSnapshot(@params.Snapshot);
        return data.Symbol(get(data.ResolveType(@params.Project, @params.Type)), @params.Project);
    }

    private object? OfSignature(JsonValue json, Func<SnapshotData, Handle, Signature, object?> get)
    {
        GetSignaturePropertyParams @params = Read<GetSignaturePropertyParams>(json);
        SnapshotData data = GetSnapshot(@params.Snapshot);
        return get(data, @params.Project, data.ResolveSignature(@params.Project, @params.Signature));
    }

    /// <summary>
    /// A symbol for a request that needs no program. That of a file is held until <paramref name="lease"/> is
    /// disposed; that of a snapshot comes with its <paramref name="data"/>.
    /// </summary>
    private Symbol ResolveSymbol(SymbolReference reference, out SourceFileLease? lease, out SnapshotData? data)
    {
        lease = null;
        data = null;
        switch (reference.Kind)
        {
            case SymbolOwnerKind.File:
                if (reference.File is null || reference.Snapshot != 0 || reference.Project.Value != 0)
                {
                    throw RequestException.Client("invalid file symbol reference");
                }
                lease = AcquireCachedSourceFile(reference.File);
                if (SourceFileSymbols.Get(lease.SourceFile, reference.Id) is { } symbol)
                {
                    return symbol;
                }
                lease.Dispose();
                throw RequestException.Client($"symbol {reference.Id} not found in source file");
            case SymbolOwnerKind.Snapshot:
                if (reference.File is not null || reference.Snapshot == 0 || reference.Project.Value == 0)
                {
                    throw RequestException.Client("invalid snapshot symbol reference");
                }
                data = GetSnapshot(reference.Snapshot);
                return data.ResolveSymbol(reference.Id);
            default:
                throw RequestException.Client($"invalid symbol reference kind {(uint)reference.Kind}");
        }
    }

    private SymbolResponse? SymbolOfSymbol(GetSymbolPropertyParams @params, Func<Symbol, Symbol?> get)
    {
        Symbol symbol = ResolveSymbol(@params.Symbol, out SourceFileLease? lease, out SnapshotData? data);
        using (lease)
        {
            return get(symbol) is not { } result ? null : data is null ? Responses.FileSymbol(result) : data.Symbol(result, @params.Symbol.Project);
        }
    }

    /// <summary>The symbols of a table, in an order that is always the same.</summary>
    private object SymbolsOfSymbol(Context ctx, GetSymbolPropertyParams @params, Func<Symbol, SymbolTable?> get)
    {
        Symbol symbol = ResolveSymbol(@params.Symbol, out SourceFileLease? lease, out SnapshotData? data);
        using (lease)
        {
            SymbolTable? table = get(symbol);
            var symbols = new Symbol[table.Len()];
            int count = 0;
            foreach ((_, Symbol member) in table.All())
            {
                symbols[count++] = member;
            }
            if (data is null)
            {
                // They are all of this file, so that their places in it give an order without a checker.
                GoSort.SortFunc(symbols, CompareInFile);
                return Array.ConvertAll(symbols, Responses.FileSymbol);
            }
            Handle project = @params.Symbol.Project;
            if (symbols.Length > 1)
            {
                (Checker checker, Action done) = data.GetProgram(project).GetTypeChecker(CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.API));
                try
                {
                    GoSort.SortFunc(symbols, checker.CompareSymbols);
                }
                finally
                {
                    done();
                }
            }
            return Array.ConvertAll(symbols, member => data.Symbol(member, project));
        }
    }

    private static int CompareInFile(Symbol left, Symbol right)
    {
        Node[] leftDeclarations = left.Declarations() ?? [];
        Node[] rightDeclarations = right.Declarations() ?? [];
        if (leftDeclarations.Length != 0 != (rightDeclarations.Length != 0))
        {
            return leftDeclarations.Length != 0 ? -1 : 1;
        }
        int order = leftDeclarations.Length == 0 ? 0 : leftDeclarations[0].Pos().CompareTo(rightDeclarations[0].Pos());
        order = order != 0 ? order : StringUtil.CompareCodePoints(left.Name(), right.Name());
        return order != 0 ? order : AstUtil.GetSymbolId(left).CompareTo(AstUtil.GetSymbolId(right));
    }

    private static bool IsSupportedAssignmentPattern(Node node)
    {
        if (!AstUtil.IsAssignmentPattern(node))
        {
            return false;
        }
        Node parent = node.Parent;
        return parent.Kind switch
        {
            Kind.BinaryExpression => parent.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken && parent.AsBinaryExpression().Left == node,
            Kind.ForOfStatement => parent.Initializer() == node,
            Kind.PropertyAssignment => parent.Initializer() == node && IsSupportedAssignmentPattern(parent.Parent),
            Kind.ArrayLiteralExpression => IsSupportedAssignmentPattern(parent),
            _ => false,
        };
    }

    private static ConditionalTypeRootResponse ConditionalRoot(CheckerSetup c, GetTypePropertyParams @params)
    {
        Type type = c.ResolveType(@params.Type);
        if ((type.Flags() & TypeFlags.Conditional) == 0)
        {
            throw RequestException.Client($"type {@params.Type} is not conditional");
        }
        ConditionalRoot root = type.AsConditionalType().Root();
        return new ConditionalTypeRootResponse
        {
            CheckType = c.Type(root.CheckType())!,
            ExtendsType = c.Type(root.ExtendsType())!,
            IsDistributive = root.IsDistributive(),
            InferTypeParameters = c.Types(root.InferTypeParameters()),
            OuterTypeParameters = c.Types(root.OuterTypeParameters()),
            Alias = root.Alias() is not { } alias ? null : new TypeAliasResponse { Symbol = c.Symbol(alias.Symbol())!, TypeArguments = c.Types(alias.TypeArguments()) },
        };
    }

    /// <summary>A node that the checker made, as a tree of its own.</summary>
    private static SourceFileResponse Encode(Node? node) => node is null ? SourceFileResponse.None : new SourceFileResponse(EncoderUtil.EncodeNode(node, null!));

    private static SourceFileResponse IndexSignature(CheckerSetup c, IndexInfoToIndexSignatureDeclarationParams @params)
    {
        Type keyType = c.ResolveType(@params.KeyType);
        Type valueType = c.ResolveType(@params.ValueType);
        Node? declaration = c.ResolveLocation(@params.Declaration);
        if (declaration is not null && (!AstUtil.IsIndexSignatureDeclaration(declaration) || declaration.Parameters().Length != 1))
        {
            throw RequestException.Client("expected an index signature declaration with one parameter");
        }
        Node? location = c.ResolveLocation(@params.Location);
        IndexInfo info = CheckerUtil.NewIndexInfo(keyType, valueType, @params.IsReadonly, declaration!);
        return Encode(c.Checker.IndexInfoToIndexSignatureDeclaration(info, location!, (Flags)@params.Flags));
    }

    private static string TypePredicateText(CheckerSetup c, TypePredicateToStringParams @params)
    {
        var kind = (TypePredicateKind)@params.Kind;
        if (kind is < TypePredicateKind.This or > TypePredicateKind.AssertsIdentifier)
        {
            throw RequestException.Client("invalid type predicate kind");
        }
        if (kind is TypePredicateKind.Identifier or TypePredicateKind.AssertsIdentifier && @params.ParameterName == "")
        {
            throw RequestException.Client("identifier type predicate requires a parameter name");
        }
        Type? type = @params.Type != 0 ? c.ResolveType(@params.Type)
            : kind is TypePredicateKind.This or TypePredicateKind.Identifier ? throw RequestException.Client("non-assertion type predicate requires a type")
            : null;
        Node? location = c.ResolveLocation(@params.Location);
        TypePredicate predicate = CheckerUtil.NewTypePredicate(kind, @params.ParameterName, @params.ParameterIndex, type!);
        return c.Checker.TypePredicateToStringEx(predicate, location!, (TypeFormatFlags?)@params.Flags ?? TypeFormatFlags.UseAliasDefinedOutsideCurrentScope);
    }

    private readonly record struct ProjectFile(Snapshot Snapshot, Project Project, Program Program, SourceFile? File);

    private static ProjectFile FindProjectFile(Snapshot snapshot, Handle handle, DocumentIdentifier file)
    {
        Project project = snapshot.ProjectCollection.GetProjectByHandle(handle) ?? throw RequestException.Client($"project {handle.Value} not found");
        Program program = project.GetProgram() ?? throw RequestException.Client("project has no program");
        return new ProjectFile(snapshot, project, program, FindSourceFile(program, file));
    }

    /// <summary>A snapshot with the auto-imports of a file, which the caller releases. The language server may use it, too.</summary>
    private Snapshot PrepareAutoImports(Context ctx, Snapshot snapshot, SourceFile file)
    {
        Snapshot prepared = snapshotHost.CloneSnapshotWithAutoImports(ctx, snapshot, LsConvUtil.FileNameToDocumentURI(file.FileName()), null);
        projectSession?.TryAdoptSnapshotInBackground(snapshot, prepared);
        return prepared;
    }

    private TextEdit[] GetImportAdderEdits(Context ctx, GetImportAdderEditsParams @params)
    {
        SnapshotData data = GetSnapshot(@params.Snapshot);
        ProjectFile place = FindProjectFile(data.Snapshot, @params.Project, @params.File);
        SourceFile file = place.File ?? throw NoSourceFile(@params.File);
        ID projectID = place.Project.ID();
        if (data.Snapshot.AutoImportRegistry() is { } current && current.IsPreparedForImportingFile(file.FileName(), projectID, data.Snapshot.UserPreferences()))
        {
            return ImportEdits(ctx, data, @params, place, projectID);
        }
        Snapshot prepared = PrepareAutoImports(ctx, data.Snapshot, file);
        try
        {
            place = FindProjectFile(prepared, @params.Project, @params.File);
            return ImportEdits(ctx, data, @params, place with { File = place.File ?? throw NoSourceFile(@params.File) }, projectID);
        }
        finally
        {
            prepared.Deref();
        }
    }

    private static TextEdit[] ImportEdits(Context ctx, SnapshotData data, GetImportAdderEditsParams @params, ProjectFile place, ID projectID)
    {
        (Snapshot snapshot, _, Program program, SourceFile? file) = place;
        if (snapshot.AutoImportRegistry() is not { } registry)
        {
            return [];
        }
        UserPreferences preferences = snapshot.UserPreferences();
        (Checker checker, Action done) = program.GetTypeChecker(ctx);
        try
        {
            View view = AutoImportUtil.NewView(registry, file!, projectID, program, checker, preferences.ModuleSpecifierPreferences());
            ImportAdder importAdder = AutoImportUtil.NewImportAdder(
                ctx, checker, view, snapshot.GetPreferences(file!.FileName().AsString()).FormatCodeSettings, snapshot.Converters(), preferences);
            var symbols = new CheckerSetup(data, program, checker, @params.Project);
            for (int i = 0; i < @params.Actions.Length; i++)
            {
                ImportAdderAction action = @params.Actions[i];
                if (action.Kind != "importSymbol")
                {
                    throw RequestException.Client($"unknown import adder action kind {SemverUtil.GoQuote(action.Kind)}");
                }
                SymbolReference symbol = action.Symbol ?? throw RequestException.Client($"import adder action {i} missing symbol");
                importAdder.AddImportFromExportedSymbol(symbols.ResolveSymbol(symbol), action.IsValidTypeOnlyUseSite ?? true);
            }
            return importAdder.HasFixes() ? ToTextEdits(file, importAdder.Edits()) : [];
        }
        finally
        {
            done();
        }
    }

    internal static TextEdit[] ToTextEdits(SourceFile file, IReadOnlyList<Lsp.LsProto.TextEdit> edits)
    {
        string text = file.OriginalText();
        LSPLineMap lineMap = LsConvUtil.ComputeLSPLineStarts(text);
        var result = new TextEdit[edits.Count];
        for (int i = 0; i < result.Length; i++)
        {
            int start = Offset(edits[i].Range.Start);
            int end = Offset(edits[i].Range.End);
            if (start < 0 || end < 0)
            {
                return [];
            }
            result[i] = new TextEdit { Pos = start, End = end, NewText = edits[i].NewText };
        }
        return result;

        int Offset(Position position)
        {
            if (position.Line >= (uint)lineMap.LineStarts.Length)
            {
                return -1;
            }
            long offset = (long)lineMap.LineStarts[(int)position.Line] + position.Character;
            return offset <= text.Length ? (int)offset : -1;
        }
    }

    private static LanguageService NewLanguageService(Snapshot snapshot, Program program, Handle handle, string activeFile) =>
        new((snapshot.ProjectCollection.GetProjectByHandle(handle) ?? throw RequestException.Client($"project {handle.Value} not found")).ID(), program, snapshot, activeFile);

    private ReferencedSymbolEntry[] GetReferencedSymbolsForNode(Context ctx, GetReferencedSymbolsForNodeParams @params)
    {
        SnapshotData data = GetSnapshot(@params.Snapshot);
        Program program = data.GetProgram(@params.Project);
        Node node = SnapshotData.ResolveNode(program, @params.Node);
        LanguageService service = NewLanguageService(data.Snapshot, program, @params.Project, "");
        var result = new List<ReferencedSymbolEntry>();
        foreach (SymbolAndEntries entry in service.GetReferencedSymbolsForNode(ctx, @params.Position, node, program.GetSourceFiles()) ?? [])
        {
            if (entry.DefinitionNode() is not { } definition)
            {
                continue;
            }
            var references = new List<NodeHandle>();
            foreach (ReferenceEntry reference in entry.References() ?? [])
            {
                if (reference.IsNodeEntry())
                {
                    references.Add(Responses.Node(reference.Node()));
                }
            }
            result.Add(new ReferencedSymbolEntry
            {
                Definition = Responses.Node(definition),
                Symbol = data.Symbol(entry.DefinitionSymbol(), @params.Project),
                References = [.. references],
            });
        }
        return [.. result];
    }

    private SignatureUsageResponse[] GetSignatureUsages(Context ctx, GetSignatureUsagesParams @params)
    {
        SnapshotData data = GetSnapshot(@params.Snapshot);
        Program program = data.GetProgram(@params.Project);
        Node declaration = SnapshotData.ResolveNode(program, @params.SignatureDecl);
        List<SignatureUsage>? usages = NewLanguageService(data.Snapshot, program, @params.Project, "").GetSignatureUsages(ctx, declaration);
        return usages?.ConvertAll(static usage => new SignatureUsageResponse { Name = Responses.Node(usage.Name), Call = Responses.Node(usage.Call) }).ToArray() ?? [];
    }

    private CompletionInfoResponse? GetCompletionsAtPosition(Context ctx, GetCompletionsAtPositionParams @params)
    {
        if (@params.IncludeSymbol)
        {
            // The client may ask for their types.
            ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.API);
        }
        SnapshotData data = GetSnapshot(@params.Snapshot);
        ProjectFile place = FindProjectFile(data.Snapshot, @params.Project, @params.File);
        if (place.File is null)
        {
            return null;
        }
        (CompletionList? list, Exception? err) = Completions(place);
        if (err is not null && GoErrors.Is(err, LanguageServiceUtil.ErrNeedsAutoImports))
        {
            if (@params.IncludeSymbol)
            {
                throw RequestException.Client($"snapshot is not prepared for auto-imports for {@params.File}");
            }
            Snapshot prepared = PrepareAutoImports(ctx, data.Snapshot, place.File);
            try
            {
                if (ctx.Err() is not null)
                {
                    throw ContextError(ctx);
                }
                place = FindProjectFile(prepared, @params.Project, @params.File);
                (list, err) = place.File is null ? (null, null) : Completions(place);
            }
            finally
            {
                prepared.Deref();
            }
        }
        if (err is not null)
        {
            throw new RequestException(err);
        }
        return list is null ? null : new CompletionInfoResponse
        {
            IsIncomplete = list.IsIncomplete,
            Entries = list.Items.ConvertAll(item => Entry(item.Item, item.Symbol)).ToArray(),
        };

        (CompletionList?, Exception?) Completions(ProjectFile place) => NewLanguageService(place.Snapshot, place.Program, @params.Project, place.File!.FileName().AsString())
            .GetCompletionsAtPosition(ctx, place.File, (int)@params.Position, @params.TriggerCharacter!, @params.IncludeSymbol);

        CompletionEntryResponse Entry(Lsp.LsProto.CompletionItem item, Symbol? symbol) => new()
        {
            Name = item.Label,
            Kind = (uint)(item.Kind ?? 0),
            SortText = item.SortText,
            InsertText = item.InsertText,
            FilterText = item.FilterText,
            Detail = item.Detail,
            LabelDetails = item.LabelDetails is not { } details ? null : new CompletionEntryLabelDetailsResponse { Detail = details.Detail, Description = details.Description },
            Symbol = data.Symbol(symbol, @params.Project),
        };
    }
}
