// C#-only stopgaps for part F (nodebuilderimpl.go); no Go counterpart in the checker package.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.ContentMapping;
using TsSharp.TsPath;

namespace TsSharp.Checking;

public sealed partial class NodeBuilderImpl
{
    // STOPGAP: Go calls contentmapper.RewritesForImport (tsc/internal/contentmapper/filematcher.go), which is not ported
    // yet (only FilterExtensionRewrites is, in _Shims/TsOptions/ContentMapper.cs). This is a faithful port of its body;
    // replace the call with ContentMapperUtil.RewritesForImport once the contentmapper package lands.
    internal static ReadOnlySpan<ExtensionRewrite> rewriteContentMappedModuleSpecifier_rewritesForImport(ExtensionRewrite[] rewrites, RootedFilePath importingFile, ModuleSpecifier specifier, Func<RootedFilePath, string> extensionForFileName, CaseSensitivity caseSensitivity)
    {
        if (!importingFile.IsEmpty && extensionForFileName != null && specifier.IsRelative())
        {
            var path = importingFile.Directory().ResolveFile(specifier.AsString());
            return ContentMapperUtil.FilterExtensionRewrites(rewrites, extensionForFileName(path), caseSensitivity);
        }
        return rewrites;
    }
}

// STOPGAP: Go uses CompositeSymbolIdentity (a struct) by value as the key of NodeBuilderContext.symbolDepth, so two
// identities with the same fields are the same key. The foundation declares it as a class (Go takes its address in
// visitAndTransformType), which would make the dictionary compare references; value equality restores Go's semantics.
public sealed partial class CompositeSymbolIdentity : IEquatable<CompositeSymbolIdentity>
{
    public bool Equals(CompositeSymbolIdentity other) =>
        other is not null && isConstructorNode == other.isConstructorNode && symbolId.Equals(other.symbolId) && nodeId.Equals(other.nodeId);

    public override bool Equals(object obj) => obj is CompositeSymbolIdentity other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(isConstructorNode, symbolId, nodeId);
}

// Go: *wrappingTracker satisfies nodebuilder.SymbolTracker implicitly; its methods are public in the manifest, so the
// interface is implemented implicitly once declared here.
internal sealed partial class wrappingTracker : TsSharp.NodeBuilding.SymbolTracker
{
}
