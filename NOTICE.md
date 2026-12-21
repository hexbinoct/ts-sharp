# Notice

ts-sharp is a C# port of the TypeScript compiler (https://github.com/microsoft/TypeScript, tag v7.1.2),
Copyright (c) Microsoft Corporation, licensed under the Apache License, Version 2.0
(see `LICENSE-TypeScript.txt`). Ported source files carry a header naming the Go file they were ported from.
Generated files are produced from TypeScript's own data files (`ast.json`, `diagnosticMessages.json`,
compiler option definitions, Unicode tables) and bundled `lib.*.d.ts` files.

Parts of the Go standard library are ported so that results match tsgo bit for bit: sorting
(`Core/GoSort*.cs`, from `slices`), `math` (`JsNum/GoMath.cs`), `math/big` parsing (`JsNum/GoBig.cs`),
float formatting (`JsNum/GoFloatFormat.cs`) and Unicode case tables (`StringUtil/Generated/GoUnicodeCase.Generated.cs`).
Copyright (c) 2009 The Go Authors. Licensed under the BSD 3-Clause license (https://go.dev/LICENSE).
