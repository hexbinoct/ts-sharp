// Go: ast.SourceFile satisfies lsconv.Script structurally; C# has to say so.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.LanguageServices.LsConv;

namespace TsSharp.Ast;

public sealed partial class SourceFile : Script;
