// Ported from TypeScript v7.1.2: tsc/internal/ls/hovericon.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    /// <summary>
    /// vsImageCatalogGuid is the GUID of the shared VS image catalog (see
    /// Microsoft.VisualStudio.Imaging.KnownImageIds), mirroring the constant duplicated in
    /// TypeScript-VS's ImageIdMapping.cs (which avoids taking an assembly reference just for this GUID).
    /// </summary>
    private const string vsImageCatalogGuid = "ae27a6b0-e345-4288-96df-5eaf394ee369";

    // Known image IDs from Microsoft.VisualStudio.Imaging.KnownImageIds, restricted to the subset
    // consumed by TypeScript-VS's ImageIdMapping.cs for hover tooltips. Corsa (this LSP server) has no
    // TSServer/Roslyn dependency to reuse that mapping from, so the values are duplicated here.
    private const int imageIdWarning = 0x00000637;
    private const int imageIdKeyword = 0x00000635;
    private const int imageIdModulePrivate = 0x0000077D;
    private const int imageIdModuleProtected = 0x0000077E;
    private const int imageIdModulePublic = 0x0000077F;
    private const int imageIdType = 0x00000CA1;
    private const int imageIdNamespace = 0x0000079F;
    private const int imageIdClassPrivate = 0x000001D7;
    private const int imageIdClassProtected = 0x000001D8;
    private const int imageIdClassPublic = 0x000001D9;
    private const int imageIdInterfacePrivate = 0x00000646;
    private const int imageIdInterfaceProtected = 0x00000647;
    private const int imageIdInterfacePublic = 0x00000648;
    private const int imageIdEnumPrivate = 0x00000469;
    private const int imageIdEnumProtected = 0x0000046A;
    private const int imageIdEnumPublic = 0x0000046B;
    private const int imageIdEnumMember = 0x00000465;
    private const int imageIdLocalVariable = 0x000006D3;
    private const int imageIdPropertyPrivate = 0x00000982;
    private const int imageIdPropertyProtected = 0x00000983;
    private const int imageIdPropertyPublic = 0x00000984;
    private const int imageIdMethodPrivate = 0x00000756;
    private const int imageIdMethodProtected = 0x00000757;
    private const int imageIdMethodPublic = 0x00000758;
    private const int imageIdLabel = 0x0000067D;
    private const int imageIdAssembly = 0x000000C4;
    private const int imageIdConstantPrivate = 0x0000026A;
    private const int imageIdConstantProtected = 0x0000026B;
    private const int imageIdConstantPublic = 0x0000026C;

    /// <summary>
    /// getVSHoverImageId maps a symbol's ScriptElementKind/modifiers to the VS image shown next to the
    /// symbol name in hover tooltips. This mirrors TypeScript-VS's ImageIdMapping.GetImageId, which the
    /// legacy (TSServer-backed) hover path uses; Corsa has no TSServer to source that mapping from, so
    /// the LSP hover response must carry the equivalent icon directly.
    /// </summary>
    internal static VSImageId getVSHoverImageId(ScriptElementKind kind, ScriptElementKindModifier modifiers)
    {
        // No internal/exported arm: the *Internal VS icons carry a chevron overlay that conveys
        // C# assembly-scoped visibility, a concept that doesn't apply to TypeScript.
        int pick(int @private, int @protected, int @public) =>
            (modifiers & ScriptElementKindModifier.Private) != 0 ? @private
            : (modifiers & ScriptElementKindModifier.Protected) != 0 ? @protected
            : @public;

        int id = kind switch
        {
            ScriptElementKind.Warning => imageIdWarning,
            ScriptElementKind.Keyword => imageIdKeyword,
            ScriptElementKind.ScriptElement => pick(imageIdModulePrivate, imageIdModuleProtected, imageIdModulePublic),
            ScriptElementKind.PrimitiveType => imageIdType,
            ScriptElementKind.ModuleElement => imageIdNamespace,
            ScriptElementKind.ConstructorImplementationElement
                or ScriptElementKind.ClassElement
                or ScriptElementKind.LocalClassElement
                or ScriptElementKind.TypeElement
                => pick(imageIdClassPrivate, imageIdClassProtected, imageIdClassPublic),
            ScriptElementKind.InterfaceElement => pick(imageIdInterfacePrivate, imageIdInterfaceProtected, imageIdInterfacePublic),
            ScriptElementKind.EnumElement => pick(imageIdEnumPrivate, imageIdEnumProtected, imageIdEnumPublic),
            ScriptElementKind.EnumMemberElement => imageIdEnumMember,
            ScriptElementKind.ParameterElement
                or ScriptElementKind.VariableElement
                or ScriptElementKind.LocalVariableElement
                or ScriptElementKind.VariableUsingElement
                or ScriptElementKind.VariableAwaitUsingElement
                or ScriptElementKind.LetElement
                or ScriptElementKind.String
                => imageIdLocalVariable,
            ScriptElementKind.ConstElement => pick(imageIdConstantPrivate, imageIdConstantProtected, imageIdConstantPublic),
            ScriptElementKind.MemberGetAccessorElement
                or ScriptElementKind.MemberSetAccessorElement
                or ScriptElementKind.MemberVariableElement
                or ScriptElementKind.MemberAccessorVariableElement
                => pick(imageIdPropertyPrivate, imageIdPropertyProtected, imageIdPropertyPublic),
            ScriptElementKind.FunctionElement
                or ScriptElementKind.LocalFunctionElement
                or ScriptElementKind.MemberFunctionElement
                or ScriptElementKind.CallSignatureElement
                or ScriptElementKind.IndexSignatureElement
                or ScriptElementKind.ConstructSignatureElement
                => pick(imageIdMethodPrivate, imageIdMethodProtected, imageIdMethodPublic),
            ScriptElementKind.TypeParameterElement => imageIdType,
            ScriptElementKind.Label => imageIdLabel,
            ScriptElementKind.Alias => imageIdModulePublic,
            _ => imageIdAssembly,
        };
        return new VSImageId { Guid = vsImageCatalogGuid, Id = id };
    }

    /// <summary>
    /// buildVSHoverRawContent assembles the VS-specific rich hover content (symbol icon + colorized
    /// declaration line, plus an optional colorized documentation block) matching the shape that
    /// TypeScript-VS's legacy HoverService.cs builds from TSServer's quickinfo-full response
    /// (ImageElement + ClassifiedTextElement wrapped in a ContainerElement).
    /// </summary>
    internal static VSContainerElement buildVSHoverRawContent(VSImageId imageId, VSClassifiedTextRun[] quickInfoRuns, VSClassifiedTextRun[] documentationRuns)
    {
        if (quickInfoRuns.Length == 0)
        {
            return null;
        }

        var displayLine = new VSContainerElement
        {
            Style = VSContainerElementStyle.Wrapped,
            Elements = [new VSImageElement { ImageId = imageId }, new VSClassifiedTextElement { Runs = quickInfoRuns }],
        };

        if (documentationRuns.Length == 0)
        {
            return displayLine;
        }

        return new VSContainerElement
        {
            Style = VSContainerElementStyle.Stacked,
            Elements = [displayLine, new VSClassifiedTextElement { Runs = documentationRuns }],
        };
    }
}
