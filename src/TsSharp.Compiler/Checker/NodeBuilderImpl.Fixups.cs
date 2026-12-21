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
