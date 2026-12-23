// Ported from TypeScript v7.1.2: tsc/internal/lsp/lsproto/baseproto.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Core;
using TsSharp.JsonRpc;

namespace TsSharp.Lsp.LsProto;

// https://microsoft.github.io/language-server-protocol/specifications/base/0.9/specification/
//
// Go's BaseReader and BaseWriter only embed jsonrpc.Reader and jsonrpc.Writer "for backwards compatibility"; here the
// functions return those.

public static partial class LsProtoUtil
{
    /// <summary>NewBaseReader creates a new BaseReader.</summary>
    public static Reader NewBaseReader(IGoReader r) => JsonRpcUtil.NewReader(r);

    /// <summary>NewBaseWriter creates a new BaseWriter.</summary>
    public static Writer NewBaseWriter(IGoWriter w) => JsonRpcUtil.NewWriter(w);
}
