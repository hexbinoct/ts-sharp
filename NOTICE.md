# Notice

ts-sharp is a C# port of the TypeScript compiler, https://github.com/microsoft/TypeScript (tag v7.1.2),
Copyright (c) Microsoft Corporation, licensed under the Apache License, Version 2.0. ts-sharp is licensed under the same
license, see [LICENSE.txt](LICENSE.txt). It has been changed throughout: the code was translated from Go to C#, and in places
redesigned for .NET. Each ported source file names the file it was ported from.

ts-sharp is an independent project. It is not made, supported or endorsed by Microsoft. TypeScript is a trademark of
Microsoft; the name is used here only to say what this software is compatible with.

The texts of all licenses below are in [licenses/](licenses).

| What | From | License |
|---|---|---|
| Everything not listed below, including the bundled `lib.*.d.ts` files, the diagnostic messages with their translations, and tests derived from TypeScript's own | microsoft/TypeScript v7.1.2 | [LICENSE.txt](LICENSE.txt), and the notices that TypeScript passes on for its own sources: [TypeScript-NOTICE.txt](licenses/TypeScript-NOTICE.txt). They cover, among others, xxh3 (`Core/Xxh3.cs`), parcel-bundler/watcher (`FsWatch/`), go-winio (`Vfs/OsVfs/NativePath.cs`) and the DOM library files |
| Sorting (`Core/GoSort*.cs`), math and big numbers (`JsNum/GoMath.cs`, `JsNum/GoBig.cs`), number formatting (`JsNum/GoFloatFormat.cs`), Unicode case tables (`StringUtil/Generated/GoUnicode*.cs`) | Go standard library, Copyright 2009 The Go Authors | [BSD 3-Clause](licenses/go-LICENSE.txt) |
| Language tags (`XText/Language/`) and their tables | golang.org/x/text v0.44.0, Copyright 2009 The Go Authors | [BSD 3-Clause](licenses/go-LICENSE.txt) |
| Data in the Unicode and language tables | Unicode Character Database and CLDR, Copyright Unicode, Inc. | [Unicode License v3](licenses/unicode-LICENSE.txt) |
| Types and documentation of the Language Server Protocol (`Lsp/LsProto/`), generated from its meta-model (`tools/TsSharp.Generators/LsProto/lspModel.json`) | microsoft/vscode-languageserver-node, Copyright (c) Microsoft Corporation | [MIT](licenses/vscode-languageserver-node-LICENSE.txt) |
| Text diff of the test runner (`tests/TsSharp.Baselines/TsBaseline/Patience.cs`) | peter-evans/patience v0.3.0, Copyright (c) 2022 Peter Evans | [MIT](licenses/patience-LICENSE.txt) |
| The .NET runtime, which a published `tssharp` contains | dotnet/runtime, Copyright (c) .NET Foundation and Contributors | [MIT](licenses/dotnet-LICENSE.txt), [notices](licenses/dotnet-THIRD-PARTY-NOTICES.txt) |
| The garbage collector's contract with the runtime (`src/TsSharp.Gc/interface/`), copied; the shape of the allocation and write barrier helpers (`src/TsSharp.Gc/link/alloc.S`, `barriers.S`, `bulk.cpp`) and the class `ObjectHeader` that a build without object headers puts into CoreLib (`tools/corelib/patch/ObjectHeader.cs`), written anew with the names, registers and signatures of the originals | dotnet/runtime v11.0.1, Copyright (c) .NET Foundation and Contributors | [MIT](licenses/dotnet-LICENSE.txt) |
| Lines of .NET's own garbage collector in the patch that plants errors into it (`tests/gcfaults/faults.patch`); not part of the program | dotnet/runtime v11.0.1, `src/coreclr/gc`, Copyright (c) .NET Foundation and Contributors | [MIT](licenses/dotnet-LICENSE.txt) |

`dotnet publish` puts these files next to the program. Keep them with it when you pass it on.
